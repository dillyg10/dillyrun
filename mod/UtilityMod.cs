using Il2CppEmber.Scopes.Application.Utilities.UI;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using Il2CppEmber.Scopes.Application.Audio.Data;
using Il2CppEmber.Scopes.Battle.Board.Controllers;
using Il2CppEmber.Scopes.Battle.Characters;
using Il2CppEmber.Simulation.Core.Events.EventTypes;
using Il2CppEmber.Balancing.Sheets.Characters;
using Il2CppEmber.Scopes.GameRun.Audio;
using Il2CppEmber.Scopes.GameRun.UI;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard.Elements;
using StatusType = Il2CppEmber.Balancing.Sheets.Characters.Attacks.StatusType;
using Il2CppEmber.Scopes.Battle.InputHandling;
using UnityEngine.EventSystems;
using Il2CppEmber.Scopes.GameRun.UI.Common.Effects;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard;
using Il2CppEmber.Scopes.GameRun.UI.Navigation;
using UnityEngine.InputSystem;
using Il2CppEmber.Scopes.GameRun.UI.BattleSpeed;
using Il2CppEmber.Simulation.Core.State.Components;
using Il2CppEmber.Simulation.Core.RNG;
using Il2CppEmber.Simulation.Core.Events.Data;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppEmber.Simulation.Core.Dto;
using ClassRef = Il2Cppgg.leyline.balancing.Data.BalancingRef<Il2CppEmber.Balancing.Sheets.Characters.Classes.IHeroClassEntry>;
using Il2CppEmber.Simulation.UnityRuntime.Entities;
using Il2CppEmber.Simulation.UnityRuntime.Entities.View;
using System;
using Il2CppEmber.Simulation.Core.Config;

using Il2Cppgg.leyline.netcode.Utilities;
using Il2CppPhoton.Deterministic;
using Il2CppEmber.Scopes.Battle.UI;
using Il2CppEmber.Scopes.Battle.UI.Hud;
using Il2CppEmber.Balancing.SimulationBridge;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppEmber.Scopes.Battle.UI.BattleResult;
using Il2CppEmber.Simulation.Core.State;
using Il2CppEmber.Simulation.UnityRuntime;
using Il2CppTMPro;
using MelonLoader;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

[assembly: MelonInfo(typeof(Dillyrun.UtilityMod), "dillyrun", "1.2.0", "dillyg10")]
[assembly: MelonGame("Leyline", "Guildrun")]

namespace Dillyrun;

public sealed partial class UtilityMod : MelonMod
{

    private static UtilityMod instance;
    private readonly List<(FP Delta, long Clock, int Damage, (uint Ids, uint Hp, uint Mana, uint Cells) Roster)> steps = new();
    private readonly List<(int Step, EntityId Id, int Stored, int Displayed, bool Alive, int Mana, int LockedMana)> hpChanges = new();
    private readonly Dictionary<EntityId, (int Stored, int Displayed, bool Alive, int Mana, int LockedMana)> originalHp = new();
    private readonly Dictionary<EntityId, (int Stored, int Displayed, bool Alive, int Mana, int LockedMana)> expectedHp = new();
    private int hpIndex, corrections;
    private readonly List<(int Step, EntityId Target, EntityId Source, DamageSourceIdType Kind, int SourceKey, int Damage, bool Crit)> hits = new();
    private int nextHit, earlyHits;
    // TimingComponent is a native value type. Its generated getter boxes a copy.
    private readonly List<(EntityId Id, TimingComponent Timing, FsmComponent Fsm, int Mana, int LockedMana)[]> clocksBeforeUpdate = new();
    private int capturedClocks;
    private readonly HashSet<int> matchedHits = new();
    private readonly List<RNGSession?> rngBeforeUpdate = new();
    private QtnRandomProvider originalRng, replayRng;
    private IntPtr liveFrame;
    private string hitMismatch;
    private readonly Dictionary<EntityId, (Vector2 Offset, Vector2 ImageSize)> hudGeometry = new();
    private BattleUIController combatHud;
    private bool loggedBars;
    private readonly List<(Il2CppSystem.Guid Value, int Step)> ids = new();
    private bool captureIds, invalid, startingReplay;
    private int guidDepth, nextId, nextStep;
    private int openingSeed, privateIdCount;
    private BattleConfig originalConfig;
    private readonly Dictionary<EntityId, ClassRef[]> classes = new();

    private void CopyClasses(Il2CppReferenceArray<CharacterDto> roster, bool restore)
    {
        if (roster == null) return;
        foreach (var actor in roster)
        {
            if (restore)
            {
                var saved = classes[actor.EntityId];
                actor.HeroClasses = saved == null ? null : new Il2CppReferenceArray<ClassRef>(saved);
            }
            else
            {
                var source = actor.HeroClasses;
                ClassRef[] saved = null;
                if (source != null)
                {
                    saved = new ClassRef[source.Length];
                    for (int i = 0; i < saved.Length; i++) saved[i] = source[i];
                }
                classes.Add(actor.EntityId, saved);
            }
        }
    }

    private void CopyClasses(BattleConfig config, bool restore)
    {
        CopyClasses(config.HeroDtos, restore);
        CopyClasses(config.ReserveHeroDtos, restore);
        CopyClasses(config.EnemyDtos, restore);
    }
    private static Il2CppReferenceArray<T> RebuildArray<T>(Il2CppReferenceArray<T> source, Func<T,T> copy)
        where T : Il2CppSystem.Object
    {
        if (source == null) return null;
        var result = new Il2CppReferenceArray<T>(source.Length);
        for (int i = 0; i < source.Length; i++)
            if (source[i] != null) result[i] = copy(source[i]);
        return result;
    }

