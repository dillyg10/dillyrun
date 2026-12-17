using Il2CppInterop.Runtime;
using HeroChoice = Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters.HeroChoice;
using HeroEntry = Il2CppEmber.Balancing.Sheets.Characters.Heroes.HeroEntry;
using System;
using System.Collections.Generic;
using Il2CppEmber.Scopes.GameRun.Shop.UI;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard;
using Il2CppEmber.Balancing.Sheets.Characters;
using HeroRef = Il2Cppgg.leyline.balancing.Data.BalancingRef<Il2CppEmber.Balancing.Sheets.Characters.Heroes.IHeroEntry>;
using UnityEngine;
using UnityEngine.UI;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private readonly Dictionary<string, Sprite> heroIcons = new();
    private readonly List<GameObject> auctionMarks = new();

    private readonly List<(string Key, Sprite Portrait)> priorShop = new();
    private ShopUIController pendingAuction;
    private int shopFrames;
    private ShopUIController observedShop;
    private RectTransform frozenPanel;
    private float nextAuctionCheck;
    private int? drawnAuctionOffers;

    private static int AuctionOfferSignature(ShopUIController shop)
    {
        var hash = new HashCode();
        foreach (var offer in shop._heroChoicesPanel._heroCardShopItemViews)
        {
            if (!offer || !offer.gameObject.activeInHierarchy || !offer._heroCardView ||
                !offer.HeroRef.HasValue()) continue;
            hash.Add(offer._heroCardView.GetInstanceID());
            hash.Add(offer.HeroRef.Id.ToString());
        }
        return hash.ToHashCode();
    }

    private static bool ShopReady(ShopUIController shop)
    {
        if (!shop || !shop.isActiveAndEnabled) return false;
        var canvas = shop._canvasGroup;
        if (!canvas || !canvas.isActiveAndEnabled || canvas.alpha < .99f ||
            !canvas.interactable || !canvas.blocksRaycasts) return false;
        var choices = shop._heroChoicesPanel;
        return choices && choices.gameObject.activeInHierarchy && shop._proceedButton &&
            choices._heroCardShopItemViews != null && shop._shopReader != null;
    }

    private void CheckVisibleAuction()
    {
        if (pendingAuction || Time.unscaledTime < nextAuctionCheck) return;
        nextAuctionCheck = Time.unscaledTime + .75f;
        var shop = observedShop;
        if (!ShopReady(shop)) return;
        if (!shop._shopReader.IsSuperShop)
        {
            if (!regularShopChecked) ShopOpening(shop);
            return;
        }
        if (shop._shopReader.Data?.FrozenHeroesForSale?.Count > 0 &&
            (!frozenPanel || !frozenPanel.gameObject.activeInHierarchy || drawnAuctionOffers != AuctionOfferSignature(shop)))
            RefreshFrozenShop(shop);
    }
    private readonly List<(RectTransform Root, CanvasGroup Halo, RectTransform Spark, Vector2[] Points)> auctionGlows = new();

    private bool regularShopChecked;

    private static void ShopOpening(ShopUIController __instance)
    {
        if (instance == null) return;
        instance.observedShop = __instance;
        instance.regularShopChecked = false;
        instance.pendingAuction = __instance;
        instance.shopFrames = 4;
    }

    private static void SnapshotShop(ShopUIController __instance, bool __0)
    {
        var mod = instance;
        if (mod == null || __instance._shopReader == null || __instance._shopReader.IsSuperShop) return;
        mod.priorShop.Clear();
        if (__0) mod.ReadVisibleOffers(__instance);
    }

    private void ReadVisibleOffers(ShopUIController shop)
    {
        if (!shop._heroChoicesPanel) return;
        foreach (var offer in shop._heroChoicesPanel._heroCardShopItemViews)
        {
            if (!offer || !offer.gameObject.activeInHierarchy || !offer._heroCardView ||
                !offer._heroCardView.gameObject.activeInHierarchy || !offer.HeroRef.HasValue()) continue;
            string key = offer.HeroRef.Id.ToString();
            if (!heroIcons.TryGetValue(key, out var icon) || !icon)
                icon = offer._heroCardView._heroPortraitImage?.sprite;
            priorShop.Add((key, icon));
        }
    }

    private static void ShopClosing(ShopUIController __instance)
    {
        var mod = instance;
        var reader = __instance._shopReader;
        if (mod == null || reader == null || reader.IsSuperShop || !__instance._canvasGroup ||
            !__instance._canvasGroup.gameObject.activeInHierarchy || __instance._canvasGroup.alpha <= 0) return;
        if (!reader.IsShopFrozen.CurrentValue) { mod.priorShop.Clear(); return; }
        if (!__instance._heroChoicesPanel || !__instance._heroChoicesPanel.gameObject.activeInHierarchy) return;
        mod.priorShop.Clear();
        mod.ReadVisibleOffers(__instance);
        mod.LoggerInstance.Msg($"Frozen shop closed with {mod.priorShop.Count} visible hero offers.");
    }

    private void InstallFrozenShopHooks()
    {
        HarmonyInstance.Patch(HarmonyLib.AccessTools.DeclaredMethod(typeof(ShopUIController), "HideShop"), prefix: Hook(nameof(ShopClosing)));
        // Observe the controller once. ShowShop returns a UniTask and can still be
        // transitioning when its synchronous portion returns.
        Patch(typeof(ShopUIController), "OnStart", nameof(ShopOpening));
        Patch(typeof(ShopUIController), "SetFrozenOverlaysActive", nameof(SnapshotShop));
        Patch(typeof(Il2CppEmber.Scopes.GameRun.Shop.UI.Views.HeroCardShopItemView), "SetHero", nameof(OfferBound));
        Patch(typeof(HeroCardView), "InitializeHero", nameof(RememberHeroIcon));
        Patch(typeof(ShopUIController), "UpdateShopChoices", nameof(ShopOpening));
        Patch(typeof(ShopUIController), "_HandleNotifications_b__41_0", nameof(ShopOpening));
        Patch(typeof(ShopUIController), "HideShop", nameof(HideFrozenShop));
    }

    private static void OfferBound(Il2CppEmber.Scopes.GameRun.Shop.UI.Views.HeroCardShopItemView __instance)
    {
        if (instance == null || !__instance._heroCardView) return;
        var hero = __instance.HeroRef;
        if (!hero.HasValue()) return;
        var key = hero.Id.ToString();
        var image = __instance._heroCardView._heroPortraitImage;
        if (image && image.sprite && !instance.heroIcons.ContainsKey(key))
            instance.heroIcons[key] = image.sprite;
    }
    private static void RememberHeroIcon(HeroRef __0, CharacterVisualConfig __1)
    {
        if (instance == null || __1 == null) return;
        var key = __0.Id.ToString();
        var sprite = __1.SmallPortraitSprite ? __1.SmallPortraitSprite : __1.SquarePortraitSprite;
        if (sprite) instance.heroIcons[key] = sprite;
    }

    private static void HideFrozenShop(ShopUIController __instance)
    {
        var mod = instance;
        if (mod == null) return;
        mod.pendingAuction = null;
        mod.HideShopWarning();
        mod.nextAuctionCheck = Time.unscaledTime + .75f;
        mod.ClearAuctionMarks();
    }

    private void ClearAuctionMarks()
    {
        regularShopChecked = false;
        pityHoverBar = null;
        pityHint = null;
        frozenPanel = null;
        drawnAuctionOffers = null;
        auctionGlows.Clear();
        foreach (var mark in auctionMarks)
            if (mark) { mark.SetActive(false); UnityEngine.Object.Destroy(mark); }
        auctionMarks.Clear();
    }

    private static void RefreshFrozenShop(ShopUIController __instance)
    {
        var mod = instance;
        if (mod == null) return;
        try
        {
            if (!ShopReady(__instance)) return;
            mod.ClearAuctionMarks();
            if (__instance._shopReader.IsSuperShop) mod.DrawFrozenShop(__instance);
            else
            {
                mod.regularShopChecked = true;
                mod.DrawPity(__instance);
            }
        }
        catch (Exception error)
        {
            mod.ClearAuctionMarks();
            mod.regularShopChecked = true;
            mod.LoggerInstance.Warning($"Shop indicator unavailable: {error.Message}");
        }
    }

    // Runtime invocation boxes a populated Nullable<HeroChoice> as its underlying value.
    private static unsafe HeroChoice FrozenChoice(IntPtr list, IntPtr getter, int index)
    {
        IntPtr exception = IntPtr.Zero;
        void** args = stackalloc void*[1];
        args[0] = &index;
        var boxed = IL2CPP.il2cpp_runtime_invoke(getter, list, args, ref exception);
        Il2CppInterop.Runtime.Il2CppException.RaiseExceptionIfNecessary(exception);
        if (boxed == IntPtr.Zero) return null;
        var type = IL2CPP.il2cpp_object_get_class(boxed);
        if (type == Il2CppClassPointerStore<Il2CppSystem.Nullable<HeroChoice>>.NativeClassPtr)
        {
            var nullable = new Il2CppSystem.Nullable<HeroChoice>(boxed);
            return nullable.HasValue ? nullable.Value : null;
        }
        if (type != Il2CppClassPointerStore<HeroChoice>.NativeClassPtr)
            throw new InvalidOperationException("Unexpected boxed frozen hero type.");
        return new HeroChoice(boxed);
    }
    private void DrawFrozenShop(ShopUIController shop)
    {
        var reader = shop._shopReader;
        if (reader == null || !reader.IsSuperShop) return;
        var frozen = reader.Data.FrozenHeroesForSale;

        var keys = new HashSet<string>();
        var portraits = new List<Sprite>();
        if (frozen != null && frozen.Count > 0)
        {
            var getter = IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.il2cpp_object_get_class(frozen.Pointer), "get_Item", 1);
            if (getter == IntPtr.Zero) throw new MissingMethodException("Frozen hero list indexer");
            for (int i = 0; i < frozen.Count; i++)
            {
                var choice = FrozenChoice(frozen.Pointer, getter, i);
                if (choice == null) continue;
                string key = choice.HeroRef.Id.ToString();
                keys.Add(key);
                var config = choice.HeroEntry?.TryCast<HeroEntry>()?.VisualConfig;
                var icon = config?.SmallPortraitSprite;
                if (!icon) icon = config?.SquarePortraitSprite;
                if (!icon) icon = config?.PortraitSprite;
                if (!icon) heroIcons.TryGetValue(key, out icon);
                if (icon) portraits.Add(icon);
            }
        }
        LoggerInstance.Msg($"Auction freeze reminder: stored slots {frozen?.Count ?? 0}, snapshot {priorShop.Count}, resolved heroes {keys.Count}, portraits {portraits.Count}.");
        if (keys.Count == 0) return;

        var choices = shop._heroChoicesPanel;
        var board = shop._proceedButton.transform.parent;
        while (board.parent && !choices.transform.IsChildOf(board)) board = board.parent;
        if (portraits.Count > 0)
        {
            var root = Mark("Frozen shop heroes", board);
            frozenPanel = root;
            root.anchorMin = root.anchorMax = root.pivot = Vector2.one;
            root.pivot = new Vector2(1,0);
            root.anchoredPosition = new Vector2(0, 36);
            root.sizeDelta = new Vector2(30 + 56 * portraits.Count, 68);
            var face = root.gameObject.AddComponent<Image>();
            var skin = board.GetComponent<Image>();
            face.color = skin ? skin.color : new Color(.07f,.08f,.08f,.89f);
            if (skin) { face.sprite = skin.sprite; face.type = skin.type; face.material = skin.material; }
            face.raycastTarget = false;
            DrawFlake(root, new Vector2(9, -9), new Vector2(0,1));
            for (int i = 0; i < portraits.Count; i++)
            {
                var img = CreateRect("Frozen hero", root).AddComponent<Image>();
                img.sprite = portraits[i]; img.preserveAspect = true; img.raycastTarget = false;
                var r = img.rectTransform;
                r.anchorMin = r.anchorMax = new Vector2(0,.5f);
                r.anchoredPosition = new Vector2(49 + i * 56, 0);
                r.sizeDelta = new Vector2(52,52);
            }
        }
        foreach (var offer in choices._heroCardShopItemViews)
        {
            if (!offer || !offer.gameObject.activeSelf || !offer.HeroRef.HasValue() ||
                !keys.Contains(offer.HeroRef.Id.ToString())) continue;
            var card = offer._heroCardView;
            if (!card || !card._frontFrame || !card._rankImage) continue;
            AddAuctionGlow(card._frontFrame);
            var rank = card._rankImage.rectTransform;
            var marker = Mark("Frozen match", rank);
            marker.anchorMin = marker.anchorMax = new Vector2(0,.5f);
            float diameter = Mathf.Clamp(rank.rect.height * .8f, 24f, 40f);
            marker.anchoredPosition = new Vector2(-diameter * .55f,0);
            marker.localScale = Vector3.one * (diameter / 16f);
            DrawFlake(marker, Vector2.zero, new Vector2(.5f,.5f));
        }
        drawnAuctionOffers = AuctionOfferSignature(shop);
    }

    private void AddAuctionGlow(Image frame)
    {
        if (!frame || !frame.sprite) return;
        var source = frame.rectTransform;
        var root = Mark("Frozen match glow", source.parent);
        root.anchorMin = source.anchorMin;
        root.anchorMax = source.anchorMax;
        root.pivot = source.pivot;
        root.sizeDelta = source.sizeDelta;
        root.anchoredPosition3D = source.anchoredPosition3D;
        root.localScale = source.localScale;
        root.localRotation = source.localRotation;
        root.SetSiblingIndex(source.GetSiblingIndex());
        root.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        var halo = root.gameObject.AddComponent<CanvasGroup>();
        halo.blocksRaycasts = halo.interactable = false;
        var bounds = frame.GetPixelAdjustedRect();
        if (frame.preserveAspect)
        {
            float ratio = frame.sprite.rect.width / frame.sprite.rect.height;
            var size = new Vector2(Mathf.Min(bounds.width, bounds.height * ratio),
                Mathf.Min(bounds.height, bounds.width / ratio));
            bounds = new Rect(bounds.center - size * .5f, size);
        }
        float left = bounds.xMin - 4, right = bounds.xMax + 4, top = bounds.yMax + 3;
        float bottom = bounds.yMin - 5, shoulder = bottom + (right - left) * .5f;
        var points = new[] { new Vector2(left,top), new Vector2(right,top),
            new Vector2(right,shoulder), new Vector2(bounds.center.x,bottom), new Vector2(left,shoulder) };
        for (int i = 0; i < points.Length; i++)
        {
            var start = points[i];
            var end = points[(i + 1) % points.Length];
            GoldStroke(root, start, end, 10, new Color(1,.55f,.05f,.18f));
            GoldStroke(root, start, end, 5, new Color(1,.68f,.09f,.55f));
            GoldStroke(root, start, end, 2, new Color(1,.88f,.4f,1));
        }
        var spark = GoldStroke(root, points[0], points[0] + Vector2.right * 20, 3, Color.white);
        auctionGlows.Add((root, halo, spark, points));
    }

    private static RectTransform GoldStroke(RectTransform root, Vector2 start, Vector2 end, float width, Color color)
    {
        var image = CreateRect("Gold edge", root).AddComponent<Image>();
        image.raycastTarget = image.maskable = false;
        image.color = color;
        var rect = image.rectTransform;
        rect.anchorMin = rect.anchorMax = root.pivot;
        rect.anchoredPosition = (start + end) * .5f;
        var delta = end - start;
        rect.sizeDelta = new Vector2(delta.magnitude + 1, width);
        rect.localRotation = Quaternion.Euler(0,0,Mathf.Atan2(delta.y,delta.x) * Mathf.Rad2Deg);
        return rect;
    }

    private void AnimateAuctionGlow()
    {
        float time = UnityEngine.Time.unscaledTime;
        foreach (var glow in auctionGlows)
        {
            if (!glow.Root || !glow.Spark) continue;
            glow.Halo.alpha = .72f + .28f * Mathf.Sin(time * 4);
            float phase = Mathf.Repeat(time * 1.8f, glow.Points.Length);
            int edge = (int)phase;
            var a = glow.Points[edge];
            var b = glow.Points[(edge + 1) % glow.Points.Length];
            float inset = Mathf.Min(.5f, 10 / Mathf.Max(1,(b-a).magnitude));
            glow.Spark.anchoredPosition = Vector2.Lerp(a, b, Mathf.Lerp(inset, 1-inset, phase-edge));
            glow.Spark.localRotation = Quaternion.Euler(0,0,Mathf.Atan2(b.y-a.y,b.x-a.x) * Mathf.Rad2Deg);
        }
    }
    private RectTransform Mark(string name, Transform parent)
    {
        var obj = CreateRect(name, parent);
        auctionMarks.Add(obj);
        return obj.GetComponent<RectTransform>();
    }

    private static void DrawFlake(Transform parent, Vector2 position, Vector2 anchor)
    {
        var rect = CreateRect("Snowflake", parent).GetComponent<RectTransform>();
        rect.anchorMin = rect.anchorMax = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = new Vector2(16,16);
        for (int i = 0; i < 6; i++)
        {
            float angle = i * Mathf.PI / 3;
            var arm = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
            var side = new Vector2(-arm.y,arm.x);
            IconStroke(rect, Vector2.zero, 7 * arm, 1.25f);
            IconStroke(rect, 4 * arm, 6 * arm + 2 * side, 1.1f);
            IconStroke(rect, 4 * arm, 6 * arm - 2 * side, 1.1f);
        }
    }
}
