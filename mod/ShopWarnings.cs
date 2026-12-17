using System;
using Il2CppEmber.Scopes.GameRun.Challenge.Data;
using Il2CppEmber.Scopes.GameRun.Shop.UI;
using Il2CppEmber.Simulation.Core.State;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private RectTransform shopSign, shopTriangle, shopHint, freezePulse;
    private RectTransform[] freezeArrow, fragmentArrow;
    private float nextShopWarningCheck;
    private bool reportedShopWarningError;

    private void HideShopWarning()
    {
        if (shopSign && shopSign.gameObject.activeSelf) shopSign.gameObject.SetActive(false);
        if (freezePulse && freezePulse.gameObject.activeSelf) freezePulse.gameObject.SetActive(false);
    }

    private void UpdateShopWarnings()
    {
        if (Time.unscaledTime < nextShopWarningCheck) return;
        nextShopWarningCheck = Time.unscaledTime + .08f;
        try
        {
            var shop = observedShop;
            if ((!warnAuctionFreeze.Value && !warnKeyFragment.Value) || !ShopReady(shop) ||
                shop._shopReader.IsSuperShop || !shop._proceedButton.isActiveAndEnabled ||
                !shop._proceedButton.IsInteractable())
            {
                HideShopWarning();
                return;
            }

            var run = shop._runSessionReader;
            // Emergency Rewind opens an extra shop on the same node. Only a win
            // advances to campfire, even if the game's fragment button is glowing.
            if (run == null || run.IsEndlessMode || run.CurrentActIndex != 0 ||
                run.CurrentChunkIndex is < 0 or > 1 || !run.IsPenultimateFloorInChunk ||
                run.IsCurrentEncounterEventFight ||
                (run.LastSimulationReport?.Result ?? result) != SimulationResult.Victory)
            {
                HideShopWarning();
                return;
            }
            var freeze = shop._freezeShopButton;
            bool needsFreeze = warnAuctionFreeze.Value && run.CurrentChunkIndex == 0 &&
                freeze && freeze.isActiveAndEnabled && freeze.IsInteractable() &&
                !shop._shopReader.IsShopFrozen.CurrentValue;
            var key = shop._keyFragmentButton;
            var pay = key ? key.PayButton : null;
            var challenge = shop._challengeReader;
            var tax = run.CurrentChunkIndex == 0 ? ChallengeType.PayShopTaxAct1 : ChallengeType.PayShopTaxAct2;
            bool needsKey = warnKeyFragment.Value && pay && pay.isActiveAndEnabled &&
                challenge != null && challenge.IsChallengeRun && challenge.GetChallengeState(tax) == ChallengeState.Pending;
            if (!needsFreeze && !needsKey) { HideShopWarning(); return; }

            var proceed = shop._proceedButton.GetComponent<RectTransform>();
            if (!shopSign || shopSign.parent != proceed) BuildShopWarning(shop,proceed);
            shopSign.gameObject.SetActive(true);
            if (freezePulse) freezePulse.gameObject.SetActive(needsFreeze);
            var canvas = shop._proceedButton.GetComponentInParent<Canvas>().rootCanvas;
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            bool hover = Mouse.current != null && RectTransformUtility.RectangleContainsScreenPoint(
                proceed, Mouse.current.position.ReadValue(), camera);
            shopHint.gameObject.SetActive(hover && needsFreeze);
            ShowShopArrow(freezeArrow, hover && needsFreeze ? freeze : null);
            ShowShopArrow(fragmentArrow, hover && needsKey ? pay : null);
        }
        catch (Exception error)
        {
            HideShopWarning();
            nextShopWarningCheck = Time.unscaledTime + 2;
            if (!reportedShopWarningError) LoggerInstance.Warning($"Shop warnings unavailable: {error}");
            reportedShopWarningError = true;
        }
    }

    private void BuildShopWarning(ShopUIController shop, RectTransform proceed)
    {
        if (shopSign) UnityEngine.Object.Destroy(shopSign.gameObject);
        if (freezePulse) UnityEngine.Object.Destroy(freezePulse.gameObject);
        shopSign = CreateRect("Shop warning",proceed).GetComponent<RectTransform>();
        shopSign.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        Stretch(shopSign);
        AttachWarningPulse(shop._keyFragmentButton,shopSign);
        if (shop._freezeShopButton)
        {
            freezePulse = CreateRect("Freeze reminder",shop._freezeShopButton.transform).GetComponent<RectTransform>();
            freezePulse.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            // The native pulse has fixed-size artwork designed for a Proceed-sized
            // button. Scale the whole effect, including its animated children.
            var freezeRect = shop._freezeShopButton.GetComponent<RectTransform>();
            freezePulse.anchorMin = freezePulse.anchorMax = freezePulse.pivot = new Vector2(.5f,.5f);
            freezePulse.anchoredPosition = Vector2.zero;
            freezePulse.sizeDelta = proceed.rect.size;
            freezePulse.localScale = new Vector3(
                freezeRect.rect.width / Mathf.Max(1f,proceed.rect.width),
                freezeRect.rect.height / Mathf.Max(1f,proceed.rect.height),1f);
            AttachWarningPulse(shop._keyFragmentButton,freezePulse);
        }
        shopTriangle = WarningTriangle(shopSign);
        RectTransform[] Arrow() => new[]{WarningStroke(shopSign),WarningStroke(shopSign),WarningStroke(shopSign)};
        freezeArrow = Arrow();
        fragmentArrow = Arrow();
        shopHint = CreateRect("Auction House freeze hint",shopSign).GetComponent<RectTransform>();
        shopHint.anchorMin = shopHint.anchorMax = new Vector2(1,0);
        shopHint.pivot = Vector2.one;
        shopHint.anchoredPosition = new Vector2(0,-8);
        shopHint.sizeDelta = new Vector2(340,80);
        // Card prices render after the shop header. Sort just the noninteractive hint above them.
        var parentCanvas = proceed.GetComponentInParent<Canvas>();
        var hintCanvas = shopHint.gameObject.AddComponent<Canvas>();
        hintCanvas.overrideSorting = true;
        hintCanvas.sortingLayerID = parentCanvas.sortingLayerID;
        int order = Mathf.Max(parentCanvas.sortingOrder,parentCanvas.rootCanvas.sortingOrder);
        foreach (var cardCanvas in shop._heroChoicesPanel.GetComponentsInChildren<Canvas>(true))
            if (cardCanvas.overrideSorting && cardCanvas.sortingLayerID == hintCanvas.sortingLayerID)
                order = Mathf.Max(order,cardCanvas.sortingOrder);
        hintCanvas.sortingOrder = Mathf.Min(32767,order + 1);
        Paint(shopHint,new Color(.07f,.08f,.08f,1f));
        shopHint.GetComponent<Image>().raycastTarget = false;
        Border(shopHint,new Color(.48f,.48f,.42f),1);
        var label = CreateLabel(shopHint,proceed.GetComponentInChildren<TextMeshProUGUI>(true),17);
        Stretch(label.rectTransform);
        label.margin = new Vector4(12,6,12,6);
        label.color = new Color(.97f,.94f,.82f);
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.enableWordWrapping = true;
        label.text = "Heros frozen in the shop before the auction house can upgrade higher tier units.";
    }

    private void ShowShopArrow(RectTransform[] strokes, Button target)
    {
        foreach (var stroke in strokes) stroke.gameObject.SetActive(target != null);
        if (!target) return;
        var rect = target.GetComponent<RectTransform>();
        Vector2 start = shopSign.InverseTransformPoint(shopTriangle.position);
        Vector2 end = shopSign.InverseTransformPoint(rect.TransformPoint(rect.rect.center));
        var direction = (end-start).normalized;
        var wing = new Vector2(-direction.y,direction.x)*6;
        var tip = end-direction*8;
        PlaceStroke(strokes[0],start+direction*18,tip,2.5f);
        PlaceStroke(strokes[1],tip-direction*12+wing,tip,3);
        PlaceStroke(strokes[2],tip-direction*12-wing,tip,3);
    }
}
