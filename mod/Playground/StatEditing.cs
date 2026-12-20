using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard;
using Il2CppEmber.Simulation.Core.State.Components.Stats;
using Il2CppPhoton.Deterministic;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dillyrun.Playground;

internal static class CardTargets
{
    internal static TargetStatType ManaStat(float x,float left,float width)=>
        x>left+width*.65f ? TargetStatType.ManaRegen : TargetStatType.MaxMana;

    // An uninitialized placeholder can report index zero for every icon.
    // Only use that native index if it actually belongs to an equipment slot.
    internal static int EquipmentIndex(bool initialized,int index,int position,int count)
    {
        if(initialized && index>=0 && index<count) return index;
        return position>=0 && position<count ? position : -1;
    }
}

internal sealed partial class Editor
{
    // Read concrete value types, like the combat engine. Going through
    // HeroData.GetStat boxes CharacterStat behind an IL2CPP interface and
    // can report a different number from the hero card.
    private static CharacterStat? CardStat(CharacterStatsComponent stats,TargetStatType type)=>type switch
    {
        TargetStatType.BaseAttackDamage=>stats.BaseAttackDamage,
        TargetStatType.Attack=>stats.Attack,
        TargetStatType.Magic=>stats.Magic,
        TargetStatType.AttackSpeed=>stats.AttackSpeed,
        TargetStatType.Defense=>stats.Defense,
        TargetStatType.AttackRange=>stats.AttackRange,
        TargetStatType.Crit=>stats.Crit,
        TargetStatType.OmniVamp=>stats.OmniVamp,
        TargetStatType.DamageAmp=>stats.DamageAmp,
        TargetStatType.MaxHealth=>stats.MaxHealth,
        TargetStatType.MaxMana=>stats.MaxMana,
        TargetStatType.ManaRegen=>stats.ManaRegen,
        TargetStatType.HPPerSecond=>stats.HPPerSecond,
        TargetStatType.BaseTrueDamage=>stats.BaseTrueDamage,
        TargetStatType.BonusTrueDamage=>stats.BonusTrueDamage,
        _=>null
    };

    private static FP WholeBonus(int amount)=>FP.FromRaw((long)amount<<16);

    private UnitPlan pressedHero;
    private TargetStatType pressedStat;
    private TargetStatType? HoveredBar(Slider health,TextMeshProUGUI healthText,Slider manaSlider,
        TextMeshProUGUI manaText,Camera camera)
    {
        if((health && OverNative(health.GetComponent<RectTransform>(),camera)) ||
            (healthText && OverNative(healthText.rectTransform,camera)))
            return TargetStatType.MaxHealth;

        // Guildrun places mana regen at the right end of the same TMP line.
        var mana=manaSlider ? manaSlider.GetComponent<RectTransform>() : null;
        if(OverNative(mana,camera) || (manaText && OverNative(manaText.rectTransform,camera)))
        {
            var bar=mana?mana:manaText.rectTransform;
            if(RectTransformUtility.ScreenPointToLocalPointInRectangle(bar,MousePoint,camera,out var local))
                return CardTargets.ManaStat(local.x,bar.rect.xMin,bar.rect.width);
        }
        return null;
    }

    private bool StatHit(StatView view,Camera camera)=>view && view.gameObject.activeInHierarchy &&
        ((view._statIcon && OverNative(view._statIcon.rectTransform,camera)) ||
         (view._statText && OverNative(view._statText.rectTransform,camera)) ||
         (view._tooltipRaycastTarget && OverNative(view._tooltipRaycastTarget.GetComponent<RectTransform>(),camera)));

    private bool InspectStats(HeroCardView card,HeroData hero,Camera camera)
    {
        if(HoveredBar(card._healthSlider,card._healthText,card._manaSlider,card._manaText,camera) is {} bar)
            return StatHover(hero,bar);
        bool Hit(StatView view,TargetStatType type)
        {
            if(!StatHit(view,camera)) return false;
            // SetAttackSpeedStatValue displays AttackSpeed in the base speed slot.
            return StatHover(hero,type==TargetStatType.BaseAttackSpeed ? TargetStatType.AttackSpeed : type);
        }
        if(card._statTextList is { Count:>0 } rows)
        {
            for(int i=0;i<rows.Count;i++)
                if(rows[i] is {} row && Hit(row.StatView,row.Type)) return true;
        }
        else if(card._statViews is {} views)
            foreach(var pair in views)
                if(Hit(pair.Value,pair.Key)) return true;
        return false;
    }

