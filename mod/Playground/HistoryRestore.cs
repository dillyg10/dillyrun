using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Balancing.Sheets.Encounters.Stages;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Balancing.SimulationBridge;
using Il2CppEmber.Balancing.Utilities;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.Player.Services;
using Il2CppPhoton.Deterministic;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private readonly Dictionary<ItemId,RecordedEffect> recordedItems=new();
    private readonly Dictionary<RelicId,RecordedEffect> recordedRelics=new();
    private bool historyPrepared;

    private static FP RecordedValue(decimal value)=>FP.FromRaw((long)decimal.Round(value*65536m));

    private string CheckActBossEffect(HistoryBattle replay)
    {
        if(replay.Stage!=setup.Stage) return "";
        var active=flow._playerService.Cast<PlayerService>().Data.ActiveActBossRelics;
        int expected=replay.ActBossEffect??0;
        int actual=active.Count==0 ? 0 : active[0].EntryRef.Id.SequentialId;
        const string key="act2ActBossStacks";
        decimal stacks=registry.Data.GlobalPermanentCustomData.TryGetValue(key,out var value)
            ? (decimal)value.AsDouble : 0;
        log($"History stage {setup.Stage}, act boss effect expected {expected}, active {actual}, count {active.Count}, stacks {stacks}.");
        if(actual!=expected || active.Count>1 ||
            (expected>=7002 && replay.Global?.TryGetValue(key,out var recorded)==true && stacks!=recorded))
            return "Act boss effect differs from the original fight. ";
        return replay.ActBossEffect.HasValue ? "" : "Original act boss unknown. Boss effect omitted. ";
    }

    private void PrepareImportedBattle(StageEntry stage)
    {
        var source=setup.History;
        if(source==null || historyPrepared) return;
        historyPrepared=true;
        var cells=new HashSet<(int,int)>();
        foreach(var plan in setup.Heroes)
        {
            if(plan.Reserve<0 && (plan.X<0 || plan.X>=stage.Width || plan.Y<0 ||
                plan.Y>=stage.Height/2 || !cells.Add((plan.X,plan.Y))))
            {
                plan.X=plan.Y=-1;
                source.DefaultPlacement=true;
            }
            if(!catalog.Heroes.ContainsKey(plan.Id)) continue;
            if(plan.Recorded.Rank>=2 && !catalog.Specs.ContainsKey(plan.B))
                plan.B=catalog.Upgrades(plan,2).FirstOrDefault()?.Id??0;
            if(!catalog.Mods.ContainsKey(plan.A)) plan.A=0;
            if(plan.A==0 || !catalog.Mods.ContainsKey(plan.S)) plan.S=0;
            ReadRecordedTriggers(plan);
        }

        var spawns=stage.EnemyPlacements;
        if(source.Enemies is not {Length:>0} ids || spawns==null || spawns.Length==0) return;
        // Preserve native spawn order when the saved encounter is unchanged.
        // Simulation DTOs can be sorted by tile instead of by spawn.
        if(source.EnemyCells?.Length==ids.Length*2 && spawns.Length==ids.Length &&
            spawns.All(s=>Enumerable.Range(0,ids.Length).Any(i=>ids[i]==s.EnemyRef.Id.SequentialId &&
                source.EnemyCells[i*2]==s.Position.x && source.EnemyCells[i*2+1]==s.Position.y))) return;
        var plans=new List<EnemyPlan>();
        bool exact=source.EnemyCells?.Length==ids.Length*2;
        if(!exact && ids.Length!=spawns.Length) return;
        for(int i=0;i<ids.Length;i++)
        {
            var p=spawns[Math.Min(i,spawns.Length-1)];
            int x=exact ? source.EnemyCells[i*2] : p.Position.x;
            int y=exact ? source.EnemyCells[i*2+1] : p.Position.y;
            var tile=spawns.FirstOrDefault(s=>s.Position.x==x && s.Position.y==y)??p;
            plans.Add(new EnemyPlan{Id=ids[i],X=x,Y=y,Direction=(int)tile.Direction});
        }
        if(EnemyPlan.Valid(plans,stage.Width,stage.Height) && plans.All(e=>catalog.Enemies.ContainsKey(e.Id)))
            setup.Enemies=plans;
    }

    private void ReadRecordedTriggers(UnitPlan plan)
    {
        if(plan.Recorded.Data==null) return;
        var triggers=new Dictionary<int,Trigger>();
        for(int rank=1;rank<=plan.Rank;rank++)
            if(EquippedAbility(plan,rank) is {} option)
                triggers[rank]=ReadTrigger(option,rank,plan.Rank);
        foreach(var (rank,trigger) in triggers)
        {
            // A shared channel cannot be attributed to either ability alone.
            if(triggers.Any(pair=>pair.Key!=rank && pair.Value.Tracking.Keys.Any(trigger.Tracking.ContainsKey))) continue;
            var gains=trigger.Stats.ToDictionary(s=>(int)s.Key,s=>(decimal)s.Value.AsDouble);
            plan.Triggers[rank-1]=HistoryBattle.ExtractCount(plan.Recorded,trigger.Tracking,gains);
        }
    }

    private void RestoreMember(HeroData hero,UnitPlan plan)
    {
        var source=plan.Recorded;
        if(source.StartingHealth>0) hero.CombatStartMaxHealthModifier=RecordedValue(source.StartingHealth);
        if(source.DamageLevel>0) hero.SetDamageLevel(source.DamageLevel);
        // An extra item slot can come from an event as well as a rank.
        while(hero.ItemSlotCount<Math.Min(5,source.Items.Length))
        {
            int before=hero.ItemSlotCount;
            registry.IncrementItemSlots(hero.HeroId);
            if(hero.ItemSlotCount<=before) break;
        }
        if(source.Data!=null)
            foreach(var (key,value) in source.Data)
                registry.SetPermanentCustomDataElement(hero.HeroId,key,RecordedValue(value));
        // These are the recorded permanent modifiers only. Native creation
        // already applies rank bonuses and equipping the items applies gear.
        if(source.Stats!=null)
            foreach(var (type,amount) in source.Stats)
                if(amount!=0) registry.AddPermanentStatBonus(hero.HeroId,(TargetStatType)type,RecordedValue(amount));
    }

    private void MatchQuest(RecordedEffect recorded,bool relic,string title,string name)
    {
        if(recorded.Quest!=null || setup.History?.Quests==null) return;
        // The original importer only had a name for some relic quests.
        var candidates=setup.History.Quests.Where(q=>q.Relic==relic && q.Item==null &&
            (string.Equals(q.Name,title,StringComparison.OrdinalIgnoreCase) ||
             string.Equals(q.Name,name,StringComparison.OrdinalIgnoreCase))).Take(2).ToArray();
        if(candidates.Length==1) recorded.Quest=candidates[0];
    }

    private void RestoreItem(ItemId id,RecordedEffect recorded)
    {
        recordedItems[id]=recorded;
        var entry=registry.Data.Items[id].ItemEntry?.TryCast<ItemEntry>();
        if(entry!=null && entry.HasQuestEffect)
            MatchQuest(recorded,false,entry.Title,entry.NameLocaKey?.EnglishText);
        if(recorded.Data==null) return;
        foreach(var (key,value) in recorded.Data)
            registry.SetPermanentCustomDataElement(id,key,RecordedValue(value));
        if(recorded.Data.TryGetValue(CustomDataConstants.LegacyStacks,out var count)) itemCounts[id]=(int)count;
    }

    private void RestoreRelic(int entryId,RecordedEffect recorded)
    {
        var player=staging._playerService.Cast<PlayerService>();
        var entry=(RelicEntry)catalog.Relics[entryId].Entry;
        if(entry.HasQuestEffect) MatchQuest(recorded,true,entry.Title,entry.NameLocaKey?.EnglishText);
        foreach(var relic in player.Data.ActiveRelics.Values)
        {
            if(relic.EntryRef.Id.SequentialId!=entryId || recordedRelics.ContainsKey(relic.Id)) continue;
            recordedRelics[relic.Id]=recorded;
            if(recorded.Data!=null)
                foreach(var (key,value) in recorded.Data)
                    player.SetPermanentCustomDataElement(relic.Id,key,RecordedValue(value));
            return;
        }
    }
}
