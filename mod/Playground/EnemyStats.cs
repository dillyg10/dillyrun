using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Scopes.Battle.UI;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.UI.EnemyCard;
using UnityEngine;
using UnityEngine.InputSystem;
using Object=UnityEngine.Object;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private EnemyId? shownEnemy,pressedEnemy;
    private EnemyCardView shownEnemyCard;

    // Bind the concrete ID while Guildrun populates the card. Don't read a
    // boxed nullable from a hidden or not-yet-initialized card.
    private static void EnemyShown(EnemyCardView __instance,IReadOnlyEnemyData __0)
    {
        var e=live;
        if(e==null || !e.editing || __0 is null || (e.sidebar && __instance!=e.sidebar._enemyCardView)) return;
        try
        {
            e.shownEnemy=__0.EnemyId;
            e.shownEnemyCard=__instance;
        }
        catch(Exception ex)
        {
            e.shownEnemy=null;
            e.log("Could not bind the enemy card. "+ex.Message);
        }
    }

    private bool EnemyCardVisible()=>shownEnemyCard && shownEnemyCard.gameObject.activeInHierarchy &&
        shownEnemyCard._nameText && shownEnemyCard._nameText.canvasRenderer.GetInheritedAlpha()>.01f;

    private bool OverEnemyCard()
    {
        if(!EnemyCardVisible()) return false;
        var camera=NativeCamera(shownEnemyCard._nameText.rectTransform);
        return OverNative(shownEnemyCard.GetComponent<RectTransform>(),camera) ||
            (shownEnemyCard._contentHolder && OverNative(shownEnemyCard._contentHolder.GetComponent<RectTransform>(),camera));
    }

    private bool InspectEnemyStats()
    {
        if(!formationReady || !EnemyCardVisible() || shownEnemy is not {} id ||
           !enemyBindings.TryGetValue(id,out var plan) || !registry.Data.Enemies.TryGetValue(id,out var enemy)) return false;
        var card=shownEnemyCard;
        var camera=NativeCamera(card._nameText.rectTransform);
        var hovered=HoveredBar(card._healthSlider,card._healthText,card._manaSlider,card._manaText,camera);
        if(hovered==null && card._statTextList is { Count:>0 } rows)
        {
            for(int i=0;i<rows.Count;i++)
                if(rows[i] is {} row && StatHit(row.StatView,camera)){ hovered=row.Type; break; }
        }
        if(hovered==null && card._statViews is {} views)
            foreach(var pair in views)
                if(StatHit(pair.Value,camera)){ hovered=pair.Key; break; }
        if(hovered is not {} type) return false;
        if(type==TargetStatType.BaseAttackSpeed) type=TargetStatType.AttackSpeed;
        if(CardStat(enemy._stats,type) is not {} stat) return false;
        EditHint("Click to edit",136);
        var mouse=Mouse.current;
        if(mouse==null) return true;
        if(mouse.leftButton.wasPressedThisFrame){ pressedEnemy=id; pressedStat=type; }
        if(!mouse.leftButton.wasReleasedThisFrame || pressedEnemy is not {} pressed || !id.Equals(pressed) || pressedStat!=type) return true;
        pressedEnemy=null;
        int min=type is TargetStatType.MaxHealth or TargetStatType.MaxMana ? 1 : 0;
        EditNumber(catalog.Enemies[plan.Id].Name,StatCaption(type),stat.IntValue,min,
            value=>SetEnemyStat(enemy,plan,type,value),
            plan.Bonuses.ContainsKey((int)type)?()=>SetEnemyStat(enemy,plan,type,null):null);
        return true;
    }

    private void SetEnemyStat(EnemyData enemy,EnemyPlan plan,TargetStatType type,int? requested)
    {
        if(!enemyBindings.TryGetValue(enemy.EnemyId,out var current) || current!=plan) return;
        var snapshot=enemy._stats;
        if(CardStat(snapshot,type) is not {} stat) return;
        int key=(int)type, previous=plan.Bonuses.GetValueOrDefault(key);
        int Preview(int step)
        {
            var copy=snapshot;
            copy.AddConstantBonus(type,WholeBonus(step));
            copy.RecalculateConnectedStats();
            return CardStat(copy,type).Value.IntValue;
        }
        int? delta=requested.HasValue ?
            StatAdjustment.Find(requested.Value,stat.IntValue,stat.ConstantPercentageBonus.RawValue,
                stat.TotalPercentageModifier.RawValue,Preview) : checked(-previous);
        if(!delta.HasValue){ Notice($"Current modifiers prevent {requested} {StatCaption(type)}."); return; }
        int net=checked(previous+delta.Value);
        int ReadBack()
        {
            RefreshEnemyStats(enemy);
            return CardStat(enemy._stats,type).Value.IntValue;
        }
        // AddConstantStatBonus updates both the card data and the modifier
        // list that EnemyData.ToDto passes to the combat engine.
        if(!StatAdjustment.Commit(requested??Preview(delta.Value),delta.Value,
            amount=>enemy.AddConstantStatBonus(type,WholeBonus(amount)),ReadBack))
        {
            Notice("This stat could not be changed. Restored its previous value.");
            return;
        }
        if(net==0) plan.Bonuses.Remove(key);
        else plan.Bonuses[key]=net;
        setup.Enemies=formation;
        if(EnemyCardVisible() && shownEnemy is {} shown && enemy.EnemyId.Equals(shown))
            shownEnemyCard.UpdateStats(enemy.Cast<IReadOnlyEnemyData>());
        var hud=Object.FindObjectOfType<BattleUIController>();
        if(hud && hud._healthBars!=null && hud._healthBars.TryGetValue(enemy.EntityId,out var bar) && bar)
        {
            var stats=enemy._stats;
            bar.CheckAndUpdateHealth(stats.Health,stats.MaxHealth.IntValue,0);
            if(enemy.HasActiveAbility) bar.CheckAndUpdateStartingMana(enemy.CurrentMana,stats.MaxMana.IntValue);
        }
    }
}
