using System;
using Il2CppEmber.Scopes.MainMenu.UI;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Localization.Components;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Dillyrun.Playground;

internal static partial class Host
{
    private const string MenuLink = "DillyRun.PlaygroundLink";

    private static void AddMenuButton(MainMenuUIController menu)
    {
        var quit = menu._quitButton;
        if (!quit) return;
        var list = quit.transform.parent.GetComponent<RectTransform>();
        var existing=list.Find(MenuLink);
        if (existing) { menuButton=existing.GetComponent<Button>(); return; }

        // Quit has the native GenericButton skin and audio without an extra
        // controller like OpenSettingsButton. Replace its action and text.
        var button = Object.Instantiate(quit, list, false);
        try
        {
            button.gameObject.name = MenuLink;
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener((UnityAction)(Action)(() => Open(menu)));
            foreach (var localized in button.GetComponentsInChildren<LocalizeStringEvent>(true))
                localized.enabled = false;
            button.GetComponentInChildren<TextMeshProUGUI>(true).text = "PLAYGROUND";
            button.interactable = CanOpen;
            menuButton = button;
            var before = menu._playFromTutorialButton;
            if (!before || before.transform.parent != list) before = menu._settingsButton;
            button.transform.SetSiblingIndex(before ? before.transform.GetSiblingIndex() : quit.transform.GetSiblingIndex());
            button.gameObject.SetActive(true);
            FitMenu(list);
        }
        catch
        {
            button.gameObject.SetActive(false);
            Object.Destroy(button.gameObject);
            throw;
        }

        // OnStart callbacks from the standalone tools have run by this point.
        // Leave their developer menus in place and hide only the old shortcut.
        const string legacy = "GuildrunSandboxing.IntegratedLink";
        var old = list.Find(legacy);
        if (!old && menu._settingsButton) old = menu._settingsButton.transform.Find(legacy);
        if (old) old.gameObject.SetActive(false);
    }

    private static void FitMenu(RectTransform list)
    {
        // The native list grows down from a fixed top below the logo. With an
        // active save, Abandon Run can add another row. Preserve button heights.
        var layout = list.GetComponent<VerticalLayoutGroup>();
        var panel = list.parent.GetComponent<RectTransform>();
        if (!layout || !layout.enabled || !panel) return;
        float top = panel.InverseTransformPoint(list.TransformPoint(list.rect.max)).y;
        float space = top - panel.rect.yMin - layout.padding.vertical - 24;
        int count = 0;
        for (int i = 0; i < list.childCount; i++)
        {
            var row = list.GetChild(i).GetComponent<RectTransform>();
            if (!row || !row.gameObject.activeSelf) continue;
            var element = row.GetComponent<LayoutElement>();
            if (element && element.ignoreLayout) continue;
            space -= row.rect.height;
            count++;
        }
        if (count > 1) layout.spacing = Mathf.Clamp(space / (count - 1), 0, layout.spacing);
        LayoutRebuilder.MarkLayoutForRebuild(list);
    }
}