    private bool StatHover(HeroData hero,TargetStatType type)
    {
        if(!members.TryGetValue(hero.HeroId,out var plan) || CardStat(hero._stats,type) is not {} stat) return false;
        EditHint("Click to edit",136);
        var mouse=Mouse.current;
        if(mouse==null) return true;
        if(mouse.leftButton.wasPressedThisFrame) { pressedHero=plan; pressedStat=type; }
        if(!mouse.leftButton.wasReleasedThisFrame || pressedHero!=plan || pressedStat!=type) return true;
        pressedHero=null;
        string caption=StatCaption(type);
        int min=type is TargetStatType.MaxHealth or TargetStatType.MaxMana ? 1 : 0;
        int displayed=stat.IntValue;
        log($"Editing {catalog.Heroes[plan.Id].Name} {caption}, current {displayed}.");
        EditNumber(catalog.Heroes[plan.Id].Name,caption,displayed,min,
            value=>SetStat(hero,plan,type,value),
            plan.StatBonuses.ContainsKey((int)type) ? ()=>SetStat(hero,plan,type,null) : null);
        return true;
    }

    internal static string StatCaption(TargetStatType type)=>type switch {
            TargetStatType.BaseAttackDamage=>"Basic attack damage",
            TargetStatType.BaseAttackSpeed=>"Base attack speed",
            TargetStatType.AttackSpeed=>"Attack speed",
            TargetStatType.AttackRange=>"Attack range",
            TargetStatType.MoveSpeed=>"Move speed",
            TargetStatType.OmniVamp=>"Omnivamp",
            TargetStatType.DamageAmp=>"Damage amplification",
            TargetStatType.MaxHealth=>"Max HP",
            TargetStatType.MaxMana=>"Max mana",
            TargetStatType.ManaRegen=>"Mana regen",
            TargetStatType.StartingMana=>"Starting mana",
            TargetStatType.HPPerSecond=>"HP per second",
            TargetStatType.BaseTrueDamage=>"Base true damage",
            TargetStatType.BonusTrueDamage=>"Bonus true damage",
            TargetStatType.FrostResistance=>"Frost resistance",
            TargetStatType.StunResistance=>"Stun resistance",
            _=>type.ToString()
        };

    private void SetStat(HeroData hero,UnitPlan plan,TargetStatType type,int? requested)
    {
        if(!members.TryGetValue(hero.HeroId,out var current) || current!=plan) return;
        var snapshot=hero._stats;
        if(CardStat(snapshot,type) is not {} stat) return;
        int before=stat.IntValue;
        int Preview(int amount)
        {
            var copy=snapshot;
            copy.AddConstantBonus(type,WholeBonus(amount));
            copy.RecalculateConnectedStats();
            return CardStat(copy,type).Value.IntValue;
        }
        int key=(int)type;
        int previous=plan.StatBonuses.GetValueOrDefault(key);
        // Reset subtracts only this editor's saved bonus. Computing a target
        // from base stats would also undo equipped items and rank bonuses.
        int? delta=requested.HasValue
            ? StatAdjustment.Find(requested.Value,before,stat.ConstantPercentageBonus.RawValue,
                stat.TotalPercentageModifier.RawValue,Preview)
            : checked(-previous);
        string name=catalog.Heroes[plan.Id].Name;
        if(!delta.HasValue)
        {
            log($"Skipped {name} {type} edit from {before} to {requested}. No exact bonus.");
            Notice($"Current modifiers prevent {requested} {type}. Kept {before}.");
            return;
        }
        int value=requested??Preview(delta.Value);
        int net=checked(previous+delta.Value);
        int actual=before;
        int RefreshAndRead()
        {
            flow._effectsService.RefreshConstantEffects();
            if(type==TargetStatType.MaxHealth) FillHealth(hero);
            return actual=CardStat(hero._stats,type).Value.IntValue;
        }
        if(!StatAdjustment.Commit(value,delta.Value,
            step=>registry.AddPermanentStatBonus(hero.HeroId,type,WholeBonus(step)),RefreshAndRead))
        {
            log($"Rejected {name} {type} edit from {before} to {value}. After rollback: {actual}.");
            Notice($"Couldn't set {type} to {value}. Current value is {actual}.");
            return;
        }
        if(net==0) plan.StatBonuses.Remove(key);
        else plan.StatBonuses[key]=net;
        log($"Set {name} {type} from {before} to {actual}. Requested {value}, adjustment {delta.Value}, saved bonus {net}.");
    }

    private static void FillHealth(HeroData hero)
    {
        // Adding a positive HP bonus heals, but reducing the cap can leave
        // previous health above it. In placement every edited hero starts full.
        var stats=hero._stats;
        stats.Health=stats.MaxHealth.IntValue;
        hero._stats=stats;
    }
}
