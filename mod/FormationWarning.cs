using Il2CppEmber.Simulation.Core.State.Effects.Conditions;
using ClassRef = Il2Cppgg.leyline.balancing.Data.BalancingRef<Il2CppEmber.Balancing.Sheets.Characters.Classes.IHeroClassEntry>;
using System;
using System.Collections.Generic;
using Il2CppEmber.Scopes.Battle.Board.Controllers;
using Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.Utilities.Tooltips;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using Il2CppEmber.Balancing.Sheets.Abilities.PassiveAbilities;
using Il2CppEmber.Balancing.Sheets.RankModifiers;
using Il2CppEmber.Simulation.Core.Utilities;
using Il2CppEmber.Balancing.SimulationBridge.Effects;
using Il2CppEmber.Simulation.Core.State.Effects.PlacementFeedbacks;
using Il2CppEmber.Scopes.Battle.UI;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.SimulationBridge.Effects.Actions;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using Object = UnityEngine.Object;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private BattleUIController placementHud;
    private Il2CppEmber.Scopes.GameRun.UI.BattleSpeed.BattleSpeedController placementSpeed;
    private BoardController formationBoard;
    private RectTransform formationSign;
    private GameRunTooltipController formationTooltips;
    private TooltipView formationProbe;
    private readonly List<RectTransform> formationTargets = new();
    private readonly List<(RectTransform Shaft, RectTransform Left, RectTransform Right)> formationLines = new();
    private IsEffectTargetInBackRowCondition backRowCheck;
    private IsEffectTargetInFrontRowCondition frontRowCheck;
    private bool InPlacementEdgeRows(Vector2Int cell, int rearwardSteps)
    {
        var board = formationBoard._boardDataReader;
        if (!board.IsInPlayableRange(cell)) return false;
        var rearward = HexGridUtils.IsCellBehind(Vector2Int.up, Vector2Int.zero) ? Vector2Int.up : Vector2Int.down;
        var beyond = cell + rearward * rearwardSteps;
        return !board.IsInBounds(beyond) || !board.IsInPlayableRange(beyond);
    }
    private bool InFrontPlacementRow(Vector2Int cell)
    {
        var board = formationBoard._boardDataReader;
        if (!board.IsInPlayableRange(cell)) return false;
        // The front edge borders the enemy half. The rear edge borders the outside of the board.
        foreach (var step in FrontRowDirections)
        {
            var neighbor = cell + step;
            if (board.IsInBounds(neighbor) && !board.IsInPlayableRange(neighbor)) return true;
        }
        return false;
    }

    private readonly Dictionary<HeroId, string> criticalDefenseReadings = new();

    private bool CriticalDefensesFails(HeroId id, Vector2Int cell)
    {
        bool met = InFrontPlacementRow(cell);
        string reading = $"placed {cell}, front row {met}";
        if (!criticalDefenseReadings.TryGetValue(id, out var previous) || previous != reading)
        {
            LoggerInstance.Msg($"Critical Defenses on {id}: {reading}.");
            criticalDefenseReadings[id] = reading;
        }
        return !met;
    }
    private readonly Dictionary<HeroId, Sprite> placementCriticalIcons = new();

    // Use the same rank-key range as the shop tables. Placement can expose incomplete HeroData.
    private const int MaxFormationRankKey = 8;

    private bool CollectCriticalDefenses(HeroId id, HeroData hero, Vector2Int cell, BottomHeroView slot)
    {
        if (hero.AppliedRankModifiers is null) return CollectKnownCriticalDefenses(id, cell, slot);
        placementCriticalIcons.Remove(id);
        foreach (var entry in PlacementModifiers(hero))
        {
            var title = (entry.Title ?? "").Replace(" ", "").Replace("_", "");
            if (!title.Contains("CriticalDefenses", StringComparison.OrdinalIgnoreCase))
            {
                var named = entry.TryCast<Il2Cppgg.leyline.balancing.Data.INamedBalancingEntry>();
                if (named is null || !string.Equals(Il2CppEmber.Balancing.Extensions.BalancingLocalizationExtensions.GetLocalizedName(named),
                    "Critical Defenses", StringComparison.OrdinalIgnoreCase)) continue;
            }
            placementCriticalIcons[id] = entry.Icon;
            break;
        }
        return CollectKnownCriticalDefenses(id, cell, slot);
    }

    private bool CollectKnownCriticalDefenses(HeroId id, Vector2Int cell, BottomHeroView slot)
    {
        if (!placementCriticalIcons.TryGetValue(id, out var sprite) || !sprite ||
            !CriticalDefensesFails(id, cell)) return false;
        if (!slot) return true;
        AddAbilityWarning(slot,sprite);
        return true;
    }

    private void AddAbilityWarning(BottomHeroView slot, Sprite sprite)
    {
        if (!slot || slot.IsReserveSlot || slot.IsEmpty) return;
        Image target=slot._heroIcon;
        if (sprite)
            foreach (var image in slot.GetComponentsInChildren<Image>())
                if (image && image.isActiveAndEnabled && (image.sprite==sprite || image.overrideSprite==sprite))
                {
                    target=image;
                    break;
                }
        if (!target) return;
        var rect=target.rectTransform;
        if (formationAbilityIcons.Add(rect.GetInstanceID())) formationTargets.Add(rect);
        if (slot._heroIcon) abilityPortraits[rect.GetInstanceID()]=slot._heroIcon.rectTransform;
    }
    private readonly Dictionary<int,RectTransform> abilityPortraits=new();
    private bool hasCriticalDefensesWarning;
    private string lastCriticalSummary;

    private static readonly Vector2Int[] FrontRowDirections = { Vector2Int.up, Vector2Int.down };

    private static IEnumerable<RankModifierEntry> PlacementModifiers(HeroData hero)
    {
        if (hero.AppliedRankModifiers is not { } modifiers) yield break;
        for (int rank = 0; rank <= MaxFormationRankKey; rank++)
        {
            if (!modifiers.ContainsKey(rank)) continue;
            var reference = modifiers[rank];
            if (reference is null) continue;
            var entry = Il2CppEmber.Balancing.BalancingExtensions.ToEntry(reference)?.TryCast<RankModifierEntry>();
            if (entry is not null) yield return entry;
        }
    }

    // HUD slots are pooled. Even a visible icon can retain the previous occupant's
    // tooltip, so use the current loadout for rules and the HUD only to aim arrows.
    private static IEnumerable<(PassiveAbilityEntry Passive, RankModifierEntry Modifier)> PlacementAbilities(HeroData hero)
    {
        if (hero._passiveAbilities is { } passives)
            for (int i = 0; i < passives.Count; i++)
            {
                var reference = passives[i];
                if (reference is null) continue;
                var entry = Il2CppEmber.Balancing.BalancingExtensions.ToEntry(reference)?.TryCast<PassiveAbilityEntry>();
                if (entry is not null) yield return (entry, null);
            }
        foreach (var entry in PlacementModifiers(hero)) yield return (null, entry);
    }

    private readonly Dictionary<(int Board, HeroId Hero), Vector2Int> placedCells = new();

    private static void FormationHeroPlaced(BoardController __instance,
        Il2CppEmber.Scopes.Battle.Board.Notifications.HeroPlacedNotification __0)
    {
        if (instance == null) return;
        instance.placedCells[(__instance.GetInstanceID(), __0.HeroId)] = __0.Position;
        instance.formationHash = null;
    }

    private float nextFormationCheck;
    private int? formationHash;
    private float nextFormationRefresh;
    private bool readingFormationCheck, failedFormationCheck;
    private static readonly Color warningRed = new Color(1,.19f,.16f);

    private static void ReadItemCheck(TooltipView __instance, ConditionalBonusData __0)
    {
        var mod = instance;
        if (mod != null && mod.readingFormationCheck && mod.formationProbe == __instance)
            mod.failedFormationCheck |= !__0.IsConditionMet;
    }

    private static RectTransform WarningStroke(Transform parent)
    {
        var image = CreateRect("Formation warning line", parent).AddComponent<Image>();
        image.raycastTarget = false;
        image.color = warningRed;
        return image.rectTransform;
    }

    private static void PlaceStroke(RectTransform line, Vector2 from, Vector2 to, float width)
    {
        Vector2 delta = to - from;
        line.localPosition = (from + to) * .5f;
        line.sizeDelta = new Vector2(delta.magnitude, width);
        line.localRotation = Quaternion.Euler(0,0,Mathf.Atan2(delta.y,delta.x)*Mathf.Rad2Deg);
    }

    private static RectTransform WarningTriangle(RectTransform parent)
    {
        var icon = CreateRect("Warning icon", parent).GetComponent<RectTransform>();
        icon.anchorMin = icon.anchorMax = new Vector2(0,.5f);
        icon.anchoredPosition = new Vector2(39,0);
        var a = new Vector2(-15,-12);
        var b = new Vector2(15,-12);
        var c = new Vector2(0,15);
        PlaceStroke(WarningStroke(icon),a,b,3.5f);
        PlaceStroke(WarningStroke(icon),b,c,3.5f);
        PlaceStroke(WarningStroke(icon),c,a,3.5f);
        PlaceStroke(WarningStroke(icon),new Vector2(0,7), new Vector2(0,-3),3);
        PlaceStroke(WarningStroke(icon),new Vector2(-1.5f,-7),new Vector2(1.5f,-7),3);
        return icon;
    }

    private RectTransform formationIcon;
    private RectTransform formationArrowLayer;
    private string lastArrowLayout;
    private readonly HashSet<int> formationAbilityIcons = new();
    private bool fragmentFxAttached;
    private float nextFragmentLookup;

    private void AttachFragmentWarning()
    {
        if (fragmentFxAttached || Time.unscaledTime < nextFragmentLookup) return;
        nextFragmentLookup = Time.unscaledTime + 2;
        var fragment = Object.FindObjectOfType<Il2CppEmber.Scopes.GameRun.Shop.UI.Views.KeyFragmentButtonView>(true);
        fragmentFxAttached = AttachWarningPulse(fragment, formationSign);
    }

    private static bool AttachWarningPulse(Il2CppEmber.Scopes.GameRun.Shop.UI.Views.KeyFragmentButtonView fragment,
        RectTransform host)
    {
        if (!fragment || !fragment.PayButton || fragment.BigVfx == null) return false;
        bool attached = false;
        var sourceButton = fragment.PayButton.GetComponent<RectTransform>();
        foreach (var source in fragment.BigVfx)
        {
            if (!source || source == fragment.gameObject || fragment.PayButton.transform.IsChildOf(source.transform)) continue;
            // Stretch-anchored fragment graphics need the button-sized parent they had in the shop.
            var clone = Object.Instantiate(source, host, false);
            var rect = clone.GetComponent<RectTransform>();
            var original = source.GetComponent<RectTransform>();
            if (rect && original && sourceButton.rect.width > 0 && sourceButton.rect.height > 0)
            {
                var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
                original.GetWorldCorners(corners);
                var lower = sourceButton.InverseTransformPoint(corners[0]);
                var upper = sourceButton.InverseTransformPoint(corners[2]);
                rect.anchorMin = new Vector2((lower.x-sourceButton.rect.xMin)/sourceButton.rect.width,
                    (lower.y-sourceButton.rect.yMin)/sourceButton.rect.height);
                rect.anchorMax = new Vector2((upper.x-sourceButton.rect.xMin)/sourceButton.rect.width,
                    (upper.y-sourceButton.rect.yMin)/sourceButton.rect.height);
                rect.localScale = Vector3.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
            }
            else
            {
                var offset = sourceButton.InverseTransformPoint(source.transform.position);
                clone.transform.position = host.TransformPoint(host.rect.center + (Vector2)offset - sourceButton.rect.center);
            }
            clone.transform.SetAsFirstSibling();
            foreach (var graphic in clone.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
            var fade = clone.GetComponent<CanvasGroup>() ?? clone.AddComponent<CanvasGroup>();
            fade.alpha *= .25f;
            fade.blocksRaycasts = false;
            foreach (var particles in clone.GetComponentsInChildren<ParticleSystem>(true))
            {
                var emission = particles.emission;
                emission.rateOverTimeMultiplier *= .35f;
                emission.rateOverDistanceMultiplier *= .35f;
            }
            clone.SetActive(true);
            attached = true;
        }
        return attached;
    }

    private string lastSealReading;
    private bool SealNeedsTransfer(HeroData holder)
    {


        var classes = holder.Classes;
        var reader = formationTooltips.Context?.BattleContextReader;
        if (classes == null || reader == null) return false;
        int count = classes.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<ClassRef>>().Count;
        int limit = formationBoard._runSessionService._difficultyService._singleton.ChallengeWinsPerClass;
        bool matched = false;
        bool canProgress = false;
        string reading = holder.HeroRef.Id.ToString();
        for (int i = 0; i < count; i++)
        {
            var classRef = classes[i];
            if (classRef is null) continue;
            var entry = Il2CppEmber.Balancing.BalancingExtensions.ToEntry(classRef)
                .Cast<Il2CppEmber.Balancing.Sheets.Characters.Classes.HeroClassEntry>();
            string key = SealChargeKey(entry.Title) ?? SealChargeKey(entry.TagName);
            reading += $" {entry.Title}/{entry.TagName}";
            if (key == null) continue;
            matched = true;
            int charges = reader.GetGlobalCustomData(key).AsInt;
            reading += $" {charges}/{limit}";
            canProgress |= charges < limit;
        }
        if (reading != lastSealReading)
        {
            LoggerInstance.Msg($"Rift Seal holder and quest counts: {reading}");
            lastSealReading = reading;
        }
        return matched && !canProgress;
    }

    private static string SealChargeKey(string className)
    {
        return className?.Trim().ToLowerInvariant() switch
        {
            "tank" or "vanguard" => Il2CppEmber.Balancing.Utilities.CustomDataConstants.RiftAnchorTankVanguardCount,
            "assassin" or "duelist" or "warrior" => Il2CppEmber.Balancing.Utilities.CustomDataConstants.RiftAnchorAssassinDuelistWarriorCount,
            "mage" or "mystic" => Il2CppEmber.Balancing.Utilities.CustomDataConstants.RiftAnchorMageMysticCount,
            _ => null
        };
    }

    private readonly Dictionary<int, HeroId> equipmentBarOwners = new();

    private static void EquipmentBarBound(Il2CppEmber.Scopes.Battle.UI.Hud.HealthBarView __instance, HeroId __0)
    {
        if (instance != null) instance.equipmentBarOwners[__instance.GetInstanceID()] = __0;
    }

    private static void EquipmentBarDestroyed(Il2CppEmber.Scopes.Battle.UI.Hud.HealthBarView __instance)
    {
        instance?.equipmentBarOwners.Remove(__instance.GetInstanceID());
    }

    private bool SealSlotNeedsTransfer(HeroData holder)
    {
        try
        {
            return SealNeedsTransfer(holder);
        }
        catch (Exception error)
        {
            var detail = error.ToString();
            if (detail != lastSealError) LoggerInstance.Warning($"Rift Seal eligibility check failed: {detail}");
            lastSealError = detail;
        }
        return false;
    }

    private string lastSealError;

    private bool IsFormationSeal(ItemEntry entry)
    {
        if (formationBoard._anchorItemRef is not null && entry.Id.Equals(formationBoard._anchorItemRef.Id)) return true;
        string name = (entry.Title ?? "").Replace(" ", "").Replace("_", "");
        return name.Equals("RiftSeal", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("RiftAnchor", StringComparison.OrdinalIgnoreCase);
    }

    private readonly List<CanvasGroup> formationPulses = new();

    private void ClearFormationPulses()
    {
        foreach (var pulse in formationPulses)
            if (pulse) { pulse.gameObject.SetActive(false); Object.Destroy(pulse.gameObject); }
        formationPulses.Clear();
    }

    private void BuildFormationPulses()
    {
        ClearFormationPulses();
        foreach (var target in formationTargets)
        {
            var root = CreateRect("Formation pulse",target).GetComponent<RectTransform>();
            Stretch(root);
            var group = root.gameObject.AddComponent<CanvasGroup>();
            group.blocksRaycasts = false;
            formationPulses.Add(group);
            var size = target.rect.size * .5f + Vector2.one * 2;
            var a = new Vector2(-size.x,-size.y);
            var b = new Vector2(size.x,-size.y);
            PlaceStroke(WarningStroke(root),a,b,1.6f);
            PlaceStroke(WarningStroke(root),b,-a,1.6f);
            PlaceStroke(WarningStroke(root),-a,-b,1.6f);
            PlaceStroke(WarningStroke(root),-b,a,1.6f);
        }
    }

    private void CheckFormation()
    {
        if (!formationBoard) formationBoard = Object.FindObjectOfType<BoardController>();
        if (!formationBoard) { ClearFormationPulses(); if (formationArrowLayer) formationArrowLayer.gameObject.SetActive(false); return; }
        var button = formationBoard._startBattleButton;
        if (playing || !button || !button.isActiveAndEnabled ||
            formationBoard._runSessionDataReader.BattleFlowState.CurrentValue != Il2CppEmber.Scopes.GameRun.RunSession.Data.BattleFlowState.Placement)
        {
            ClearFormationPulses();
            if (formationSign) formationSign.gameObject.SetActive(false);
            if (formationArrowLayer) formationArrowLayer.gameObject.SetActive(false);
            lastArrowLayout = null;
            placedCells.Clear();
            criticalDefenseReadings.Clear();
            placementCriticalIcons.Clear();
            formationHash = null;
            return;
        }
        if (!formationSign)
        {
            fragmentFxAttached = false;
            if (formationArrowLayer) Object.Destroy(formationArrowLayer.gameObject);
            var layer = CreateRect("Formation warning arrows", null);
            var overlay = layer.AddComponent<Canvas>();
            overlay.renderMode = RenderMode.ScreenSpaceOverlay;
            overlay.sortingOrder = short.MaxValue;
            formationArrowLayer = layer.GetComponent<RectTransform>();
            formationLines.Clear();
            formationHash = null;
            formationSign = CreateRect("Formation warning", button.transform).GetComponent<RectTransform>();
            Stretch(formationSign);
            formationIcon = WarningTriangle(formationSign);
        }
        if (!formationTooltips) formationTooltips = Object.FindObjectOfType<GameRunTooltipController>(true);
        if (!formationTooltips) return;
        bool refresh = formationHash == null || Time.unscaledTime >= nextFormationRefresh;
        if (refresh)
        {
            nextFormationRefresh = Time.unscaledTime + 1f;
            foreach (var slot in Object.FindObjectsOfType<BottomHeroView>())
            {
                if (!slot.isActiveAndEnabled || slot.IsEmpty || slot.IsReserveSlot) continue;
                int key = slot.GetInstanceID();
                // A placement screen can reuse an occupied HUD slot without calling SetHero.
                // IL2CPP can throw while wrapping an unset nullable during the UI transition.
                try
                {
                    var owner = slot.HeroId;
                    if (owner is not null && owner.HasValue) partyBindings[key] = (slot, owner.Value);
                }
                catch (NullReferenceException) { continue; }
            }
        }
        var heroes = new List<(BottomHeroView Slot, Vector2Int Cell, HeroData Holder, HeroId Id)>();

        var hash = new HashCode();
        var fieldHeroes = new List<(HeroId Id, HeroData Data, Vector2Int Cell)>();
        var candidates = new List<(Il2CppEmber.Scopes.GameRun.UI.Slots.PlaceholderSlotView Slot, RectTransform Target, bool Seal)>();
        if (!combatHud) combatHud = Object.FindObjectOfType<BattleUIController>();
        placementHud = combatHud;
        if (!placementSpeed) placementSpeed = Object.FindObjectOfType<Il2CppEmber.Scopes.GameRun.UI.BattleSpeed.BattleSpeedController>(true);
        foreach (var pair in partyBindings.Values)
        {
            var slot = pair.Slot;
            if (!slot || !slot.isActiveAndEnabled || slot.IsReserveSlot || slot.IsEmpty ||
                slot._gameRegistryReader == null || !slot._gameRegistryReader.TryGetHeroData(pair.Id,out var data) || data == null) continue;
            var holder = data.TryCast<HeroData>();
            if (holder is null) continue;
            if (slot._gameRegistryReader.IsHeroInReserve(pair.Id)) continue;
            if (!placedCells.TryGetValue((formationBoard.GetInstanceID(), pair.Id), out var cell))
                cell = holder.CellPosition;
            if (!formationBoard._boardDataReader.IsInBounds(cell)) continue;
            heroes.Add((slot,cell,holder,pair.Id));

            hash.Add(pair.Id.GetHashCode()); hash.Add(cell); hash.Add(slot.GetInstanceID());
            foreach (var ability in slot._abilitiesView._abilities)
                if (ability && ability._abilityIcon && ability._abilityIcon.sprite) hash.Add(ability._abilityIcon.sprite.GetInstanceID());
        }
        // Placement bars can be pre-spawned before their simulation entity IDs are registered.
        // The visible field slots already own the same item tooltip the player can inspect.
        if (combatHud && combatHud._healthBarsParentTransform)
        foreach (var fieldBar in combatHud._healthBarsParentTransform.GetComponentsInChildren<Il2CppEmber.Scopes.Battle.UI.Hud.HealthBarView>())
        {
            if (!equipmentBarOwners.TryGetValue(fieldBar.GetInstanceID(), out var owner)) continue;
            var registry = combatHud._gameRegistryReader;
            if (registry == null || !registry.TryGetHeroData(owner, out var ownerData) || ownerData == null ||
                registry.IsHeroInReserve(owner)) continue;
            var fieldHero = ownerData.TryCast<HeroData>();
            if (fieldHero is not null)
            {
                if (!placedCells.TryGetValue((formationBoard.GetInstanceID(), owner), out var fieldCell))
                    fieldCell = fieldHero.CellPosition;
                if (formationBoard._boardDataReader.IsInBounds(fieldCell))
                {
                    fieldHeroes.Add((owner, fieldHero, fieldCell));
                    hash.Add(owner.Guid.GetHashCode());
                    hash.Add(fieldCell);
                }
            }
            var slots = fieldBar._itemSlotViews;
            if (slots == null) continue;
            foreach (var fieldSlot in slots)
            {
                if (!fieldSlot || !fieldSlot._activeSlotParent || !fieldSlot._activeSlotImage || !fieldSlot._activeSlotParent.activeInHierarchy) continue;
                var source = fieldSlot._itemTooltipSource;
                var entry = source?._itemEntry?.TryCast<ItemEntry>();
                if (entry == null) continue;
                bool seal = IsFormationSeal(entry);
                if (seal ? !warnSeal.Value : !warnItems.Value) continue;
                if (seal)
                {
                    if (!SealSlotNeedsTransfer(ownerData.Cast<HeroData>())) continue;
                }
                else
                {
                    string title = (entry.Title ?? "").Replace(" ", "").Replace("'", "").Replace("’", "").Replace("_", "");
                    bool positional = title.Contains("WizardsFocus",StringComparison.OrdinalIgnoreCase) ||
                        title.Contains("DeadeyeHood",StringComparison.OrdinalIgnoreCase) ||
                        title.Contains("SentinelsPlate",StringComparison.OrdinalIgnoreCase) ||
                        title.Contains("LoneWolfsBow",StringComparison.OrdinalIgnoreCase) ||
                        title.Contains("SquiresHelm",StringComparison.OrdinalIgnoreCase) ||
                        title.Contains("SquiresSword",StringComparison.OrdinalIgnoreCase);
                    if (!positional)
                    {
                        foreach (var effect in entry.GetAllEffects())
                            if (effect?.TryCast<ModularEffectWithPlacementFeedback>()?.PlacementFeedback != null) positional = true;
                    }
                    if (!positional || (entry.HasQuestEffect && !source._effectsReader.IsQuestEffectCompleted(fieldSlot.ItemId.Value))) continue;
                }
                var target = fieldSlot._activeSlotImage.rectTransform;
                hash.Add(target.GetInstanceID()); hash.Add(entry.Pointer); hash.Add(seal);
                candidates.Add((fieldSlot,target,seal));
            }
        }
        var rewind = RewindTarget();
        hash.Add(rewind ? rewind.GetInstanceID() : 0);
        int signature = hash.ToHashCode();
        if (refresh || formationHash != signature)
        {
            if (!formationTooltips) formationTooltips = Object.FindObjectOfType<GameRunTooltipController>(true);
            if (!formationTooltips || !formationTooltips._tooltipView) return;
            if (!formationProbe)
            {
                formationProbe = Object.Instantiate(formationTooltips._tooltipView,formationBoard.transform);
                formationProbe.gameObject.SetActive(false);
            }
            var previousTargets = formationTargets.ToArray();
            formationTargets.Clear();
            hasCriticalDefensesWarning = false;
            formationAbilityIcons.Clear();
            abilityPortraits.Clear();
            var abilityReasons = new List<string>();
            if (warnAbilities.Value)
            {
                foreach (var hero in heroes)
                {
                    if (hero.Holder.AppliedRankModifiers is null)
                        hasCriticalDefensesWarning |= CollectKnownCriticalDefenses(hero.Id, hero.Cell, hero.Slot);
                    else placementCriticalIcons.Remove(hero.Id);
                    int adjacent = 0;
                    bool allyBehind = false;
                    bool allyInFront = false;
                    foreach (var other in heroes)
                    {
                        if (other.Slot == hero.Slot || HexGridUtils.Distance(other.Cell,hero.Cell) != 1) continue;
                        adjacent++;
                        allyBehind |= HexGridUtils.IsCellBehind(other.Cell,hero.Cell);
                        allyInFront |= HexGridUtils.IsCellInFront(other.Cell,hero.Cell);
                    }
                    foreach (var (passive, modifier) in PlacementAbilities(hero.Holder))
                    {
                        bool isLover = passive?.Title?.Contains("Lover", StringComparison.OrdinalIgnoreCase) == true;
                        bool needsBehind = false;
                        bool needsInFront = false;
                        bool needsOneNeighbor = modifier?.Title?.Replace(" ","").Contains("ScalingAttack",StringComparison.OrdinalIgnoreCase) == true;
                        string name = (modifier?.Title ?? "").Replace(" ", "").Replace("_", "");
                        bool fromShadows = name.Contains("FromTheShadows", StringComparison.OrdinalIgnoreCase);
                        bool backRow =
                            name.Contains("RearSupport", StringComparison.OrdinalIgnoreCase);
                        bool criticalDefenses = name.Contains("CriticalDefenses", StringComparison.OrdinalIgnoreCase);
                        bool frontRow = name.Contains("MageArmor", StringComparison.OrdinalIgnoreCase);
                        bool aloneAtBack = name.Contains("Hermit", StringComparison.OrdinalIgnoreCase);
                        if (!aloneAtBack && !fromShadows && !criticalDefenses && modifier != null)
                        {
                            var named = modifier.TryCast<Il2Cppgg.leyline.balancing.Data.INamedBalancingEntry>();
                            if (named != null)
                            {
                                var displayName = Il2CppEmber.Balancing.Extensions.BalancingLocalizationExtensions.GetLocalizedName(named);
                                fromShadows = string.Equals(displayName, "From the Shadows", StringComparison.OrdinalIgnoreCase);
                                aloneAtBack = string.Equals(displayName, "Hermit", StringComparison.OrdinalIgnoreCase);
                                criticalDefenses = string.Equals(displayName, "Critical Defenses", StringComparison.OrdinalIgnoreCase);
                            }
                        }
                        var effects = passive?.GetAllEffects() ?? modifier?.GetAllEffects();
                        if (effects != null)
                        {
                            foreach (var effect in effects)
                            {
                                var feedback = effect?.TryCast<ModularEffectWithPlacementFeedback>()?.PlacementFeedback;
                                if (feedback == null) continue;
                                backRow |= feedback.TryCast<IsInBackRow>() != null;
                                frontRow |= feedback.TryCast<IsInFrontRow>() != null;
                                aloneAtBack |= feedback.TryCast<OnlyHeroBackTwoRows>() != null;
                                needsOneNeighbor |= feedback.TryCast<AdjacentToExactlyOne>() != null;
                                needsInFront |= feedback.TryCast<ExactlyOneAllyInFront>() != null ||
                                    feedback.TryCast<ExactlyOneAllyInFrontAndSelf>() != null;
                                needsBehind |= feedback.TryCast<ExactlyOneAllyBehind>() != null ||
                                    feedback.TryCast<ExactlyOneAllyBehindAndSelf>() != null ||
                                    feedback.TryCast<ExactlyOneAllyBehindSelfOnly>() != null;
                            }
                        }
                        if (isLover && !needsBehind && !needsInFront)
                        {
                            var wearer = hero.Holder.HeroEntry.Cast<Il2CppEmber.Balancing.Sheets.Characters.Heroes.HeroEntry>();
                            needsInFront = string.Equals(wearer.Title, "Sal", StringComparison.OrdinalIgnoreCase);
                            needsBehind = !needsInFront;
                        }
                        bool failedRow = aloneAtBack && (!InPlacementEdgeRows(hero.Cell, 2) ||
                            heroes.Exists(other => other.Slot != hero.Slot && InPlacementEdgeRows(other.Cell, 2)));
                        if (fromShadows) failedRow |= !InPlacementEdgeRows(hero.Cell, 1);
                        if (criticalDefenses)
                        {
                            placementCriticalIcons[hero.Id] = modifier.Icon;
                            failedRow |= CriticalDefensesFails(hero.Id, hero.Cell);
                            hasCriticalDefensesWarning |= failedRow;
                        }
                        if (((backRow && !fromShadows) || (frontRow && !criticalDefenses)) && formationTooltips.Context?.BattleContextReader is { } reader)
                        {
                            var owner = hero.Holder.EntityId;
                            if (backRow && !fromShadows)
                                failedRow |= !(backRowCheck ??= new()).IsTargetConditionMet(default, reader, null, owner);
                            if (frontRow && !criticalDefenses)
                                failedRow |= !(frontRowCheck ??= new()).IsTargetConditionMet(default, reader, null, owner);
                        }
                        if (failedRow || (needsInFront && !allyInFront) || (needsBehind && !allyBehind) || (needsOneNeighbor && adjacent != 1))
                        {
                            abilityReasons.Add($"{hero.Id}: {modifier?.Title ?? passive?.Title} at {hero.Cell}");
                            AddAbilityWarning(hero.Slot, passive?.Icon ?? modifier?.Icon);
                        }
                    }
                }
                foreach (var field in fieldHeroes)
                {
                    if (heroes.Exists(h => h.Id.Guid.Equals(field.Id.Guid))) continue;
                    BottomHeroView bound = null;
                    foreach (var binding in partyBindings.Values)
                    {
                        var slot = binding.Slot;
                        if (slot && slot.isActiveAndEnabled && !slot.IsReserveSlot && binding.Id.Guid.Equals(field.Id.Guid))
                        {
                            bound = slot;
                            break;
                        }
                    }
                    hasCriticalDefensesWarning |= CollectCriticalDefenses(field.Id, field.Data, field.Cell, bound);
                }
            }
            if (rewind) formationTargets.Add(rewind);
            foreach (var candidate in candidates)
            {
                if (candidate.Seal) { formationTargets.Add(candidate.Target); continue; }
                var source = candidate.Slot._itemTooltipSource;
                formationProbe.Clear();
                source.Context = formationTooltips.Context;
                failedFormationCheck = false;
                readingFormationCheck = true;
                try { source.PopulateView(formationProbe, formationTooltips._tooltipConfig, formationTooltips._keywordParser); }
                finally { readingFormationCheck = false; }
                if (failedFormationCheck) formationTargets.Add(candidate.Target);
            }
            if (formationHash == null || !System.Linq.Enumerable.SequenceEqual(previousTargets, formationTargets))
                BuildFormationPulses();
            var summary = $"party={heroes.Count}, field={fieldHeroes.Count}, known={placementCriticalIcons.Count}, critical warning={hasCriticalDefensesWarning}, ability targets={formationAbilityIcons.Count}";
            if (abilityReasons.Count > 0) summary += $", rules={string.Join(", ", abilityReasons)}";
            if (summary != lastCriticalSummary)
            {
                LoggerInstance.Msg($"Formation warning state: {summary}");
                lastCriticalSummary = summary;
            }
            formationHash = signature;
        }
        formationSign.gameObject.SetActive(hasCriticalDefensesWarning || formationTargets.Count > 0);
        if (formationTargets.Count == 0) { formationArrowLayer.gameObject.SetActive(false); lastArrowLayout = null; return; }
        AttachFragmentWarning();
        var canvas = button.GetComponentInParent<Canvas>().rootCanvas;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        bool hover = Mouse.current != null && RectTransformUtility.RectangleContainsScreenPoint(
            button.GetComponent<RectTransform>(), Mouse.current.position.ReadValue(),camera);
        formationArrowLayer.gameObject.SetActive(hover);
        if (!hover) { lastArrowLayout = null; return; }
        var start = RectTransformUtility.WorldToScreenPoint(camera, formationIcon.TransformPoint(formationIcon.rect.center));
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(formationArrowLayer, start, null, out var origin)) return;
        float scale = canvas.scaleFactor;
        var layout = new System.Text.StringBuilder();
        for (int i=0; i<Math.Max(formationTargets.Count,formationLines.Count); i++)
        {
            if (i == formationLines.Count) formationLines.Add((WarningStroke(formationArrowLayer), WarningStroke(formationArrowLayer), WarningStroke(formationArrowLayer)));
            var line = formationLines[i];
            var target=i<formationTargets.Count ? formationTargets[i] : null;
            bool abilityTarget=target && formationAbilityIcons.Contains(target.GetInstanceID());
            if (abilityTarget && !target.gameObject.activeInHierarchy)
                abilityPortraits.TryGetValue(target.GetInstanceID(),out target);
            bool show = hover && target && target.gameObject.activeInHierarchy;
            line.Shaft.gameObject.SetActive(show);
            line.Left.gameObject.SetActive(show);
            line.Right.gameObject.SetActive(show);
            if (show)
            {
                var targetCanvas = target.GetComponentInParent<Canvas>().rootCanvas;
                var targetCamera = targetCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : targetCanvas.worldCamera;
                var screen = RectTransformUtility.WorldToScreenPoint(targetCamera, target.TransformPoint(target.rect.center));
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(formationArrowLayer, screen, null, out var end)) continue;
                var direction = (end - origin).normalized;
                var tip = end - direction * (8 * scale);
                var wing = new Vector2(-direction.y, direction.x) * (5 * scale);
                var tail = tip - direction * (11 * scale);
                PlaceStroke(line.Shaft, origin + direction * (17 * scale), tip, 2.5f * scale);
                PlaceStroke(line.Left, tail + wing, tip, 3 * scale);
                PlaceStroke(line.Right, tail - wing, tip, 3 * scale);
                layout.Append(abilityTarget ? " ability@" : " item@");
                layout.Append(Vector2Int.RoundToInt(screen));
            }
        }
        string endpoints = layout.ToString();
        if (lastArrowLayout != endpoints)
        {
            LoggerInstance.Msg($"Formation arrows on Fight hover ({Screen.width}x{Screen.height}):{endpoints}");
            lastArrowLayout = endpoints;
        }
    }

    private void UpdateFormationWarning()
    {
        float pulseAlpha = .36f + .14f * Mathf.Sin(Time.unscaledTime * 3.2f);
        foreach (var pulse in formationPulses) if (pulse) pulse.alpha = pulseAlpha;
        if (Time.unscaledTime < nextFormationCheck) return;
        nextFormationCheck = Time.unscaledTime + (formationBoard ? .12f : 1f);
        try { CheckFormation(); }
        catch (Exception error)
        {
            ClearFormationPulses();
            if (formationSign) formationSign.gameObject.SetActive(false);
            formationHash = null;
            if (formationArrowLayer) formationArrowLayer.gameObject.SetActive(false);
            nextFormationCheck = Time.unscaledTime + 3;
            LoggerInstance.Warning($"Formation warning unavailable: {error}");
        }
    }
}
