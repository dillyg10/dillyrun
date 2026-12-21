using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Il2CppEmber.Scopes.Battle.BattleSimulation.Notifications;
using Il2CppEmber.Scopes.Battle.Catwalk.Controllers;
using Il2CppEmber.Scopes.GameRun.UI.Feedback;
using Il2CppEmber.Scopes.GameRun.UI.ChunkUI;
using Il2CppEmber.Scopes.GameRun.UI.Navigation;
using Il2CppEmber.Scopes.GameRun.Audio;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Sheets.EnemyScaling;
using Il2CppEmber.Balancing.Sheets.Encounters.Stages;
using Il2CppEmber.Scopes.GameRun.Difficulty.Services;
using Il2CppCodeStage.AntiCheat.ObscuredTypes;
using Il2CppEmber.Scopes.Battle.Board.Controllers;
using Il2CppEmber.Scopes.Battle.UI.Hud;
using Il2CppEmber.Scopes.Battle.Board.Services;
using Il2CppEmber.Scopes.Battle.InputHandling;
using Il2CppEmber.Scopes.Battle.UI.BattleFlow;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Services;
using Il2CppEmber.Scopes.GameRun.Challenge.Services;
using Il2CppEmber.Scopes.GameRun.InputHandling;
using Il2CppEmber.Scopes.GameRun.RunSession.Data;
using Il2CppEmber.Scopes.GameRun.RunSession.Services;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard;
using Il2CppEmber.Scopes.GameRun.UI.EnemyCard;
using Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel;
using Il2CppEmber.Scopes.SandboxBattle.UI;
using Il2CppEmber.System.Bootstrap;
using Il2CppEmber.Balancing.Sheets.Encounters;
using Il2Cppgg.leyline.core.Bootstrap;
using UnityEngine;
using UnityEngine.InputSystem;
using Object=UnityEngine.Object;

namespace Dillyrun.Playground;

// The host owns scope transitions and campaign isolation. This module never
// opens a save slot or uses the regular sandbox editor's saved configuration.
internal sealed partial class Editor : IDisposable
{
    private static Editor live;
    internal static HistoryBattle ReplayingHistory=>
        live?.setup.History is {} replay && live.setup.Stage==replay.Stage ? replay : null;
    private readonly string file;
    private readonly Action<string> log;
    private readonly Action<ScopeIdentifier,bool> change;
    private Setup setup;
    private Catalog catalog;
    private GameRegistryService registry;
    private BoardService board;
    private BoardController field;
    private BattleFlowUIStateController flow;
    private SandboxBattleUIController staging;
    private bool waiting, editing, finishing, reloading, won;
    [ThreadStatic] private static bool showingResultPanels;
    private float readyAt;
    private readonly Dictionary<int,HeroId> bindings=new();
    private readonly Dictionary<HeroId,Vector2Int> placed=new();
    private Action deferred;
    private float saveAt;
    private int dragFrame=-10;
    private Action deletion;