    private static EffectDto CopyEffect(EffectDto source)
    {
        var dto = new EffectDto {
            Id = source.Id, OriginData = source.OriginData, SerializationInfo = source.SerializationInfo,
            IsPlayerEffect = source.IsPlayerEffect, QuestProgress = source.QuestProgress
        };
        CopyOwnerId<EntityId>(source, dto, "<OwnerEntityId>k__BackingField");
        CopyOwnerId<ItemId>(source, dto, "<OwnerItemId>k__BackingField");
        CopyOwnerId<RelicId>(source, dto, "<OwnerRelicId>k__BackingField");
        return dto;
    }
    // Copy these three GUID-based value types through the native field API to avoid nullable boxing.
    [System.Runtime.InteropServices.DllImport("GameAssembly", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern void il2cpp_field_get_value(IntPtr obj, IntPtr field, IntPtr buffer);

    [System.Runtime.InteropServices.DllImport("GameAssembly", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern void il2cpp_field_set_value(IntPtr obj, IntPtr field, IntPtr buffer);

    [System.Runtime.InteropServices.DllImport("GameAssembly", CallingConvention = System.Runtime.InteropServices.CallingConvention.Cdecl)]
    private static extern int il2cpp_class_value_size(IntPtr klass, out uint alignment);

    private static void CopyOwnerId<T>(EffectDto source, EffectDto target, string name) where T : struct
    {
        var klass = IL2CPP.il2cpp_object_get_class(source.Pointer);
        var field = IL2CPP.il2cpp_class_get_field_from_name(klass, name);
        if (field == IntPtr.Zero) throw new MissingFieldException("EffectDto", name);
        var fieldClass = IL2CPP.il2cpp_class_from_il2cpp_type(IL2CPP.il2cpp_field_get_type(field));
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Il2CppSystem.Nullable<T>).TypeHandle);
        if (fieldClass == IntPtr.Zero || fieldClass != Il2CppClassPointerStore<Il2CppSystem.Nullable<T>>.NativeClassPtr)
            throw new InvalidOperationException($"Unexpected native type for {name}.");
        int size = il2cpp_class_value_size(fieldClass, out _);
        if (size <= 0 || size > 64) throw new InvalidOperationException($"Unexpected owner ID size {size} for {name}.");
        var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
        try
        {
            il2cpp_field_get_value(source.Pointer, field, buffer);
            il2cpp_field_set_value(target.Pointer, field, buffer);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
    }
    private Il2CppSystem.Collections.Generic.IReadOnlyDictionary<K,V> RestoreMap<K,V>(
        string field, Il2CppSystem.Collections.Generic.IReadOnlyDictionary<K,V> original,
        Il2CppSystem.Collections.Generic.IReadOnlyDictionary<K,V> restored)
    {
        if (original == null) return null;
        if (restored != null) return restored;
        var source = original.TryCast<Il2CppSystem.Collections.Generic.IDictionary<K,V>>();
        if (source == null) throw new InvalidOperationException($"Missing {field}; source dictionary cannot be copied.");
        var copy = new Il2CppSystem.Collections.Generic.Dictionary<K,V>(source);
        return copy.Cast<Il2CppSystem.Collections.Generic.IReadOnlyDictionary<K,V>>();
    }

    private CharacterDto RebuildCharacter(CharacterDto a)
    {
        var b = new CharacterDto
        {
            EntityId = a.EntityId, Rank = a.Rank, CharacterRef = a.CharacterRef,
            ActiveAbility = a.ActiveAbility, Position = a.Position, Rotation = a.Rotation,
            DamageLevel = a.DamageLevel, EquippedItemLimit = a.EquippedItemLimit,
            CombatStartMaxHealthModifier = a.CombatStartMaxHealthModifier
        };
        var mods = a.StatModifications;
        if (mods != null)
        {
            var list = new Il2CppSystem.Collections.Generic.List<Il2CppEmber.Simulation.Core.State.Components.Stats.StatModification>();
            int count = mods.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<Il2CppEmber.Simulation.Core.State.Components.Stats.StatModification>>().Count;
            for (int i = 0; i < count; i++) list.Add(mods[i]);
            b.StatModifications = list.Cast<Il2CppSystem.Collections.Generic.IReadOnlyList<Il2CppEmber.Simulation.Core.State.Components.Stats.StatModification>>();
        }
        // CheckRoster restores the character and item dictionaries. CopyClasses restores the opening classes.
        return b;
    }

    private void CheckRoster(Il2CppReferenceArray<CharacterDto> original, Il2CppReferenceArray<CharacterDto> restored)
    {
        if (original == null) return;
        for (int i = 0; i < original.Length; i++)
        {
            var a = original[i];
            var b = restored[i];
            if (a == null || b == null || !a.EntityId.Equals(b.EntityId))
                throw new InvalidOperationException($"Roster entry {i} did not round-trip.");
            b.EquippedItems = RebuildArray(a.EquippedItems, item => new ItemDto { Id = item.Id, ItemRef = item.ItemRef });
            b.PermanentCustomData = RestoreMap("character permanent data", a.PermanentCustomData, b.PermanentCustomData);
            b.AppliedRankModifiers = RestoreMap("rank modifiers", a.AppliedRankModifiers, b.AppliedRankModifiers);
            if (b.EquippedItems != null)
                for (int k = 0; k < b.EquippedItems.Length; k++)
                {
                    var item = b.EquippedItems[k];
                    if (item != null && a.EquippedItems[k] != null)
                        item.PermanentCustomData = RestoreMap("item permanent data", a.EquippedItems[k].PermanentCustomData, item.PermanentCustomData);
                }
        }
    }

    private void PrepareReplayConfig(BattleConfig c)
    {
        var a = originalConfig;
        c.Seed = openingSeed;
        c.BoardWidth = a.BoardWidth;
        c.BoardHeight = a.BoardHeight;
        c.CellSize = a.CellSize;
        c.BattleDuration = a.BattleDuration;
        c.CurrentPlayerShards = a.CurrentPlayerShards;
        c.CurrentChunkIndex = a.CurrentChunkIndex;
        c.IsBossFloor = a.IsBossFloor;
        c.FightMode = a.FightMode;
        c.HeroDtos = RebuildArray(a.HeroDtos, RebuildCharacter);
        c.ReserveHeroDtos = RebuildArray(a.ReserveHeroDtos, RebuildCharacter);
        c.EnemyDtos = RebuildArray(a.EnemyDtos, RebuildCharacter);
        c.EffectDtos = RebuildArray(a.EffectDtos, CopyEffect);
        c.ActiveRelics = RebuildArray(a.ActiveRelics, relic => new RelicDto { Id = relic.Id, EntryRef = relic.EntryRef });
        int[] thresholds = a.FightModeThresholds == null ? null : (int[])a.FightModeThresholds;
        c.FightModeThresholds = thresholds == null ? null : new Il2CppStructArray<int>(thresholds);
        c.GlobalPermanentCustomData = RestoreMap("global permanent data", a.GlobalPermanentCustomData, c.GlobalPermanentCustomData);
        CheckRoster(a.HeroDtos, c.HeroDtos);
        CheckRoster(a.ReserveHeroDtos, c.ReserveHeroDtos);
        CheckRoster(a.EnemyDtos, c.EnemyDtos);
        if (c.EffectDtos != null)
            for (int i = 0; i < c.EffectDtos.Length; i++)
                if (c.EffectDtos[i] != null) c.EffectDtos[i].PermanentCustomData = RestoreMap("effect permanent data", a.EffectDtos[i].PermanentCustomData, c.EffectDtos[i].PermanentCustomData);
        if (c.ActiveRelics != null)
            for (int i = 0; i < c.ActiveRelics.Length; i++)
                if (c.ActiveRelics[i] != null) c.ActiveRelics[i].PermanentCustomData = RestoreMap("relic permanent data", a.ActiveRelics[i].PermanentCustomData, c.ActiveRelics[i].PermanentCustomData);
        CopyClasses(c, true);
    }
    private SimulationReferences originalReferences;
    private GuidFactory liveFactory, privateFactory;
    private SimulationRunner privateRunner;
    private double budget;
    private float speed = 1f;
    private BattleSpeedController speedHud;
    private readonly List<(RectTransform Source, RectTransform Target)> speedTargets = new();
    private Canvas nativeHudCanvas;
    private bool paused;
    private GameObject pauseRoot, summaryRow;
    private HeroCardView inspectionCard;
    private EntityId inspectedHero;
    private int displayedStep = -1;
    private RectTransform proceedRect;
    private Vector2 oldMin, oldMax, oldSize, oldPosition;
    private float returnAt = -1f;
    private readonly Dictionary<EntityId, HealthBarView> bars = new();
    private readonly Dictionary<EntityId, (int Current, int Max, int Shield)> displayedHealth = new();
    private readonly HashSet<EntityId> visibleBars = new();
    private BattleUIController battleUi;
    private readonly List<Renderer> hidden = new();
    private readonly Dictionary<int, EntityViewController> originalModels = new();
    private readonly Dictionary<int, EntityViewController> replayModels = new();
    private EntityUpdater originalViews, replayViews;
    private GameObject viewRoot;

    private float previousAlpha;
    private readonly HashSet<int> combatGraphics = new();
    private readonly List<Graphic> resultBackdrops = new();
    private readonly Dictionary<int, float> combatVolumes = new();
    private readonly List<(UnityEngine.Rendering.Volume Volume, float Weight)> resultVolumes = new();
    private IntPtr runner;
    private SimulationResult result;
    private BattleResultPanelView panel;
    private Button replayButton;
    private CanvasGroup replayBlocker;
    private bool ownsBlocker;
    private bool wasInteractable;

    private BattleTimerController battleClock;
    private string resultClock;
    private int clockSecond = -1;
    private readonly List<(int Step, EntityId Entity, StatusType Type, int Count)> statusEvents = new();
    private readonly Dictionary<(EntityId, StatusType),int> lastStacks = new();
    private static readonly StatusType[] statusTypes = (StatusType[])Enum.GetValues(typeof(StatusType));
    private readonly List<(int Step, EntityId Entity, bool Death)> voiceEvents = new();
    private FMODBattleAudioService voiceService;
    private int voiceIndex, statusIndex;

    private NavigationUIController navigation;
    private CanvasGroup replayVisibility;
    private bool replayAudioScope;
    private readonly Dictionary<EntityId,(ICharacterEntry Entry, Vector3 Position)> audioCharacters = new();
    private readonly HashSet<EntityId> enemyIds = new();
    private readonly List<(int Step, EntityId Id, bool Death)> enemySounds = new();
    private readonly List<(int Step, DamageSourceInfo Source)> enemyHits = new();
    private int enemySoundIndex, enemyHitIndex, resolvedAudio;

    private static bool ResolveReplayAudio(EntityId __0, ref ICharacterEntry __1, ref Vector3 __2, ref bool __result)
    {
        var m = instance;
        if (m == null || !m.replayAudioScope) return true;
        if (m.privateRunner.FrameWrapper.TryGetEntity(__0, out var entity) && entity.CharacterEntry != null)
            __1 = entity.CharacterEntry;
        else if (m.audioCharacters.TryGetValue(__0, out var captured)) __1 = captured.Entry;
        else return true;
        if (m.replayViews._entityViews.TryGetValue(__0, out var model) && model)
            __2 = model.View ? model.View.transform.position : model.transform.position;
        else if (m.audioCharacters.TryGetValue(__0, out var missing)) __2 = missing.Position;
        else __2 = Vector3.zero;
        __result = true;
        m.resolvedAudio++;
        return false;
    }

    private static void EnemyAttack(FMODBattleAudioService __instance, EntityId __0) => EnemySound(__instance, __0, false);
    private static void EnemyDeath(FMODBattleAudioService __instance, EntityId __0) => EnemySound(__instance, __0, true);
    private static void EnemySound(FMODBattleAudioService service, EntityId id, bool death)
    {
        var m = instance;
        if (m == null || m.playing || m.result != SimulationResult.None || !m.enemyIds.Contains(id) || m.enemySounds.Count >= 65536) return;
        m.voiceService = service;
        m.enemySounds.Add((m.steps.Count, id, death));
    }

    private static void EnemyHit(FMODBattleAudioService __instance, DamageSourceInfo __0)
    {
        var m = instance;
        if (m == null || m.playing || m.result != SimulationResult.None || !m.enemyIds.Contains(__0.SourceEntityId) || m.enemyHits.Count >= 65536) return;
        m.voiceService = __instance;
        m.enemyHits.Add((m.steps.Count, __0));
    }
    private float menuOpenedAt = -1;
    private readonly List<(int Step, EntityId Entity, int Index, float RateFactor)> skillCasts = new();
    private readonly List<(int Step, DamageSourceInfo Source)> skillHits = new();
    private int castIndex, skillHitIndex;

    private readonly HashSet<(EntityId Entity, int Skill)> recordedCastKinds = new();
    private int suppressedSkillCasts;

    private static bool AllowSkillCast(EntityId __0, int __2)
    {
        var m = instance;
        if (m == null || !m.playing || m.replayAudioScope || !m.recordedCastKinds.Contains((__0, __2))) return true;
        m.suppressedSkillCasts++;
        return false;
    }

    private static void SkillCast(FMODBattleAudioService __instance, EntityId __0, float __1, int __2)
    {
        var m = instance;
        if (m == null || m.playing || m.startingReplay || m.runner == IntPtr.Zero || m.result != SimulationResult.None || m.skillCasts.Count >= 65536) return;
        m.voiceService = __instance;
        float baseRate = m.fightSpeedControl ? (m.fightSpeedControl._timescaleDataReader?.BaseTimescale ?? 0) : 0;
        m.skillCasts.Add((m.steps.Count, __0, __2, baseRate > 0 ? __1 / baseRate : 1f));
        m.recordedCastKinds.Add((__0, __2));
    }

    private static void SkillHit(FMODBattleAudioService __instance, DamageSourceInfo __0)
    {
        var m = instance;
        if (m == null || m.playing || m.startingReplay || m.runner == IntPtr.Zero || m.result != SimulationResult.None || m.skillHits.Count >= 65536) return;
        m.voiceService = __instance;
        m.skillHits.Add((m.steps.Count, __0));
    }

    private bool MenuSuspendsReplay()
    {
        var settings = navigation ? navigation._settingsUIController : null;
        var menu = navigation ? navigation._settingsPanelView : null;
        var resume = menu ? menu.ContinueButton : null;
        var graphic = resume ? resume.targetGraphic : null;
        bool open = (settings && settings.IsOpen) || (resume && resume.isActiveAndEnabled &&
            (!graphic || (graphic.isActiveAndEnabled && graphic.canvasRenderer.GetInheritedAlpha() > .01f)));
        if (open && menuOpenedAt < 0)
        {
            LoggerInstance.Msg($"Escape menu opened at replay update {nextStep}.");
            menuOpenedAt = UnityEngine.Time.unscaledTime;
            speed = 0;
            ApplyAnimationSpeed();
            replayOverlay.GetComponent<Canvas>().enabled = false;
            replayVisibility.alpha = 0;
            replayVisibility.blocksRaycasts = replayVisibility.interactable = false;
            if (pauseRoot) pauseRoot.SetActive(false);
        }
        else if (!open && menuOpenedAt >= 0)
        {
            LoggerInstance.Msg($"Escape menu closed at replay update {nextStep}; manual pause={paused}.");
            if (returnAt >= 0) returnAt += UnityEngine.Time.unscaledTime - menuOpenedAt;
            menuOpenedAt = -1;
            replayOverlay.GetComponent<Canvas>().enabled = true;
            replayVisibility.alpha = 1;
            replayVisibility.blocksRaycasts = replayVisibility.interactable = true;
            if (pauseRoot) pauseRoot.SetActive(true);
        }
        return open;
    }
    private static void SkillVoice(FMODBattleAudioService __instance, EntityId __0) => RecordVoice(__instance, __0, false);
    private static void DeathVoice(FMODBattleAudioService __instance, EntityId __0) => RecordVoice(__instance, __0, true);

    private static void RecordVoice(FMODBattleAudioService service, EntityId entity, bool death)
    {
        var m = instance;
        if (m == null || m.runner == IntPtr.Zero || m.result != SimulationResult.None || m.playing || m.voiceEvents.Count >= 65536) return;
        m.voiceService = service;
        m.voiceEvents.Add((m.steps.Count, entity, death));
    }

    private void CaptureStacks(EntityId id, HealthBarView bar)
    {
        var icons = bar._activeStatusIcons;
        if (icons == null) return;
        foreach (var type in statusTypes)
        {
            int count = icons.TryGetValue(type, out var icon) && icon && icon.gameObject.activeInHierarchy ? icon.CurrentStackCount : 0;
            var key = (id, type);
            lastStacks.TryGetValue(key, out int old);
            if (old == count || statusEvents.Count >= 262144) continue;
            lastStacks[key] = count;
            statusEvents.Add((steps.Count, id, type, count));
        }
    }

    private readonly Dictionary<int,(Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel.BottomHeroView Slot, HeroId Id)> partyBindings = new();
    private static void PartyBound(Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel.BottomHeroView __instance, IReadOnlyHeroData __0)
    {
        if (instance != null && __0 != null) instance.partyBindings[__instance.GetInstanceID()] = (__instance, __0.HeroId);
    }
    private static void PartyEmpty(Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel.BottomHeroView __instance)
    {
        instance?.partyBindings.Remove(__instance.GetInstanceID());
    }
    private GameObject storm;
    private bool stormBeforeReplay;
    private int stormStep = -1;
    private FMODBattleAudioService music;
    private string encounterBiome, encounterVariation, fightBiome, fightVariation, resultMusic;
    private bool replayMusic;
    private readonly List<(int Step, OnFeedbackEvent Event)> feedback = new();
    private VfxController sourceVfx, privateVfx;
    private int feedbackIndex;
    private BattleResultPanelView leaderboardPanel;
    private int layoutRetries;

    private static void StormStarted(BoardController __instance)
    {
        var m = instance;
        if (m == null || m.playing || m.runner == IntPtr.Zero) return;
        m.storm = __instance._stormVfx;
        m.stormStep = m.steps.Count;
    }

    private readonly List<(int Step, OnShardsGainedEvent Event)> shardDrops = new();
    private int shardIndex;

    private readonly List<(int Step, Action Play)> visualCalls = new();
    private int visualIndex;
    private readonly Dictionary<IntPtr, UIProjectileVfxBatcher> privateProjectiles = new();
    private readonly Dictionary<int,float> clipRates = new();

    private static void AnimationTriggered(Il2CppEmber.Simulation.UnityRuntime.Entities.Animations.AnimationHandler __instance, float __1)
    {
        var m = instance;
        if (m != null && m.playing && __instance._animator)
            m.clipRates[__instance._animator.GetInstanceID()] = __1;
    }
    private static bool CaptureVisual => instance != null && !instance.playing && !instance.startingReplay &&
        instance.originalConfig != null && instance.result == SimulationResult.None && instance.visualCalls.Count < 65536;

    private static void AuraApplied(VfxController __instance, OnCharacterStatusAppliedEvent __1)
    {
        if (!CaptureVisual) return;
        var m = instance;
        m.sourceVfx = __instance;
        m.visualCalls.Add((m.steps.Count, () => {
            if (m.privateVfx && m.replayViews._entityViews.TryGetValue(__1.TargetEntityId, out var view) && view && view.View)
                m.privateVfx._SubscribeToSimulationEvents_b__10_0(view.View, __1);
        }));
    }
    private static void AuraRemoved(VfxController __instance, OnCharacterStatusRemovedEvent __1)
    {
        if (!CaptureVisual) return;
        var m = instance;
        m.sourceVfx = __instance;
        m.visualCalls.Add((m.steps.Count, () => {
            if (m.privateVfx && m.replayViews._entityViews.TryGetValue(__1.TargetEntityId, out var view) && view && view.View)
                m.privateVfx._SubscribeToSimulationEvents_b__10_1(view.View, __1);
        }));
    }

    private static void ProjectileShown(UIProjectileVfxBatcher __instance, UIParticleSystemVfxComponent.PositionData __0,
        UIParticleSystemVfxComponent.PositionData __1, UIParticleSystemVfxComponent.RotationData __2)
    {
        if (!CaptureVisual || !__instance._container) return;
        var size = new Vector2(Screen.width, Screen.height);
        var from = __0.GetScreenPosition(__instance._worldCamera) / size;
        var to = __1.GetScreenPosition(__instance._worldCamera) / size;
        instance.visualCalls.Add((instance.steps.Count, () => {
            if (!__instance._container) return;
            var current = new Vector2(Screen.width, Screen.height);
            var m = instance;
            if (!m.privateProjectiles.TryGetValue(__instance.Pointer, out var batch))
            {
                batch = new UIProjectileVfxBatcher(__instance._template, __instance._container, __instance._chunkCapacity);
                m.privateProjectiles.Add(__instance.Pointer, batch);
            }
            batch.Launch(new UIParticleSystemVfxComponent.PositionData(from * current),
                new UIParticleSystemVfxComponent.PositionData(to * current), __2);
        }));
    }
    private static void ShardsShown(VfxController __instance, OnShardsGainedEvent __0)
    {
        var m = instance;
        if (m == null || m.playing || m.startingReplay || m.runner == IntPtr.Zero ||
            m.shardDrops.Count >= 65536 || m.panel) return;
        m.sourceVfx = __instance;
        m.shardDrops.Add((m.steps.Count, __0));
    }
    private static void FeedbackShown(VfxController __instance, OnFeedbackEvent __0)
    {
        var m = instance;
        if (m == null || m.playing || m.runner == IntPtr.Zero || m.result != SimulationResult.None || m.feedback.Count >= 65536) return;
        m.sourceVfx = __instance;
        m.feedback.Add((m.steps.Count, __0));
    }

    private static void EncounterMusic(FMODBattleAudioService __instance, string __0, string __1)
    {
        var m = instance;
        if (m == null || m.replayMusic) return;
        m.music = __instance;
        m.encounterBiome = __0;
        m.encounterVariation = __1;
        if (m.runner != IntPtr.Zero && m.result == SimulationResult.None)
        { m.fightBiome = __0; m.fightVariation = __1; }
    }

    private static void LeaderboardChanged(BattleResultPanelView __instance, bool __0)
    {
        var m = instance;
        if (m == null) return;
        m.leaderboardPanel = __0 ? __instance : null;
        m.layoutRetries = __0 ? 60 : 0;
    }

    private sealed class MusicState
    {
        public string Path;
        public int Timeline;
        public readonly Dictionary<string,float> Local = new(), Global = new();
    }

    private MusicState fightMusicState, resultMusicState;
    private MusicState ReadMusic()
    {
        if (music == null) return null;
        string path = music._currentEncounterBGMPath;
        if (string.IsNullOrEmpty(path) || !music._audioService.TryGetActiveEvent(path, out var track)) return null;
        var snapshot = new MusicState { Path = path };
        track.getTimelinePosition(out snapshot.Timeline);
        foreach (var name in new[] { AudioConstants.BGMGamePhaseParameter, AudioConstants.BGMGameSpeedParameter,
            AudioConstants.BGMFinalBossPhaseParameter, AudioConstants.BGMBattleEnemyAmountParameter, AudioConstants.BGMBattleHeroAmountParameter })
        {
            if (Il2CppFMODUnity.RuntimeManager.StudioSystem.getParameterByName(name, out var global) == Il2CppFMOD.RESULT.OK)
                snapshot.Global[name] = global;
            else if (track.getParameterByName(name, out var local) == Il2CppFMOD.RESULT.OK) snapshot.Local[name] = local;
        }
        return snapshot;
    }

    private void ApplyMusic(MusicState snapshot)
    {
        if (snapshot == null) return;
        foreach (var p in snapshot.Global) music._audioService.SetGlobalParameter(p.Key, p.Value);
        if (!music._audioService.TryGetActiveEvent(snapshot.Path, out var track)) return;
        foreach (var p in snapshot.Local) track.setParameterByName(p.Key, p.Value, true);
        track.setTimelinePosition(snapshot.Timeline);
    }

    private sealed class LightingState
    {
        private readonly Dictionary<Light,(Color Color,float Intensity)> lights = new();
        private readonly Dictionary<Image,Color> screenTints = new();
        private readonly Color sky = RenderSettings.ambientSkyColor, ground = RenderSettings.ambientGroundColor,
            equator = RenderSettings.ambientEquatorColor, fog = RenderSettings.fogColor;
        private readonly float intensity = RenderSettings.ambientIntensity;
        private readonly bool fogEnabled = RenderSettings.fog;
        public LightingState(HashSet<int> activeGraphics = null)
        {
            foreach (var light in UnityEngine.Object.FindObjectsOfType<Light>())
                lights[light] = (light.color,light.intensity);
            var canvasSizes = new Dictionary<int, Vector2>();
            foreach (var graphic in UnityEngine.Object.FindObjectsOfType<Graphic>())
            {
                if (!graphic.isActiveAndEnabled) continue;
                activeGraphics?.Add(graphic.GetInstanceID());
                var image = graphic.TryCast<Image>();
                if (!image) continue;
                var canvas = image.canvas;
                if (!canvas) continue;
                int id = canvas.GetInstanceID();
                if (!canvasSizes.TryGetValue(id, out var rootSize))
                {
                    var root = canvas.rootCanvas;
                    if (!root) continue;
                    rootSize = root.GetComponent<RectTransform>().rect.size;
                    canvasSizes.Add(id, rootSize);
                }
                var size = image.rectTransform.rect.size;
                if (rootSize.x > 0 && rootSize.y > 0 && size.x >= rootSize.x * .85f && size.y >= rootSize.y * .85f)
                    screenTints[image] = image.color;
            }
        }
        public void Apply()
        {
            foreach (var p in screenTints) if (p.Key) p.Key.color = p.Value;
            RenderSettings.ambientSkyColor = sky;
            RenderSettings.ambientGroundColor = ground;
            RenderSettings.ambientEquatorColor = equator;
            RenderSettings.ambientIntensity = intensity;
            RenderSettings.fog = fogEnabled;
            RenderSettings.fogColor = fog;
            foreach (var p in lights) if (p.Key) { p.Key.color = p.Value.Color; p.Key.intensity = p.Value.Intensity; }
        }
    }
    private LightingState openingLight, resultLight;
    private void PreparePresentation()
    {
        if (stormStep >= 0 && openingLight != null) { resultLight = new LightingState(); openingLight.Apply(); }
        if (storm) { stormBeforeReplay = storm.activeSelf; storm.SetActive(stormStep == 0); }
        if (sourceVfx)
        {
            privateVfx = viewRoot.AddComponent<VfxController>();
            privateVfx._characterViewProvider = replayViews.Cast<Il2CppEmber.Simulation.UnityRuntime.Entities.ICharacterViewProvider>();
            privateVfx._particleSystemPools = sourceVfx._particleSystemPools;
            privateVfx._visualFeedbackSingleton = sourceVfx._visualFeedbackSingleton;
            privateVfx._boardController = sourceVfx._boardController;
            privateVfx._boardDataReader = sourceVfx._boardDataReader;
            privateVfx._onBattleEnded = sourceVfx._onBattleEnded;
            privateVfx._timescaleService = sourceVfx._timescaleService;
        }
        if (music != null && !string.IsNullOrEmpty(fightBiome))
        {
            resultMusicState = ReadMusic();
            resultMusic = resultMusicState?.Path;
            replayMusic = true;
            music.StopEncounterBGM();
            if (fightMusicState != null) { music.StartBGM(fightMusicState.Path); ApplyMusic(fightMusicState); }
            else music.StartEncounterBGM(fightBiome, fightVariation);
        }
    }
    private void ReplayCues()
    {
        if (storm && stormStep >= 0 && nextStep >= stormStep && !storm.activeSelf) { storm.SetActive(true); resultLight?.Apply(); }
        while (visualIndex < visualCalls.Count && visualCalls[visualIndex].Step <= nextStep)
        {
            var cue = visualCalls[visualIndex++];
            try { cue.Play(); }
            catch (Exception error) { LoggerInstance.Warning($"Replay presentation at update {cue.Step}: {error.Message}"); }
        }
        while (privateVfx && feedbackIndex < feedback.Count && feedback[feedbackIndex].Step <= nextStep)
        {
            var cue = feedback[feedbackIndex++];
            try { privateVfx._SubscribeToSimulationEvents_b__10_6(cue.Event); }
            catch (Exception error) { LoggerInstance.Warning($"Replay visual cue {cue.Event.FeedbackKey} at update {cue.Step}: {error.Message}"); }
        }
        while (privateVfx && shardIndex < shardDrops.Count && shardDrops[shardIndex].Step <= nextStep)
        {
            var cue = shardDrops[shardIndex++];
            try { privateVfx._SubscribeToSimulationEvents_b__10_7(cue.Event); }
            catch (Exception error) { LoggerInstance.Warning($"Replay shard drop at update {cue.Step}: {error.Message}"); }
        }
        while (statusIndex < statusEvents.Count && statusEvents[statusIndex].Step <= nextStep)
        {
            var cue = statusEvents[statusIndex++];
            if (bars.TryGetValue(cue.Entity, out var bar) && bar)
            {
                if (cue.Count > 0 && bar._statusIconsParent) bar._statusIconsParent.gameObject.SetActive(true);
                bar.SetStatusStack(cue.Type, cue.Count);
            }
        }
        replayAudioScope = true;
        try { PlayAudioCues(); }
        finally { replayAudioScope = false; }
    }

    private void PlayAudioCues()
    {
        while (enemySoundIndex < enemySounds.Count && enemySounds[enemySoundIndex].Step <= nextStep)
        {
            var cue = enemySounds[enemySoundIndex++];
            if (cue.Death) voiceService.PlayDeath(cue.Id);
            else voiceService.PlayAttackCast(cue.Id, speed);
        }
        while (enemyHitIndex < enemyHits.Count && enemyHits[enemyHitIndex].Step <= nextStep)
            voiceService.PlayBasicAttackHit(enemyHits[enemyHitIndex++].Source);
        while (castIndex < skillCasts.Count && skillCasts[castIndex].Step <= nextStep)
        {
            var cue = skillCasts[castIndex++];
            voiceService.PlaySkillCast(cue.Entity, speed * cue.RateFactor, cue.Index);
        }
        while (skillHitIndex < skillHits.Count && skillHits[skillHitIndex].Step <= nextStep)
            voiceService.PlayActiveAbilityHit(skillHits[skillHitIndex++].Source);
        while (voiceIndex < voiceEvents.Count && voiceEvents[voiceIndex].Step <= nextStep)
        {
            var cue = voiceEvents[voiceIndex++];
            if (cue.Death) voiceService.PlayDeathVoiceOver(cue.Entity);
            else voiceService.PlaySkillVoiceOver(cue.Entity);
        }
    }
    private GameObject replayOverlay;
    private bool playing;



    public override void OnInitializeMelon()
    {
        if (Application.version != "0.5.14")
        {
            LoggerInstance.Warning($"Replay is unavailable on Guildrun {Application.version}.");
            return;
        }

        instance = this;
        try
        {
            HarmonyInstance.Patch(AccessTools.DeclaredMethod(typeof(SimulationRunner), nameof(SimulationRunner.Start)),
                prefix: Hook(nameof(BeforeRunnerStart)), postfix: Hook(nameof(RunnerStarted)));
            HarmonyInstance.Patch(AccessTools.DeclaredMethod(typeof(Il2CppEmber.Simulation.Core.Handlers.DamageHandler), "ApplyDamage"),
                prefix: Hook(nameof(BeforeDamage)));
            InstallShardSummaryHooks();
            Patch(typeof(BoardController), "_HandleNotifications_b__38_0", nameof(FormationHeroPlaced));
            Patch(typeof(HealthBarView), "InitializeEquipmentSlots", nameof(EquipmentBarBound));
            Patch(typeof(HealthBarView), "UpdateEquipmentSlots", nameof(EquipmentBarBound));
            Patch(typeof(HealthBarView), "OnDestroy", nameof(EquipmentBarDestroyed));
            InstallFrozenShopHooks();
            foreach (var method in AccessTools.GetDeclaredMethods(typeof(Il2CppEmber.Scopes.Battle.UI.Sidebar.InformationSidebarController)))
                if (method.Name == "ShowHeroCard")
                    HarmonyInstance.Patch(method, postfix: Hook(nameof(BattleCardShown)));
            Patch(typeof(Il2CppEmber.Scopes.Application.UI.Tooltips.TooltipView), "WithConditionalBonus", nameof(ReadItemCheck));
            Patch(typeof(DamageTextView), "PlayFeedback", nameof(NumberShown));
            Patch(typeof(Il2CppEmber.Simulation.UnityRuntime.Entities.Animations.AnimationHandler), "TriggerAnimation", nameof(AnimationTriggered));
            foreach (var method in typeof(GuidFactory).GetMethods())
                if (method.Name == nameof(GuidFactory.NewGuid))
                    HarmonyInstance.Patch(method, prefix: Hook(nameof(BeforeGuid)), postfix: Hook(nameof(AfterGuid)));
            HarmonyInstance.Patch(AccessTools.DeclaredMethod(typeof(SimulationRunner), nameof(SimulationRunner.Update)),
                prefix: Hook(nameof(BeforeUpdate)), postfix: Hook(nameof(RunnerUpdated)));
            Patch(typeof(BattleResultPanelView), nameof(BattleResultPanelView.StartBattleResultSequence), nameof(ResultsShown));
            Patch(typeof(BattleResultPanelView), "OnDisable", nameof(ResultsHidden));
            Patch(typeof(EffectKeywordView), nameof(EffectKeywordView.Flash), nameof(RecordFlash));
            Patch(typeof(BattleUIController), "Method_Private_Void_EntityId_HeroId_0", nameof(MapHero));
            BlockDuringReplay(typeof(BattleInputHandlerController), nameof(BattleInputHandlerController.SyncUpdate));
            BlockDuringReplay(typeof(BattleInputHandlerController), nameof(BattleInputHandlerController.RenderUpdate));
            BlockDuringReplay(typeof(BattleCharacterCardController), nameof(BattleCharacterCardController.PerformUpdate));
            Patch(typeof(FMODBattleAudioService), nameof(FMODBattleAudioService.PlaySkillVoiceOver), nameof(SkillVoice));
            Patch(typeof(FMODBattleAudioService), nameof(FMODBattleAudioService.PlayDeathVoiceOver), nameof(DeathVoice));
            HarmonyInstance.Patch(AccessTools.DeclaredMethod(typeof(FMODBattleAudioService), nameof(FMODBattleAudioService.TryGetCharacterData)),
                prefix: Hook(nameof(ResolveReplayAudio)));
            Patch(typeof(FMODBattleAudioService), nameof(FMODBattleAudioService.PlayAttackCast), nameof(EnemyAttack));
            Patch(typeof(Il2CppEmber.Scopes.Battle.SimulationRelay.Services.SimulationRelayService),"OnSimulationUpdate",nameof(RecordKeywordStates));
            Patch(typeof(ActiveAbilityComponent), nameof(ActiveAbilityComponent.Start), nameof(RecordAbilityEvent));
            Patch(typeof(FMODBattleAudioService), nameof(FMODBattleAudioService.PlayDeath), nameof(EnemyDeath));
            Patch(typeof(FMODBattleAudioService), nameof(FMODBattleAudioService.PlayBasicAttackHit), nameof(EnemyHit));
            HarmonyInstance.Patch(AccessTools.DeclaredMethod(typeof(FMODBattleAudioService), nameof(FMODBattleAudioService.PlaySkillCast)),
                prefix: Hook(nameof(AllowSkillCast)), postfix: Hook(nameof(SkillCast)));
            Patch(typeof(FMODBattleAudioService), nameof(FMODBattleAudioService.PlayActiveAbilityHit), nameof(SkillHit));

            Patch(typeof(BoardController), "_SubscribeToSimulationEvents_b__39_0", nameof(StormStarted));
            Patch(typeof(VfxController), "_SubscribeToSimulationEvents_b__10_0", nameof(AuraApplied));
            Patch(typeof(VfxController), "_SubscribeToSimulationEvents_b__10_1", nameof(AuraRemoved));
            Patch(typeof(UIProjectileVfxBatcher), "Launch", nameof(ProjectileShown));
            Patch(typeof(VfxController), "_SubscribeToSimulationEvents_b__10_7", nameof(ShardsShown));
            Patch(typeof(VfxController), "_SubscribeToSimulationEvents_b__10_6", nameof(FeedbackShown));
            Patch(typeof(FMODBattleAudioService), nameof(FMODBattleAudioService.StartEncounterBGM), nameof(EncounterMusic));
            Patch(typeof(BattleResultPanelView), nameof(BattleResultPanelView.SetViewForLeaderboard), nameof(LeaderboardChanged));
            var bottom = typeof(Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel.BottomHeroView);
            Patch(bottom, "SetHero", nameof(PartyBound));
            Patch(bottom, "SetEmpty", nameof(PartyEmpty));
            LoggerInstance.Msg("Fight replay hooks installed.");
        }
        catch (Exception error)
        {
            HarmonyInstance.UnpatchSelf();
            ClearAuctionMarks();
        instance = null;
            LoggerInstance.Warning($"Replay hooks unavailable: {error}");
        }
    }

    private void BlockDuringReplay(Type controller, string method)
    {
        HarmonyInstance.Patch(AccessTools.DeclaredMethod(controller, method),
            prefix: Hook(nameof(AllowLiveBattleInput)));
    }

    private static bool AllowLiveBattleInput() => instance == null || !instance.replayBlocker;

    private static void BattleCardShown(Il2CppEmber.Scopes.Battle.UI.Sidebar.InformationSidebarController __instance)
    {
        if (instance != null && !instance.playing) instance.BindPreviewCard(__instance._heroCardView);
    }

    private void Patch(Type type, string method, string postfix)
    {
        var target = AccessTools.DeclaredMethod(type, method) ?? throw new MissingMethodException(type.FullName, method);
        HarmonyInstance.Patch(target, postfix: new HarmonyMethod(typeof(UtilityMod), postfix));
    }

    public override void OnDeinitializeMelon()
    {
        ClearAuctionMarks();
        instance = null;
        HarmonyInstance.UnpatchSelf();
        Clear();
    }

    public override void OnSceneWasUnloaded(int buildIndex, string sceneName) { ClearAuctionMarks();
        foreach (var binding in System.Linq.Enumerable.ToArray(partyBindings))
            if (!binding.Value.Slot) partyBindings.Remove(binding.Key);
        placedCells.Clear(); Clear(); }

    private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(UtilityMod), name);

    private static void BeforeRunnerStart(SimulationRunner.Arguments __0)
    {
        var m = instance;
        if (m == null || m.startingReplay) return;
        try
        {
            m.Clear();
            m.originalReferences = __0.SimulationReferences;
            m.liveFactory = m.originalReferences.GuidFactory.TryCast<GuidFactory>();
            if (m.liveFactory == null) return;
            m.originalConfig = __0.BattleConfig;
            if (m.originalConfig.EnemyDtos != null)
                foreach (var enemy in m.originalConfig.EnemyDtos)
                    if (enemy != null) m.enemyIds.Add(enemy.EntityId);
            m.CopyClasses(__0.BattleConfig, false);
            m.openingSeed = __0.BattleConfig.Seed;
            // Freeze mutable roster, stat and permanent-effect data before the live runner consumes it.
            var openingConfig = new BattleConfig();
            m.PrepareReplayConfig(openingConfig);
            m.originalConfig = openingConfig;
            m.captureIds = true;
        }
        catch (Exception error) { m.invalid = true; m.LoggerInstance.Warning($"Replay input unavailable: {error.Message}"); }
    }

    private static void RunnerStarted(SimulationRunner __result)
    {
        var m = instance;
        if (m == null || m.startingReplay) return;
        m.captureIds = false;
        if (__result == null || m.originalConfig == null) return;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        m.trackedEffects = UnityEngine.Object.FindObjectsOfType<EffectKeywordView>(true);
        double effectsMs = timer.Elapsed.TotalMilliseconds;
        m.openingLight = new LightingState(m.combatGraphics);
        double lightingMs = timer.Elapsed.TotalMilliseconds - effectsMs;
        m.fightBiome = m.encounterBiome;
        m.fightVariation = m.encounterVariation;
        m.liveFrameAt = UnityEngine.Time.realtimeSinceStartupAsDouble;
        m.fightSpeedControl = UnityEngine.Object.FindObjectOfType<BattleSpeedController>();
        m.originalViews = __result._entityUpdater;
        m.runner = __result.Pointer;
        m.liveFrame = __result.FrameWrapper?.Frame?.Pointer ?? IntPtr.Zero;
        m.originalRng = __result.FrameWrapper?.Frame?.Rng?.TryCast<QtnRandomProvider>();
        m.combatHud = UnityEngine.Object.FindObjectOfType<BattleUIController>();
        foreach (var volume in UnityEngine.Object.FindObjectsOfType<UnityEngine.Rendering.Volume>())
            if (volume.isActiveAndEnabled) m.combatVolumes[volume.GetInstanceID()] = volume.weight;
        if (timer.Elapsed.TotalMilliseconds >= 8)
            m.LoggerInstance.Msg($"Replay presentation setup: {timer.Elapsed.TotalMilliseconds:F1} ms, including {effectsMs:F1} ms for effect discovery and {lightingMs:F1} ms for lighting and HUD capture ({m.combatGraphics.Count} active graphics).");

    }

    private static void BeforeDamage(Frame __0, DamageSourceInfo __2, Il2CppEmber.Simulation.Core.State.Entities.Entity __3,
        ref int __4, ref bool __7)
    {
        var m = instance;
        if (m == null || __0 == null || __3 == null) return;
        if (m.captureIds && __0.Pointer == m.liveFrame)
        {
            if (m.hits.Count >= 262144) { m.invalid = true; return; }
            m.hits.Add((m.steps.Count, __3.Id, __2.SourceEntityId, __2.Type, __2.Id, __4, __7));
            return;
        }
        if (!m.playing || m.privateRunner == null || m.privateRunner.FrameWrapper.Frame.Pointer != __0.Pointer) return;
        // Hits are appended in tick order. Prefer a current-tick match; allow one tick
        // of lead only for the same target, source, damage kind and source key.
        for (int i = m.nextHit; i < m.hits.Count && m.hits[i].Step <= m.nextStep + 1; i++)
        {
            var hit = m.hits[i];
            if (hit.Step < m.nextStep || m.matchedHits.Contains(i) || !hit.Target.Equals(__3.Id) ||
                !hit.Source.Equals(__2.SourceEntityId) || hit.Kind != __2.Type || hit.SourceKey != __2.Id) continue;
            if (hit.Step > m.nextStep && ++m.earlyHits == 1)
                m.LoggerInstance.Msg($"Matched one-update-early {hit.Kind} on {__3.GetName()}: replay {m.nextStep + 1}, recorded {hit.Step + 1}.");
            m.matchedHits.Add(i);
            while (m.matchedHits.Remove(m.nextHit)) m.nextHit++;
            __4 = hit.Damage;
            __7 = hit.Crit;
            return;
        }
        string expected = m.nextHit >= m.hits.Count ? "end of hit trace" :
            $"update {m.hits[m.nextHit].Step + 1}, target {m.hits[m.nextHit].Target}, source {m.hits[m.nextHit].Source}, kind {m.hits[m.nextHit].Kind}/{m.hits[m.nextHit].SourceKey}";
        int same = m.hits.FindIndex(m.nextHit, h => h.Target.Equals(__3.Id) && h.Source.Equals(__2.SourceEntityId) && h.Kind == __2.Type && h.SourceKey == __2.Id);
        string matchingStep = same < 0 ? "none remaining" : (m.hits[same].Step + 1).ToString();
        m.hitMismatch ??= $"Unexpected hit at update {m.nextStep + 1} on {__3.GetName()} ({__3.Id}), source {__2.SourceEntityId}, kind {__2.Type}/{__2.Id}; next recorded: {expected}; next matching attack: {matchingStep}.";
    }

    private void MeasureBars()
    {
        if (!combatHud || !combatHud._gameCamera || combatHud._healthBars == null) return;
        foreach (var pair in originalModels)
        {
            var view = pair.Value;
            if (!view || hudGeometry.ContainsKey(view.EntityId) ||
                !combatHud._healthBars.TryGetValue(view.EntityId, out var bar) || !bar || !bar.isActiveAndEnabled) continue;
            var img = bar._healthBarImage;
            if (!img || !img.canvas || !img.gameObject.activeInHierarchy) continue;
            var canvas = img.canvas.rootCanvas;
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var r = img.rectTransform;
            var a = RectTransformUtility.WorldToScreenPoint(camera, r.TransformPoint(r.rect.min));
            var b = RectTransformUtility.WorldToScreenPoint(camera, r.TransformPoint(r.rect.max));
            var size = new Vector2(Mathf.Abs(b.x-a.x)/Screen.width, Mathf.Abs(b.y-a.y)/Screen.height);
            if (size.x <= 0 || size.y <= 0) continue;
            var location = view.View ? view.View.transform.position : view.transform.position;
            var v = combatHud._gameCamera.WorldToViewportPoint(location);
            var center = (a+b)*0.5f;
            hudGeometry[view.EntityId] = (new Vector2(center.x/Screen.width-v.x, center.y/Screen.height-v.y), size);
        }
    }
    private static void BeforeUpdate(SimulationRunner __instance)
    {
        var m = instance;
        if (m == null || __instance.Pointer != m.runner) return;
        m.captureIds = !m.invalid && m.result == SimulationResult.None;
        if (!m.captureIds) return;
        try
        {
            var entities = __instance.FrameWrapper.Entities;
            if (m.capturedClocks + entities.Count > 131072)
                throw new InvalidOperationException("Combat timer recording limit reached.");
            var clocks = new (EntityId, TimingComponent, FsmComponent, int, int)[entities.Count];
            for (int i = 0; i < clocks.Length; i++)
            {
                var fighter = entities[i];
                if(m.steps.Count==0 && fighter.IsHero)
                {
                    var stats=fighter.Stats;
                    try
                    {
                        if(m.combatHud && m.combatHud._gameRegistryReader is {} registry && registry.TryGetHeroData(fighter.Id,out var holder) && holder?.Stats is {} entryStats) stats=entryStats;
                    }
                    catch(NullReferenceException) { /* The registry can still be binding on the first update. */ }
                    catch(Il2CppInterop.Runtime.Il2CppException) { /* Use the pre-update simulation stats. */ }
                    m.openingAttributes[fighter.Id]=Attributes(stats);
                }
                clocks[i] = (fighter.Id, fighter.Timing, fighter.Fsm, fighter.Stats.Mana, fighter.Stats.LockedMana);
            }
            m.capturedClocks += clocks.Length;
            m.clocksBeforeUpdate.Add(clocks);
            m.rngBeforeUpdate.Add(m.originalRng == null ? null : m.originalRng._session);
        }
        catch (Exception error)
        {
            m.captureIds = false;
            m.invalid = true;
            m.LoggerInstance.Warning($"Combat timer capture unavailable at update {m.steps.Count + 1}: {error}");
        }
    }

    private static void RunnerUpdated(SimulationRunner __instance, FP __0)
    {
        var m = instance;
        if (m == null || __instance.Pointer != m.runner || !m.captureIds) return;
        m.captureIds = false;
        try
        {
            if (m.steps.Count >= 65536 || __0.RawValue < 0) { m.invalid = true; return; }
            var frame = __instance.FrameWrapper;
            foreach (var e in frame.Entities)
            {
                var hp = (e.Stats.Health, e.CurrentHealth, e.IsAlive(), e.Stats.Mana, e.Stats.LockedMana);
                bool known=m.originalHp.TryGetValue(e.Id,out var previous);
                if(known && previous==hp) continue;
                if(!hp.Item3 && (!known || previous.Alive)) m.RecordCombatantEvent(e,frame.TimeSinceStart.RawValue,true);
                if (m.hpChanges.Count >= 262144) { m.invalid = true; return; }
                m.originalHp[e.Id] = hp;
                m.hpChanges.Add((m.steps.Count, e.Id, hp.Item1, hp.Item2, hp.Item3, hp.Item4, hp.Item5));
            }
            if (m.steps.Count == 1 || (m.steps.Count == 8 && m.fightMusicState == null))
            {
                try { m.fightMusicState = m.ReadMusic(); }
                catch (Exception error) { m.LoggerInstance.Warning($"Fight music capture unavailable: {error.Message}"); }
            }
            m.steps.Add((__0, frame.TimeSinceStart.RawValue, frame.DamageDealtByPlayer, RosterStamp(frame)));
            m.CaptureDamageHistory(frame);
            m.result = frame.Result;
            if (m.result != SimulationResult.None) m.terminalCaptureAt = UnityEngine.Time.unscaledTime;
            if (m.steps.Count == 1 || m.steps.Count % 30 == 0 || m.result != SimulationResult.None)
            {
                RememberViews(m.originalViews, m.originalModels);
                m.MeasureBars();
            }
            if (m.replayButton && m.HasRecording())
            {
                m.replayButton.interactable = true;

            }
        }
        catch (Exception error) { m.invalid = true; m.LoggerInstance.Warning($"Replay trace unavailable: {error.Message}"); }
    }

    private static (uint Ids, uint Hp, uint Mana, uint Cells) RosterStamp(ReadOnlyFrame frame)
    {
        uint ids = 0, hp = 0, mana = 0, cells = 0;
        foreach (var entity in frame.Entities)
        {
            uint id = unchecked((uint)entity.Id.GetHashCode());
            ids ^= id;
            hp ^= unchecked((id ^ (uint)entity.CurrentHealth) * 16777619u);
            mana ^= unchecked((id ^ (uint)entity.CurrentMana) * 16777619u);
            var cell = entity.CellPosition;
            cells ^= unchecked(((id ^ (uint)cell.x) * 16777619u ^ (uint)cell.y) * 16777619u);
        }
        return (ids, hp, mana, cells);
    }
    private static bool BeforeGuid(GuidFactory __instance, ref Il2CppSystem.Guid __result, out bool __state)
    {
        var m = instance;
        __state = false;
        if (m == null) return true;
        if (m.privateFactory != null && __instance.Pointer == m.privateFactory.Pointer)
        {
            if (m.nextId < m.ids.Count) __result = m.ids[m.nextId++].Value;
            else
            {
                int ordinal = ++m.privateIdCount;
                __result = new Il2CppSystem.Guid($"{m.openingSeed:x8}-4752-5554-{(m.nextStep >> 16):x4}-{(m.nextStep & 65535):x4}{ordinal:x8}");
                if (ordinal == 1)
                    m.LoggerInstance.Msg($"Private replay requested an additional ID at update {m.nextStep + 1}.");
            }
            return false;
        }
        if (m.captureIds && m.liveFactory != null && __instance.Pointer == m.liveFactory.Pointer)
        {
            m.guidDepth++;
            __state = true;
        }
        return true;
    }

    private static void AfterGuid(bool __state, Il2CppSystem.Guid __result)
    {
        var m = instance;
        if (!__state || m == null || --m.guidDepth != 0) return;
        if (m.ids.Count >= 65536) m.invalid = true;
        else m.ids.Add((__result, m.runner == IntPtr.Zero ? -1 : m.steps.Count + 1));
    }
    private readonly Dictionary<EntityId, HeroId> heroMapping = new();
    private readonly List<(int Step, EffectKeywordView View, FlashType Flash)> flashes = new();
    private readonly List<(int Step, Image Image, float Progress, Color Color, bool Visible)> fills = new();
    private readonly Dictionary<int,(float, Color, bool)> lastFill = new();
    private readonly Dictionary<int,(Image Image, float Progress, Color Color, bool Visible)> resultFills = new();
    private readonly List<Renderer> recapRenderers = new();
    private EffectKeywordView[] trackedEffects = Array.Empty<EffectKeywordView>();
    private int fillIndex, flashIndex;

    private static void MapHero(EntityId __0, HeroId __1)
    {
        if (instance != null && !instance.playing) instance.heroMapping[__0] = __1;
    }

    private static void RecordFlash(EffectKeywordView __instance, FlashType __0)
    {
        var m = instance;
        if (m != null && m.runner != IntPtr.Zero && m.result == SimulationResult.None && !m.playing && m.flashes.Count < 65536)
            m.flashes.Add((m.steps.Count, __instance, __0));
    }

    private sealed class ClipTrack
    {
        public readonly List<(int Step, int State, float Phase, bool Transition)> Samples = new();
        public int Cursor;
    }

    private readonly Dictionary<EntityId,ClipTrack> recordedClips = new();
    private int clipSampleCount, sampledStep = -1;

    private BattleSpeedController fightSpeedControl;
    private readonly List<float> presentationIntervals = new();
    private float pendingPresentationTime;
    private bool timingClosed;
    private double liveFrameAt, replayFrameAt, originalActiveSeconds, replayActiveSeconds;
    private float captureRateMin = float.MaxValue, captureRateMax;

    private void CapturePresentationClock()
    {
        if (timingClosed || !fightSpeedControl || fightSpeedControl._timescaleDataReader == null) return;
        float rate = fightSpeedControl._timescaleDataReader.BaseTimescale;
        double now = UnityEngine.Time.realtimeSinceStartupAsDouble;
        double elapsed = Math.Max(0, now - liveFrameAt);
        liveFrameAt = now;
        if (rate <= 0 || UnityEngine.Time.timeScale <= 0) return;
        captureRateMin = Math.Min(captureRateMin, rate);
        captureRateMax = Math.Max(captureRateMax, rate);
        originalActiveSeconds += elapsed;
        pendingPresentationTime += (float)elapsed * rate;
        int count = steps.Count - presentationIntervals.Count;
        if (count <= 0) return;
        float interval = pendingPresentationTime / count;
        for (int i = 0; i < count; i++) presentationIntervals.Add(interval);
        pendingPresentationTime = 0;
        timingClosed = result != SimulationResult.None;
    }
    private void CaptureClipPhases()
    {
        if (!originalViews || sampledStep == steps.Count || clipSampleCount >= 262144) return;
        sampledStep = steps.Count;
        foreach (var fighter in originalViews._entityViews.Values)
        {
            if (!fighter || !fighter.View) continue;
            var animator = fighter.View.Animator;
            if (!animator || !animator.isActiveAndEnabled || animator.layerCount == 0) continue;
            var state = animator.GetCurrentAnimatorStateInfo(0);
            if (state.fullPathHash == 0) continue;
            if (!recordedClips.TryGetValue(fighter.EntityId, out var track))
                recordedClips[fighter.EntityId] = track = new ClipTrack();
            track.Samples.Add((sampledStep, state.fullPathHash, state.normalizedTime, animator.IsInTransition(0)));
            clipSampleCount++;
        }
    }

    private void SyncClipPhases()
    {
        foreach (var fighter in replayViews._entityViews.Values)
        {
            if (!fighter || !fighter.View || originalModels.ContainsKey(fighter.GetInstanceID()) ||
                !recordedClips.TryGetValue(fighter.EntityId, out var track)) continue;
            var animator = fighter.View.Animator;
            if (!animator || !animator.isActiveAndEnabled || animator.layerCount == 0) continue;
            var samples = track.Samples;
            while (track.Cursor + 1 < samples.Count && samples[track.Cursor + 1].Step <= nextStep) track.Cursor++;
            var sample = samples[track.Cursor];
            if (sample.Step > nextStep || sample.Transition || animator.IsInTransition(0)) continue;
            float phase = sample.Phase;
            if (track.Cursor + 1 < samples.Count)
            {
                var after = samples[track.Cursor + 1];
                if (after.State == sample.State && !after.Transition && after.Phase >= phase)
                    phase = Mathf.Lerp(phase, after.Phase, (float)(nextStep - sample.Step) / (after.Step - sample.Step));
            }
            else if (sample.Step != nextStep) continue;
            var actual = animator.GetCurrentAnimatorStateInfo(0);
            if ((actual.fullPathHash != sample.State || phase - actual.normalizedTime > .04f) &&
                animator.HasState(0, sample.State))
                animator.Play(sample.State, 0, phase);
        }
    }
    // Preserve the pose Unity actually rendered, including blended attack windups.
    private struct BonePose
    {
        public Vector3 Position, Scale;
        public Quaternion Rotation;
    }
    private sealed class FighterPose
    {
        public Transform[] Source, Destination;
        public string[] Names;
        public int SourceId, DestinationId, Cursor, SkeletonLength;
        public readonly List<(int Step, BonePose[] Bones)> Frames = new();
    }
    private readonly Dictionary<EntityId,FighterPose> poses = new();
    private int poseBones, poseStep = -1;

    private static Transform[] RigBones(SkinnedMeshRenderer mesh, Transform fighter)
    {
        var bones = new List<Transform>();
        foreach (var bone in mesh.bones) bones.Add(bone);
        // Model growth can be applied above the skeleton or to the renderer itself.
        void IncludeParents(Transform node)
        {
            if (!node || (node != fighter && !node.IsChildOf(fighter))) return;
            while (node)
            {
                if (!bones.Contains(node)) bones.Add(node);
                if (node == fighter) break;
                node = node.parent;
            }
        }
        IncludeParents(mesh.rootBone);
        IncludeParents(mesh.transform);
        return bones.ToArray();
    }
    private void CapturePoses()
    {
        if (!originalViews || poseStep == steps.Count || poseBones >= 2000000) return;
        poseStep = steps.Count;
        foreach (var fighter in originalViews._entityViews.Values)
        {
            var mesh = fighter && fighter.View ? fighter.View.TargetSkinnedMeshRenderer : null;
            if (!mesh || !mesh.enabled) continue;
            if (!poses.TryGetValue(fighter.EntityId, out var rig))
            {
                poses[fighter.EntityId] = rig = new FighterPose { SourceId = mesh.GetInstanceID(), SkeletonLength = mesh.bones.Length, Source = RigBones(mesh, fighter.transform) };
                rig.Names = Array.ConvertAll(rig.Source, bone => bone ? bone.name : null);
            }
            if (rig.SourceId != mesh.GetInstanceID() || rig.Source.Length == 0) continue;
            var frame = new BonePose[rig.Source.Length];
            for (int i = 0; i < frame.Length; i++)
            {
                var bone = rig.Source[i];
                if (bone) frame[i] = new BonePose { Position = bone.localPosition, Rotation = bone.localRotation, Scale = bone.localScale };
            }
            rig.Frames.Add((poseStep, frame));
            poseBones += frame.Length;
        }
    }

    private void ApplyRecordedPoses()
    {
        if (!replayViews || nextStep >= steps.Count) return;
        foreach (var fighter in replayViews._entityViews.Values)
        {
            if (!fighter || !fighter.View || originalModels.ContainsKey(fighter.GetInstanceID()) ||
                !poses.TryGetValue(fighter.EntityId, out var rig) || rig.Frames.Count == 0) continue;
            var mesh = fighter.View.TargetSkinnedMeshRenderer;
            if (!mesh || !mesh.enabled) continue;
            if (rig.DestinationId != mesh.GetInstanceID())
            {
                rig.DestinationId = mesh.GetInstanceID();
                var bones = RigBones(mesh, fighter.transform);
                rig.Destination = bones.Length == rig.Source.Length ? bones : null;
                for (int i = 0; rig.Destination != null && i < bones.Length; i++)
                    if (!bones[i] || bones[i] == rig.Source[i] || bones[i].name != rig.Names[i])
                        bones[i] = null;
            }
            if (rig.Destination == null) continue;
            var frames = rig.Frames;
            while (rig.Cursor + 1 < frames.Count && frames[rig.Cursor + 1].Step <= nextStep) rig.Cursor++;
            var a = frames[rig.Cursor];
            var b = frames[Math.Min(rig.Cursor + 1, frames.Count - 1)];
            bool withinPose = nextStep >= a.Step && nextStep <= b.Step;
            float t = b.Step == a.Step ? 0 : (float)(nextStep - a.Step) / (b.Step - a.Step);
            for (int i = 0; i < rig.Destination.Length; i++)
            {
                var bone = rig.Destination[i];
                if (!bone) continue;
                bone.localScale = Vector3.Lerp(a.Bones[i].Scale, b.Bones[i].Scale, t);
                if (!withinPose || i >= rig.SkeletonLength) continue;
                bone.localPosition = Vector3.Lerp(a.Bones[i].Position, b.Bones[i].Position, t);
                bone.localRotation = Quaternion.Slerp(a.Bones[i].Rotation, b.Bones[i].Rotation, t);
            }
        }
    }
    public override void OnLateUpdate()
    {
        if (playing) { ApplyRecordedPoses(); return; }
        if (runner == IntPtr.Zero || invalid) return;
        CapturePresentationClock();
        if (result != SimulationResult.None)
        {
            if (terminalCaptureAt >= 0 && !terminalNumbersClosed)
            {
                numberTail = Mathf.Clamp(UnityEngine.Time.unscaledTime - terminalCaptureAt, 0f, 3f);
                CaptureDamageNumbers();
                if (panel || numberTail >= 3f)
                {
                    foreach (int slot in shownNumbers)
                        numberSamples.Add((steps.Count, numberTail, slot, null, default, 0, default, 0));
                    terminalNumbersClosed = true;
                }
            }
            return;
        }
        CapturePoses();
        CaptureClipPhases();
        CaptureDamageNumbers();
        foreach (var v in trackedEffects) SampleFill(v);
    }

    private readonly Dictionary<int,Material> fightMaterials = new();
    private void SampleFill(EffectKeywordView v)
    {
        if (!v || !v.isActiveAndEnabled || !v._fillImage) return;
        var img = v._fillImage;
        var mat = v._fillMaterialInstance;
        bool shaderFill = mat && mat.HasProperty(EffectKeywordView.FillProgressPropertyID);
        if (!shaderFill && img.type != Image.Type.Filled) return;
        var state = (shaderFill ? mat.GetFloat(EffectKeywordView.FillProgressPropertyID) : img.fillAmount,
            shaderFill ? mat.GetColor(EffectKeywordView.FillColorPropertyID) : img.color, img.gameObject.activeSelf && img.enabled);
        int id = img.GetInstanceID();
        if (lastFill.TryGetValue(id, out var last) && last.Equals(state)) return;
        if (fills.Count >= 262144) return;
        fightMaterials[id] = mat;
        lastFill[id] = state;
        fills.Add((steps.Count, img, state.Item1, state.Item2, state.Item3));
    }

    private readonly Dictionary<int,(Material Original, Material Replay, bool Enabled)> replayMaterials = new();
    private void UpdateEffectViews()
    {
        while (fillIndex < fills.Count && fills[fillIndex].Step <= nextStep)
        {
            var f = fills[fillIndex++];
            if (!f.Image) continue;
            int id = f.Image.GetInstanceID();
            if (!replayMaterials.TryGetValue(id, out var materials))
            {
                if (!fightMaterials.TryGetValue(id, out var source)) continue;
                materials = (f.Image.material, source ? new Material(source) : null, f.Image.enabled);
                replayMaterials.Add(id, materials);
                resultFills[id] = (f.Image, f.Image.fillAmount, f.Image.color, f.Image.gameObject.activeSelf);
                if (materials.Replay) f.Image.material = materials.Replay;
            }
            var mat = materials.Replay;
            f.Image.enabled = true;
            if (mat && mat.HasProperty(EffectKeywordView.FillProgressPropertyID))
            {
                mat.SetFloat(EffectKeywordView.FillProgressPropertyID, f.Progress);
                mat.SetColor(EffectKeywordView.FillColorPropertyID, f.Color);
            }
            else
            {
                f.Image.fillAmount = f.Progress;
                f.Image.color = f.Color;
            }
            f.Image.gameObject.SetActive(f.Visible);
        }
        while (flashIndex < flashes.Count && flashes[flashIndex].Step <= nextStep)
        {
            var f = flashes[flashIndex++];
            if (f.View && f.View.isActiveAndEnabled) f.View.Flash(f.Flash);
        }
    }
    private RectTransform nativeCardRect;
    private readonly List<(int Step, float Tail, int Slot, string Text, Color Color, float Size, Vector2 Position, float Scale)> numberSamples = new();
    private readonly HashSet<int> shownNumbers = new(), currentNumbers = new();
    private readonly Dictionary<int,TextMeshProUGUI> numberLabels = new();
    private int numberIndex;
    private float terminalCaptureAt = -1, numberTail;
    private bool terminalNumbersClosed;
    private readonly Dictionary<int,DamageTextView> observedNumbers = new();
    private static void NumberShown(DamageTextView __instance)
    {
        var m = instance;
        if (m != null && m.runner != IntPtr.Zero && !m.playing && !m.panel && __instance)
            m.observedNumbers[__instance.GetInstanceID()] = __instance;
    }

    private void CaptureDamageNumbers()
    {
        if (numberSamples.Count >= 262144) return;
        currentNumbers.Clear();
        if (result == SimulationResult.None && combatHud && combatHud._healthBars != null)
            foreach (var fighter in originalModels.Values)
                if (fighter && combatHud._healthBars.TryGetValue(fighter.EntityId, out var bar) && bar)
                    CaptureStacks(fighter.EntityId, bar);
        foreach (var view in observedNumbers.Values)
            if (view && view.isActiveAndEnabled) CaptureNumber(view);
        foreach (int slot in shownNumbers)
            if (!currentNumbers.Contains(slot)) numberSamples.Add((steps.Count, numberTail, slot, null, default, 0, default, 0));
        shownNumbers.Clear();
        shownNumbers.UnionWith(currentNumbers);
    }

    private void CaptureNumber(DamageTextView view)
    {
        var label = view ? view._damageText : null;
        if (!label || !label.isActiveAndEnabled || !label.canvas || string.IsNullOrEmpty(label.text)) return;
        var canvas = label.canvas.rootCanvas;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var rect = label.rectTransform;
        var center = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center));
        var unit = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center + Vector2.up));
        int slot = view.GetInstanceID();
        if (!currentNumbers.Add(slot)) return;
        var color = label.color;
        color.a *= label.canvasRenderer.GetInheritedAlpha();
        numberSamples.Add((steps.Count, numberTail, slot, label.text, color, label.fontSize,
            new Vector2(center.x / Screen.width, center.y / Screen.height), Vector2.Distance(unit, center) / Screen.height));
    }

    private void DrawDamageNumbers(float tail = 0)
    {
        while (numberIndex < numberSamples.Count && numberSamples[numberIndex].Step <= nextStep && numberSamples[numberIndex].Tail <= tail)
        {
            var sample = numberSamples[numberIndex++];
            numberLabels.TryGetValue(sample.Slot, out var label);
            if (sample.Text == null)
            {
                if (label) label.gameObject.SetActive(false);
                continue;
            }
            if (!label)
            {
                var template = battleUi._healthBarPrefab._damageTextPrefab._damageText;
                label = CreateLabel(replayOverlay.transform, template, 20);
                label.fontSharedMaterial = template.fontSharedMaterial;
                label.spriteAsset = template.spriteAsset;
                label.fontStyle = template.fontStyle;
                label.richText = true;
                label.alignment = TextAlignmentOptions.Center;
                label.rectTransform.sizeDelta = new Vector2(300,100);
                numberLabels.Add(sample.Slot, label);
            }
            label.gameObject.SetActive(true);
            label.text = sample.Text;
            label.color = sample.Color;
            label.fontSize = sample.Size;
            var r = label.rectTransform;
            r.anchorMin = r.anchorMax = sample.Position;
            r.anchoredPosition = Vector2.zero;
            r.localScale = Vector3.one * (sample.Scale * replayOverlay.GetComponent<RectTransform>().rect.height);
        }
    }
    private void RestoreCombatPresentation()
    {
        // A pinned results card can remain visible after its owning panel has faded out.
        foreach (var card in UnityEngine.Object.FindObjectsOfType<HeroCardView>())
        {
            var cardRect = card.GetComponent<RectTransform>();
            if (cardRect && card._nameText && card._nameText.canvasRenderer.GetInheritedAlpha() > .01f &&
                (!nativeCardRect || cardRect.position.x > nativeCardRect.position.x)) nativeCardRect = cardRect;
            foreach (var graphic in card.GetComponentsInChildren<Graphic>(true))
                if (graphic.enabled) { resultBackdrops.Add(graphic); graphic.enabled = false; }
        }
        foreach (var r in panel.GetComponentsInChildren<Renderer>(true))
            if (r && r.enabled && !r.forceRenderingOff) { recapRenderers.Add(r); r.forceRenderingOff = true; }
        foreach (var g in panel.GetComponentsInChildren<Graphic>(true))
            if (g && g.enabled) { resultBackdrops.Add(g); g.enabled = false; }
        foreach (var g in UnityEngine.Object.FindObjectsOfType<Graphic>())
        {
            if (!g.isActiveAndEnabled || combatGraphics.Contains(g.GetInstanceID()) || !g.canvas) continue;
            var rect = g.rectTransform.rect;
            var root = g.canvas.rootCanvas.GetComponent<RectTransform>().rect;
            if (rect.width < root.width * 0.8f || rect.height < root.height * 0.8f) continue;
            string name = (g.name + " " + g.material.name + " " + g.material.shader.name).ToLowerInvariant();
            if (!(name.Contains("blur") || name.Contains("backdrop") || name.Contains("dimmer") || name.Contains("darken"))) continue;
            resultBackdrops.Add(g);
            g.enabled = false;
        }
        foreach (var volume in UnityEngine.Object.FindObjectsOfType<UnityEngine.Rendering.Volume>())
        {
            if (!volume.isActiveAndEnabled) continue;
            combatVolumes.TryGetValue(volume.GetInstanceID(), out var weight);
            if (Mathf.Approximately(weight, volume.weight)) continue;
            resultVolumes.Add((volume, volume.weight));
            volume.weight = weight;
        }
    }
    private static void ResultsShown(BattleResultPanelView __instance)
    {
        var mod = instance;
        if (mod == null || mod.panel == __instance) return;
        try { mod.AddReplayButton(__instance); }
        catch (Exception error)
        {
            mod.Clear();
            mod.LoggerInstance.Warning($"Replay button unavailable: {error}");
        }
    }

    private static void ResultsHidden(BattleResultPanelView __instance)
    {
        var mod = instance;
        if (mod != null && mod.panel == __instance) mod.Clear();
    }

    private void AddReplayButton(BattleResultPanelView view)
    {
        if (panel) Clear();
        var layout = view._buttonContainerLayoutGroup;
        var title = view.PanelTitleText;
        if (!layout || !title || !view.ProceedButton) return;

        panel = view;
        BuildActionRow(view.ProceedButton, false);
    }

    private void BuildActionRow(Button proceed, bool leaderboard)
    {
        Canvas.ForceUpdateCanvases();
        proceedRect = proceed.GetComponent<RectTransform>();
        oldMin = proceedRect.anchorMin;
        oldMax = proceedRect.anchorMax;
        oldSize = proceedRect.sizeDelta;
        oldPosition = proceedRect.anchoredPosition;
        var bounds = proceedRect.rect;
        summaryRow = CreateRect("Dillyrun.ResultActions", proceedRect.parent);
        var row = summaryRow.GetComponent<RectTransform>();
        row.SetSiblingIndex(proceedRect.GetSiblingIndex());
        row.pivot = proceedRect.pivot;
        row.anchorMin = oldMin;
        row.anchorMax = oldMax;
        row.sizeDelta = oldSize;
        row.anchoredPosition = oldPosition;
        var sizing = summaryRow.AddComponent<LayoutElement>();
        sizing.preferredWidth = bounds.width;
        sizing.preferredHeight = bounds.height;
        proceedRect.SetParent(row, false);
        Stretch(proceedRect);
        proceedRect.anchorMin = new Vector2(.25f, 0);
        proceedRect.offsetMin = new Vector2(3, 0);
        var root = CreateRect("Dillyrun.ReplayFight", row);
        var rect = root.GetComponent<RectTransform>();
        Stretch(rect);
        rect.anchorMax = new Vector2(.25f, 1);
        rect.offsetMax = new Vector2(-3, 0);
        replayButton = StyledButton(root, proceed, proceed.GetComponent<Image>());
        root.AddComponent<RectMask2D>();
        CopyButtonArt(proceedRect, rect);
        if (!leaderboard) GreenFill(rect, 6);
        else if (proceed.targetGraphic?.TryCast<Image>() is Image art) root.GetComponent<Image>().color = art.color;
        var highlight = CreateRect("Replay highlight", rect).AddComponent<Image>();
        Stretch(highlight.rectTransform);
        highlight.raycastTarget = false;
        var colors = replayButton.colors;
        colors.normalColor = Color.clear;
        colors.highlightedColor = new Color(1f, .96f, .75f, .18f);
        colors.selectedColor = colors.highlightedColor;
        colors.pressedColor = new Color(0, 0, 0, .22f);
        colors.disabledColor = new Color(0, 0, 0, .45f);
        replayButton.targetGraphic = highlight;
        replayButton.colors = colors;
        replayButton.transition = Selectable.Transition.ColorTint;
        var icon = CreateRect("Repeat", rect);
        icon.transform.localScale = Vector3.one * 1.5f;
        DrawRepeat(icon.transform);
        bool available = HasRecording();
        replayButton.interactable = available;
        replayButton.onClick.AddListener((UnityAction)(Action)BeginReplay);
        if (!leaderboard) AddStatsTab();
    }

    private static GameObject CreateRect(string name, Transform parent)
    {
        var obj = new GameObject(name, new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppSystem.Type>(
            new[] { Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>() }));
        if (parent) obj.transform.SetParent(parent, false);
        return obj;
    }

    private static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }

    private static void PlaceBeside(GameObject root, float width)
    {
        root.AddComponent<LayoutElement>().ignoreLayout = true;
        var rect = root.GetComponent<RectTransform>();
        rect.anchorMin = new Vector2(0, 0);
        rect.anchorMax = new Vector2(0, 1);
        rect.pivot = new Vector2(1, .5f);
        rect.sizeDelta = new Vector2(width, 0);
        rect.anchoredPosition = new Vector2(-3, 0);
    }

    // Icons use the same UI coordinate space as the native button and need no font glyphs.
    private static void IconStroke(Transform parent, Vector2 from, Vector2 to, float width)
    {
        var stroke = CreateRect("Icon stroke", parent).AddComponent<Image>();
        stroke.raycastTarget = false;
        stroke.color = new Color(.97f, .94f, .78f);
        var rect = stroke.rectTransform;
        var direction = to - from;
        rect.anchoredPosition = (from + to) * .5f;
        rect.sizeDelta = new Vector2(direction.magnitude + .4f, width);
        rect.localRotation = Quaternion.Euler(0, 0, Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg);
    }

    private static void DrawRepeat(Transform parent)
    {
        var previous = new Vector2(7, 0);
        for (int i = 1; i <= 20; i++)
        {
            float angle = -i * 300f / 20f * Mathf.Deg2Rad;
            var next = new Vector2(7 * Mathf.Cos(angle), 7 * Mathf.Sin(angle));
            IconStroke(parent, previous, next, 2);
            previous = next;
        }
        IconStroke(parent, previous, previous + new Vector2(-4, 1), 2);
        IconStroke(parent, previous, previous + new Vector2(-1, -4), 2);
    }
    // Rebuild the decorative image hierarchy without duplicating Proceed's callbacks.
    private static void CopyButtonArt(RectTransform source, RectTransform destination)
    {
        for (int i = 0; i < source.childCount; i++)
        {
            var child = source.GetChild(i).TryCast<RectTransform>();
            if (!child || !child.gameObject.activeSelf || child.GetComponent<TextMeshProUGUI>()) continue;
            var node = CreateRect(child.name, destination);
            var rect = node.GetComponent<RectTransform>();
            rect.pivot = child.pivot;
            rect.anchorMin = child.anchorMin;
            rect.anchorMax = child.anchorMax;
            rect.sizeDelta = child.sizeDelta;
            rect.anchoredPosition = child.anchoredPosition;
            rect.localRotation = child.localRotation;
            rect.localScale = child.localScale;
            var art = child.GetComponent<Image>();
            if (art && art.enabled)
            {
                var image = node.AddComponent<Image>();
                image.sprite = art.overrideSprite;
                image.type = art.type;
                image.material = art.material;
                image.color = art.color;
                image.pixelsPerUnitMultiplier = art.pixelsPerUnitMultiplier;
                image.raycastTarget = false;
            }
            CopyButtonArt(child, rect);
        }
    }
    private static CanvasGroup GreenFill(Transform parent, float inset)
    {
        var fill = CreateRect("Green button face", parent);
        var rect = fill.GetComponent<RectTransform>();
        Stretch(rect);
        rect.offsetMin = Vector2.one * inset;
        rect.offsetMax = -Vector2.one * inset;
        var group = fill.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
        for (int i = 0; i < 16; i++)
        {
            var stripe = CreateRect("Gradient", rect).AddComponent<Image>();
            stripe.raycastTarget = false;
            Stretch(stripe.rectTransform);
            stripe.rectTransform.anchorMin = new Vector2(i / 16f, 0);
            stripe.rectTransform.anchorMax = new Vector2((i + 1) / 16f, 1);
            stripe.color = Color.Lerp(new Color(.10f,.21f,.23f), new Color(.10f,.56f,.42f), i / 15f);
        }
        return group;
    }
    private static Button StyledButton(GameObject root, Selectable template, Image art)
    {
        var button = root.AddComponent<Button>();
        var image = root.AddComponent<Image>();
        image.color = new Color(.10f, .20f, .18f);
        if (art && art.sprite && art.color.a > .1f)
        {
            image.sprite = art.sprite;
            image.type = art.type;
            image.material = art.material;
            image.color = art.color;
        }
        button.targetGraphic = image;
        button.colors = template.colors;
        button.spriteState = template.spriteState;
        button.transition = template.transition == Selectable.Transition.SpriteSwap
            ? Selectable.Transition.SpriteSwap : Selectable.Transition.ColorTint;
        return button;
    }
    private static TextMeshProUGUI CreateLabel(Transform parent, TextMeshProUGUI template, int fontSize)
    {
        var label = CreateRect("Label", parent).AddComponent<TextMeshProUGUI>();
        label.font = template.font;
        label.fontSize = fontSize;
        label.raycastTarget = false;
        label.richText = false;
        return label;
    }
    private bool HasRecording() =>
        (result == SimulationResult.Victory || result == SimulationResult.Defeat)
        && !invalid && originalConfig != null && liveFactory != null && steps.Count > 0 && originalViews;

    private void BeginReplay()
    {
        if (playing || !panel || !replayButton || !HasRecording()) return;

        replayButton.interactable = false;
        try { (music ?? voiceService)?._audioService?.PlayOneShot(Il2CppEmber.Balancing.Audio.SfxType.UiInGameButtonClick, Vector3.zero); }
        catch (Exception error) { LoggerInstance.Warning($"Replay click sound: {error.Message}"); }
        string stage = "locking the results controls";
        try
        {
            replayBlocker = panel.GetComponent<CanvasGroup>();
            ownsBlocker = !replayBlocker;
            if (ownsBlocker) replayBlocker = panel.gameObject.AddComponent<CanvasGroup>();
            if (!replayBlocker) throw new InvalidOperationException("Results CanvasGroup unavailable.");
            wasInteractable = replayBlocker.interactable;
            previousAlpha = replayBlocker.alpha;
            replayBlocker.interactable = false;
            replayBlocker.alpha = 0f;
            stage = "creating the replay canvas";
            RestoreCombatPresentation();
            CreateOverlay();
            stage = "preparing native battle views";
            viewRoot = new GameObject("Dillyrun.BattleViews");
            viewRoot.transform.SetParent(originalViews.transform.parent, false);
            viewRoot.transform.localPosition = originalViews.transform.localPosition;
            viewRoot.transform.localRotation = originalViews.transform.localRotation;
            viewRoot.transform.localScale = originalViews.transform.localScale;
            replayViews = viewRoot.AddComponent<EntityUpdater>();
            HideOriginalViews();
            battleUi = combatHud ? combatHud : UnityEngine.Object.FindObjectOfType<BattleUIController>(true);
            hpIndex = corrections = nextHit = earlyHits = 0;
            matchedHits.Clear();
            hitMismatch = null;
            expectedHp.Clear();
            loggedBars = false;
            nextStep = nextId = privateIdCount = 0;
            foreach (var track in recordedClips.Values) track.Cursor = 0;
            foreach (var rig in poses.Values) { rig.Cursor = 0; rig.DestinationId = 0; rig.Destination = null; }
            LoggerInstance.Msg($"Replay pose capture: {poses.Count} rigs, {poseBones} bone samples, measured pacing for {presentationIntervals.Count}/{steps.Count} updates.");
            budget = 0;
            speed = speedHud._timescaleDataReader.BaseTimescale;
            stage = "copying native battle inputs";
            var config = new BattleConfig();
            PrepareReplayConfig(config);
            privateFactory = new GuidFactory(liveFactory._netcodeService);
            var refs = new SimulationReferences {
                Balancing = originalReferences.Balancing, ErrorReporting = originalReferences.ErrorReporting,
                GuidFactory = privateFactory.Cast<IGuidFactory>()
            };
            var args = new SimulationRunner.Arguments { BattleConfig = config, SimulationReferences = refs,
                EntityUpdater = replayViews, Record = false };
            stage = $"constructing private frame (heroes={config.HeroDtos?.Length}, enemies={config.EnemyDtos?.Length}, effects={config.EffectDtos?.Length}, relics={config.ActiveRelics?.Length}, balancing={refs.Balancing != null}, guidFactory={refs.GuidFactory != null})";
            startingReplay = true;
            try { privateRunner = SimulationRunner.Start(args); }
            finally { startingReplay = false; }
            if (invalid || privateRunner == null || privateRunner.Pointer == runner)
                throw new InvalidOperationException("Could not reproduce native simulation initialization.");
            replayRng = privateRunner.FrameWrapper?.Frame?.Rng?.TryCast<QtnRandomProvider>();
            if (replayRng != null && originalRng != null && replayRng.Pointer == originalRng.Pointer)
                throw new InvalidOperationException("Replay RNG is shared with the original runner.");
            playing = true;
            PreparePresentation();
            replayFrameAt = UnityEngine.Time.realtimeSinceStartupAsDouble;
            replayActiveSeconds = 0;
            LoggerInstance.Msg($"Replay presentation: storm step {stormStep}, {feedback.Count} visual feedback cues, {shardDrops.Count} shard drops, encounter music {fightBiome}/{fightVariation}.");
            LoggerInstance.Msg($"Replay HUD capture: {fills.Count} fill changes across {lastFill.Count} indicators; {flashes.Count} flashes, {skillCasts.Count} skill casts and {skillHits.Count} skill hits.");
            LoggerInstance.Msg($"Private runner started: {steps.Count} engine updates, {ids.Count} generated IDs, expected {result}.");
        }
        catch (Exception error)
        {
            EndReplay();
            LoggerInstance.Warning($"Replay overlay unavailable while {stage}: {error}");
        }
    }

    private void CreateOverlay()
    {
        var template = panel.PanelTitleText;
        replayOverlay = CreateRect("Dillyrun.ReplayOverlay", null);
        navigation = UnityEngine.Object.FindObjectOfType<NavigationUIController>();
        replayVisibility = replayOverlay.AddComponent<CanvasGroup>();
        var canvas = replayOverlay.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.overrideSorting = true;
        canvas.sortingOrder = short.MaxValue - 1;
        var scale = replayOverlay.AddComponent<CanvasScaler>();
        scale.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scale.referenceResolution = new Vector2(1280, 720);
        replayOverlay.AddComponent<GraphicRaycaster>();

        var background = CreateRect("Background", replayOverlay.transform).AddComponent<Image>();
        Stretch(background.rectTransform);
        background.color = Color.clear;
        var trigger = background.gameObject.AddComponent<EventTrigger>();
        var press = new EventTrigger.Entry { eventID = EventTriggerType.PointerDown };
        press.callback.AddListener((UnityAction<BaseEventData>)(Action<BaseEventData>)(data => {
            var pointer = data.TryCast<PointerEventData>();
            if (pointer != null && pointer.button == PointerEventData.InputButton.Right)
                queuedInspectPoint = pointer.position;
        }));
        trigger.triggers.Add(press);

        battleClock = UnityEngine.Object.FindObjectOfType<BattleTimerController>();
        if (battleClock && battleClock._timerText)
        {
            resultClock = battleClock._timerText.text;
            battleClock.UpdateTimer(0);
        }
        speedHud = UnityEngine.Object.FindObjectOfType<BattleSpeedController>();
        if (!speedHud || !speedHud._autoView || speedHud._timescaleDataReader == null)
            throw new InvalidOperationException("Battle Speed controls are unavailable.");
        var auto = speedHud._autoView;
        pauseRoot = CreateRect("Dillyrun.Pause", auto.transform);
        PlaceBeside(pauseRoot, auto.Toggle.GetComponent<RectTransform>().rect.height);
        var speedSkin = speedHud._speedViews[0];
        var pause = StyledButton(pauseRoot, speedSkin.Toggle, speedSkin._backgroundImage);
        var pauseImage = pause.GetComponent<Image>();
        pauseImage.pixelsPerUnitMultiplier = speedSkin._backgroundImage.pixelsPerUnitMultiplier;
        var restingColor = speedHud._autoOffColor;
        pauseImage.color = restingColor;
        var pauseFill = GreenFill(pauseRoot.transform, 2);
        var pauseIcon = CreateRect("Pause icon", pauseRoot.transform);
        IconStroke(pauseIcon.transform, new Vector2(-3, -5), new Vector2(-3, 5), 2.5f);
        IconStroke(pauseIcon.transform, new Vector2(3, -5), new Vector2(3, 5), 2.5f);
        var playIcon = CreateRect("Resume icon", pauseRoot.transform);
        IconStroke(playIcon.transform, new Vector2(-3, 5), new Vector2(4, 0), 2);
        IconStroke(playIcon.transform, new Vector2(4, 0), new Vector2(-3, -5), 2);
        IconStroke(playIcon.transform, new Vector2(-3, -5), new Vector2(-3, 5), 2);
        playIcon.SetActive(false);
        pause.onClick.AddListener((UnityAction)(Action)(() => {
            paused = !paused;
            pauseImage.color = paused ? speedHud._autoOnColor : restingColor;
            pauseFill.alpha = paused ? .65f : 1f;
            pauseIcon.SetActive(!paused);
            playIcon.SetActive(paused);
        }));
        nativeHudCanvas = auto.GetComponentInParent<Canvas>().rootCanvas;
        foreach (var target in UnityEngine.Object.FindObjectsOfType<TooltipRaycastTarget>())
        {
            if (!target.IsActive || target.TooltipSource == null ||
                (target.TooltipSource.TryCast<Il2CppEmber.Scopes.Application.UI.Tooltips.Sources.ItemEntryTooltipSource>() == null &&
                 target.TooltipSource.TryCast<Il2CppEmber.Scopes.GameRun.Utilities.Tooltips.Sources.ItemInstanceTooltipSource>() == null &&
                 target.TooltipSource.TryCast<Il2CppEmber.Scopes.Application.UI.Tooltips.Sources.AbilityEntryTooltipSource>() == null &&
                 target.TooltipSource.TryCast<Il2CppEmber.Scopes.GameRun.Utilities.Tooltips.Sources.AbilityInstanceTooltipSource>() == null)) continue;
            var rect = target.GetComponent<RectTransform>();
            if (!rect || target.transform.IsChildOf(panel.transform)) continue;
            var proxy = CreateRect("Replay tooltip", replayOverlay.transform);
            var image = proxy.AddComponent<Image>();
            image.color = Color.clear;
            var tooltip = proxy.AddComponent<TooltipRaycastTarget>();
            tooltip.SetSource(target.TooltipSource);
            tooltip._anchor = target.GetAnchor();
            speedTargets.Add((rect, image.rectTransform));
        }
        var skipRoot=CreateRect("Skip replay",pauseRoot.transform);
        PlaceBeside(skipRoot,auto.Toggle.GetComponent<RectTransform>().rect.height);
        var skip=StyledButton(skipRoot,speedSkin.Toggle,speedSkin._backgroundImage);
        GreenFill(skipRoot.transform,2);
        foreach(float x in new[]{-7f,0f})
        {
            IconStroke(skipRoot.transform,new(x,-5),new(x,5),2);
            IconStroke(skipRoot.transform,new(x,5),new(x+6,0),2);
            IconStroke(skipRoot.transform,new(x+6,0),new(x,-5),2);
        }
        skip.onClick.AddListener((UnityAction)(Action)EndReplay);
        AddSpeedTarget(skip,EndReplay);
        AddSpeedTarget(pause, () => pause.onClick.Invoke());
        AddSpeedTarget(auto.Toggle, () => {
            speedHud._timescaleService.SetAutoMode(!speedHud._timescaleDataReader.IsAutoMode.CurrentValue);
            RefreshSpeedSelection();
        });
        var views = speedHud._speedViews;
        for (int i = 0; i < views.Length; i++)
        {
            int index = i;
            AddSpeedTarget(views[i].Toggle, () => {
                speedHud._timescaleService.SetAutoMode(false);
                speedHud._timescaleService.SetBaseTimescale(index);
                RefreshSpeedSelection();
            });
        }
        SyncSpeedTargets();
    }

    private void RefreshSpeedSelection()
    {
        var data = speedHud._timescaleDataReader;
        int index = data.TimescaleIndex.CurrentValue;
        bool automatic = data.IsAutoMode.CurrentValue;
        speedHud.SyncSelectedToggle();
        speedHud.UpdateIndicatorVisibility(index);
        var views = speedHud._speedViews;
        for (int i = 0; i < views.Length; i++)
        {
            views[i].Toggle.SetIsOnWithoutNotify(i == index);
            views[i].SetActiveIndicator(i == index);
        }
        speedHud._autoView.SetColor(automatic ? speedHud._autoOnColor : speedHud._autoOffColor);
    }
    private void AddSpeedTarget(Selectable control, Action click)
    {
        var root = CreateRect("Replay input " + control.name, replayOverlay.transform);
        var image = root.AddComponent<Image>();
        image.color = Color.clear;
        var button = root.AddComponent<Button>();
        button.targetGraphic = image;
        button.transition = Selectable.Transition.None;
        button.onClick.AddListener((UnityAction)(Action)(() => { if (playing) click(); }));
        speedTargets.Add((control.GetComponent<RectTransform>(), image.rectTransform));
    }

    private void SyncSpeedTargets()
    {
        var camera = nativeHudCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : nativeHudCanvas.worldCamera;
        foreach (var (source, target) in speedTargets)
        {
            if (!source || !target) continue;
            var ownCanvas = source.GetComponentInParent<Canvas>();
            var sourceCamera = ownCanvas ? (ownCanvas.rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : ownCanvas.rootCanvas.worldCamera) : camera;
            var bounds = source.rect;
            var min = RectTransformUtility.WorldToScreenPoint(sourceCamera, source.TransformPoint(bounds.min));
            var max = RectTransformUtility.WorldToScreenPoint(sourceCamera, source.TransformPoint(bounds.max));
            target.anchorMin = new Vector2(min.x / Screen.width, min.y / Screen.height);
            target.anchorMax = new Vector2(max.x / Screen.width, max.y / Screen.height);
            target.offsetMin = target.offsetMax = Vector2.zero;
        }
    }
    private void ApplyAnimationSpeed()
    {
        foreach (var pair in replayModels)
        {
            var model = pair.Value;
            if (originalModels.ContainsKey(pair.Key) || !model || !model.View || !model.View.Animator) continue;
            var animator = model.View.Animator;
            animator.updateMode = AnimatorUpdateMode.UnscaledTime;
            animator.speed = speed * (clipRates.TryGetValue(animator.GetInstanceID(), out var rate) ? rate : 1f);
        }
    }

    private static void RememberViews(EntityUpdater updater, Dictionary<int, EntityViewController> models)
    {
        if (!updater) return;
        foreach (var views in new[] { updater._entityViews, updater._preSpawnedEntityViews })
        {
            if (views == null) continue;
            foreach (var view in views.Values)
                if (view) models[view.GetInstanceID()] = view;
        }
    }

    private void HideOriginalViews()
    {
        RememberViews(originalViews, originalModels);
        foreach (var view in originalModels.Values)
        {
            if (!view || !view.gameObject.activeInHierarchy) continue;
            foreach (var renderer in view.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer || renderer.forceRenderingOff) continue;
                hidden.Add(renderer);
                renderer.forceRenderingOff = true;
            }
        }
    }
    private HeroCardView hoverCard;
    private readonly List<(Image Icon, HeroCardAbilityView Ability, Il2CppTRavljen.Tooltip.TooltipObject Native)> previewAbilities = new();
    private readonly List<(RectTransform Rect, ITooltipSource Source)> previewItems = new();
    private RectTransform hoveredIcon;
    private bool previewDetailsShown;
    private Il2CppTRavljen.Tooltip.TooltipObject activeDiamondTip;
    private TooltipView previewTip;

    private void ResetReplayHover()
    {
        if (activeDiamondTip) activeDiamondTip.HideTooltip();
        activeDiamondTip = null;
        hoveredIcon = null;
        if (previewTip) previewTip.gameObject.SetActive(false);
    }

    private void BindPreviewItemTargets(HeroCardView card)
    {
        var slots = card._equipmentSlots;
        if (slots is null) return;
        var heroId = card.HeroId;
        var party = heroId is not null && heroId.HasValue
            ? FindPreviewPartySlot(heroId.Value) : null;
        int bound = 0;
        for (int index = 0; index < slots.Count; index++)
        {
            try { if (BindPreviewItem(slots[index], party)) bound++; }
            catch (Exception error)
            {
                LoggerInstance.Warning($"Inspection card equipment slot {index} unavailable: {error}");
            }
        }
        LoggerInstance.Msg($"Inspection card bound {bound} occupied item tooltip targets.");
    }

    private Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel.BottomHeroView FindPreviewPartySlot(HeroId hero)
    {
        foreach (var binding in partyBindings.Values)
            if (binding.Slot && binding.Id.Guid.Equals(hero.Guid)) return binding.Slot;
        return null;
    }

    private bool BindPreviewItem(Il2CppEmber.Scopes.GameRun.UI.Slots.PlaceholderSlotView slot,
        Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel.BottomHeroView party)
    {
        if (!slot) return false;
        if (!slot._activeSlotParent || !slot._activeSlotParent.activeSelf) return false;
        var target = slot._tooltipRaycastTarget;
        var source = target ? target.TooltipSource : null;
        if (party && party._itemSlotViews is { } equippedSlots)
            foreach (var equipped in equippedSlots)
            {
                if (!equipped || equipped.SlotIndex != slot.SlotIndex || !equipped._activeSlotParent ||
                    !equipped._activeSlotParent.activeSelf || !equipped._tooltipRaycastTarget) continue;
                source = equipped._tooltipRaycastTarget.TooltipSource ?? source;
                break;
            }
        if (source is null && slot._itemTooltipSource?._itemEntry is not null)
            source = slot._itemTooltipSource.Cast<ITooltipSource>();
        if (source is null) return false;
        var rect = slot.GetComponent<RectTransform>();
        if (!rect) return false;
        previewItems.Add((rect, source));
        return true;
    }

    private void BindPreviewCard(HeroCardView card)
    {
        ResetReplayHover();
        if (previewTip && hoverCard != card) { UnityEngine.Object.Destroy(previewTip.gameObject); previewTip = null; }
        hoverCard = card;
        previewAbilities.Clear();
        previewItems.Clear();
        if (!card) return;
        BindPreviewItemTargets(card);
        var sources = new List<HeroCardAbilityView>(card.GetComponentsInChildren<HeroCardAbilityView>(true));
        var id = card.HeroId;
        if (id != null && id.HasValue)
            foreach (var binding in partyBindings.Values)
                if (binding.Slot && binding.Id.Guid.Equals(id.Value.Guid) && binding.Slot._abilitiesView)
                    foreach (var ability in binding.Slot._abilitiesView._abilities)
                        if (ability) sources.Insert(0, ability);

        void Bind(Image icon, Il2CppTRavljen.Tooltip.TooltipObject native)
        {
            if (!icon || !icon.sprite) return;
            var match = sources.Find(a => a && a._abilityIcon && a._abilityIcon.sprite == icon.sprite && a._abilityTooltipSource is { } source &&
                (source._activeAbilityEntry != null || source._passiveAbilityEntry != null || source._rankModifierEntry != null));
            if (match || native) previewAbilities.Add((icon, match, native));
        }
        Bind(card._rankBModifierIcon, card._rankBTooltipObject);
        Bind(card._rankAModifierIcon, card._rankATooltipObject);
        Bind(card._rankSModifierIcon, card._rankSTooltipObject);
        foreach (var group in card.GetComponentsInChildren<HeroRankModifiersView>(true))
            foreach (var modifier in group._modifiers)
                if (modifier != null) Bind(modifier.Image, modifier.TooltipObject);
        foreach (var ability in card.GetComponentsInChildren<HeroCardAbilityView>(true))
            Bind(ability._abilityIcon, null);
        LoggerInstance.Msg($"Inspection card hover bound {previewAbilities.Count} ability targets and {card._equipmentSlots?.Count ?? 0} equipment slots.");
    }

    private void UpdatePreviewHover()
    {
        if (!hoverCard || !hoverCard.gameObject.activeInHierarchy || Mouse.current == null ||
            !hoverCard._nameText || hoverCard._nameText.canvasRenderer.GetInheritedAlpha() < .01f)
        {
            if (hoveredIcon) ResetReplayHover();
            return;
        }
        var point = Mouse.current.position.ReadValue();
        bool Hit(Image image)
        {
            if (!image || !image.isActiveAndEnabled || !image.canvas) return false;
            var canvas = image.canvas.rootCanvas;
            return RectTransformUtility.RectangleContainsScreenPoint(image.rectTransform, point,
                canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera);
        }
        RectTransform hit = null;
        ITooltipSource item = null;
        var canvas = hoverCard._nameText.canvas.rootCanvas;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        foreach (var entry in previewItems)
        {
            if (!entry.Rect || !entry.Rect.gameObject.activeInHierarchy ||
                !RectTransformUtility.RectangleContainsScreenPoint(entry.Rect, point, camera)) continue;
            hit = entry.Rect;
            item = entry.Source;
            break;
        }
        Il2CppEmber.Scopes.GameRun.Utilities.Tooltips.Sources.AbilityInstanceTooltipSource ability = null;
        Il2CppTRavljen.Tooltip.TooltipObject native = null;
        if (!hit)
            foreach (var entry in previewAbilities)
                if (Hit(entry.Icon))
                { hit = entry.Icon.rectTransform; ability = entry.Ability?._abilityTooltipSource; native = entry.Native; break; }
        bool details = Keyboard.current != null && Keyboard.current.shiftKey.isPressed;
        if (hit == hoveredIcon)
        {
            if (!hit || activeDiamondTip || (previewTip && previewTip.gameObject.activeSelf && details == previewDetailsShown)) return;
        }
        else ResetReplayHover();
        if (!hit) return;
        if (ability == null && item is null)
        {
            if (native) { hoveredIcon = hit; activeDiamondTip = native; native.ShowTooltip(); }
            return;
        }
        if (!formationTooltips) formationTooltips = UnityEngine.Object.FindObjectOfType<Il2CppEmber.Scopes.GameRun.Utilities.Tooltips.GameRunTooltipController>(true);
        if (!formationTooltips || !formationTooltips._tooltipView) return;
        if (!previewTip)
        {
            var template = formationTooltips._tooltipView;
            previewTip = UnityEngine.Object.Instantiate(template, hoverCard.transform.parent);
            // Unity copies the live view's generated children. The cloned view's
            // runtime section list does not necessarily track those copies.
            var container = previewTip._sectionsContainer;
            if (container && template._sectionsContainer && template._sections is { } sections)
            {
                for (int i = 0; i < sections.Count; i++)
                {
                    var row = sections[i].Item1;
                    if (!row || row.transform.parent != template._sectionsContainer) continue;
                    int index = row.transform.GetSiblingIndex();
                    if (index >= container.childCount) continue;
                    var copy = container.GetChild(index).gameObject;
                    copy.SetActive(false);
                    UnityEngine.Object.Destroy(copy);
                }
            }
            var rect = previewTip.GetComponent<RectTransform>();
            var cardRect = hoverCard.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = cardRect.anchorMin;
            rect.pivot = new Vector2(1,.5f);
            rect.localScale = cardRect.localScale;
            rect.position = cardRect.TransformPoint(new Vector3(cardRect.rect.xMin - 8, cardRect.rect.center.y, 0));
            rect.SetAsLastSibling();
            var group = previewTip.GetComponent<CanvasGroup>();
            if (!group) group = previewTip.gameObject.AddComponent<CanvasGroup>();
            group.blocksRaycasts = false;
        }
        hoveredIcon = hit;
        previewTip.gameObject.SetActive(true);
        previewTip.Clear();
        previewTip.SetDetailsMode(details);
        if (item is not null)
        {
            var instanceSource = item.TryCast<Il2CppEmber.Scopes.GameRun.Utilities.Tooltips.Sources.ItemInstanceTooltipSource>();
            if (instanceSource is not null) instanceSource.Context = formationTooltips.Context;
            item.PopulateView(previewTip, formationTooltips._tooltipConfig, formationTooltips._keywordParser);
        }
        else
        {
            ability.Context = formationTooltips.Context;
            ability.PopulateView(previewTip, formationTooltips._tooltipConfig, formationTooltips._keywordParser);
        }
        previewTip.Show(details);
        if (previewTip._canvasGroup) previewTip._canvasGroup.alpha = 1f;
        LayoutRebuilder.ForceRebuildLayoutImmediate(previewTip.GetComponent<RectTransform>());
        previewDetailsShown = details;
        if (item is not null) LoggerInstance.Msg("Inspection card item hover reached tooltip display.");
    }

    private Vector2? queuedInspectPoint;
    private bool rightWasDown;
    private void InspectReplayHero()
    {
        try
        {
            var mouse = Mouse.current;
            var frame = privateRunner.FrameWrapper;
            bool down = mouse != null && mouse.rightButton.isPressed;
            bool pressed = down && !rightWasDown;
            rightWasDown = down;
            // Prefer the UI event; the physical edge also reaches health bars which intercept UI hits.
            if ((queuedInspectPoint.HasValue || pressed) && battleUi && battleUi._gameCamera)
            {
                Vector2 point = queuedInspectPoint ?? mouse.position.ReadValue();
                queuedInspectPoint = null;
                LoggerInstance.Msg($"Replay inspection click {point} at step {nextStep}.");
                EntityId? picked = null;
                var camera = battleUi._gameCamera;
                var viewport = new Vector3(point.x / Screen.width, point.y / Screen.height, 0);
                var ray = camera.ViewportPointToRay(viewport);
                float nearestMesh = float.PositiveInfinity;
                float nearestCenter = Screen.height * .055f;
                int candidates = 0;
                foreach (var entity in frame.Entities)
                {
                    if (!entity.IsAlive() || (!entity.IsHero && !heroMapping.ContainsKey(entity.Id)) ||
                        !replayViews._entityViews.TryGetValue(entity.Id, out var view) || !view) continue;
                    candidates++;
                    if (bars.TryGetValue(entity.Id, out var bar) && bar && bar._healthBarImage &&
                        RectTransformUtility.RectangleContainsScreenPoint(bar._healthBarImage.rectTransform, point, null))
                    { picked = entity.Id; break; }

                    var model = view.View;
                    var mesh = model ? model.TargetSkinnedMeshRenderer : null;
                    if (mesh && mesh.bounds.IntersectRay(ray, out float depth) && depth < nearestMesh)
                    {
                        nearestMesh = depth;
                        picked = entity.Id;
                    }
                    if (!float.IsPositiveInfinity(nearestMesh)) continue;
                    var position = model ? model.transform.position : view.transform.position;
                    var center = camera.WorldToViewportPoint(mesh ? mesh.bounds.center :
                        position + Vector3.up * (battleUi._healthBarVerticalOffset * .5f));
                    var pixels = new Vector2(center.x * Screen.width, center.y * Screen.height);
                    float distance = Vector2.Distance(pixels, point);
                    if (center.z > 0 && distance < nearestCenter) { nearestCenter = distance; picked = entity.Id; }
                }
                if (!picked.HasValue)
                {
                    foreach (var slot in UnityEngine.Object.FindObjectsOfType<Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel.BottomHeroView>())
                    {
                        var icon = slot._heroIcon;
                        if (!icon || !icon.isActiveAndEnabled || !icon.canvas) continue;
                        var canvas = icon.canvas.rootCanvas;
                        var slotRect = slot.GetComponent<RectTransform>();
                        var cameraForUi = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
                        bool hit = RectTransformUtility.RectangleContainsScreenPoint(slotRect, point, cameraForUi);
                        if (!hit && cameraForUi)
                        {
                            var min = cameraForUi.WorldToViewportPoint(slotRect.TransformPoint(slotRect.rect.min));
                            var max = cameraForUi.WorldToViewportPoint(slotRect.TransformPoint(slotRect.rect.max));
                            hit = Rect.MinMaxRect(min.x, min.y, max.x, max.y).Contains(new Vector2(point.x/Screen.width, point.y/Screen.height));
                        }
                        if (!hit) continue;
                        HeroId portraitId;
                        if (partyBindings.TryGetValue(slot.GetInstanceID(), out var binding) && binding.Slot == slot)
                            portraitId = binding.Id;
                        else
                        {
                            var slotId = slot.HeroId;
                            if (slotId == null || !slotId.HasValue) continue;
                            portraitId = slotId.Value;
                        }
                        foreach (var entity in frame.Entities)
                        {
                            if (!entity.IsHero) continue;
                            if ((heroMapping.TryGetValue(entity.Id, out var id) && id.Guid.Equals(portraitId.Guid)) ||
                                (battleUi._gameRegistryReader.TryGetHeroData(entity.Id, out var data) && data.HeroId.Guid.Equals(portraitId.Guid)))
                            { picked = entity.Id; break; }
                        }
                        break;
                    }
                }
                if (!picked.HasValue)
                {
                    LoggerInstance.Msg($"No replay hero hit among {candidates} visible candidates at {Screen.width}x{Screen.height}.");
                    ResetReplayHover();
            if (inspectionCard) inspectionCard.gameObject.SetActive(false);
                    return;
                }
                if (!battleUi._gameRegistryReader.TryGetHeroData(picked.Value, out var hero) &&
                    !(heroMapping.TryGetValue(picked.Value, out var mapped) && battleUi._gameRegistryReader.TryGetHeroData(mapped, out hero)))
                {
                    LoggerInstance.Warning($"Replay hero lookup missing for {picked.Value}.");
                    return;
                }
                if (!inspectionCard)
                {
                    var panelView = UnityEngine.Object.FindObjectOfType<HeroPanelView>(true);
                    if (!panelView || !panelView._heroCardPrefab || panelView._viewFactory == null)
                        throw new InvalidOperationException("Native hero card factory unavailable.");
                    inspectionCard = panelView._viewFactory.Create<HeroCardView>(panelView._heroCardPrefab, replayOverlay.transform);
                    var rect = inspectionCard.GetComponent<RectTransform>();
                    rect.anchorMin = rect.anchorMax = new Vector2(1, .5f);
                    rect.pivot = new Vector2(1, .5f);
                    // The navigation prefab and the battle HUD use different canvas scales.
                    var overlay = replayOverlay.GetComponent<RectTransform>();
                    rect.localScale = Vector3.one * (overlay.rect.height / 1080f);
                    rect.anchoredPosition = new Vector2(-8, -overlay.rect.height * .04f);
                    if (nativeCardRect)
                    {
                        var nativeCanvas = nativeCardRect.GetComponentInParent<Canvas>().rootCanvas;
                        var cardCamera = nativeCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : nativeCanvas.worldCamera;
                        var origin = RectTransformUtility.WorldToScreenPoint(cardCamera, nativeCardRect.position);
                        var up = RectTransformUtility.WorldToScreenPoint(cardCamera, nativeCardRect.TransformPoint(Vector3.up));
                        rect.anchorMin = rect.anchorMax = new Vector2(origin.x / Screen.width, origin.y / Screen.height);
                        rect.pivot = nativeCardRect.pivot;
                        rect.sizeDelta = nativeCardRect.rect.size;
                        rect.localScale = Vector3.one * (Vector2.Distance(up, origin) * overlay.rect.height / Screen.height);
                        rect.anchoredPosition = Vector2.zero;
                    }
                    var group = inspectionCard.GetComponent<CanvasGroup>();
                    if (!group) group = inspectionCard.gameObject.AddComponent<CanvasGroup>();
                    group.blocksRaycasts = true;
                    group.interactable = false;
                }
                inspectionCard.gameObject.SetActive(true);
                inspectionCard.SetHero(hero);
                inspectionCard.Show(true, false);
                inspectionCard.SetExpanded(true);
                BindPreviewCard(inspectionCard);
                // Keyword subscriptions on the cloned card still see the completed fight.
                // Detach just its presentation, leaving the recorded party HUD indicators active.
                foreach (var keyword in inspectionCard.GetComponentsInChildren<EffectKeywordView>(true))
                {
                    var image = keyword._iconImage;
                    if (!image || !image.sprite) continue;
                    keyword.DisposeSubscription();
                    if (keyword._fillImage && keyword._fillImage != image) keyword._fillImage.enabled = false;
                    image.material = null;
                    image.color = Color.white;
                    image.canvasRenderer.SetColor(Color.white);
                }
                foreach (var ability in inspectionCard.GetComponentsInChildren<HeroCardAbilityView>(true))
                {
                    var icon = ability._abilityIcon;
                    if (!icon || !icon.sprite) continue;

                    icon.material = null;
                    icon.color = Color.white;
                    icon.canvasRenderer.SetColor(Color.white);
                }
                var modifiers = inspectionCard.GetComponentInChildren<HeroRankModifiersView>(true);
                if (modifiers && modifiers._modifiers != null)
                    foreach (var modifier in modifiers._modifiers)
                    {
                        var image = modifier?.Image;
                        if (!image || !image.sprite || !image.isActiveAndEnabled) continue;
                        image.material = null;
                        image.canvasRenderer.SetColor(Color.white);
                    }
                LoggerInstance.Msg($"Inspecting replay hero {picked.Value} at update {nextStep}.");
                inspectedHero = picked.Value;
                displayedStep = -1;
            }
            if (!inspectionCard || !inspectionCard.gameObject.activeSelf) return;
            UpdatePreviewHover();
            if (displayedStep == nextStep) return;
            if (!frame.TryGetEntity(inspectedHero, out var selected)) { ResetReplayHover(); inspectionCard.gameObject.SetActive(false); return; }
            inspectionCard.SetStatsFromCharacter(selected.Cast<IReadOnlyCharacter>());
            int hp = expectedHp.TryGetValue(inspectedHero, out var saved) ? saved.Displayed : selected.CurrentHealth;
            inspectionCard._healthText.text = hp.ToString("N0");
            inspectionCard._healthSlider.normalizedValue = hp / (float)Math.Max(1, selected.Stats.MaxHealth.Value.AsInt);
            if (inspectionCard._manaText) inspectionCard._manaText.text = selected.CurrentMana.ToString("N0");
            if (inspectionCard._manaSlider) inspectionCard._manaSlider.normalizedValue = selected.CurrentMana / (float)Math.Max(1, selected.Stats.MaxMana.Value.AsInt);
            displayedStep = nextStep;
        }
        catch (Exception error)
        {
            ResetReplayHover();
            if (inspectionCard) inspectionCard.gameObject.SetActive(false);
            LoggerInstance.Warning($"Replay hero inspection unavailable: {error}");
        }
    }
    public override void OnUpdate()
    {
        UpdateStatsHover();
        CheckVisibleAuction();
        AnimateAuctionGlow();
        UpdatePityHover();
        if (!playing) UpdatePreviewHover();
        UpdateFormationWarning();
        if (pendingAuction && --shopFrames <= 0)
        {
            var shop = pendingAuction;
            pendingAuction = null;
            RefreshFrozenShop(shop);
        }
        if (!playing && layoutRetries > 0 && panel && panel == leaderboardPanel)
        {
            layoutRetries--;
            foreach (var button in panel.GetComponentInParent<Canvas>().rootCanvas.GetComponentsInChildren<Button>(false))
            {
                if (!button.isActiveAndEnabled || button == panel.ProceedButton || button == replayButton) continue;
                var label = button.GetComponentInChildren<TextMeshProUGUI>();
                if (!label || !string.Equals(label.text.Trim(), "PROCEED", StringComparison.OrdinalIgnoreCase)) continue;
                RemoveActionRow();
                BuildActionRow(button, true);
                layoutRetries = 0;
                break;
            }
        }
        if (!playing) return;
        if (!panel || !panel.isActiveAndEnabled || !replayOverlay)
        {
            Clear();
            return;
        }

        double frameNow = UnityEngine.Time.realtimeSinceStartupAsDouble;
        double frameElapsed = Math.Max(0, frameNow - replayFrameAt);
        replayFrameAt = frameNow;
        if (MenuSuspendsReplay()) return;
        SyncSpeedTargets();
        InspectReplayHero();
        if (returnAt >= 0)
        {
            DrawDamageNumbers(Mathf.Max(0, 3f - (returnAt - UnityEngine.Time.unscaledTime)));
            if (UnityEngine.Time.unscaledTime >= returnAt) EndReplay();
            return;
        }
        float selected = paused ? 0f : speedHud._timescaleDataReader.BaseTimescale;
        if (selected != speed)
        {
            speed = selected;
            ApplyAnimationSpeed();
        }
        if (speed == 0) return;
        replayActiveSeconds += frameElapsed;
        budget += frameElapsed * speed;
        try
        {
            // Only the private runner advances. Preserve the game's deterministic delta sequence.
            for (int count = 0; nextStep < steps.Count && count < 256; count++)
            {
                var tick = steps[nextStep];
                float interval = nextStep < presentationIntervals.Count ? presentationIntervals[nextStep] : tick.Delta.AsFloat;
                if (budget < interval) break;
                budget -= interval;
                var before = privateRunner.FrameWrapper;
                foreach (var entry in clocksBeforeUpdate[nextStep])
                {
                    if (!before.TryGetEntity(entry.Id, out var fighter))
                        throw new InvalidOperationException($"Missing fighter {entry.Id} before replay update {nextStep + 1}.");
                    fighter.Timing = entry.Timing;
                    fighter.Fsm = entry.Fsm;
                    var stats = fighter.Stats;
                    if (stats.Mana != entry.Mana || stats.LockedMana != entry.LockedMana)
                    {
                        stats.Mana = entry.Mana;
                        stats.LockedMana = entry.LockedMana;
                        fighter.Stats = stats;
                    }
                }
                var rng = rngBeforeUpdate[nextStep];
                if (rng.HasValue && replayRng != null) replayRng._session = rng.Value;
                privateRunner.Update(tick.Delta);
                if (hitMismatch != null) throw new InvalidOperationException(hitMismatch);
                if (nextHit < hits.Count && hits[nextHit].Step <= nextStep)
                    {
                    var missing = hits[nextHit];
                    throw new InvalidOperationException($"Missing recorded hit at update {nextStep + 1}: target {missing.Target}, source {missing.Source}, kind {missing.Kind}/{missing.SourceKey}, damage {missing.Damage}.");
                }
                var frame = privateRunner.FrameWrapper;
                while (hpIndex < hpChanges.Count && hpChanges[hpIndex].Step == nextStep)
                {
                    var change = hpChanges[hpIndex++];
                    expectedHp[change.Id] = (change.Stored, change.Displayed, change.Alive, change.Mana, change.LockedMana);
                }
                var actual = RosterStamp(frame);
                if (!invalid && actual.Mana != tick.Roster.Mana && actual.Ids == tick.Roster.Ids &&
                    actual.Hp == tick.Roster.Hp && actual.Cells == tick.Roster.Cells &&
                    frame.TimeSinceStart.RawValue == tick.Clock && frame.DamageDealtByPlayer == tick.Damage)
                {
                    foreach (var e in frame.Entities)
                    {
                        if (!expectedHp.TryGetValue(e.Id, out var saved) || saved.Alive != e.IsAlive())
                            throw new InvalidOperationException($"Cannot restore mana for {e.GetName()} at update {nextStep + 1}.");
                        var stats = e.Stats;
                        if (stats.Mana == saved.Mana && stats.LockedMana == saved.LockedMana) continue;
                        stats.Mana = saved.Mana;
                        stats.LockedMana = saved.LockedMana;
                        e.Stats = stats;
                    }
                    actual = RosterStamp(frame);
                }
                if (!invalid && actual.Hp != tick.Roster.Hp && actual.Ids == tick.Roster.Ids &&
                    actual.Mana == tick.Roster.Mana && actual.Cells == tick.Roster.Cells &&
                    frame.TimeSinceStart.RawValue == tick.Clock && frame.DamageDealtByPlayer == tick.Damage)
                {
                    foreach (var e in frame.Entities)
                    {
                        if (!expectedHp.TryGetValue(e.Id, out var saved) || e.CurrentHealth == saved.Displayed) continue;
                        if (saved.Alive != e.IsAlive())
                            throw new InvalidOperationException($"Life-state mismatch at update {nextStep + 1} for entity {e.Id} ({e.GetName()}): original alive={saved.Alive}, HP={saved.Displayed}; private alive={e.IsAlive()}, HP={e.CurrentHealth}.");
                        var stats = e.Stats;
                        if (corrections++ == 0)
                            LoggerInstance.Msg($"Reconciling private HP at update {nextStep + 1}: {e.GetName()}, original {saved.Displayed}, replay {e.CurrentHealth}.");
                        stats.Health = saved.Stored;
                        e.Stats = stats;
                    }
                    actual = RosterStamp(frame);
                }
                if (invalid || frame.TimeSinceStart.RawValue != tick.Clock || frame.DamageDealtByPlayer != tick.Damage || actual != tick.Roster)
                    throw new InvalidOperationException($"Replay diverged at update {nextStep + 1}: " +
                        $"clock {tick.Clock}/{frame.TimeSinceStart.RawValue}, damage {tick.Damage}/{frame.DamageDealtByPlayer}, " +
                        $"IDs match={actual.Ids == tick.Roster.Ids}, HP match={actual.Hp == tick.Roster.Hp}, " +
                        $"mana match={actual.Mana == tick.Roster.Mana}, cells match={actual.Cells == tick.Roster.Cells}, GUID stream valid={!invalid}.");
                nextStep++;
                int second = (int)frame.TimeSinceStart.AsFloat;
                if (battleClock && second != clockSecond) { battleClock.UpdateTimer(second); clockSecond = second; }
            }
            RememberViews(replayViews, replayModels);
            ApplyAnimationSpeed();
            SyncClipPhases();
            UpdateEffectViews();
            UpdateBars();
            ReplayCues();
            float particleDelta = UnityEngine.Time.unscaledDeltaTime * speed;
            foreach (var batch in privateProjectiles.Values) batch.Tick(particleDelta, particleDelta);
            DrawDamageNumbers();
            if (nextStep == steps.Count)
            {
                var terminal = privateRunner.FrameWrapper.Result;
                if (invalid || nextHit != hits.Count || (terminal != result && (terminal != SimulationResult.None || nextId != ids.Count || privateIdCount != 0)))
                    throw new InvalidOperationException($"Replay ended after {nextStep} updates: result {terminal}/{result}, IDs {nextId}/{ids.Count}, hits {nextHit}/{hits.Count}.");
                if (nextId < ids.Count)
                    LoggerInstance.Msg($"Matching terminal result with {ids.Count - nextId} unused original IDs. First unused allocation step: {ids[nextId].Step} (-1 is initialization).");
                LoggerInstance.Msg($"Fight timing: original {originalActiveSeconds:F3}s at native base {captureRateMin:F2}..{captureRateMax:F2}; replay {replayActiveSeconds:F3}s, final native index {speedHud._timescaleDataReader.TimescaleIndex.CurrentValue}, base {speed:F2}.");
                LoggerInstance.Msg($"Reached recorded {result} endpoint after {nextStep} verified updates (private result {terminal}).");
                returnAt = UnityEngine.Time.unscaledTime + 3f;
            }
        }
        catch (Exception error)
        {
            EndReplay();
            LoggerInstance.Warning($"Engine replay stopped: {error}");
        }
    }

    private void UpdateBars()
    {
        if (!battleUi || !battleUi._healthBarPrefab || !battleUi._gameCamera)
        {
            if (!loggedBars) LoggerInstance.Warning($"Replay HUD unavailable: controller={(bool)battleUi}, prefab={(battleUi && battleUi._healthBarPrefab)}, camera={(battleUi && battleUi._gameCamera)}.");
            loggedBars = true;
            return;
        }
        var frame = privateRunner.FrameWrapper;
        visibleBars.Clear();
        foreach (var e in frame.Entities)
        {
            if (!e.IsAlive() || !replayViews._entityViews.TryGetValue(e.Id, out var view) || !view) continue;
            int maxHealth = e.Stats.MaxHealth.Value.AsInt;
            if (!bars.TryGetValue(e.Id, out var bar))
            {
                bar = UnityEngine.Object.Instantiate(battleUi._healthBarPrefab, replayOverlay.transform, false);
                bars.Add(e.Id, bar);
                int maxMana = e.Stats.MaxMana.Value.AsInt;
                bar.Initialize(e.GetName(), maxHealth, e.CurrentHealth, 0, e.CurrentMana, maxMana, e.IsHero, maxMana > 0, new Il2CppSystem.Nullable<int>(0));
            }
            var location = view.View ? view.View.transform.position : view.transform.position;
            audioCharacters[e.Id] = (e.CharacterEntry, location);
            var p = battleUi._gameCamera.WorldToViewportPoint(location + Vector3.up * battleUi._healthBarVerticalOffset);
            if (p.z <= 0) continue;
            visibleBars.Add(e.Id);
            if (!bar.gameObject.activeSelf) bar.gameObject.SetActive(true);
            var rect = bar.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(p.x, p.y);
            rect.anchoredPosition3D = Vector3.zero;
            rect.localScale = Vector3.one;
            var opacity = bar.GetComponent<CanvasGroup>();
            if (opacity) opacity.alpha = 1f;
            var image = bar._healthBarImage;
            if (image && hudGeometry.TryGetValue(e.Id, out var measured))
            {
                // Match the native fill image, including offsets inside the prefab and the source canvas scale.
                var overlayRect = replayOverlay.GetComponent<RectTransform>();
                var ir = image.rectTransform;
                var localSize = ir.rect.size;
                if (localSize.x > 0 && localSize.y > 0)
                {
                    var corners = ir.rect;
                    var a = overlayRect.InverseTransformPoint(ir.TransformPoint(corners.min));
                    var b = overlayRect.InverseTransformPoint(ir.TransformPoint(corners.max));
                    if (Mathf.Abs(b.x-a.x) > 0.01f && Mathf.Abs(b.y-a.y) > 0.01f)
                        rect.localScale = new Vector3(measured.ImageSize.x * overlayRect.rect.width / Mathf.Abs(b.x-a.x),
                            measured.ImageSize.y * overlayRect.rect.height / Mathf.Abs(b.y-a.y), 1f);
                    var center = overlayRect.InverseTransformPoint(ir.TransformPoint(corners.center));
                    var vp = battleUi._gameCamera.WorldToViewportPoint(location);
                    var desired = overlayRect.rect.min + Vector2.Scale(overlayRect.rect.size,
                        new Vector2(vp.x, vp.y) + measured.Offset);
                    rect.anchoredPosition += desired - new Vector2(center.x, center.y);
                }
            }
            if (image)
            {
                for (var node = image.transform; node && node != rect; node = node.parent)
                    if (!node.gameObject.activeSelf) node.gameObject.SetActive(true);
                image.enabled = true;
                image.canvasRenderer.SetAlpha(1f);
            }
            int hp = expectedHp.TryGetValue(e.Id, out var recorded) ? recorded.Displayed : e.CurrentHealth;
            int shield = e.Statuses.GetTotalShield();
            if (!displayedHealth.TryGetValue(e.Id, out var last) || last != (hp, maxHealth, shield))
            {
                // These replay-only bars are outside the live damage/healing event subscriptions.
                bar.CheckAndUpdateHealth(hp, maxHealth, shield);
                bar.UpdateShaderFill(hp, shield);
                if (image) image.SetMaterialDirty();
                var healthText = bar._healthText;
                if (healthText)
                    healthText.text =  $"{hp:N0}";
                displayedHealth[e.Id] = (hp, maxHealth, shield);
            }
            bar.UpdateMana(e.CurrentMana);
        }
        if (!loggedBars && nextStep >= 2)
        {
            LoggerInstance.Msg($"Replay HUD: {visibleBars.Count} visible bars for {frame.Entities.Count} entities, {hudGeometry.Count} native bar measurements, {hits.Count} recorded hits.");
            loggedBars = true;
        }
        foreach (var pair in bars)
            if (!visibleBars.Contains(pair.Key) && pair.Value.gameObject.activeSelf) pair.Value.gameObject.SetActive(false);
    }    private void EndReplay()
    {
        resultLight?.Apply();
        resultLight = null;
        if (playing && storm) storm.SetActive(stormBeforeReplay);
        if (replayMusic && music != null)
        {
            music.StopEncounterBGM();
            if (!string.IsNullOrEmpty(resultMusic)) music.StartBGM(resultMusic);
            ApplyMusic(resultMusicState);
            resultMusicState = null;
        }
        replayMusic = false;
        foreach (var batch in privateProjectiles.Values) batch.Dispose();
        privateProjectiles.Clear();
        clipRates.Clear();
        privateVfx = null;
        visualIndex = shardIndex = feedbackIndex = 0;
        playing = false;
        foreach (var graphic in resultBackdrops) if (graphic) graphic.enabled = true;
        resultBackdrops.Clear();
        foreach (var r in recapRenderers) if (r) r.forceRenderingOff = false;
        recapRenderers.Clear();
        foreach (var item in replayMaterials)
        {
            var f = resultFills[item.Key];
            if (f.Image)
            {
                f.Image.fillAmount = f.Progress;
                f.Image.color = f.Color;
                f.Image.material = item.Value.Original;
                f.Image.enabled = item.Value.Enabled;
                f.Image.gameObject.SetActive(f.Visible);
            }
            if (item.Value.Replay) UnityEngine.Object.Destroy(item.Value.Replay);
        }
        replayMaterials.Clear();
        resultFills.Clear();
        flashIndex = fillIndex = 0;
        foreach (var item in resultVolumes) if (item.Volume) item.Volume.weight = item.Weight;
        resultVolumes.Clear();
        if (replayOverlay)
        {
            replayOverlay.SetActive(false);
            UnityEngine.Object.Destroy(replayOverlay);
        }
        replayOverlay = null;
        bars.Clear();
        displayedHealth.Clear();
        returnAt = -1f;
        paused = false;
        if (pauseRoot) { pauseRoot.SetActive(false); UnityEngine.Object.Destroy(pauseRoot); }
        queuedInspectPoint = null;
        rightWasDown = false;
        if (battleClock && battleClock._timerText && resultClock != null) battleClock._timerText.text = resultClock;
        battleClock = null;
        resultClock = null;
        clockSecond = -1;
        if (castIndex > 0) LoggerInstance.Msg($"Replay skill audio: played {castIndex} recorded casts, suppressed {suppressedSkillCasts} additional native cast callbacks.");
        suppressedSkillCasts = 0;
        castIndex = skillHitIndex = 0;
        menuOpenedAt = -1;
        if (resolvedAudio > 0) LoggerInstance.Msg($"Resolved {resolvedAudio} replay character audio lookups.");
        resolvedAudio = enemySoundIndex = enemyHitIndex = 0;
        replayAudioScope = false;
        navigation = null;
        replayVisibility = null;
        voiceIndex = statusIndex = 0;
        ResetReplayHover();
        BindPreviewCard(null);
        inspectionCard = null;
        nativeCardRect = null;
        numberLabels.Clear();
        numberIndex = 0;
        speedTargets.Clear();
        nativeHudCanvas = null;
        speedHud = null;
        if (replayViews)
        {
            try { RememberViews(replayViews, replayModels); }
            catch (Exception error) { LoggerInstance.Warning($"Replay view lookup: {error.Message}"); }
            try { privateRunner?.Dispose(); }
            catch (Exception error) { LoggerInstance.Warning($"Private runner disposal: {error.Message}"); }
            try { replayViews.ReleaseAll(); }
            catch (Exception error) { LoggerInstance.Warning($"Replay pool cleanup: {error.Message}"); }
        }
        foreach (var entry in replayModels)
        {
            var view = entry.Value;
            if (!view || originalModels.ContainsKey(entry.Key)) continue;
            view.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(view.gameObject);
        }
        replayModels.Clear();
        if (viewRoot) UnityEngine.Object.Destroy(viewRoot);
        viewRoot = null;
        replayViews = null;
        privateRunner = null;
        privateFactory = null;
        battleUi = null;
        foreach (var renderer in hidden)
            if (renderer) renderer.forceRenderingOff = false;
        hidden.Clear();
        if (replayBlocker)
        {
            replayBlocker.alpha = previousAlpha;
            replayBlocker.interactable = wasInteractable;
            if (ownsBlocker) UnityEngine.Object.Destroy(replayBlocker);
        }
        replayBlocker = null;
        if (replayButton) replayButton.interactable = HasRecording();
    }

    private void RemoveActionRow()
    {
        CloseStats();
        RemoveStatsTab();
        if (statsHeader) { statsHeader.gameObject.SetActive(false); UnityEngine.Object.Destroy(statsHeader.gameObject); }
        statsHeader = null;
        if (replayButton)
        {
            replayButton.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(replayButton.gameObject);
        }
        replayButton = null;
        if (summaryRow && proceedRect)
        {
            var sibling = summaryRow.transform.GetSiblingIndex();
            proceedRect.SetParent(summaryRow.transform.parent, false);
            proceedRect.SetSiblingIndex(sibling);
            proceedRect.anchorMin = oldMin;
            proceedRect.anchorMax = oldMax;
            proceedRect.sizeDelta = oldSize;
            proceedRect.anchoredPosition = oldPosition;
        }
        if (summaryRow) { summaryRow.SetActive(false); UnityEngine.Object.Destroy(summaryRow); }
        summaryRow = null;
        proceedRect = null;

    }
    private void Clear()
    {
        EndReplay();
        RemoveActionRow();
        panel = null;
        runner = IntPtr.Zero;
        result = SimulationResult.None;
        storm = null;
        fightMusicState = null;
        openingLight = null;
        stormStep = -1;
        visualCalls.Clear();
        shardDrops.Clear(); generatedShards.Clear(); shardSource=null;
        feedback.Clear();
        sourceVfx = null;
        leaderboardPanel = null;
        openingAttributes.Clear(); damageHistory.Clear(); relicHistory=null; hasRelicDamage=false; statMode=0;
        abilityEvents.Clear(); combatantEvents.Clear();
        effectTracks.Clear(); abilityTracks.Clear(); keywordEvents.Clear(); keywordCaptureFailed=false;
        sampleTimes.Clear();
        statsCaptureFailed = false;
        heroMapping.Clear();
        fills.Clear();
        fightMaterials.Clear();
        lastFill.Clear();
        flashes.Clear();
        trackedEffects = Array.Empty<EffectKeywordView>();
        audioCharacters.Clear();
        enemySounds.Clear();
        enemyHits.Clear();
        enemyIds.Clear();
        skillCasts.Clear();
        recordedCastKinds.Clear();
        skillHits.Clear();
        voiceEvents.Clear();
        voiceService = null;
        statusEvents.Clear();
        lastStacks.Clear();
        numberSamples.Clear();
        observedNumbers.Clear();
        terminalCaptureAt = -1;
        terminalNumbersClosed = false;
        numberTail = 0;
        shownNumbers.Clear();
        currentNumbers.Clear();
        fightSpeedControl = null;
        presentationIntervals.Clear();
        pendingPresentationTime = 0;
        timingClosed = false;
        originalActiveSeconds = 0;
        captureRateMin = float.MaxValue;
        captureRateMax = 0;
        steps.Clear();
        recordedClips.Clear();
        poses.Clear();
        poseBones = 0;
        poseStep = -1;
        sampledStep = -1;
        clipSampleCount = 0;
        hits.Clear();
        clocksBeforeUpdate.Clear();
        capturedClocks = 0;
        rngBeforeUpdate.Clear();
        originalRng = replayRng = null;
        matchedHits.Clear();
        hudGeometry.Clear();
        liveFrame = IntPtr.Zero;
        hpChanges.Clear();
        originalHp.Clear();
        expectedHp.Clear();
        combatHud = null;
        ids.Clear();
        guidDepth = 0;
        captureIds = invalid = false;
        originalConfig = null;

        classes.Clear();
        originalReferences = null;
        liveFactory = null;
        originalViews = null;
        originalModels.Clear();
        combatGraphics.Clear();
        combatVolumes.Clear();
    }
}




