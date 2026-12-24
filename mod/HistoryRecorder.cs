using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cppgg.leyline.balancing.Data;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Sheets.Encounters.Stages;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Balancing.SimulationBridge;
using Il2CppEmber.Scopes.Battle.BattleSimulation.Services;
using Il2CppEmber.Scopes.Battle.EndScreen;
using Il2CppEmber.Scopes.GameRun.Challenge.Data;
using Il2CppEmber.Scopes.GameRun.Player.Data.Relics;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.Persistence.Services;
using Il2CppEmber.Scopes.GameRun.RunSession.Data;
using Il2CppEmber.Scopes.GameRun.RunSession.Services;
using Il2CppEmber.Simulation.Core.Config;
using Il2CppEmber.Simulation.Core.Dto;
using Il2CppEmber.Simulation.Core.Report;
using Il2CppEmber.Simulation.Core.State;
using Il2CppEmber.Simulation.Core.State.Components.Stats;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using FP = Il2CppPhoton.Deterministic.FP;
using Fight = Dillyrun.MatchArchive.Fight;
using Hero = Dillyrun.MatchArchive.Hero;
using Outcome = Dillyrun.MatchArchive.Outcome;
using Quest = Dillyrun.MatchArchive.Quest;
using Run = Dillyrun.MatchArchive.Run;
using NativeMap = Il2CppSystem.Collections.Generic.IReadOnlyDictionary<string,Il2CppPhoton.Deterministic.FP>;
using SpecializationRef = Il2Cppgg.leyline.balancing.Data.BalancingRef<Il2CppEmber.Balancing.Sheets.Characters.Specializations.IHeroSpecializationEntry>;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private Run recordedRun;
    private Fight recordingFight;
    private IntPtr recordingService;
    private Outcome pendingScreen;
    private bool tracedCampaignStart;
    private string abandonedHistoryId;
    private bool recordingLastBoss;

    private void InstallHistoryRecorder()
    {
        // Only campaign services produce these events. Private replay runners
        // and combat previews cannot publish results into the history.
        try
        {
            Patch(typeof(BattleSimulationService),"CreateBattleConfig",nameof(HistoryBattleCreated));
            Patch(typeof(BattleSimulationService),"OnBattleFinished",nameof(HistoryBattleFinished));
            // Leave the nested life-depleted, challenge and run-state
            // notifications alone. Read the outcome after the game settles it.
            Patch(typeof(EndScreenController),"Show",nameof(HistoryEndScreen));
            HarmonyInstance.Patch(HarmonyLib.AccessTools.DeclaredMethod(typeof(RunSessionService),"AbandonRunAsync"),
                prefix:Hook(nameof(HistoryAbandoned)));
            LoggerInstance.Msg("Campaign match recording enabled. Using battle and run summaries.");
        }
        catch (Exception ex) { LoggerInstance.Warning($"Match recorder setup failed: {ex}"); }
    }

    private bool MayRecord => MatchArchive.CanRecord(Playground.Host.Active,startingReplay,playing);
    private static string HistoryId(Il2CppSystem.Guid id) => id.ToString("N");

    private static void HistoryBattleCreated(BattleSimulationService __instance,BattleConfig __result)
    {
        var m=instance;
        if (m==null || !m.MayRecord || __result==null) return;
        try { m.BeginRecordedFight(__instance,__result); }
        catch (Exception ex) { m.LoggerInstance.Warning($"Could not snapshot battle: {ex}"); }
    }

    private void BeginRecordedFight(BattleSimulationService service,BattleConfig config)
    {
        recordingFight=null;
        pendingScreen=Outcome.Unknown;
        var session=service._runSessionDataReader;
        if (session==null || session.IsDebugSession || session.HasDebugReplayJson ||
            config.HeroDtos==null || config.HeroDtos.Length==0) return;
        if (session.IsEndlessMode)
        {
            // Endless follows a campaign victory. Track the floor independently
            // so neither a retry nor a loss can change the campaign's result.
            historyArchive.NoteEndlessFloor(1+(int)session.CurrentEndlessFloor.CurrentValue);
            return;
        }
        var save=service._runSessionService._gameRunPersistenceService;
        if (!RecordingMatches(session))
        {
            recordedRun=historyArchive.Resume(Guid.Parse(HistoryId(session.RunId)),session.RunSeed.CurrentValue,
                DateTime.Now.AddSeconds(-PlayedSeconds(save)));
        }
        if (recordedRun==null) return;
        if (!tracedCampaignStart) LoggerInstance.Msg("Campaign start — capturing lineup.");
        var battle=CaptureLineup(service,config);
        if (battle.Party.Length==0) return;
        if (!tracedCampaignStart) LoggerInstance.Msg($"Campaign start — lineup captured, party size {battle.Party.Length}.");
        try
        {
            if (battle.Party.Length==1) battle.PartyOrder=new[]{0};
            else
            {
                // Use the concrete registry just like Playground's SaveLayout.
                // Avoid marshalling HeroId through a generic IL2CPP interface.
                var roster=new List<string>(battle.Party.Length);
                foreach (var hero in service._gameRegistryDataReader.Data.Heroes.Values)
                    roster.Add(HistoryId(hero.HeroId.Guid));
                battle.PartyOrder=battle.OrderFromRoster(roster);
            }
        }
        catch (Exception ex) { LoggerInstance.Warning("History roster order: "+ex.Message); }
        battle.Stage=session.GetCurrentEncounter()?.TryCast<StageEntry>()?.Id.SequentialId ?? 0;
        battle.Trial=session.IsCurrentEncounterEventFight || battle.Stage/1000==50;
        try
        {
            // Read the same concrete relic list used by the Playground.
            var bosses=service._playerReader.Data.ActiveActBossRelics;
            if (bosses!=null) battle.ActBossEffect=bosses.Count==0 ? 0 : bosses[0].EntryRef.Id.SequentialId;
        }
        catch (Exception ex) { LoggerInstance.Warning("History act boss effect: "+ex.Message); }
        if (!tracedCampaignStart) LoggerInstance.Msg($"Campaign start — party order and boss effect {battle.ActBossEffect} checked.");
        // The simulation config lists owned relics only. Capture temporary
        // fight rules separately, including the exact objective of a trial.
        try
        {
            var limited=service._playerReader.GetActiveLimitedRelics();
            int count=limited?.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<IReadOnlyLimitedRelic>>().Count??0;
            var events=new List<int>();
            for (int i=0;i<count;i++)
            {
                int rule=limited[i].EntryRef.Id.SequentialId;
                if (battle.Trial ? MatchArchive.IsTrialRule(rule) : MatchArchive.IsChallenge(rule))
                    battle.Encounter??=new MatchArchive.Encounter { Rule=rule };
                else if (MatchArchive.IsCombatEventEffect(rule)) events.Add(rule);
            }
            if (events.Count!=0) battle.CombatEventEffects=events.ToArray();
        }
        catch (Exception ex) { LoggerInstance.Warning("History encounter rule: "+ex.Message); }
        battle.Number=MatchArchive.StageNumber(battle.Stage);
        if (battle.Number==0)
        {
            var prior=recordedRun.Fights.LastOrDefault(f=>f.Act==battle.Act && !f.Trial);
            battle.Number=prior==null ? 1 : prior.Number+(prior.Result==Outcome.Defeat || battle.Trial ? 0 : 1);
        }
        recordedRun.Rift|=service._challengeReader.IsChallengeRun || battle.Relics.Contains(MatchArchive.RedRift);
        recordedRun.Difficulty=recordedRun.Rift ? MatchArchive.RedRift : save._difficultyReader.SelectedDifficultyIndex.CurrentValue;
        recordingLastBoss=!battle.Trial && battle.Boss && session.IsLastChunk && session.IsLastAct;
        recordingService=service.Pointer;
        recordingFight=battle;
        if (!tracedCampaignStart) LoggerInstance.Msg("Campaign start — battle snapshot ready.");
    }

    private static long PlayedSeconds(GameRunPersistenceService save) =>
        Math.Max(0,save?._playerStatsReader?.GetTimePlayedSeconds() ?? 0);

    private static Dictionary<string,decimal> ReadValues(NativeMap data)
    {
        if (data==null) return null;
        var result=new Dictionary<string,decimal>();
        var map=data.TryCast<Il2CppSystem.Collections.Generic.Dictionary<string,FP>>();
        if (map!=null)
        {
            foreach (var pair in map) result[pair.Key]=(decimal)pair.Value.AsDouble;
        }
        else
        {
            var keys=data.Keys.GetEnumerator();
            var iterator=keys.Cast<Il2CppSystem.Collections.IEnumerator>();
            while (iterator.MoveNext()) result[keys.Current]=(decimal)data[keys.Current].AsDouble;
        }
        return result;
    }

    // An IL2CPP Nullable<T> getter returns a boxed T or null. Use the actual
    // boxed value, never the generated Nullable wrapper for this property.
    private static unsafe int RecordedSpecialization(HeroData hero)
    {
        // Prefer the live choice. The save DTO also exposes its numeric ID
        // independently of the active ability, added class or triggered effects.
        var liveGetter=IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.il2cpp_object_get_class(hero.Pointer),
            "get_Specialization",0);
        var error=IntPtr.Zero;
        if (liveGetter!=IntPtr.Zero)
        {
            var choice=IL2CPP.il2cpp_runtime_invoke(liveGetter,hero.Pointer,null,ref error);
            if (error==IntPtr.Zero && choice!=IntPtr.Zero &&
                new Il2CppSystem.Object(choice).TryCast<SpecializationRef>() is {} reference &&
                reference.Id.SequentialId>0) return reference.Id.SequentialId;
        }
        var saved=hero.ToSaveDto();
        var getter=IL2CPP.il2cpp_class_get_method_from_name(IL2CPP.il2cpp_object_get_class(saved.Pointer),
            "get_SpecializationSequentialId",0);
        if (getter==IntPtr.Zero) throw new MissingMethodException("HeroSaveDto.SpecializationSequentialId");
        error=IntPtr.Zero;
        var boxed=IL2CPP.il2cpp_runtime_invoke(getter,saved.Pointer,null,ref error);
        Il2CppException.RaiseExceptionIfNecessary(error);
        if (boxed==IntPtr.Zero || IL2CPP.il2cpp_object_get_class(boxed)!=Il2CppClassPointerStore<int>.NativeClassPtr)
            return 0;
        return new Il2CppSystem.Object(boxed).Unbox<int>();
    }

    private Fight CaptureLineup(BattleSimulationService service,BattleConfig config)
    {
        var registry=service._gameRegistryDataReader;
        Hero[] Team(Il2CppReferenceArray<CharacterDto> team)
        {
            var list=new List<Hero>();
            if (team==null) return list.ToArray();
            foreach (var unit in team)
            {
                if (unit==null) continue;
                var items=unit.EquippedItems;
                int count=items?.Length??0;
                var hero=new Hero {
                    Entity=HistoryId(unit.EntityId.Guid),Id=unit.CharacterRef.Id.SequentialId,Rank=unit.Rank,
                    DamageLevel=unit.DamageLevel,StartingHealth=(decimal)unit.CombatStartMaxHealthModifier.AsDouble,
                    Active=unit.ActiveAbility?.Id.SequentialId??0, Data=ReadValues(unit.PermanentCustomData),
                    Items=new int[count],ItemIds=new string[count],ItemData=new Dictionary<string,decimal>[count],
                    Classes=unit.HeroClasses?.Select(c=>c.Id.SequentialId).ToArray()??Array.Empty<int>(),
                    Stats=new Dictionary<int,decimal>()
                };
                if ((registry.TryGetHeroData(unit.EntityId,out var found) ||
                    registry.TryGetHeroData(HeroId.FromEntityId(unit.EntityId),out found)) &&
                    found.TryCast<HeroData>() is {} data)
                {
                    var pos=data.CellPosition;
                    hero.CellX=pos.x;
                    hero.CellY=pos.y;
                    if (registry.IsHeroInReserve(data.HeroId)) hero.ReserveSlot=registry.GetHeroReserveIndex(data.HeroId);
                    if (hero.Rank>=2)
                    {
                        try { hero.ChoiceHint=RecordedSpecialization(data); }
                        catch (Exception ex) { LoggerInstance.Warning($"Hero {hero.Id} specialization: {ex}"); }
                    }
                }
                if (hero.Rank>=2 && hero.ChoiceHint==0)
                    LoggerInstance.Warning($"No specialization in campaign hero {hero.Id} at rank {hero.Rank}.");
                var upgrades=new List<int>();
                var modifiers=unit.AppliedRankModifiers;
                if (modifiers!=null)
                    for (int r=0;r<=MaxFormationRankKey;r++)
                        if (modifiers.ContainsKey(r) && modifiers[r] is {} entry) upgrades.Add(entry.Id.SequentialId);
                hero.Modifiers=upgrades.ToArray();
                var mods=unit.StatModifications;
                if (mods!=null)
                {
                    int n=mods.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<StatModification>>().Count;
                    for (int i=0;i<n;i++)
                    {
                        var stat=mods[i];
                        int key=(int)stat.Type;
                        hero.Stats[key]=hero.Stats.GetValueOrDefault(key)+(decimal)stat.Value.AsDouble;
                    }
                }
                for (int i=0;i<count;i++)
                {
                    var item=items[i];
                    if (item==null) continue;
                    hero.Items[i]=item.ItemRef.Id.SequentialId;
                    hero.ItemIds[i]=HistoryId(item.Id.Guid);
                    hero.ItemData[i]=ReadValues(item.PermanentCustomData);
                }
                list.Add(hero);
            }
            return list.ToArray();
        }
        var enemies=new List<int>();
        var enemyEntities=new List<string>();
        var cells=new List<int>();
        string enemyPrefix=null;
        if (config.EnemyDtos!=null)
            foreach (var unit in config.EnemyDtos)
                if (unit!=null)
                {
                    var registered=registry.TryGetEnemyData(unit.EntityId,out var enemy);
                    var entry=registered ? enemy.EnemyRef.Id : unit.CharacterRef.Id;
                    // EnemyData.CellPosition is a stub returning (0,0). Use the
                    // simulation position of this specific enemy, including duplicates.
                    var pos=unit.Position;
                    var cell=Playground.HistoryBattle.BoardCell(pos.X.AsDouble,pos.Z.AsDouble,config.CellSize.AsDouble);
                    cells.Add(cell.X);
                    cells.Add(cell.Y);
                    enemyPrefix??=entry.Prefix;
                    enemies.Add(entry.SequentialId);
                    enemyEntities.Add(HistoryId(unit.EntityId.Guid));
                }
        var relics=config.ActiveRelics;
        int n=relics?.Length??0;
        var fight=new Fight {
            Seed=config.Seed,Act=config.CurrentChunkIndex+1,Boss=config.IsBossFloor,
            RewindActive=service._playerReader.IsStabilizerActive.CurrentValue,
            RewindShards=service._playerReader.AccumulatedShards.CurrentValue,
            Balance=config.CurrentPlayerShards,EnemyCells=cells.Count==2*enemies.Count ? cells.ToArray() : null,
            EnemyEntities=enemyEntities.ToArray(),
            Party=Team(config.HeroDtos),Reserve=Team(config.ReserveHeroDtos),Enemies=enemies.ToArray(),EnemyPrefix=enemyPrefix,
            Relics=new int[n],RelicIds=new string[n],RelicData=new Dictionary<string,decimal>[n],
            Global=ReadValues(config.GlobalPermanentCustomData)??new()
        };
        for (int i=0;i<n;i++)
        {
            var r=relics[i];
            fight.Relics[i]=r.EntryRef.Id.SequentialId;
            fight.RelicIds[i]=HistoryId(r.Id.Guid);
            fight.RelicData[i]=ReadValues(r.PermanentCustomData);
        }
        fight.Quests=RecordedQuests(service,fight);
        fight.ReadCounters();
        return fight;
    }

    private Quest[] RecordedQuests(BattleSimulationService service,Fight fight)
    {
        var quests=new List<Quest>();
        var effects=service._effectsReader;
        foreach (var hero in fight.Party.Concat(fight.Reserve))
        for (int i=0;i<hero.Items.Length;i++)
        {
            if (hero.ItemIds[i]==null) continue;
            try
            {
                var entry=BalancingExtensions.ToEntry(new BalancingRef<IItemEntry>(
                    new BalancingEntryId("tem",hero.Items[i])))?.TryCast<ItemEntry>();
                if (entry==null || !entry.HasQuestEffect) continue;
                var id=new ItemId(new Il2CppSystem.Guid(hero.ItemIds[i]));
                quests.Add(new Quest { Item=hero.ItemIds[i],Name=entry.Title,
                    Complete=effects.IsQuestEffectCompleted(id),Progress=effects.GetQuestEffectProgress(id) });
            }
            catch (Exception ex) { LoggerInstance.Warning($"History item quest {hero.Items[i]}: {ex.Message}"); }
        }
        for (int i=0;i<fight.Relics.Length;i++)
        {
            try
            {
                var entry=BalancingExtensions.ToEntry(new BalancingRef<IRelicEntry>(
                    new BalancingEntryId("Relic",fight.Relics[i])))?.TryCast<RelicEntry>();
                if (entry==null || !entry.HasQuestEffect) continue;
                var id=new RelicId(new Il2CppSystem.Guid(fight.RelicIds[i]));
                quests.Add(new Quest { Relic=true,Item=fight.RelicIds[i],Name=entry.Title,
                    Complete=effects.IsQuestEffectCompleted(id),Progress=effects.GetQuestEffectProgress(id) });
            }
            catch (Exception ex) { LoggerInstance.Warning($"History relic quest {fight.Relics[i]}: {ex.Message}"); }
        }
        return quests.ToArray();
    }

    private static void HistoryBattleFinished(BattleSimulationService __instance,SimulationReport __0,
        SimulationPermanentChanges __1)
    {
        var m=instance;
        if (m?.recordingFight==null || !m.MayRecord || m.recordingService!=__instance.Pointer ||
            __0==null || __0.Result==SimulationResult.None) return;
        try { m.CompleteRecordedFight(__instance,__0,__1); }
        catch (Exception ex) { m.LoggerInstance.Warning($"Could not save battle: {ex}"); }
    }

    private void CompleteRecordedFight(BattleSimulationService service,SimulationReport report,SimulationPermanentChanges changes)
    {
        var session=service._runSessionDataReader;
        if (!RecordingMatches(session)) return;
        var fight=recordingFight;
        fight.Result=report.Result==SimulationResult.Victory ? Outcome.Victory : Outcome.Defeat;
        try
        {
            var frame=session.LastSimulationFrame;
            if (frame!=null)
            {
                fight.Elapsed=TimeSpan.FromSeconds(frame.TimeSinceStart.AsDouble).Ticks;
                try
                {
                    var stats=frame.Stats;
                    long dealt=0,taken=0;
                    foreach (var hero in fight.Party.Concat(fight.Reserve))
                    {
                        var entity=new EntityId(new Il2CppSystem.Guid(hero.Entity));
                        dealt+=stats.GetTotalDamageDealt(entity);
                        taken+=stats.GetTotalDamageTaken(entity);
                    }
                    foreach (var pair in stats._directDamageDealtPerRelic) dealt+=pair.Value;
                    foreach (var pair in stats._statusStacksDamageDealtPerRelic) dealt+=pair.Value;
                    fight.DamageDealt=dealt;
                    fight.DamageTaken=taken;
                }
                catch (Exception ex) { LoggerInstance.Warning($"History damage unavailable: {ex.Message}"); }
                if (fight.HasEnemyList && fight.EnemyEntities?.Length==fight.Enemies.Length)
                {
                    try
                    {
                        var defeated=new List<int>();
                        for (int i=0;i<fight.Enemies.Length;i++)
                        {
                            var id=new EntityId(new Il2CppSystem.Guid(fight.EnemyEntities[i]));
                            if (frame.TryGetEntity(id,out var enemy) ? !enemy.IsAlive() : fight.Result==Outcome.Victory)
                                defeated.Add(fight.Enemies[i]);
                        }
                        fight.DefeatedEnemies=defeated.ToArray();
                    }
                    catch (Exception ex) { LoggerInstance.Warning($"History enemy results unavailable: {ex.Message}"); }
                }
                foreach (var id in service.GetDeadHeroIds(frame))
                {
                    var key=HistoryId(id.Guid);
                    foreach (var hero in fight.Party) if (hero.Entity==key) hero.Dead=true;
                }
            }
        }
        catch (Exception ex) { LoggerInstance.Warning($"History battle frame: {ex.Message}"); }

        var end=fight.EndSnapshot();
        try
        {
            ApplyRecordedChanges(end,service,changes);
            end.Quests=RecordedQuests(service,end);
        }
        catch (Exception ex) { LoggerInstance.Warning($"History end-of-battle values: {ex}"); }
        end.ReadCounters();
        var run=recordedRun;
        run.Elapsed=PlayedSeconds(service._runSessionService._gameRunPersistenceService)*TimeSpan.TicksPerSecond;
        if (run.Elapsed<=0) run.Elapsed=Math.Max(0,(DateTime.Now-run.Date).Ticks);
        run.Fights.Add(fight);
        run.Final=end;
        recordingFight=null;
        // A battle defeat is not a campaign defeat. A rewind or a lost trial
        // can lead straight to another fight in the same run.
        var state=session.VictoryState.CurrentValue;
        var signal=Outcome.Unknown;
        if (state==RunVictoryState.Victory)
            signal=Outcome.Victory;
        else if (state==RunVictoryState.Defeat || service._playerReader.IsPlayerDefeated)
            signal=Outcome.Defeat;
        // A confirmed lost run needs no further challenge data. On a win or
        // rewind we still need to check for a failed Red Rift requirement.
        bool ended=signal!=Outcome.Unknown || pendingScreen!=Outcome.Unknown;
        bool failedRift=run.Rift && (pendingScreen==Outcome.Defeat ||
            ((!ended || fight.Result==Outcome.Victory) && service._challengeReader.RunState.CurrentValue==ChallengeState.Failed));
        run.Result=run.Rift
            ? MatchArchive.RiftOutcome(fight,failedRift,ended)
            : MatchArchive.ResolveRunOutcome(pendingScreen,signal,
                wonFinalBoss:recordingLastBoss && fight.Result==Outcome.Victory);
        pendingScreen=Outcome.Unknown;
        PersistRecordedRun();
    }

    private static void ApplyRecordedChanges(Fight end,BattleSimulationService service,SimulationPermanentChanges changes)
    {
        // The permanent change set holds absolute values, not deltas.
        static Dictionary<string,decimal> Update(Dictionary<string,decimal> prior,NativeMap latest)
        {
            var values=ReadValues(latest);
            if (values==null || values.Count==0) return prior;
            var copy=prior==null ? new Dictionary<string,decimal>() : new(prior);
            foreach (var pair in values) copy[pair.Key]=pair.Value;
            return copy;
        }
        end.Global=Update(end.Global,service._gameRegistryDataReader.GlobalPermanentCustomData);
        if (changes==null) return;
        end.Global=Update(end.Global,changes.GlobalPermanentCustomData);
        foreach (var hero in end.Party.Concat(end.Reserve))
        {
            var entity=new EntityId(new Il2CppSystem.Guid(hero.Entity));
            foreach (var change in changes._modifiedStats)
            {
                if (!change.OwnerId.Equals(entity)) continue;
                int stat=(int)change.StatType;
                hero.Stats[stat]=hero.Stats.GetValueOrDefault(stat)+(decimal)change.Delta.AsDouble;
            }
            if (changes._entityPermanentCustomData.ContainsKey(entity))
                hero.Data=Update(hero.Data,changes.GetEntityPermanentCustomData(entity));
            for (int i=0;i<hero.Items.Length;i++)
            {
                if (hero.ItemIds[i]==null) continue;
                var item=new ItemId(new Il2CppSystem.Guid(hero.ItemIds[i]));
                if (changes._itemPermanentCustomData.ContainsKey(item))
                    hero.ItemData[i]=Update(hero.ItemData[i],changes.GetItemPermanentCustomData(item));
            }
        }
        for (int i=0;i<end.Relics.Length;i++)
        {
            var relic=new RelicId(new Il2CppSystem.Guid(end.RelicIds[i]));
            if (changes._relicPermanentCustomData.ContainsKey(relic))
                end.RelicData[i]=Update(end.RelicData[i],changes.GetRelicPermanentCustomData(relic));
        }
    }

    private bool RecordingMatches(RunSessionDataReader session) =>
        session!=null && MayRecord && recordedRun!=null && recordedRun.Result==Outcome.Unknown &&
        recordedRun.RecordingId==HistoryId(session.RunId);

    private void PersistRecordedRun()
    {
        historyArchive.SaveRecording(recordedRun);
        if (recordedRun.Result!=Outcome.Unknown)
        {
            LoggerInstance.Msg($"Saved campaign match ({recordedRun.Fights.Count} battles, {recordedRun.Result}).");
            RefreshHistory();
        }
    }

    private static void HistoryEndScreen(EndScreenController __instance,bool __0)
    {
        var m=instance;
        if (m==null || !m.MayRecord) return;
        try
        {
            var session=__instance._runSessionService?._gameRunPersistenceService?._runSessionReader;
            if (session==null || session.IsDebugSession || session.HasDebugReplayJson || session.IsEndlessMode) return;
            m.RecordEndScreen(session,__0);
        }
        catch (Exception ex) { m.LoggerInstance.Warning($"History run summary: {ex}"); }
    }

    private void RecordEndScreen(RunSessionDataReader session,bool isVictory)
    {
        var key=HistoryId(session.RunId);
        if (key==abandonedHistoryId) return;
        if (recordedRun?.RecordingId!=key)
        {
            // A shop requirement can end a resumed run before its next fight.
            if (recordingFight!=null) return;
            var checkpoint=historyArchive.Resume(Guid.Parse(key),session.RunSeed.CurrentValue,DateTime.Now);
            if (checkpoint==null || checkpoint.Fights.Count==0) return;
            recordedRun=checkpoint;
        }
        if (recordingFight!=null)
        {
            // Never write the previous fight as the final one.
            pendingScreen=isVictory ? Outcome.Victory : Outcome.Defeat;
            return;
        }
        if (MatchArchive.ApplyEndScreen(recordedRun,isVictory)) PersistRecordedRun();
    }

    private static void HistoryAbandoned(RunSessionService __instance)
    {
        var m=instance;
        if (m==null || !m.MayRecord) return;
        try
        {
            var session=__instance._gameRunPersistenceService._runSessionReader;
            if (session==null) return;
            m.abandonedHistoryId=HistoryId(session.RunId);
            if (!m.RecordingMatches(session)) return;
            m.recordingFight=null;
            m.recordedRun=null;
            m.pendingScreen=Outcome.Unknown;
        }
        catch (Exception ex) { m.LoggerInstance.Warning($"History abandon: {ex}"); }
    }

}
