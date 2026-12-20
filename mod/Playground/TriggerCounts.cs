using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Sheets.Abilities.ActiveAbilities;
using Il2CppEmber.Balancing.Sheets.Abilities.PassiveAbilities;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.RankModifiers;
using Il2CppEmber.Balancing.SimulationBridge.Effects;
using Il2CppEmber.Balancing.SimulationBridge.Effects.Actions;
using Il2CppEmber.Balancing.Utilities;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Simulation.Core.State.Effects.Actions;
using Il2CppPhoton.Deterministic;
using UnityEngine;
using UnityEngine.Events;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private readonly Dictionary<Option,int> pendingCounts=new();
    private readonly Dictionary<int,Option> baseTriggers=new();
    private readonly Dictionary<Option,Trigger> pendingTriggers=new();
    private readonly Dictionary<string,long> otherTrackers=new();

    private Option EquippedAbility(UnitPlan plan,int rank)=>rank==1 ? BaseTrigger(plan) :
        rank==2 ? catalog.Specs[plan.B] : catalog.Mods[plan.Upgrade(rank)];

    private Option BaseTrigger(UnitPlan plan)
    {
        if(baseTriggers.TryGetValue(plan.Id,out var cached)) return cached;
        try { return baseTriggers[plan.Id]=ResolveBaseTrigger(plan); }
        catch(Exception ex)
        {
            log($"Base ability unavailable for hero {plan.Id}. {ex.Message}");
            return baseTriggers[plan.Id]=null;
        }
    }

    private Option ResolveBaseTrigger(UnitPlan plan)
    {
        var entry=(HeroEntry)catalog.Heroes[plan.Id].Entry;
        Option option=null;
        if(entry.HasPassiveAbility && BalancingExtensions.ToEntry(entry.PassiveAbilityRef)?.TryCast<PassiveAbilityEntry>() is {} p)
            option=new(Kind.Specialization,p.Id.SequentialId,p.NameLocaKey?.EnglishText??p.Title,"",p.Icon,p);
        if(option!=null && !ReadTrigger(option,1,1).Supported) option=null;
        if(option==null && entry.HasActiveAbility && BalancingExtensions.ToEntry(entry.ActiveAbilityRef)?.TryCast<ActiveAbilityEntry>() is {} a)
        {
            option=new(Kind.Specialization,a.Id.SequentialId,a.NameLocaKey?.EnglishText??a.Title,"",a.Icon,a);
            if(!ReadTrigger(option,1,1).Supported) option=null;
        }
        return option;
    }

    private void PrepareCounts()
    {
        var plan=members.Values.First(m=>m.Id==heroContext);
        pendingTriggers.Clear();
        otherTrackers.Clear();
        int rank=Math.Max(plan.Rank,pickerRank);
        // Include the other slots in candidate previews, e.g. Petrification
        // references the counter that belongs to Stone Skin in the base slot.
        for(int slot=1;slot<=plan.Rank;slot++)
        {
            if(slot==pickerRank || plan.Triggers[slot-1]<=0 || EquippedAbility(plan,slot) is not {} applied) continue;
            ReadTrigger(applied,slot,rank).Accumulate(otherTrackers,plan.Triggers[slot-1]);
        }
        foreach(var option in source)
        {
            if(option.Kind==Kind.None) continue;
            var trigger=ReadTrigger(option,pickerRank,rank);
            if(!trigger.Supported) continue;
            pendingTriggers[option]=trigger;
            pendingCounts[option]=pickerRank==1 || plan.Upgrade(pickerRank)==option.Id ? plan.Triggers[pickerRank-1] : 0;
        }
    }

    private void DrawTriggerInput(RectTransform row,Option option,Il2CppTMPro.TextMeshProUGUI body)
    {
        Label(row,"Triggers",cellWidth-182,3,74,32,16,Ivory);
        var input=Input(row,cellWidth-108,4,91,31,pendingCounts[option].ToString(),"0",true);
        input.onValueChanged.AddListener((UnityAction<string>)(Action<string>)(s=>{
            pendingCounts[option]=int.TryParse(s,out int n)?Math.Max(0,n):0;
            if(!popup || !body || source==null) return;
            try
            {
                DescribeUpgrade(option);
                body.text=descriptions[option].Body;
                if(hovering==option) hovering=null;
            }
            catch(Exception ex) { Report(ex); }
        }));
        input.onSubmit.AddListener((UnityAction<string>)(Action<string>)(_=>Pick(option)));
    }

    private sealed class Trigger
    {
        internal readonly Dictionary<string,int> Tracking=new();
        internal readonly Dictionary<TargetStatType,FP> Stats=new();
        internal bool Supported=>Tracking.Count!=0 || Stats.Count!=0;
        internal void Accumulate(Dictionary<string,long> totals,int count)
        {
            foreach(var (key,amount) in Tracking)
                totals[key]=totals.GetValueOrDefault(key)+(long)count*amount;
        }
    }

    // Read the actual effect actions. Never replay battle triggers in placement:
    // they can consume items, hit enemies or grant rewards to other heroes.
    private Trigger ReadTrigger(Option option,int slot,int rank)
    {
        var result=new Trigger();
        void Track(int number,int amount)
        {
            if(number>0) result.Tracking[CustomDataConstants.GetCustomDataTrackingKey(number)]=amount;
        }
        try
        {
            var effects=option.Entry switch {
                PassiveAbilityEntry p=>p.GetAllEffects(),
                ActiveAbilityEntry a=>a.GetAllEffects(),
                RankModifierEntry m=>m.GetAllEffects(),
                _=>null
            };
            if(effects is null) return result;
            foreach(var effect in effects)
            {
                var module=effect?.TryCast<ModularEffect>();
                if(module?.Actions is not {} actions) continue;
                foreach(var action in actions)
                {
                    if(action is null) continue;
                    if(action.TryCast<ZuriStoneSkinGainStatsAction>() is {} stone)
                    {
                        result.Tracking[CustomDataConstants.ZuriStoneSkinStacks]=1;
                        Track(1,1);
                        result.Stats[TargetStatType.Defense]=stone._magicAndDefenseGain;
                        result.Stats[TargetStatType.Magic]=stone._magicAndDefenseGain;
                    }
                    else if(action.TryCast<DragomirGreedyConsumeShardsGainStatsAction>() is {} greedy)
                    {
                        // Count successful casts, without charging the current balance.
                        int gain=checked(rank*greedy._statsPerRank);
                        result.Stats[TargetStatType.OmniVamp]=gain;
                        result.Stats[TargetStatType.Crit]=gain;
                        Track(greedy._statDataKey,gain);
                        Track(greedy._shardDataKey,greedy._shardsToConsume);
                    }
                    else if(action.TryCast<ModifyOwnerPermanentStatAction>() is {} owner)
                        result.Stats[owner.StatType]=owner.Value;
                    else if(action.TryCast<ModifyOwnerPermanentStatPerRankAction>() is {} perRank)
                        result.Stats[perRank.StatType]=perRank._baseRank+rank*perRank._statPerRank;
                    else if(module.TargetType==EffectTargetType.Owner && action.TryCast<ModifyPermanentStatAction>() is {} stat)
                        result.Stats[stat.StatType]=stat.Value;
                    else if(action.TryCast<IncrementEntityCustomDataTrackingAction>() is {} inc)
                        Track(inc.DataNumber,inc.IncrementAmount);
                    else if(action.TryCast<IncrementEntityCustomDataTrackingPerRankAction>() is {} scaled)
                        Track(scaled.DataNumber,rank*scaled.IncrementAmountPerRank);
                    else if(action.TryCast<IncrementEntityCustomDataTrackingPerRankWithBaseAction>() is {} plus)
                        Track(plus.DataNumber,plus.BaseAmountPerRank+rank*plus.IncrementAmountPerRank);
                    else if(action.TryCast<IncrementEntityRankSpecificCustomDataTrackingAction>() is {} modifier)
                        Track(slot,modifier.IncrementAmount);
                }
            }
        }
        catch(Exception ex) { log($"Could not read all triggers for {option.Name}. {ex.Message}"); }
        return result;
    }

    private void ApplyTriggerBonuses(HeroData hero,UnitPlan plan)
    {
        var totals=new Dictionary<string,long>();
        for(int rank=1;rank<=plan.Rank;rank++)
        {
            int count=plan.Triggers[rank-1];
            if(count<=0) continue;
            var option=EquippedAbility(plan,rank);
            if(option==null) continue;
            var trigger=ReadTrigger(option,rank,plan.Rank);
            trigger.Accumulate(totals,count);
            foreach(var (stat,amount) in trigger.Stats)
                registry.AddPermanentStatBonus(hero.HeroId,stat,amount*count);
            log($"Applied {count} triggers of {option.Name} with {trigger.Stats.Count} permanent stats.");
        }
        foreach(var (key,value) in totals)
            registry.SetPermanentCustomDataElement(hero.HeroId,key,FP.FromFloat_UNSAFE(value));
    }
}
