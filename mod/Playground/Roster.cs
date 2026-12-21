using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppEmber.Balancing.Sheets.Characters.Specializations;
using Il2CppEmber.Balancing.Sheets.RankModifiers;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Balancing.SimulationBridge;
using Il2CppEmber.Balancing.SimulationBridge.Effects.QuestEffects;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.Utilities;
using Il2CppEmber.Scopes.GameRun.Player.Services;
using Il2Cppgg.leyline.balancing.Data;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppPhoton.Deterministic;
using UnityEngine;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private const int BasePartySize=3;
    private int PartySize=>registry._dataReader.MaxHeroesOnBoard.CurrentValue;
    private readonly Dictionary<int,int> sizeBonuses=new();
    private readonly Dictionary<HeroId,UnitPlan> members=new();
    private static readonly string[] keys={"totalRushTriggers","totalStallTriggers","globalShardsGenerated","globalRerolls"};
    private static BalancingRef<IHeroEntry> HeroRef(int id)=>new(new BalancingEntryId("Hero",id));
    private static BalancingRef<IRankModifierEntry> ModRef(int id)=>new(new BalancingEntryId("RankModifier",id));
    private static BalancingRef<IRelicEntry> RelicRef(int id)=>new(new BalancingEntryId("Relic",id));
    // The demo serializes the item sheet name as "tem".
    private static BalancingRef<IItemEntry> ItemRef(int id)=>new(new BalancingEntryId("tem",id));

    private static HeroChoice BaseHero(int id)=>new(HeroRef(id),1,RankModifierHelper.NoModifiers,
        new Il2CppSystem.Nullable<BalancingRef<IHeroSpecializationEntry>>());

    private void Restore()
    {
        var player=staging._playerService.Cast<PlayerService>();
        if(setup.History is {} replay && replay.Stage==setup.Stage)
        {
            // The fresh sandbox has already rolled an Act 1 boss. Moving its
            // floor cursor does not replace that boss's combat effects. Use the
            // native remove/add notifications, then restore the saved stacks
            // below so activation cannot reset accumulated Frost, Burn or Poison.
            var active=player.Data.ActiveActBossRelics;
            int wanted=replay.ActBossEffect??0;
            if(active.Count!=0 && (active.Count!=1 || active[0].EntryRef.Id.SequentialId!=wanted))
                player.ClearActBossRelics();
            if(wanted!=0 && player.Data.ActiveActBossRelics.Count==0)
                player.ActivateActBossRelic(RelicRef(wanted));
        }
        if(setup.History?.Global is {} values)
            foreach(var (key,value) in values)
                registry.SetPermanentGlobalCustomData(key,RecordedValue(value));
        ApplyCounters();
        IEnumerable<int> StartingRelics()
        {
            foreach(var relic in player.Data.ActiveRelics.Values) yield return relic.EntryRef.Id.SequentialId;
        }
        foreach(var (id,recorded,grant) in setup.RelicsToRestore(StartingRelics()))
        {
            if(!catalog.Relics.ContainsKey(id)) continue;
            if(grant) RestoreOwnedRelic(id);
            if(recorded!=null) RestoreRelic(id,recorded);
        }
        // Rebuild the native one-fight effect once per sandbox, outside inventory.
        if(setup.Rule!=0) player.ActivateLimitedRelic(RelicRef(setup.Rule),1);
        if(Setup.SoloRule(setup.Rule)) registry.SetTeamSizeFromNetworkData(1);
        if(setup.History is {} history)
        {
            // Only apply a known event choice, never infer it from a crossroads
            // prompt (e.g. the safe choice in The Slumbering Monster has no Burn).
            foreach(int id in history.CombatEventsFor(setup.Stage))
                player.ActivateLimitedRelic(RelicRef(id),1);
            // Set the native values directly. Spending or restoring a rewind
            // via the service would also trigger rewards and notifications.
            var data=player.Data;
            data.AccumulatedShards.Value=history.RewindShards ?? history.RewindBank(
                data.AccumulatedShards.Value,player._playerSingleton.AccumulatedShardsPerFightWon);
            data.IsStabilizerActive.Value=history.RewindActive;
        }
        var balance=player.Data.CurrentShards;
        if(setup.Shards>=0) balance.Value=setup.Shards;
        else setup.Shards=balance.Value;
        // Older layouts could have five fielded heroes without a size relic.
        // Preserve the extras in open reserve slots when the team limit drops.
        int fielded=setup.Heroes.Count(h=>h.Reserve<0);
        if(setup.History!=null && !Setup.SoloRule(setup.Rule) && fielded>PartySize) registry.SetTeamSizeFromNetworkData(fielded);
        setup.FitParty(PartySize,registry._dataReader.MaxHeroesInReserve.CurrentValue);
        foreach(var plan in setup.Heroes.OrderBy(h=>h.Reserve))
        {
            if(!catalog.Heroes.ContainsKey(plan.Id)) continue;
            var hero=CreateMember(plan,restoreIdentity:setup.History?.Stage==setup.Stage);
            for(int i=0;i<plan.Equipment.Length;i++)
            {
                if(!catalog.Items.ContainsKey(plan.Equipment[i])) continue;
                GiveItem(plan.Equipment[i],i<hero.ItemSlotCount?hero:null,i<hero.ItemSlotCount?i:-1,
                    plan.EquipmentTriggers[i],plan.EquippedEffects?.ElementAtOrDefault(i));
            }
        }
        for(int i=0;i<setup.Inventory.Count;i++)
            if(catalog.Items.ContainsKey(setup.Inventory[i])) GiveItem(setup.Inventory[i],null,-1,setup.InventoryTriggers[i],
                setup.BagEffects.ElementAtOrDefault(i));
    }

    // Guildrun 0.5.14 pickup rewards. Only skip acquisition for these entries.
    // Continuous perks, party expansion and combat triggers need native setup.
    private static bool InstantRelic(int id)=>id is
        720 or (>=725 and <=731) or 4039 or                         // instant kits and all seven Crests
        6001 or (>=6003 and <=6006) or 6010 or 6013 or             // starting bonuses
        (>=6018 and <=6038);                                        // equipment, Crests and Parcels

    private static bool PayoutQuest(int id)=>id is
        701 or 703 or 705 or 707 or 710 or 1027 or 1028 or 1029 or 2041 or 6002 or // Shards
        2017 or 3057 or 3058;                                                      // items and heroes

    private void RestoreOwnedRelic(int id)
    {
        int before=PartySize;
        if(InstantRelic(id))
        {
            // Recreate ownership without dispatching a new pickup. The saved
            // layout already contains whatever the player kept from this relic.
            var relic=new Il2CppEmber.Scopes.GameRun.Player.Data.Relics.RelicData(RelicRef(id));
            staging._playerService.Cast<PlayerService>().Data.ActiveRelics.Add(relic.Id,relic);
        }
        else staging._playerService.GrantRelic(RelicRef(id));
        sizeBonuses[id]=PartySize-before;
    }

    private void PickRelic(int id)
    {
        int before=PartySize;
        var active=flow._playerService.Cast<PlayerService>().Data.ActiveRelics;
        var owned=new HashSet<RelicId>();
        foreach(var relic in active.Values) owned.Add(relic.Id);
        flow._playerService.GrantRelic(RelicRef(id));
        sizeBonuses[id]=PartySize-before;
        // A bundle may include another relic. Keep the actual roll for Proceed.
        foreach(var relic in active.Values)
            if(!owned.Contains(relic.Id)) setup.Relics.Add(relic.EntryRef.Id.SequentialId);
    }

    private void RemoveRelic(RelicId id)
    {
        var active=flow._playerService.Cast<PlayerService>().Data.ActiveRelics;
        if(!active.TryGetValue(id,out var relic)) return;
        int key=relic.EntryRef.Id.SequentialId;
        int before=PartySize;
        sizeBonuses.TryGetValue(key,out int bonus);
        var service=flow._effectsService;
        var data=service.Data;
        if(data.EffectsByRelic.TryGetValue(id,out var ids))
        {
            var removed=new List<EffectId>();
            foreach(var effect in ids) removed.Add(effect);
            service.RemoveEffects(ids);
            data.EffectsByRelic.Remove(id);
            foreach(var effect in removed)
            {
                data.CompletedQuestEffects.Remove(effect);
                data.PendingQuestEffectsToComplete.Remove(effect);
                data.OnGoingQuestEffectsProgress.Remove(effect);
                data.OnGoingQuestEffectsProgressPreview.Remove(effect);
            }
        }
        data.CompletedRelicQuests.Remove(id);
        active.Remove(id);
        int index=recordedRelics.TryGetValue(id,out var original) ? setup.History.Relics.IndexOf(original) : setup.Relics.IndexOf(key);
        if(index>=0)
        {
            setup.Relics.RemoveAt(index);
            if(setup.History!=null && index<setup.History.Relics.Count) setup.History.Relics.RemoveAt(index);
        }
        recordedRelics.Remove(id);
        sizeBonuses.Remove(key);
        if(relics._relicViews.TryGetValue(id,out var view))
        {
            relics._relicViews.Remove(id);
            if(view)
            {
                view.gameObject.SetActive(false);
                view.transform.SetParent(null,false);
                view.Dispose();
                UnityEngine.Object.Destroy(view.gameObject);
            }
        }
        service.RefreshConstantEffects();
        // A one-time team size grant does not have a constant effect to undo.
        if(bonus!=0 && PartySize==before)
            registry.SetTeamSizeFromNetworkData(Math.Max(BasePartySize,before-bonus));
        int extra=registry.Data.HeroesOnBoardCount()-PartySize;
        if(extra>0)
            foreach(var hero in members.Keys.Reverse().ToArray())
            {
                if(extra<=0) break;
                if(registry._dataReader.IsHeroInReserve(hero) || !registry.TryFindFirstEmptyReserveSlot(out int slot)) continue;
                var cell=placed.TryGetValue(hero,out var pos)?pos:registry.Data.Heroes[hero].CellPosition;
                if(board!=null) board.SwapReserveAndBoardPositions(slot,cell);
                else registry.SetHeroToReserve(hero,slot);
                extra--;
            }
        relics.UpdateRelicView();
        Changed();
    }

    private HeroData CreateMember(UnitPlan plan,bool restoreIdentity=false)
    {
        var create=new HeroCreationParams(BaseHero(plan.Id));
        // Use the normal creation parameter so the registry, board, UI and
        // simulation all refer to the same hero from the start.
        if(restoreIdentity && Guid.TryParse(plan.Recorded?.Entity,out var saved) && saved!=Guid.Empty)
        {
            var id=new Il2CppSystem.Guid(saved.ToString("D"));
            if(!members.ContainsKey(new HeroId(id))) create.Guid=new Il2CppSystem.Nullable<Il2CppSystem.Guid>(id);
        }
        if(plan.X>=0 && plan.Y>=0 && plan.Reserve<0)
            create.StartingPosition=new Il2CppSystem.Nullable<Vector2Int>(new Vector2Int(plan.X,plan.Y));
        if(plan.B>0)
        {
            var spec=catalog.Specs[plan.B].Spec;
            create.SpecializationInfo=new Il2CppSystem.Nullable<BalancingRef<IHeroSpecializationEntry>>(
                new BalancingRef<IHeroSpecializationEntry>(spec.Id));
            create.Rank=plan.Rank;
            var mods=new Il2CppSystem.Collections.Generic.Dictionary<int,BalancingRef<IRankModifierEntry>>();
            if(plan.A>0) mods.Add(3,ModRef(plan.A));
            if(plan.S>0) mods.Add(4,ModRef(plan.S));
            create.RankModifiers=mods.Cast<Il2CppSystem.Collections.Generic.IReadOnlyDictionary<int,BalancingRef<IRankModifierEntry>>>();
        }
        registry.CreateHero(create);
        if(!registry.Data.TryGetHeroData(HeroRef(plan.Id),out var hero))
            throw new InvalidOperationException("The selected hero could not be created.");
        members[hero.HeroId]=plan;
        if(plan.Recorded!=null) RestoreMember(hero,plan);
        if(plan.Reserve>=0)
        {
            if(registry._dataReader.IsHeroInReserve(hero.HeroId))
            {
                int old=registry._dataReader.GetHeroReserveIndex(hero.HeroId);
                if(old!=plan.Reserve) registry.SwapHeroReserveSlots(hero.HeroId,old,plan.Reserve);
            }
            else if(board!=null) board.SwapReserveAndBoardPositions(plan.Reserve,hero.CellPosition);
            else registry.SetHeroToReserve(hero.HeroId,plan.Reserve);
        }
        ApplyTriggerBonuses(hero,plan);
        foreach(var (type,bonus) in plan.StatBonuses)
            if(bonus!=0 && CardStat(hero._stats,(TargetStatType)type).HasValue)
                registry.AddPermanentStatBonus(hero.HeroId,(TargetStatType)type,WholeBonus(bonus));
        if(plan.StatBonuses.ContainsKey((int)TargetStatType.MaxHealth) ||
           plan.Recorded?.Stats?.ContainsKey((int)TargetStatType.MaxHealth)==true) FillHealth(hero);
        return hero;
    }

    // Recreate only this combatant through the registry. This removes old
    // abilities and stat sources while keeping the board and existing item IDs.
    private void ReplaceMember(HeroId id,UnitPlan plan)
    {
        bool inspecting=InspectedHero() is {} shown && shown.HeroId.Equals(id);
        var equippedIds=registry.Data.Heroes[id].ToSaveDto().ItemIds;
        registry.DiscardHero(id);
        members.Remove(id);
        placed.Remove(id);
        registry.Data.MaxedOutHeroes.Remove(HeroRef(plan.Id));
        var hero=CreateMember(plan);
        for(int i=0;i<Math.Min(hero.ItemSlotCount,equippedIds.Length);i++)
        {
            var item=new ItemId(equippedIds[i]);
            if(registry.Data.Items.ContainsKey(item) && registry.Data.UnequippedItems.Contains(item))
                registry.EquipItem(hero.HeroId,item,new Il2CppSystem.Nullable<int>(i));
        }
        flow._effectsService.RefreshConstantEffects();
        if(inspecting && sidebar) sidebar.ShowHeroCard(hero.HeroId);
        log($"Updated {catalog.Heroes[plan.Id].Name} at rank {plan.Rank} in place.");
    }

    private void EditUpgrade(HeroId id,int rank)
    {
        var plan=members[id];
        var choices=rank==1 ? new[]{BaseTrigger(plan)} : catalog.Upgrades(plan,rank);
        if(rank>1 && plan.Upgrade(rank)!=0)
            choices=choices.Prepend(new Option(Kind.None,0,"None","Remove upgrade",null,null));
        string title=rank==1?"BASE ABILITY":rank==2?"B  /  SPECIALIZATION":rank==3?"A  /  UPGRADE":"S  /  UPGRADE";
        Open(title,choices,1,o=>ChooseUpgrade(id,rank,o),plan.Id,rank);
    }

    private void ChooseUpgrade(HeroId id,int rank,Option choice)
    {
        var plan=members[id];
        if(rank>1 && choice.Kind!=Kind.None && !catalog.Upgrades(plan,rank).Contains(choice))
            throw new InvalidOperationException("That upgrade is no longer available.");
        int count=pendingCounts.GetValueOrDefault(choice);
        if((rank==1 || plan.Upgrade(rank)==choice.Id) && count==plan.Triggers[rank-1]) return;
        if(rank<=plan.Rank || plan.Triggers.Any(v=>v!=0))
        {
            SaveLayout();
            if(rank>1) plan.SetUpgrade(rank,choice.Id);
            plan.Triggers[rank-1]=count;
            if(plan.A!=0 && !catalog.Upgrades(plan,3).Any(o=>o.Id==plan.A)) plan.SetUpgrade(3,0);
            if(plan.S!=0 && !catalog.Upgrades(plan,4).Any(o=>o.Id==plan.S)) plan.SetUpgrade(4,0);
            ReplaceMember(id,plan);
            return;
        }
        var data=registry.Data;
        var hero=data.Heroes[id];
        int next=plan.Rank+1;
        if(hero.GetNextRank()!=next) throw new InvalidOperationException("Unexpected hero rank.");
        // Give the native picker exactly the chosen entry. Its commit path applies
        // class changes, ability effects, stat bonuses, item slots and HUD events.
        try
        {
            if(next==2)
            {
                var spec=new HeroSpecializationChoice(new BalancingRef<IHeroSpecializationEntry>(choice.Spec.Id));
                data.PendingHeroSpecializationChoiceData=new HeroSpecializationChoiceData(id,
                    new Il2CppReferenceArray<HeroSpecializationChoice>(new[]{spec}));
                data.HasPendingRankUp=true;
                registry.PickHeroSpecialization(0);
            }
            else
            {
                var list=new Il2CppSystem.Collections.Generic.List<BalancingRef<IRankModifierEntry>>();
                list.Add(ModRef(choice.Id));
                data.PendingRankModifierChoiceData=new RankModifierChoiceData(id,
                    list.Cast<Il2CppSystem.Collections.Generic.IEnumerable<BalancingRef<IRankModifierEntry>>>(),next,1);
                data.HasPendingRankUp=true;
                registry.PickRankModifier(0);
            }
        }
        finally
        {
            if(data.HasPendingRankUp) registry.DebugClearPendingChoices();
            if(hero.Rank==next)
            {
                plan.SetUpgrade(next,choice.Id);
            }
        }
        if(hero.Rank!=next) throw new InvalidOperationException("The game did not apply the selected upgrade.");
        plan.Triggers[rank-1]=count;
        if(count>0)
        {
            ApplyTriggerBonuses(hero,plan);
            flow._effectsService.RefreshConstantEffects();
        }
        log($"Sandbox rank {hero.Rank} applied to {catalog.Heroes[plan.Id].Name} with {choice.Name}.");
    }

    private void GiveItem(int id,HeroData hero,int slot,int triggers=0,RecordedEffect recorded=null)
    {
        var bag=registry.Data.UnequippedItems;
        var old=new HashSet<ItemId>();
        for(int i=0;i<bag.Count;i++) old.Add(bag[i]);
        registry.CreateItem(ItemRef(id));
        for(int i=0;i<bag.Count;i++)
        {
            var item=bag[i];
            if(old.Contains(item)) continue;
            if(recorded!=null) RestoreItem(item,recorded);
            else if(triggers>0 && Scaling(id) is {} rule) SetItemCount(item,rule,triggers);
            if(hero!=null) registry.EquipItem(hero.HeroId,item,new Il2CppSystem.Nullable<int>(slot));
            else if(i!=slot && slot>=0 && slot<bag.Count) registry.MoveItem(item,slot);
            return;
        }
    }

    private void ApplyCounters()
    {
        for(int i=0;i<keys.Length;i++)
            registry.SetPermanentGlobalCustomData(keys[i],FP.FromFloat_UNSAFE(setup.Counters[i]));
    }

    private void CompleteQuests(bool restoring=false)
    {
        var service=flow._effectsService;
        var effects=service.Data;
        var quests=new List<(EffectId Id,int Amount)>();
        var settled=new List<EffectId>();
        void RemovePaidProgress(EffectId id)
        {
            // The game queues every ongoing quest at its goal, even if its
            // completion flag is already set. Paid quests must leave both maps.
            effects.OnGoingQuestEffectsProgress.Remove(id);
            effects.OnGoingQuestEffectsProgressPreview.Remove(id);
            while(effects.PendingQuestEffectsToComplete.Remove(id)) { }
        }
        void Collect(Il2CppSystem.Collections.Generic.List<EffectId> list,RecordedEffect recorded,RelicId? paidRelic=null)
        {
            foreach(var id in list)
            {
                if(effects.CompletedQuestEffects.Contains(id) || !effects.Effects.TryGetValue(id,out var effect)) continue;
                var quest=effect.EffectInstance?.TryCast<IQuestEffect>();
                if(quest is null) continue;
                int goal=quest.RequiredProgress;
                if(recorded!=null && recorded.Quest?.Complete!=true)
                    goal=Math.Min(goal-1,recorded.Quest?.Progress??0);
                else if(paidRelic is {} paid)
                {
                    settled.Add(id);
                    RemovePaidProgress(id);
                    effects.CompletedQuestEffects.Add(id);
                    effects.CompletedRelicQuests.Add(paid);
                    continue;
                }
                int amount=goal-flow._effectsReader.GetQuestEffectProgress(id);
                if(amount>0) quests.Add((id,amount));
            }
        }
        foreach(var item in registry.Data.Items.Values)
        {
            var entry=item.ItemEntry.TryCast<ItemEntry>();
            if(entry is null || !entry.HasQuestEffect || flow._effectsReader.IsQuestEffectCompleted(item.Id)) continue;
            if(field._anchorItemRef is not null && entry.Id.Equals(field._anchorItemRef.Id)) continue;
            string name=entry.NameLocaKey?.EnglishText??entry.Title;
            string key=(name??"").Replace(" ","").Replace("_","");
            if(key.Equals("RiftSeal",StringComparison.OrdinalIgnoreCase) ||
               key.Equals("RiftAnchor",StringComparison.OrdinalIgnoreCase)) continue;
            if(effects.EffectsByItem.TryGetValue(item.Id,out var ids)) Collect(ids,recordedItems.GetValueOrDefault(item.Id));
        }
        foreach(var relic in flow._playerService.Cast<PlayerService>().Data.ActiveRelics.Values)
        {
            if(flow._effectsReader.IsQuestEffectCompleted(relic.Id)) continue;
            if(effects.EffectsByRelic.TryGetValue(relic.Id,out var ids))
                Collect(ids,recordedRelics.GetValueOrDefault(relic.Id),
                    restoring && PayoutQuest(relic.EntryRef.Id.SequentialId) ? relic.Id : null);
        }
        if(quests.Count==0) return;
        foreach(var q in quests) service.IncrementQuestEffectProgress(q.Id,q.Amount);
        service.UpdateQuestProgressStatuses();
        // Status refresh can rebuild the queue while restoring other quests.
        foreach(var id in settled) RemovePaidProgress(id);
        service.CompletePendingQuestEffects();
    }

    private void ClearTeam()
    {
        if(!editing || reloading || finishing) return;
        // Save first so a failed write leaves the current team intact. Rebuild
        // the sandbox registry to discard quest effects and party-size bonuses.
        var empty=setup.WithoutTeam(flow._playerService.Cast<PlayerService>().Data.CurrentShards.Value);
        empty.Save(file);
        setup=empty;
        saveAt=0;
        Reload();
    }

    // Snapshot only placement. Combat can consume items or change their stats.
    private void SaveLayout()
    {
        var party=new List<UnitPlan>();
        var data=registry.Data;
        int Entry(ItemId id)=>data.Items.TryGetValue(id,out var item)?item.ItemRef.Id.SequentialId:0;
        foreach(var hero in data.Heroes.Values)
        {
            if(!members.TryGetValue(hero.HeroId,out var unit)) continue;
            unit.Reserve=registry._dataReader.IsHeroInReserve(hero.HeroId) ? registry._dataReader.GetHeroReserveIndex(hero.HeroId) : -1;
            var pos=placed.TryGetValue(hero.HeroId,out var settled) ? settled : hero.CellPosition;
            unit.X=pos.x; unit.Y=pos.y;
            var slots=hero.ToSaveDto().ItemIds;
            unit.Equipment=new int[slots.Length];
            unit.EquipmentTriggers=new int[slots.Length];
            if(setup.History!=null) unit.EquippedEffects=new RecordedEffect[slots.Length];
            for(int i=0;i<slots.Length;i++)
            {
                var id=new ItemId(slots[i]);
                unit.Equipment[i]=Entry(id);
                unit.EquipmentTriggers[i]=itemCounts.GetValueOrDefault(id);
                if(unit.EquippedEffects!=null) unit.EquippedEffects[i]=recordedItems.GetValueOrDefault(id);
            }
            party.Add(unit);
        }
        setup.Heroes=party;
        setup.Shards=flow._playerService.Cast<PlayerService>().Data.CurrentShards.Value;
        setup.Inventory.Clear();
        setup.InventoryTriggers.Clear();
        setup.BagEffects.Clear();
        foreach(var id in data.UnequippedItems)
        {
            setup.Inventory.Add(Entry(id));
            setup.InventoryTriggers.Add(itemCounts.GetValueOrDefault(id));
            if(setup.History!=null) setup.BagEffects.Add(recordedItems.GetValueOrDefault(id));
        }
        setup.Save(file);
    }
}
