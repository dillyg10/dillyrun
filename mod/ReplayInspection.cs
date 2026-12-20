using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Balancing.SimulationBridge;
using Il2CppEmber.Scopes.Battle.UI.Sidebar;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.UI.EnemyCard;
using Il2CppEmber.Simulation.Core.State;
using Il2Cppgg.leyline.balancing.Data;
using UnityEngine;
using Object=UnityEngine.Object;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private EnemyCardView enemyInspection;
    private readonly Dictionary<int,Sprite> replayEnemyPortraits=new();

    private void PositionInspectionCard(RectTransform rect,RectTransform source)
    {
        var overlay=replayOverlay.GetComponent<RectTransform>();
        rect.anchorMin=rect.anchorMax=rect.pivot=new Vector2(1,.5f);
        rect.localScale=Vector3.one*(overlay.rect.height/1080f);
        rect.anchoredPosition=new Vector2(-8,-overlay.rect.height*.04f);
        if (source && source.GetComponentInParent<Canvas>(true) is {} canvas)
        {
            canvas=canvas.rootCanvas;
            var camera=canvas.renderMode==RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var origin=RectTransformUtility.WorldToScreenPoint(camera,source.position);
            var up=RectTransformUtility.WorldToScreenPoint(camera,source.TransformPoint(Vector3.up));
            float scale=Vector2.Distance(up,origin)*overlay.rect.height/Screen.height;
            if (scale>0 && source.rect.width>0 && source.rect.height>0 &&
                origin.x>=0 && origin.x<=Screen.width && origin.y>=0 && origin.y<=Screen.height)
            {
                rect.anchorMin=rect.anchorMax=new Vector2(origin.x/Screen.width,origin.y/Screen.height);
                rect.pivot=source.pivot;
                rect.sizeDelta=source.rect.size;
                rect.localScale=Vector3.one*scale;
                rect.anchoredPosition=Vector2.zero;
            }
        }
        var group=rect.GetComponent<CanvasGroup>();
        if (!group) group=rect.gameObject.AddComponent<CanvasGroup>();
        group.alpha=1f;
        group.blocksRaycasts=true;
        group.interactable=false;
    }

    private void HideReplayInspection()
    {
        ResetReplayHover();
        if (inspectionCard) inspectionCard.gameObject.SetActive(false);
        if (enemyInspection) enemyInspection.gameObject.SetActive(false);
        displayedStep=-1;
    }

    private Sprite ReplayEnemyPortrait(EnemyEntry entry)
    {
        var visual=entry.VisualConfig;
        var sprite=visual?.PortraitSprite;
        if (sprite && !sprite.name.StartsWith("EnemyCardBG",StringComparison.OrdinalIgnoreCase)) return sprite;
        var prefab=visual?.Prefab;
        if (!prefab) return sprite;
        int key=prefab.GetInstanceID();
        if (!replayEnemyPortraits.TryGetValue(key,out var portrait))
        {
            try { portrait=HistoryWindow.DrawEnemyPortrait(prefab,true); }
            catch (Exception ex) { LoggerInstance.Warning($"Enemy portrait fallback: {ex.Message}"); }
            replayEnemyPortraits[key]=portrait;
        }
        return portrait ? portrait : sprite;
    }

    private void ShowReplayEnemy(EntityId id,ReadOnlyFrame frame)
    {
        if (!frame.TryGetEntity(id,out var entity)) return;
        battleUi._gameRegistryReader.TryGetEnemyData(id,out var registered);
        var entry=entity.CharacterEntry?.TryCast<EnemyEntry>();
        if (entry==null && registered!=null) entry=BalancingExtensions.ToEntry(registered.EnemyRef)?.TryCast<EnemyEntry>();
        if (entry==null) throw new InvalidOperationException($"Enemy data unavailable for {id}.");
        if (!enemyInspection)
        {
            var sidebar=Object.FindObjectOfType<InformationSidebarController>(true);
            if (!sidebar || !sidebar._enemyCardView) throw new InvalidOperationException("Enemy sidebar unavailable.");
            var template=sidebar._enemyCardView;
            enemyInspection=battleUi._viewFactory.Create<EnemyCardView>(template,replayOverlay.transform);
            PositionInspectionCard(enemyInspection.GetComponent<RectTransform>(),template.GetComponent<RectTransform>());
        }
        // The registry can contain the dead enemy or have removed it already.
        // Use a detached copy for the card and read combat values from playback.
        var copy=registered?.TryCast<EnemyData>()?.Copy();
        copy??=new EnemyData(EnemyId.FromEntityId(id),new BalancingRef<IEnemyEntry>(entry.Id));
        copy.UpdateFromEntity(entity);
        enemyInspection.gameObject.SetActive(true);
        enemyInspection.transform.SetAsLastSibling();
        enemyInspection.SetEnemy(copy.Cast<IReadOnlyEnemyData>(),ReplayEnemyPortrait(entry));
        inspectedEntity=id;
        UpdateReplayEnemy(frame);
    }

    private void UpdateReplayEnemy(ReadOnlyFrame frame)
    {
        if (displayedStep==nextStep) return;
        if (!frame.TryGetEntity(inspectedEntity,out var entity) || !entity.IsAlive()) { HideReplayInspection(); return; }
        var card=enemyInspection;
        card.SetStatsFromCharacter(entity.Cast<IReadOnlyCharacter>());
        int hp=expectedHp.TryGetValue(inspectedEntity,out var saved) ? saved.Displayed : entity.CurrentHealth;
        card._healthText.text=hp.ToString("N0");
        card._healthSlider.normalizedValue=hp/(float)Math.Max(1,entity.Stats.MaxHealth.Value.AsInt);
        if (card._manaText) card._manaText.text=entity.CurrentMana.ToString("N0");
        if (card._manaSlider) card._manaSlider.normalizedValue=entity.CurrentMana/(float)Math.Max(1,entity.Stats.MaxMana.Value.AsInt);
        displayedStep=nextStep;
    }

    private void ReleaseEnemyInspection()
    {
        enemyInspection=null;
        foreach (var image in replayEnemyPortraits.Values)
            if (image) { Object.Destroy(image.texture); Object.Destroy(image); }
        replayEnemyPortraits.Clear();
    }
}
