using System;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;
using Il2CppTMPro;
using Il2CppEmber.Scopes.Battle.UI;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using Il2CppEmber.Scopes.Application.UI.Tooltips.Sources;
using Il2CppEmber.Scopes.Application.Settings;
using Il2CppEmber.Scopes.GameRun.UI.Navigation;
using TabView = Il2CppEmber.Utilities.UI.TabView;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private MelonPreferences_Entry<bool> warnSeal, warnItems, warnAbilities, warnRewind;
    private MelonPreferences_Entry<bool> warnAuctionFreeze, warnKeyFragment;
    private BasicInfoUIPanelController basicInfo;
    private GameObject warningPage;

    private void SetupWarningOptions()
    {
        var prefs = MelonPreferences.CreateCategory("DillyRun");
        checkForUpdates = prefs.CreateEntry("CheckForUpdates", true);
        skippedRelease = prefs.CreateEntry("SkippedRelease", "");
        Patch(typeof(Il2CppEmber.Scopes.MainMenu.UI.MainMenuUIController), "OnStart", nameof(UpdateMenuReady));
        warnSeal = prefs.CreateEntry("RiftSeal", true);
        warnItems = prefs.CreateEntry("ItemPlacement", true);
        warnAbilities = prefs.CreateEntry("AbilityPlacement", true);
        warnRewind = prefs.CreateEntry("EmergencyRewind", true);
        warnAuctionFreeze = prefs.CreateEntry("AuctionHouseFreeze", true);
        warnKeyFragment = prefs.CreateEntry("KeyFragment", true);
        Patch(typeof(SettingsUIController), "ShowPanel", nameof(ShowWarningOptions));
        Patch(typeof(HeroPanelView), "OnEnable", nameof(TrackHeroPanel));
        Patch(typeof(HeroPanelView), "UpdateGlobalTrackingCounters", nameof(TrackHeroPanel));
        HarmonyInstance.Patch(HarmonyLib.AccessTools.DeclaredMethod(typeof(SimpleTooltipSource), nameof(SimpleTooltipSource.PopulateView)),
            prefix: Hook(nameof(AppendRewindReminder)), finalizer: Hook(nameof(RestoreRewindDescription)));
    }

    private RectTransform RewindTarget()
    {
        var run = formationBoard._runSessionDataReader;
        if (!warnRewind.Value || run.CurrentActIndex != 0 || run.IsEndlessMode) return null;
        // Trials can share a floor with a regular fight and add their own history entry.
        if (run.CurrentFloorIndex.CurrentValue != 4 || run.IsCurrentEncounterEventFight) return null;
        // A solo hero is often a deliberate rewind attempt. Reserves don't count.
        if (formationBoard._gameRegistryDataReader?.HeroesOnBoardCount() == 1) return null;
        if (!basicInfo) basicInfo = UnityEngine.Object.FindObjectOfType<BasicInfoUIPanelController>();
        if (!basicInfo || !basicInfo._stabilizerImage || basicInfo._playerReader == null ||
            !basicInfo._playerReader.IsStabilizerActive.CurrentValue) return null;
        return basicInfo._stabilizerImage.rectTransform;
    }

    private static void AppendRewindReminder(SimpleTooltipSource __instance, out string __state)
    {
        __state = null;
        var mod = instance;
        if (mod == null || !mod.formationSign || !mod.formationSign.gameObject.activeInHierarchy ||
            !mod.formationBoard || !mod.basicInfo) return;
        var target = mod.basicInfo._stabilizerTooltip;
        if (!target || target.TooltipSource?.Pointer != __instance.Pointer || !mod.RewindTarget()) return;

        // Let the native tooltip format and measure the reminder with its body text.
        const string reminder = "Emergency rewind shards for Act 1 have not been cashed in, lose the fight now to get them.";
        var original = __instance.Description;
        if (string.IsNullOrEmpty(original) || original.Contains(reminder)) return;
        __state = original;
        __instance.Description = original.TrimEnd() + "\n\n<color=#FF9292>" + reminder + "</color>";
    }

    private static void RestoreRewindDescription(SimpleTooltipSource __instance, string __state)
    {
        // The HUD reuses the same source after the warning clears.
        if (__state != null) __instance.Description = __state;
    }

    private HeroPanelView countPanel;
    private float nextCountRefresh;
    private int activeRush, activeStall;

    private static void TrackHeroPanel(HeroPanelView __instance)
    {
        if (instance == null) return;
        instance.countPanel = __instance;
        instance.nextCountRefresh = 0;
    }

    private void RefreshActiveCounts()
    {
        if (!countPanel || !countPanel.isActiveAndEnabled) return;
        try
        {
            if (Time.unscaledTime >= nextCountRefresh)
            {
                nextCountRefresh = Time.unscaledTime + .5f;
                CountPartyKeywords(out activeRush,out activeStall);
            }
            AddCount(countPanel._rush.CountText,activeRush);
            AddCount(countPanel._stall.CountText,activeStall);
        }
        catch (Exception error)
        {
            countPanel = null;
            LoggerInstance.Warning($"Trigger counts unavailable: {error}");
        }

        static void AddCount(TextMeshProUGUI label,int active)
        {
            if (!label) return;
            string current = label.text ?? "";
            string suffix = $" ({active})";
            if (current.EndsWith(suffix,StringComparison.Ordinal)) return;
            string total = current.Split('(')[0].TrimEnd();
            if (total.Length == 0) total = "0";
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Overflow;
            label.maxVisibleCharacters = int.MaxValue;
            label.fontSize = Mathf.Min(label.fontSize,26f);
            label.text = total + suffix;
            var layout = label.GetComponent<LayoutElement>() ?? label.gameObject.AddComponent<LayoutElement>();
            layout.preferredWidth = Mathf.Max(92,label.preferredWidth + 8);
            var group = label.transform.parent.GetComponent<HorizontalLayoutGroup>();
            if (group)
            {
                var row = group.GetComponent<LayoutElement>() ?? group.gameObject.AddComponent<LayoutElement>();
                row.preferredWidth = layout.preferredWidth + 42;
                LayoutRebuilder.MarkLayoutForRebuild(group.GetComponent<RectTransform>());
            }
        }
    }

    private static void ShowWarningOptions(SettingsUIController __instance)
    {
        try { instance?.AddWarningTab(__instance); }
        catch (Exception error) { instance?.LoggerInstance.Warning($"DillyRun settings unavailable: {error}"); }
    }

    private void AddWarningTab(SettingsUIController settings)
    {
        if (warningPage) return;
        var view = settings._tabView;
        var tabs = view._toggleTabs;
        int index = tabs.Length;
        var skin = tabs[index-1].Toggle;
        var page = CreateRect("DillyRun settings",settings._settingsUIRoot.transform);
        page.AddComponent<LayoutElement>().ignoreLayout = true;
        Stretch(page.GetComponent<RectTransform>());
        page.SetActive(false);
        var tab = UnityEngine.Object.Instantiate(skin,skin.transform.parent,false);
        tab.onValueChanged = new Toggle.ToggleEvent();
        tab.SetIsOnWithoutNotify(false);
        foreach (var loc in tab.GetComponentsInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>(true))
            loc.enabled = false;
        tab.GetComponentInChildren<TextMeshProUGUI>(true).text = "DillyRun";
        tab.gameObject.SetActive(true);
        Canvas.ForceUpdateCanvases();
        var header = view.GetComponent<RectTransform>();
        var first = tabs[0].Toggle.GetComponent<RectTransform>();
        var last = skin.GetComponent<RectTransform>();
        var left = header.InverseTransformPoint(first.TransformPoint(first.rect.min));
        var right = header.InverseTransformPoint(last.TransformPoint(last.rect.max));
        var row = CreateRect("Settings tabs",header).GetComponent<RectTransform>();
        row.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        row.anchorMin = row.anchorMax = header.pivot;
        row.anchoredPosition = new Vector2((left.x+right.x)/2,(left.y+right.y)/2);
        row.sizeDelta = new Vector2(right.x-left.x,right.y-left.y);
        foreach (var image in header.GetComponentsInChildren<Image>(false))
        {
            var rect = image.rectTransform;
            var center = header.InverseTransformPoint(rect.TransformPoint(rect.rect.center));
            if (rect.rect.width <= 4 && center.x > left.x && center.x < right.x &&
                center.y > left.y && center.y < right.y) image.enabled = false;
        }
        for (int i=0; i<=index; i++)
        {
            var control = i == index ? tab : tabs[i].Toggle;
            var rect = control.GetComponent<RectTransform>();
            rect.SetParent(row,false);
            rect.anchorMin = new Vector2(i/(float)(index+1),0);
            rect.anchorMax = new Vector2((i+1)/(float)(index+1),1);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            if (!rect.GetComponent<RectMask2D>()) rect.gameObject.AddComponent<RectMask2D>();
            if (i == 0) continue;
            var divider = Area(row,"Divider",rect.anchorMin.x,0,0,1);
            divider.sizeDelta = new Vector2(2,0);
            Paint(divider,new Color(.9f,.88f,.8f,.45f));
            divider.GetComponent<Image>().raycastTarget = false;
        }
        var expanded = new TabView.ToggleTab[index+1];
        for (int i=0; i<index; i++) expanded[i] = tabs[i];
        expanded[index] = new TabView.ToggleTab { Toggle=tab, Content=new GameObject[]{page},
            InteractableVisuals=new TabView.TabInteractableVisuals[0] };
        view._toggleTabs = expanded;
        tab.onValueChanged.AddListener((UnityAction<bool>)(Action<bool>)(on => {
            if (on) view.SelectTab(index);
            page.SetActive(on);
        }));
        var template = skin.GetComponentInChildren<TextMeshProUGUI>(true);
        TextMeshProUGUI Label(string text,float x,float y,int size)
        {
            var label = CreateLabel(page.transform,template,size);
            var rect = label.rectTransform;
            rect.anchorMin = rect.anchorMax = new Vector2(x,y);
            rect.pivot = new Vector2(0,.5f);
            rect.sizeDelta = new Vector2(420,44);
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.color = template.color;
            label.text = text;
            return label;
        }
        Label("General",.28f,.83f,24);
        Option(checkForUpdates,"Check for dillyrun updates",.77f);
        Label("Fight warnings",.28f,.68f,24);
        Option(warnSeal,"Rift seal",.62f);
        Option(warnItems,"Item placement",.56f);
        Option(warnAbilities,"Ability placement",.50f);
        Option(warnRewind,"Emergency rewind",.44f);
        Label("Shop warnings",.28f,.35f,24);
        Option(warnAuctionFreeze,"Auction House Freeze",.29f);
        Option(warnKeyFragment,"Key Fragment",.23f);
        Label($"DillyRun v{Info.Version}",.28f,.1f,18);
        warningPage = page;

        void Option(MelonPreferences_Entry<bool> option,string title,float y)
        {
            Label(title,.28f,y,20);
            var status = Label(option.Value ? "On" : "Off",.528f,y,20);
            var box = CreateRect(title,page.transform).GetComponent<RectTransform>();
            box.anchorMin = box.anchorMax = new Vector2(.51f,y);
            box.sizeDelta = new Vector2(36,36);
            Paint(box,new Color(.05f,.18f,.16f));
            Border(box,template.color,2);
            var mark = Area(box,"Check",.18f,.18f,.64f,.64f);
            Paint(mark,template.color);
            var toggle = box.gameObject.AddComponent<Toggle>();
            toggle.targetGraphic = box.GetComponent<Image>();
            toggle.graphic = mark.GetComponent<Image>();
            toggle.SetIsOnWithoutNotify(option.Value);
            toggle.onValueChanged.AddListener((UnityAction<bool>)(Action<bool>)(on => {
                option.Value = on;
                status.text = on ? "On" : "Off";
                if (option == checkForUpdates) ResetUpdateCheck();
                else
                {
                    formationHash = null;
                    nextFormationCheck = 0;
                }
                option.Category.SaveToFile(false);
            }));
        }
    }
}
