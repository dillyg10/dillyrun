using System;
using System.Collections.Generic;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard;
using Il2CppEmber.Scopes.GameRun.Utilities.Tooltips;
using UnityEngine.InputSystem;
using Il2CppTMPro;
using Il2CppEmber.Scopes.Battle.DamageTracker.Controller;
using Il2CppEmber.Scopes.Battle.UI.Tracking.Views;
using Il2CppEmber.Scopes.Battle.UI.Tracking.Data;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using Object = UnityEngine.Object;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private GameObject previousRecap;
    private UtilityMod recapCharts;
    private Button recapButton;
    private DamageTrackerUIController recapTracker;
    private bool recapCaptured;
    private float nextTrackerSearch;
    private readonly List<(RectTransform Rect, ITooltipSource Source)> recapTargets = new();
    private TooltipView recapTip;
    private RectTransform recapHit;
    private bool recapDetails;

    private void UpdatePreviousRecap()
    {
        try
        {
            if (previousRecap && previousRecap.activeSelf &&
                (UnityEngine.InputSystem.Keyboard.current?.escapeKey.wasPressedThisFrame == true ||
                 UnityEngine.InputSystem.Gamepad.current?.startButton.wasPressedThisFrame == true))
                previousRecap.SetActive(false);
            if (previousRecap && previousRecap.activeSelf)
            {
                recapCharts?.UpdateRecapTooltip(previousRecap);
                recapCharts?.UpdateTrackerHover();
            }
            else recapCharts?.ClearTrackerHover();
            if (previousRecap && !previousRecap.activeSelf && recapCharts != null && recapCharts.recapHit)
            {
                recapCharts.recapHit = null;
                if (recapCharts.recapTip) recapCharts.recapTip.gameObject.SetActive(false);
            }
            if (panel && !playing && !recapCaptured && panel.isActiveAndEnabled && !panel._isAnimating &&
                panel.ProceedButton && panel.ProceedButton.gameObject.activeInHierarchy && summaryRow)
            {
                recapCaptured = CapturePreviousRecap();
            }
            if (!previousRecap || recapButton || Time.unscaledTime < nextTrackerSearch) return;
            nextTrackerSearch = Time.unscaledTime + .5f;
            recapTracker = Object.FindObjectOfType<DamageTrackerUIController>(true);
            if (!recapTracker || !recapTracker._titleText) return;
            var template = previousRecap.transform.Find("Recap Close").GetComponent<Button>();
            var rows = recapTracker._damageTrackerParentTransform;
            var modes = recapTracker._modeToggles;
            if (!rows || modes == null || modes.Length == 0 || !modes[0]) return;
            var host = rows;
            while (host && (!modes[0].transform.IsChildOf(host) || !recapTracker._titleText.transform.IsChildOf(host)))
                host = host.parent ? host.parent.TryCast<RectTransform>() : null;
            if (!host) return;
            recapButton = RecapControl(host, template, "Show recap", () => previousRecap.SetActive(true));
            var rect = recapButton.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(.5f,0);
            rect.pivot = new Vector2(.5f,1);
            rect.sizeDelta = new Vector2(148,34);
            rect.anchoredPosition = new Vector2(0,-8);
            rect.gameObject.AddComponent<RectMask2D>();
            GreenFill(rect, 4);
            var glow = CreateRect("Hover highlight",rect).AddComponent<Image>();
            Stretch(glow.rectTransform);
            glow.raycastTarget = false;
            var colors = recapButton.colors;
            colors.normalColor = Color.clear;
            colors.highlightedColor = new Color(1f,.96f,.75f,.24f);
            colors.selectedColor = colors.highlightedColor;
            colors.pressedColor = new Color(0,0,0,.2f);
            recapButton.targetGraphic = glow;
            recapButton.colors = colors;
            recapButton.transition = Selectable.Transition.ColorTint;
            rect.GetComponentInChildren<TextMeshProUGUI>(true).transform.SetAsLastSibling();
            rect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        }
        catch (Exception e)
        {
            nextTrackerSearch = Time.unscaledTime + 5;
            LoggerInstance.Warning($"Previous battle recap unavailable: {e.Message}");
        }
    }

    private static Button RecapControl(RectTransform parent, Button skin, string caption, Action click)
    {
        var root = CreateRect(caption,parent);
        var rect = root.GetComponent<RectTransform>();
        var button = StyledButton(root,skin,skin.GetComponent<Image>());
        CopyButtonArt(skin.GetComponent<RectTransform>(),rect);
        var label = CreateLabel(rect,skin.GetComponentInChildren<TextMeshProUGUI>(true),18);
        Stretch(label.rectTransform);
        label.alignment = TextAlignmentOptions.Center;
        label.text = caption;
        button.onClick.AddListener((UnityAction)click);
        return button;
    }

    private bool CapturePreviousRecap()
    {
        var rewardRows = panel._rewardParent;
        var tracker = panel.trackerContainer;
        if (!tracker || !rewardRows || !rewardRows.gameObject.activeInHierarchy ||
            !tracker.activeInHierarchy || !panel._totalShardsText || string.IsNullOrWhiteSpace(panel._totalShardsText.text))
            return false;
        if (!nativeStatsTabs || !statsBounds || panel._totalShardsText.canvasRenderer.GetInheritedAlpha() < .99f)
            return false;
        Canvas.ForceUpdateCanvases();
        // Walk from the populated views to the two branches of the results layout.
        var stats = tracker.GetComponent<RectTransform>();
        while (stats.parent && !rewardRows.IsChildOf(stats.parent))
            stats = stats.parent.GetComponent<RectTransform>();
        var canvas = panel.GetComponentInParent<Canvas>().rootCanvas;
        var reference = canvas.GetComponent<RectTransform>();
        // The rewards list can be nested inside a scroll viewport. Include its frame,
        // title and actions, and wait for the side-by-side result layout to settle.
        var rewards = rewardRows;
        while (rewards && (!summaryRow.transform.IsChildOf(rewards) ||
               rewards.rect.height < stats.rect.height * .9f))
            rewards = rewards.parent ? rewards.parent.TryCast<RectTransform>() : null;
        if (!rewards || stats.IsChildOf(rewards)) return false;
        var left = reference.InverseTransformPoint(rewards.TransformPoint(rewards.rect.min));
        var right = reference.InverseTransformPoint(stats.TransformPoint(stats.rect.max));
        if (left.x < right.x - 2f) return false;
        var root = CreateRect("Dillyrun.PreviousBattle",null);
        root.SetActive(false);
        try
        {
            Object.DontDestroyOnLoad(root);
            var modal = root.AddComponent<Canvas>();
            modal.renderMode = RenderMode.ScreenSpaceOverlay;
            modal.sortingOrder = canvas.sortingOrder + 1;
            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = reference.rect.size;
            scaler.matchWidthOrHeight = .5f;
            root.AddComponent<GraphicRaycaster>();
            var container = root.GetComponent<RectTransform>();
            var dim = CreateRect("Backdrop",container).AddComponent<Image>();
            Stretch(dim.rectTransform);
            dim.color = new Color(0,0,0,.72f);
            var charts = new UtilityMod {
                statsCaptureFailed = statsCaptureFailed, relicHistory = relicHistory,
                hasRelicDamage = hasRelicDamage, hasRelicSupport = hasRelicSupport
            };
            foreach (var hero in damageHistory) charts.damageHistory.Add(hero.Key,hero.Value);
            charts.sampleTimes.AddRange(sampleTimes);
            charts.keywordEvents.AddRange(keywordEvents);
            charts.combatantEvents.AddRange(combatantEvents);
            foreach (var groupEvents in abilityEvents) charts.abilityEvents.Add(groupEvents.Key,groupEvents.Value);
            if (steps.Count > 0) charts.steps.Add(steps[steps.Count-1]);
            var tabs = nativeStatsTabs._toggleTabs;
            var tabControls = new Toggle[tabs.Length];
            for (int i = 0; i < tabs.Length; i++) tabControls[i] = tabs[i].Toggle;
            var pages = new GameObject[tabs.Length];
            int original = nativeStatsTabs.CurrentTabIndex;
            try
            {
                for (int i = 0; i < tabs.Length; i++)
                {
                    nativeStatsTabs.SelectTab(i);
                    if (i == 2 && !statsPage) OpenStats();
                    Canvas.ForceUpdateCanvases();
                    var page = CreateRect("Recap tab " + i,container);
                    Stretch(page.GetComponent<RectTransform>());
                    pages[i] = page;
                    foreach (var graphic in stats.GetComponentsInChildren<Graphic>(false))
                    {
                        if (i == 2 && graphic.transform.IsChildOf(statsBounds)) continue;
                        if (!graphic.enabled || graphic.canvasRenderer.GetInheritedAlpha() <= .001f) continue;
                        if (Array.Exists(tabControls, t => graphic.transform.IsChildOf(t.transform))) continue;
                        CopyRecapGraphic(graphic,page.GetComponent<RectTransform>(),reference,i == 1);
                    }
                    if (i == 1) charts.CaptureRecapTargets(stats,page.transform,reference);
                    if (i == 0)
                    {
                        try { charts.CaptureTrackerHover(this,stats,page.transform,reference); }
                        catch (Exception error) { LoggerInstance.Warning($"Tracker hover capture unavailable: {error}"); }
                    }
                    if (i == 2)
                    {
                        charts.statsBounds = CreateRect("Recap chart bounds",page.transform).GetComponent<RectTransform>();
                        PositionRecapRect(charts.statsBounds,statsBounds,reference);
                    }
                    page.SetActive(i == 0);
                }
            }
            finally
            {
                nativeStatsTabs.SelectTab(original);
                if (original != 2) { CloseStats(); RestoreMatchup(); }
            }
            foreach (var graphic in rewards.GetComponentsInChildren<Graphic>(false))
            {
                if (!graphic.enabled || graphic.transform.IsChildOf(summaryRow.transform)) continue;
                if (graphic.TryCast<Image>() && rewardRows.IsChildOf(graphic.transform) &&
                    !summaryRow.transform.IsChildOf(graphic.transform)) continue;
                CopyRecapGraphic(graphic,container,reference);
            }
            var group = root.AddComponent<ToggleGroup>();
            for (int i = 0; i < tabControls.Length; i++)
            {
                int selected = i;
                var source = tabControls[i];
                var toggle = Object.Instantiate(source,container,false);
                toggle.onValueChanged = new Toggle.ToggleEvent();
                toggle.group = group;
                toggle.SetIsOnWithoutNotify(i == 0);
                PositionRecapRect(toggle.GetComponent<RectTransform>(),source.GetComponent<RectTransform>(),reference);
                toggle.onValueChanged.AddListener((UnityAction<bool>)(Action<bool>)(on => {
                    if (!on) return;
                    for (int j = 0; j < pages.Length; j++) pages[j].SetActive(j == selected);
                    if (selected == 2 && !charts.statsPage) charts.OpenStats();
                }));
            }
            var heading = panel.PanelTitleText;
            if (heading && !heading.transform.IsChildOf(stats) && !heading.transform.IsChildOf(rewards))
                CopyRecapGraphic(heading,container,reference);
            var close = Object.Instantiate(panel.ProceedButton,container,false);
            close.name = "Recap Close";
            close.onClick = new Button.ButtonClickedEvent();
            close.onClick.AddListener((UnityAction)(Action)(()=>root.SetActive(false)));
            foreach (var localized in close.GetComponentsInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>(true))
                localized.enabled = false;
            close.GetComponentInChildren<TextMeshProUGUI>(true).text = "Close";
            charts.recapTitleStyle = close.GetComponentInChildren<TextMeshProUGUI>(true);
            charts.recapTitleStyle.spriteAsset = panel.PanelTitleText.spriteAsset;
            charts.recapButtonStyle = close.targetGraphic.TryCast<Image>();
            close.interactable = true;
            PositionRecapRect(close.GetComponent<RectTransform>(),summaryRow.GetComponent<RectTransform>(),reference);
            var cross = RecapControl(container,panel.ProceedButton,"×",()=>root.SetActive(false));
            cross.gameObject.AddComponent<RectMask2D>();
            var corner = reference.InverseTransformPoint(rewards.TransformPoint(rewards.rect.max));
            var rect = cross.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = reference.pivot;
            rect.pivot = Vector2.one;
            rect.sizeDelta = new Vector2(32,32);
            rect.anchoredPosition = new Vector2(corner.x-8,corner.y-8);
            recapCharts = charts;
        }
        catch { Object.Destroy(root); throw; }
        if (previousRecap) Object.Destroy(previousRecap);
        previousRecap = root;
        return true;
    }

    private static void PositionRecapRect(RectTransform copy, RectTransform source, RectTransform reference)
    {
        var center = reference.InverseTransformPoint(source.TransformPoint(source.rect.center));
        copy.anchorMin = copy.anchorMax = reference.pivot;
        copy.pivot = new Vector2(.5f,.5f);
        copy.sizeDelta = source.rect.size;
        copy.anchoredPosition = new Vector2(center.x,center.y);
        copy.localRotation = Quaternion.Inverse(reference.rotation)*source.rotation;
        copy.localScale = new Vector3(source.lossyScale.x/reference.lossyScale.x,source.lossyScale.y/reference.lossyScale.y,1);
    }

    private readonly List<(RectTransform Rect,string Text,bool? Rush)> trackerHits = new();
    private RectTransform trackerPopup, trackerHighlight, trackerHit;
    private TextMeshProUGUI trackerLabel;

    private void CaptureTrackerHover(UtilityMod live,Transform tracker,Transform page,RectTransform reference)
    {
        RectTransform Hit(RectTransform rect)
        {
            var hit = CreateRect("Tracker hover",page).GetComponent<RectTransform>();
            PositionRecapRect(hit,rect,reference);
            return hit;
        }
        foreach (var pair in live.heroMapping) heroMapping[pair.Key] = pair.Value;
        foreach (var square in live.keywordSquares)
            if (square.Rect) trackerHits.Add((Hit(square.Rect),square.Breakdown,square.Rush));
        foreach (var target in tracker.GetComponentsInChildren<TooltipRaycastTarget>(false))
        {
            var rect = target.GetComponent<RectTransform>();
            if (rect && target.TooltipSource != null) recapTargets.Add((Hit(rect),target.TooltipSource));
        }
        foreach (var bar in tracker.GetComponentsInChildren<BaseTrackerView>(false))
        {
            try
            {
                if (bar.IsEmpty || bar.TrackerData == null) continue;
                var rect = bar._slidersParent;
                if (!rect || rect.rect.height <= 0 || rect.rect.width <= 0) rect = bar.GetComponent<RectTransform>();
                if (rect) trackerHits.Add((Hit(rect),TrackerBreakdown(bar),null));
            }
            catch (Exception error) { live.LoggerInstance.Warning($"Recap bar unavailable: {error.Message}"); }
        }
    }

    // Save values while results are populated. The live tracker reuses its data next fight.
    private static string TrackerBreakdown(BaseTrackerView bar)
    {
        var data = bar.TrackerData;
        var hero = data.TryCast<HeroTrackerData>();
        var relics = data.TryCast<RelicTrackerData>();
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(data.EntityName)) lines.Add(data.EntityName);
        else if (relics != null) lines.Add("Relics");
        void Row(string title,int amount) => lines.Add($"{title}    {amount:N0}");
        switch (bar.CurrentMode)
        {
            case TrackerMode.DamageDealt:
                Row("Total damage dealt",data.TotalDamageDealt);
                if (hero != null)
                {
                    Row("Basic attacks",hero.TotalAutoAttackDamageDealt);
                    Row("Abilities",hero.TotalAbilityDamageDealt);
                    var names = hero.AbilityNames;
                    var amounts = hero.AbilitiesDamageDealt;
                    if (names != null && amounts != null)
                        for (int i=0;i<Math.Min(names.Length,amounts.Length);i++)
                            if (amounts[i]>0 && !string.IsNullOrWhiteSpace(names[i])) Row("    "+names[i],amounts[i]);
                    Row("Items",hero.TotalItemDamageDealt);
                }
                if (relics != null) Row("Direct damage",relics.TotalDirectDamage);
                Row("Burn",data.TotalBurnDamageDealt);
                Row("Poison",data.TotalPoisonDamageDealt);
                break;
            case TrackerMode.DamageTaken:
                Row("Total damage taken",bar.TotalValue);
                if (hero != null)
                {
                    Row("Health",hero.TotalHealthDamage);
                    Row("Blocked",hero.TotalMitigatedDamage);
                    Row("Absorbed by shields",hero.TotalShieldDamageTaken);
                }
                break;
            case TrackerMode.HealingDone:
                Row("Total healing and shielding",bar.TotalValue);
                Row("Healing",data.TotalHealingDone);
                Row("Shielding",data.TotalShieldApplied);
                break;
        }
        if (relics != null && bar.CurrentMode != TrackerMode.DamageTaken && relics._trackedRelics != null)
            foreach (var relic in relics._trackedRelics)
            {
                int value = bar.CurrentMode == TrackerMode.HealingDone ? relic.HealingDone + relic.ShieldingDone :
                    relic.DamageDealt + relic.FireDamageDealt + relic.PoisonDamageDealt;
                if (value > 0) Row("    "+relic.RelicName,value);
            }
        return string.Join("\n",lines);
    }

    private void ClearTrackerHover()
    {
        if (!trackerHit) return;
        trackerHit = null;
        HideSummaryArrows();
        if (trackerPopup) trackerPopup.gameObject.SetActive(false);
        if (trackerHighlight) trackerHighlight.gameObject.SetActive(false);
    }

    private void UpdateTrackerHover()
    {
        if (Mouse.current == null || recapHit) { ClearTrackerHover(); return; }
        var mouse = Mouse.current.position.ReadValue();
        var hit = trackerHits.Find(t => t.Rect && t.Rect.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(t.Rect,mouse,null));
        if (trackerHit == hit.Rect) return;
        ClearTrackerHover();
        if (!hit.Rect) return;
        trackerHit = hit.Rect;
        var page = trackerHit.parent.GetComponent<RectTransform>();
        if (!trackerPopup)
        {
            trackerHighlight = Area(page,"Bar highlight",0,0,0,0);
            Paint(trackerHighlight,new Color(1,1,1,.12f));
            trackerHighlight.GetComponent<Image>().raycastTarget = false;
            trackerPopup = Area(page.parent,"Tracker breakdown",.5f,.5f,0,0);
            Paint(trackerPopup,Paper);
            trackerPopup.GetComponent<Image>().raycastTarget = false;
            Border(trackerPopup,Inks[0],1);
            trackerLabel = StatsText(Area(trackerPopup,"Details",0,0,1,1),"",16);
            trackerLabel.alignment = TextAlignmentOptions.MidlineLeft;
            trackerLabel.margin = new Vector4(12,8,12,8);
            trackerLabel.spriteAsset = recapTitleStyle.spriteAsset;
            trackerLabel.richText = true;
        }
        trackerHighlight.gameObject.SetActive(!hit.Rush.HasValue);
        trackerHighlight.anchorMin = trackerHighlight.anchorMax = page.pivot;
        trackerHighlight.anchoredPosition = trackerHit.anchoredPosition;
        trackerHighlight.sizeDelta = Vector2.Scale(trackerHit.rect.size,trackerHit.localScale);
        trackerPopup.gameObject.SetActive(true);
        trackerLabel.text = hit.Text;
        var size = trackerLabel.GetPreferredValues(hit.Text) + new Vector2(32,24);
        trackerPopup.sizeDelta = size;
        var center = trackerHit.anchoredPosition;
        float gap = (trackerHighlight.sizeDelta.x+size.x)/2+12;
        float x = Mathf.Max(0,(page.rect.width-size.x)/2-8);
        float y = Mathf.Max(0,(page.rect.height-size.y)/2-8);
        trackerPopup.anchoredPosition = new Vector2(Mathf.Clamp(center.x+(center.x>0?-gap:gap),-x,x),Mathf.Clamp(center.y,-y,y));
        if (hit.Rush is bool rush) ShowSummaryArrows(trackerHit,rush);
    }

    private void CaptureRecapTargets(RectTransform stats,Transform page,RectTransform reference)
    {
        void Bind(RectTransform rect, ITooltipSource source)
        {
            if (source == null || !rect || rect.rect.width <= 0 || rect.rect.height <= 0) return;
            var hit = CreateRect("Recap hover",page).GetComponent<RectTransform>();
            PositionRecapRect(hit,rect,reference);
            recapTargets.Add((hit,source));
        }
        foreach (var card in stats.GetComponentsInChildren<MiniHeroCard>(false))
        {
            foreach (var target in card.GetComponentsInChildren<TooltipRaycastTarget>(false))
                Bind(target.GetComponent<RectTransform>(),target.TooltipSource);
            // The mini card's diamonds use legacy hover objects. Match them
            // to the battle's populated ability sources before leaving results.
            if (!card._rankModifiersView) continue;
            foreach (var mod in card._rankModifiersView._modifiers)
            {
                var icon = mod?.Image;
                if (!icon || !icon.isActiveAndEnabled || !icon.sprite) continue;
                foreach (var binding in instance.partyBindings.Values)
                {
                    if (!binding.Slot || !binding.Slot._abilitiesView || binding.Slot._abilitiesView._abilities == null) continue;
                    var match = false;
                    foreach (var ability in binding.Slot._abilitiesView._abilities)
                    {
                        if (!ability || !ability._abilityIcon || ability._abilityIcon.sprite != icon.sprite ||
                            ability._abilityTooltipSource is not {} source) continue;
                        Bind(icon.rectTransform,source.Cast<ITooltipSource>());
                        match = true;
                        break;
                    }
                    if (match) break;
                }
            }
        }
        // Prefer the icon when it sits inside a larger hoverable region.
        recapTargets.Sort((a,b) => (a.Rect.rect.width*a.Rect.rect.height).CompareTo(b.Rect.rect.width*b.Rect.rect.height));
    }

    private void UpdateRecapTooltip(GameObject root)
    {
        var mouse = Mouse.current;
        var point = mouse == null ? Vector2.zero : mouse.position.ReadValue();
        var hit = recapTargets.Find(t => t.Rect && t.Rect.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(t.Rect,point,null));
        bool details = Keyboard.current?.shiftKey.isPressed == true;
        if (recapHit == hit.Rect && (!recapHit || details == recapDetails)) return;
        if (recapTip) recapTip.gameObject.SetActive(false);
        recapHit = hit.Rect;
        recapDetails = details;
        if (!recapHit) return;
        try
        {
            if (!formationTooltips) formationTooltips = Object.FindObjectOfType<GameRunTooltipController>(true);
            if (!formationTooltips || !formationTooltips._tooltipView) return;
            var bounds = root.GetComponent<RectTransform>();
            if (!recapTip)
            {
                recapTip = CloneHoverTooltip(bounds);
                var group = recapTip.GetComponent<CanvasGroup>() ?? recapTip.gameObject.AddComponent<CanvasGroup>();
                group.blocksRaycasts = false;
            }
            recapTip.gameObject.SetActive(true);
            recapTip.Clear();
            recapTip.SetDetailsMode(details);
            var contextual = hit.Source.TryCast<IGameRunTooltipSource>();
            if (contextual != null) contextual.Context = formationTooltips.Context;
            hit.Source.PopulateView(recapTip,formationTooltips._tooltipConfig,formationTooltips._keywordParser);
            recapTip.Show(details);
            if (recapTip._canvasGroup) recapTip._canvasGroup.alpha = 1;
            var tip = recapTip.GetComponent<RectTransform>();
            tip.SetAsLastSibling();
            tip.anchorMin = tip.anchorMax = tip.pivot = new Vector2(.5f,.5f);
            tip.localScale = Vector3.one;
            LayoutRebuilder.ForceRebuildLayoutImmediate(tip);
            Vector2 center = bounds.InverseTransformPoint(recapHit.position);
            float x = Mathf.Max(0,(bounds.rect.width-tip.rect.width)/2-8);
            float y = Mathf.Max(0,(bounds.rect.height-tip.rect.height)/2-8);
            float gap = (tip.rect.width + recapHit.rect.width)/2 + 12;
            tip.anchoredPosition = new Vector2(Mathf.Clamp(center.x+(center.x>0?-gap:gap),-x,x),Mathf.Clamp(center.y,-y,y));
        }
        catch (Exception error)
        {
            if (recapTip) recapTip.gameObject.SetActive(false);
            instance?.LoggerInstance.Warning($"Recap hover unavailable: {error.Message}");
        }
    }

    private static void CopyRecapGraphic(Graphic graphic, RectTransform container, RectTransform reference, bool heroPage=false)
    {
        var source = graphic.TryCast<Image>();
        var text = graphic.TryCast<TextMeshProUGUI>();
        if (!source && !text) return;
        var mask = source ? source.GetComponent<Mask>() : null;
        if (mask && mask.enabled && !mask.showMaskGraphic) return;
        var node = CreateRect(graphic.name,container);
        PositionRecapRect(node.GetComponent<RectTransform>(),graphic.rectTransform,reference);
        if (source)
        {
            var copy = node.AddComponent<Image>();
            copy.sprite = source.overrideSprite;
            copy.type = source.type;
            copy.pixelsPerUnitMultiplier = source.pixelsPerUnitMultiplier;
            copy.fillCenter = source.fillCenter;
            copy.preserveAspect = source.preserveAspect;
            copy.fillMethod = source.fillMethod;
            copy.fillOrigin = source.fillOrigin;
            copy.fillClockwise = source.fillClockwise;
            copy.fillAmount = source.fillAmount;
            var tint = source.color * source.canvasRenderer.GetColor();
            tint.a *= source.canvasRenderer.GetInheritedAlpha();
            copy.color = tint;
            copy.raycastTarget = false;
            if (heroPage)
            {
                var card = source.GetComponentInParent<MiniHeroCard>();
                if (card && card._heroPortrait && card._heroPortrait._heroPortrait == source)
                {
                    copy.material = source.material;
                    CopyPortraitMasks(source,copy,card,container,reference);
                }
            }
        }
        else
        {
            var copy = node.AddComponent<TextMeshProUGUI>();
            copy.font = text.font;
            copy.spriteAsset = text.spriteAsset;
            copy.fontSize = text.fontSize;
            copy.fontStyle = text.fontStyle;
            copy.alignment = text.alignment;
            copy.richText = text.richText;
            copy.color = text.color;
            copy.text = text.text;
            copy.raycastTarget = false;
        }
    }

    private static void CopyPortraitMasks(Image original, Image portrait, MiniHeroCard card,
        RectTransform page, RectTransform reference)
    {
        // Keep the snapshot's draw order while restoring the portrait's clipping hierarchy.
        var child = portrait.rectTransform;
        for (var parent = original.transform.parent; parent && parent.IsChildOf(card.transform); parent = parent.parent)
        {
            var mask = parent.GetComponent<Mask>();
            var clip = parent.GetComponent<RectMask2D>();
            var art = parent.GetComponent<Image>();
            bool stencil = mask && mask.isActiveAndEnabled && art;
            if (!stencil && (!clip || !clip.isActiveAndEnabled)) continue;
            var layer = CreateRect("Portrait mask",page).GetComponent<RectTransform>();
            PositionRecapRect(layer,parent.GetComponent<RectTransform>(),reference);
            if (stencil)
            {
                var image = layer.gameObject.AddComponent<Image>();
                image.sprite = art.overrideSprite;
                image.type = art.type;
                image.pixelsPerUnitMultiplier = art.pixelsPerUnitMultiplier;
                image.preserveAspect = art.preserveAspect;
                image.raycastTarget = false;
                layer.gameObject.AddComponent<Mask>().showMaskGraphic = false;
            }
            if (clip && clip.isActiveAndEnabled)
            {
                var rectMask = layer.gameObject.AddComponent<RectMask2D>();
                rectMask.padding = clip.padding;
                rectMask.softness = clip.softness;
            }
            child.SetParent(layer,true);
            child = layer;
        }
        if (child == portrait.rectTransform)
        {
            // Some cards use a shader instead of a Unity mask. Keep oversized
            // portrait art inside the card even when the shader lacks its parent.
            var frame = card.GetComponent<RectTransform>();
            var edge = CreateRect("Portrait edge",page).GetComponent<RectTransform>();
            PositionRecapRect(edge,frame,reference);
            edge.gameObject.AddComponent<RectMask2D>().softness = new Vector2Int(6,6);
            child.SetParent(edge,true);
        }
    }
}
