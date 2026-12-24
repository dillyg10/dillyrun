using System;
using System.Threading;
using System.Threading.Tasks;
using Il2CppEmber.Scopes.MainMenu.UI;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private MelonPreferences_Entry<bool> checkForUpdates;
    private MelonPreferences_Entry<string> skippedRelease;
    private MainMenuUIController updateMenu;
    private CancellationTokenSource updateCancel;
    private Task<DillyRunRelease> updateRequest;
    private DillyRunRelease updateOffer;
    private float nextUpdateCheck;
    private RectTransform updateNotice;
    private CanvasGroup updatePulse;

    private static void UpdateMenuReady(MainMenuUIController __instance)
    {
        if (instance == null) return;
        instance.HideUpdateNotice();
        instance.updateMenu = __instance;
    }

    private void HideUpdateNotice()
    {
        if (updateNotice)
        {
            updateNotice.gameObject.SetActive(false);
            Object.Destroy(updateNotice.gameObject);
        }
        updateNotice = null;
        updatePulse = null;
    }

    private void ResetUpdateCheck()
    {
        updateCancel?.Cancel();
        updateCancel?.Dispose();
        updateCancel = null;
        updateRequest = null;
        updateOffer = null;
        nextUpdateCheck = 0;
        HideUpdateNotice();
    }

    private void TickUpdateNotice()
    {
        if (!updateMenu || !updateMenu.isActiveAndEnabled) return;
        try
        {
            if (checkForUpdates.Value && updateRequest == null && Time.unscaledTime >= nextUpdateCheck)
            {
                // Cache across trips to the main menu. Only the worker touches HTTP.
                nextUpdateCheck = Time.unscaledTime + 3600;
                updateCancel = new CancellationTokenSource();
                var cancel = updateCancel.Token;
                updateRequest = Task.Factory.StartNew(() => DillyRunRelease.FetchAsync(cancel), cancel,
                    TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();
            }
            if (updateRequest is { IsCompleted: true } completed)
            {
                updateRequest = null;
                updateCancel.Dispose();
                updateCancel = null;
                if (completed.IsCompletedSuccessfully)
                {
                    var latest = completed.Result;
                    var offer = latest?.ShouldNotify(Info.Version, skippedRelease.Value) == true ? latest : null;
                    if (offer?.Tag != updateOffer?.Tag)
                    {
                        HideUpdateNotice();
                        updateOffer = offer;
                    }
                }
                else LoggerInstance.Warning("Update check unavailable: " +
                    (completed.Exception?.GetBaseException().Message ?? "request timed out"));
            }

            // F2 can preview the card offline, when up to date or after a skip.
            // Only a real pending offer has a tag that can be saved.
            if (!updateNotice && (updateOffer != null || Keyboard.current?.f2Key.wasPressedThisFrame == true))
                ShowUpdateNotice(updateMenu, updateOffer);
            if (updatePulse) updatePulse.alpha = 2 * WarningPulseAlpha();
        }
        catch (Exception ex)
        {
            LoggerInstance.Warning($"Update notification unavailable: {ex.Message}");
            HideUpdateNotice();
            updateMenu = null;
        }
    }

    private void ShowUpdateNotice(MainMenuUIController menu, DillyRunRelease release)
    {
        var font = menu._settingsButton.GetComponentInChildren<TextMeshProUGUI>(true);
        if (!font) font = menu._versionText;
        var wishlist = menu._wishlistWidgetView ? menu._wishlistWidgetView.GetComponent<RectTransform>() : null;
        var parent = wishlist ? wishlist.parent : font.GetComponentInParent<Canvas>().transform;
        var card = updateNotice = CreateRect("DillyRun.Update", parent).GetComponent<RectTransform>();
        card.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        card.anchorMin = card.anchorMax = card.pivot = new Vector2(1, 0);
        card.sizeDelta = new Vector2(450, 94);
        // The wishlist title extends above its rect. Stay on its layer, below menu dialogs.
        card.anchoredPosition = wishlist ? wishlist.anchoredPosition + new Vector2(-16, wishlist.rect.height + 30)
            : new Vector2(-52, 236);
        if (wishlist) card.SetSiblingIndex(wishlist.GetSiblingIndex());
        Paint(card, new Color(.055f, .08f, .08f, .98f));
        var frame = Area(card, "Warning pulse", 0, 0, 1, 1);
        updatePulse = frame.gameObject.AddComponent<CanvasGroup>();
        updatePulse.blocksRaycasts = false;
        Border(frame, warningRed, 2);
        for (int i = 1; i <= 3; i++)
        {
            var glow = Area(frame, "Glow", 0, 0, 1, 1);
            glow.sizeDelta = Vector2.one * (i * 4);
            Border(glow, new Color(warningRed.r, warningRed.g, warningRed.b, .45f / i), 2);
        }
        WarningTriangle(card).anchoredPosition = new Vector2(29, 22);
        var title = CreateLabel(card, font, 21);
        title.rectTransform.anchorMin = new Vector2(.12f, .5f);
        title.rectTransform.anchorMax = new Vector2(.97f, 1);
        title.rectTransform.offsetMin = title.rectTransform.offsetMax = Vector2.zero;
        title.alignment = TextAlignmentOptions.MidlineLeft;
        title.enableWordWrapping = false;
        title.enableAutoSizing = true;
        title.fontSizeMin = 15;
        title.fontSizeMax = 21;
        title.color = new Color(.99f, .96f, .85f);
        title.text = "A new version of DillyRun is available";

        var link = HistoryButton(Area(card, "GitHub release", .03f, .12f, .5f, .38f), font,
            release == null ? "View latest on GitHub" : $"View {release.Tag} on GitHub");
        var label = link.GetComponentInChildren<TextMeshProUGUI>();
        label.enableAutoSizing = true;
        label.fontSizeMin = 12;
        label.fontSizeMax = 18;
        link.onClick.AddListener((UnityAction)(Action)(() => Application.OpenURL(release?.Page ?? DillyRunRelease.LatestPage)));
        var skip = HistoryButton(Area(card, "Skip release", .55f, .12f, .42f, .38f), font, "Skip this version");
        skip.GetComponent<Image>().color = new Color(.15f, .18f, .18f);
        skip.GetComponentInChildren<TextMeshProUGUI>().fontSize = 18;
        skip.onClick.AddListener((UnityAction)(Action)(() =>
        {
            HideUpdateNotice();
            if (release == null) return;
            updateOffer = null;
            skippedRelease.Value = release.Tag;
            skippedRelease.Category.SaveToFile(false);
        }));
    }
}