    internal static void Install(HarmonyLib.Harmony harmony)
    {
        void Hook(Type t,string name,string handler,bool before=false)
        {
            var method=AccessTools.DeclaredMethod(t,name)??throw new MissingMethodException(t.Name,name);
            var patch=new HarmonyMethod(typeof(Editor),handler);
            harmony.Patch(method,prefix:before?patch:null,postfix:before?null:patch);
        }
        Hook(typeof(FMODBattleAudioService),"_HandleNotifications_b__15_5",nameof(AllowArrivalVoice),true);
        Hook(typeof(FMODBattleAudioService),"StopEncounterBGM",nameof(KeepMusic),true);
        Hook(typeof(FMODBattleAudioService),"StartBGM",nameof(ResumeMusic),true);
        // Bind the concrete item instance. The other overload accepts a boxed
        // nullable ID which is unsafe to read from empty IL2CPP placeholders.
        var bindItem=AccessTools.DeclaredMethod(typeof(Il2CppEmber.Scopes.GameRun.UI.Slots.PlaceholderSlotView),
            "SetItemSlot",new[]{typeof(Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Items.IReadOnlyItemData),typeof(bool),typeof(bool)});
        harmony.Patch(bindItem,postfix:new HarmonyMethod(typeof(Editor),nameof(ItemBound)));
        Hook(typeof(HealthBarView),"InitializeEquipmentSlots",nameof(BarBound));
        Hook(typeof(HealthBarView),"UpdateEquipmentSlots",nameof(BarBound));
        Hook(typeof(HealthBarView),"OnDestroy",nameof(BarGone));
        Hook(typeof(NavigationUIController),"UpdateInput",nameof(AllowNavigation),true);
        Hook(typeof(FeedbackController),"Show",nameof(AllowFeedback),true);
        Hook(typeof(CatwalkController),"StartIntroCatwalk",nameof(SkipEntrance),true);
        Hook(typeof(DifficultyService),"Init",nameof(SandboxDifficulty));
        Hook(typeof(ChallengeService),"Init",nameof(AllowCampaignChallenges),true);
        Hook(typeof(BoardService),"Init",nameof(BeforeBoardReady),true);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(BoardService),"InitializeBoard"),
            prefix:new HarmonyMethod(typeof(Editor),nameof(BeginEnemyIds)),
            finalizer:new HarmonyMethod(typeof(Editor),nameof(EndEnemyIds)));
        Hook(typeof(GameRegistryService),"CreateEnemy",nameof(EnemyCreated));
        Hook(typeof(EnemyCardView),"SetEnemy",nameof(EnemyShown));
        Hook(typeof(BoardController),"_HandleNotifications_b__38_0",nameof(Placed));
        Hook(typeof(BottomHeroView),"SetHero",nameof(Bind));
        Hook(typeof(BottomHeroView),"SetEmpty",nameof(Unbind));
        Hook(typeof(HeroCardView),"OnPointerClick",nameof(AllowCardClick),true);
        Hook(typeof(RunSessionService),"StartResolution",nameof(BeforeFight),true);
        Hook(typeof(BattleInputHandlerController),"CheckDragInputSync",nameof(AllowBattleInput),true);
        Hook(typeof(BattleInputHandlerController),"OnPointerDownSync",nameof(AllowBattleInput),true);
        Hook(typeof(BattleHeroDragSubController),"OnDragRenderImpl",nameof(HeroDrag));
        Hook(typeof(ItemDragSubController),"OnDragRenderImpl",nameof(ItemDrag));
        Hook(typeof(BattleFlowUIStateController),"_HandleNotifications_b__26_0",nameof(BattleResultReady));
        // The delayed panel callback checks IsBossFloor directly, without
        // calling ContinueWithShortAnimation. Scope the override to that UI call.
        var showPanels=AccessTools.DeclaredMethod(typeof(BattleFlowUIStateController.__c__DisplayClass30_0),"_OnStart_b__2");
        harmony.Patch(showPanels,prefix:new HarmonyMethod(typeof(Editor),nameof(BeforeResultPanels)),
            finalizer:new HarmonyMethod(typeof(Editor),nameof(AfterResultPanels)));
        Hook(typeof(RunSessionDataReader),"get_IsBossFloor",nameof(ShowOrdinaryResults));
        Hook(typeof(BattleFlowUIStateController),"_InitializeBattleWonPanel_b__32_0",nameof(Proceed),true);
        Hook(typeof(BattleFlowUIStateController),"_OnStart_b__30_1",nameof(Proceed),true);
    }

    internal Editor(string path,Action<string> logger,Action<ScopeIdentifier,bool> switchScope,Setup history=null)
    {
        file=history==null ? path : null; log=logger; change=switchScope;
        try { setup=history??Setup.Load(path); }
        catch(Exception ex) { log("Could not read Playground layout. "+ex.Message); setup=new(); }
        live=this;
    }

    internal void Prepare(SandboxBattleUIController editor)
    {
        ClearUI();
        entering=null;
        staging=editor;
        waiting=true;
        reloading=finishing=editing=won=false;
        saveAt=0;
        placed.Clear();
        bindings.Clear();
        bars.Clear();
        members.Clear();
        enemyBindings.Clear();
        formation=null;
        sandboxStage=null;
        itemCounts.Clear();
        recordedItems.Clear();
        recordedRelics.Clear();
        sizeBonuses.Clear();
        registry=null; field=null; board=null; flow=null;
        // Allow the scope which invoked OnStart to finish before switching again.
        if(editor._start)
        {
            editor._start.interactable=false;
            var canvas=editor._start.GetComponentInParent<Canvas>();
            if(canvas) canvas.enabled=false;
        }
    }

    private static void SandboxDifficulty(DifficultyService __instance)
    {
        if(live==null) return;
        int maximum=__instance._singleton.MaxDifficultyIndex;
        int difficulty=live.setup.History?.Difficulty??maximum;
        __instance.SetDifficulty(difficulty>=0 && difficulty<=maximum ? difficulty : maximum);
    }

    // ChallengeService.Init copies the menu toggle into this new run. If set,
    // GameRegistryService.Init grants a Rift Seal before we restore the layout.
    // Leave the sandbox's fresh challenge data inactive. Individual trial
    // encounters and manually equipped seals still come from the layout.
    private static bool AllowCampaignChallenges()=>live==null;

    private void ConfigureEndless(bool endless)
    {
        var run=staging._runSessionService;
        if(!endless && !run.Data.IsEndlessMode) return;
        int index=-1;
        if(endless)
        {
            if(run.Data.EndlessMaps is null || run.Data.EndlessMaps.Count==0) run.InitializeEndlessData();
            if(run.Data.EndlessMaps is null || run.Data.EndlessMaps.Count==0)
                throw new InvalidOperationException("No native Endless maps available.");
            // Native CreateEnemy reads its scaling table and CurrentEndlessCycle.
            var scalings=registry.Data.EnemyScalings;
            if(scalings.Count==0)
            {
                var entries=EmberBalancing.Instance.GetAll<IEnemyScalingEntry>();
                int count=entries.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<IEnemyScalingEntry>>().Count;
                for(int i=0;i<count;i++)
                {
                    var row=entries[i].TryCast<EnemyScalingEntry>();
                    if(row is null || row.DisabledInGame || row._targetEnemyId<=0) continue;
                    scalings[row.TargetEnemyRef]=entries[i];
                }
            }
            index=setup.EndlessIndex;
        }
        run.Data.CurrentEndlessFloor.Value=(ObscuredInt)index;
        if(endless) log($"Endless floor {index+1}, cycle {run.Data.CurrentEndlessCycle.CurrentValue}, scaling entries {registry.Data.EnemyScalings.Count}.");
    }

    private RunSessionService entering;
    private static bool SkipEntrance(CatwalkController __instance)
    {
        if(live==null) return true;
        // Finish once all the native battle listeners have subscribed.
        live.entering=__instance._runSessionService;
        return false;
    }

    private void SetProgress(Option stage,IEncounterEntry encounter)
    {
        var data=staging._runSessionService.Data;
        var chunks=data.ActChunks;
        if(chunks is not { Length:>0 }) return;
        var sizes=chunks.Select(c=>c.Floors.Length).ToArray();
        int floor=stage.Group==3?sizes.Sum():stage.Floor;
        if(floor<1 || floor>sizes.Sum()) return;
        // Guildrun calls the two six-fight sections chunks. Moving the
        // cursor directly avoids awarding skipped floor rewards.
        var (chunk,node)=Setup.FloorPosition(floor,sizes);
        data.CurrentChunkIndex=chunk;
        data.CurrentFloorNodeIndex=node;
        data.CurrentFloor.Value=floor-1;
        if(stage.Group<2) chunks[chunk].Floors[node].Encounter=encounter;
        log($"Sandbox progress floor {floor}, chunk {chunk}, node {node}.");
    }

    private void EnterBattle()
    {
        waiting=false;
        catalog??=new Catalog(log);
        bool imported=setup.History?.Stage==setup.Stage;
        if(!catalog.Stages.TryGetValue(setup.Stage,out var stage))
        {
            if(imported) throw new InvalidOperationException($"Recorded stage {setup.Stage} is unavailable.");
            stage=catalog.Fights.First();
        }
        if(!imported && stage.Group<2 && stage.Tier!=3)
        {
            string encounterGroup=((StageEntry)stage.Entry).GroupName;
            stage=catalog.Fights.First(o=>o.Group==stage.Group && o.Floor==stage.Floor &&
                ((StageEntry)o.Entry).GroupName==encounterGroup);
        }
        if(setup.Stage!=stage.Id) setup.Enemies=null;
        setup.Stage=stage.Id;
        setup.Rule=Setup.FightRule(stage.Id,stage.Group,stage.Tier,setup.Rule);
        setup.EndlessFloor=Math.Max(1,setup.EndlessFloor);
        registry=staging._gameRegistryService.Cast<GameRegistryService>();
        // Never discard unexpected contents or merge a sandbox into a saved run.
        int heroes=registry.Data.Heroes.Count, items=registry.Data.Items.Count;
        bool hasSave=registry._runPersistenceReader.GameRunSaveDto is not null;
        if(hasSave || heroes!=0 || items!=0)
            throw new InvalidOperationException($"Expected a fresh sandbox. Found {heroes} heroes, {items} items, " +
                $"campaign save loaded={hasSave}, challenge run={registry._challengeModeReader.IsChallengeRun}.");
        registry.DebugClearPendingChoices();
        registry.SetTeamSizeFromNetworkData(BasePartySize);
        staging._runSessionService.DebugSetCombatSeedOverride(imported ? setup.History.Seed : 1);
        PrepareImportedBattle((StageEntry)stage.Entry);
        IEncounterEntry encounter;
        try { encounter=BuildEncounter((StageEntry)stage.Entry); }
        catch(Exception ex) when(setup.Enemies!=null)
        {
            log("Could not load the custom enemies. Restoring the original formation. "+ex);
            setup.Enemies=null;
            encounter=BuildEncounter((StageEntry)stage.Entry);
        }
        // The board reads the debug stage, while some scene consumers retain
        // the current encounter on a return from placement or results.
        staging._runSessionService.DebugSetEncounter(encounter,
            new Il2CppSystem.Nullable<BattleFlowState>(BattleFlowState.Placement));
        SetProgress(stage,encounter);
        staging._runSessionService.Data.CurrentEncounter=encounter;
        if(MatchArchive.IsTrialRule(setup.Rule))
            staging._runSessionService.Data.EventFightEncounter=encounter.Cast<IStageEntry>();
        ConfigureEndless(stage.Group==3);
        log($"Opening sandbox stage {stage.Id}  {stage.Name}");
        Restore();
        staging=null;
        readyAt=Time.unscaledTime+.15f;
        change(ScopeIdentifiers.Battle,false);
    }

    private static void BeforeBoardReady(BoardService __instance)
    {
        var editor=live;
        if(editor==null) return;
        editor.board=__instance;
        if(editor.setup.Rule==0 && editor.setup.History==null) return;
        try
        {
            // Restore() has equipped the party and set all counters. A refresh
            // after Init runs Red Rift's stat modifiers on already-spawned
            // enemies through the hero-only registry, seven failures per enemy.
            if(editor.registry!=null && editor.registry.Data.Enemies.Count==0 &&
                __instance._gameRegistryService.Pointer==editor.registry.Pointer)
                __instance._effectsService.RefreshConstantEffects();
        }
        catch(Exception ex) { editor.log("Sandbox pre-battle bonuses: "+ex.Message); }
    }

    private static void Placed(BoardController __instance,
        Il2CppEmber.Scopes.Battle.Board.Notifications.HeroPlacedNotification __0)
    {
        if(live==null || (live.field && live.field!=__instance)) return;
        live.placed[__0.HeroId]=__0.Position;
        if(live.editing) live.saveAt=Time.unscaledTime+.4f;
    }

    private static void Bind(BottomHeroView __instance,IReadOnlyHeroData __0)
    {
        if(live==null || __0 is null) return;
        try { live.bindings[__instance.GetInstanceID()]=__0.HeroId; }
        catch(Exception ex){ live.log("Sandbox hero slot binding failed. "+ex.Message); }
    }

    private static void Unbind(BottomHeroView __instance)=>live?.bindings.Remove(__instance.GetInstanceID());

    private static bool BeforeFight(RunSessionService __instance)
    {
        var e=live;
        if(e==null || !e.editing || e.field._runSessionService.Pointer!=__instance.Pointer) return true;
        if(e.popup || e.enemyDrag!=null || e.ArenaBusy || e.registry.Data.HeroesOnBoardCount()==0) return false;
        if(!e.formationReady && e.setup.Enemies!=null){ e.Notice("Restore the formation under Change Fight before starting."); return false; }
        if(e.registry.Data.Enemies.Count==0){ e.Notice("Add an enemy before starting the fight."); return false; }
        try
        {
            e.SaveLayout();
            e.editing=false;
            e.finishing=true;
            e.ClearUI();
            return true;
        }
        catch(Exception ex){ e.Report(ex); return false; }
    }

    private static void BattleResultReady(BattleFlowUIStateController __instance,BattleEndedNotification __0)
    {
        if(live==null) return;
        live.won=__0.IsVictory;
        if(!live.won) return;
        var title=__instance._battleResultPanelView?.PanelTitleText;
        if(!title) return;
        string localized=__instance._localization?.BattleWon;
        title.text=string.IsNullOrWhiteSpace(localized) ? "Battle won" : localized;
    }

    private static void BeforeResultPanels(BattleFlowUIStateController.__c__DisplayClass30_0 __instance,out bool __state)
    {
        __state=showingResultPanels;
        showingResultPanels=live!=null && __instance.state==BattleFlowState.Result;
    }

    private static void ShowOrdinaryResults(ref bool __result)
    {
        if(showingResultPanels && live?.won==true) __result=false;
    }

    private static void AfterResultPanels(bool __state) => showingResultPanels=__state;

    private static bool Proceed()
    {
        if(live==null || !live.finishing) return true;
        live.deferred=live.Reload;
        return false;
    }

    // The battle also polls the pointer independently of Unity's UI raycaster.
    // Don't start a board/portrait drag through a picker or an editor hit target.
    private static bool AllowBattleInput()
    {
        var e=live;
        if(e==null || !e.editing || e.deletion!=null) return true;
        if(e.hidden) return true;
        if(e.popup || e.enemyDrag!=null || e.OverInspectedCard() || e.Over(e.leaveButton) || e.Over(e.clearButton) || e.Over(e.hideButton) || e.Over(e.shardButton) || e.Over(e.fightControls) || e.Over(e.metaButton) || e.Over(e.enemyButton) || e.Over(e.relicAdd)) return false;
        foreach(var spot in e.controls.Values)
            if(e.Over(spot.Rect)) return false;
        return true;
    }

    private static void HeroDrag(HeroDragState __0)
    {
        if(live?.editing!=true || __0 is null || !__0.IsLocal) return;
        var id=__0.DraggedHeroId;
        live.Drag(()=>live.registry.DiscardHero(id));
    }

    private static void ItemDrag(ItemDragState __0)
    {
        if(live?.editing!=true || __0 is null || !__0.IsLocal) return;
        var id=__0.DraggedItemId;
        live.Drag(()=>live.registry.DiscardItem(id));
    }

    private void Drag(Action discard)
    {
        // A hidden editor never shows Delete or consumes the drop. A pending
        // deletion would otherwise prevent H and layout saves indefinitely.
        if(hidden) { saveAt=Time.unscaledTime+.4f; return; }
        dragFrame=Time.frameCount;
        deletion=discard;
    }

    // Only suppress the hero collection voice. Battle effects and combat
    // voice lines still use the native audio service.
    private static bool AllowArrivalVoice()=>live==null;
    private FMODBattleAudioService musicOwner;
    private bool changingBattle;

    private static bool KeepMusic(FMODBattleAudioService __instance)
    {
        if(live==null || !live.changingBattle || string.IsNullOrEmpty(__instance._currentEncounterBGMPath)) return true;
        live.musicOwner=__instance;
        return false;
    }

    private static bool ResumeMusic(FMODBattleAudioService __instance)
    {
        var editor=live;
        if(editor==null || !editor.changingBattle) return true;
        var previous=editor.musicOwner;
        string path=previous?._currentEncounterBGMPath ?? __instance._currentEncounterBGMPath;
        if(string.IsNullOrEmpty(path)) return true;
        editor.changingBattle=false;
        editor.musicOwner=null;
        try
        {
            if(__instance._audioService.TryGetActiveEvent(path,out _))
            {
                // The event lives on the application service. Transfer its
                // stop responsibility to the new scope without restarting it.
                __instance._currentEncounterBGMPath=path;
                return false;
            }
        }
        catch(Exception ex) { editor.log("Music handoff unavailable. "+ex.Message); }
        if(previous is not null) previous.StopEncounterBGM();
        __instance._currentEncounterBGMPath=null;
        return true;
    }

    private void ReleaseMusic()
    {
        changingBattle=false;
        var previous=musicOwner;
        musicOwner=null;
        if(previous is not null) previous.StopEncounterBGM();
    }

    private void Reload()
    {
        if(reloading) return;
        changingBattle=true;
        reloading=true;
        editing=false;
        ClearUI();
        change(ScopeIdentifiers.SandboxBattle,true);
    }

    private void Exit()
    {
        if(editing) SaveLayout();
        ReleaseMusic();
        editing=false; reloading=true;
        ClearUI();
        change(ScopeIdentifiers.MainMenu,true);
    }

    internal void Tick()
    {
        try
        {
            FinishArenaPreview();
            if(ArenaBusy && deferred!=null) return;
            var job=deferred;
            deferred=null;
            if(job!=null){ job(); return; }
            if(reloading) return;
            if(waiting){ EnterBattle(); return; }
            if(entering is not null)
            {
                var run=entering;
                entering=null;
                if(run.Data.BattleFlowState.Value==BattleFlowState.Intro) run.CompleteIntro();
            }
            if(Keyboard.current?.escapeKey.wasPressedThisFrame==true && popup){ ClosePopup(); return; }
            if(!field || !flow)
            {
                if(Time.unscaledTime<readyAt) return;
                readyAt=Time.unscaledTime+.25f;
                field=Object.FindObjectOfType<BoardController>(true);
                flow=Object.FindObjectOfType<BattleFlowUIStateController>(true);
                if(!field || !flow) return;
            }
            var state=field._runSessionDataReader.BattleFlowState.CurrentValue;
            if(state==BattleFlowState.Result)
            {
                if(editing){ editing=false; ClearUI(); }
                finishing=true;
                return;
            }
            if(state!=BattleFlowState.Placement || finishing) return;
            if(!editing)
            {
                if(!field._startBattleButton || (!field._startBattleButton.gameObject.activeInHierarchy && setup.Enemies?.Count!=0)) return;
                BuildUI();
                // The navigation HUD can survive the staging-to-battle switch.
                var route=Object.FindObjectOfType<ChunkUIController>();
                if(route && !field._runSessionDataReader.IsEndlessMode)
                {
                    try { route.InitializeActStructure(); }
                    catch(Exception ex) { log("Run bar refresh unavailable. "+ex.Message); }
                }
                var current=field._runSessionDataReader.GetCurrentEncounter()?.TryCast<Il2CppEmber.Balancing.Sheets.Encounters.Stages.StageEntry>();
                log($"Sandbox placement. Requested {setup.Stage}, loaded {current?.Id.SequentialId}, enemies {registry.Data.Enemies.Count}, party {PartySize}, reserve {registry._dataReader.MaxHeroesInReserve.CurrentValue}.");
                VerifyEnemies(current);
                if(current is not null && current.Id.SequentialId!=setup.Stage)
                    Notice("Fight selection could not be applied. Choose another fight.");
                editing=true;
                ApplyCounters();
                // Recreate completed perks without paying out completed quests again.
                CompleteQuests(restoring:true);
                if(setup.History!=null)
                {
                    var history=setup.History;
                    var bossNotice=CheckActBossEffect(history);
                    if(formationReady && (history.Fallbacks>0 || history.DefaultPlacement || bossNotice.Length!=0))
                    {
                        Notice((bossNotice+(history.Fallbacks>0 ? "Unknown B ranks use the first listed choice. " : "")+
                            (history.DefaultPlacement ? "Missing positions use default placement." : "")).Trim());
                        history.Fallbacks=0;
                        history.DefaultPlacement=false;
                    }
                }
                RefreshSlots();
            }
            TickUI();
            if(saveAt>0 && Time.unscaledTime>=saveAt && deletion==null)
            {
                saveAt=0;
                SaveLayout();
            }
        }
        catch(Exception ex)
        {
            if(enemyDrag!=null) CancelEnemyDrag();
            Report(ex);
            if(!editing && !finishing){ ClearUI(); reloading=true; change(ScopeIdentifiers.MainMenu,true); }
        }
    }

    private string lastError;
    private void Report(Exception ex)
    {
        if(lastError!=ex.ToString()) log("Playground error. "+ex);
        lastError=ex.ToString();
        Notice(ex.Message);
    }

    public void Dispose()
    {
        if(live==this) live=null;
        ReleaseMusic();
        ClearUI();
        ClearFormationPreviews();
        if(enemyGlyph) Object.Destroy(enemyGlyph);
        if(enemyHex) Object.Destroy(enemyHex);
    }
}
