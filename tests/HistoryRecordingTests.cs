using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dillyrun;
using Dillyrun.Playground;
using static Dillyrun.MatchArchive;

internal static class HistoryRecordingTests
{
    private static void Check(bool ok,string test)
    {
        if (!ok) throw new Exception(test);
        Console.WriteLine("PASS "+test);
    }

    private static Hero Unit(int id,int specialization) => new() {
        Entity=id.ToString("x32"),Id=id,Rank=3,ChoiceHint=specialization,CellX=3,CellY=2,
        Items=new[]{40,0,40},ItemIds=new[]{"one",null,"two"},Modifiers=new[]{237},Classes=new[]{7},
        ItemData=new Dictionary<string,decimal>[] { new() { ["bonus"]=40 },null,new() { ["bonus"]=180 } }
    };

    private static Fight Battle(int choice,Outcome outcome) => new() {
        Party=new[]{Unit(26,2601)},Reserve=new[]{Unit(21,choice)},Enemies=new[]{42,1,42},EnemyPrefix="Enemy",
        Result=outcome,Act=2,Stage=301303,Number=6,Elapsed=TimeSpan.FromSeconds(42).Ticks,
        Relics=new[]{900,50},RelicIds=new[]{"rift","book"},RelicData=new Dictionary<string,decimal>[2],
        Quests=new[]{new Quest {Item="two",Progress=3},new Quest {Item="book",Relic=true,Complete=true}},
        Global=new() { ["totalRushTriggers"]=8,["totalStallTriggers"]=3,["globalShardsGenerated"]=25 }
    };

    private static void TestPlay(Run saved,string logs)
    {
        var options=new[] { new HistoryChoices.Option(2103,0,0,0),new HistoryChoices.Option(2101,0,0,0) };
        var first=saved.Fights[0];
        var setup=HistoryBattle.Create(saved,first,h=>HistoryBattle.Pick(h.ChoiceHint,options));
        var hero=setup.Heroes[0];
        var retry=HistoryBattle.Create(saved,saved.Fights[1],h=>(h.ChoiceHint,false));
        Check(setup.History.RewindActive && setup.History.RewindBank(10,10)==57 &&
              !retry.History.RewindActive && retry.History.RewindBank(10,10)==0,
            "opening rewind availability and stored shards survive recording, resume and replay");
        Check(setup.Stage==301303 && setup.History.Seed==412 && setup.History.Difficulty==RedRift &&
            setup.Shards==9 && setup.Counters.SequenceEqual(new[]{8,3,25,0}) && setup.History.Fallbacks==0 &&
            setup.History.Enemies.SequenceEqual(new[]{42,1,42}) && setup.History.EnemyCells[3]==6,
            "Play uses the selected fight's seed, formation, difficulty, balance and opening counters");
        Check(hero.B==2601 && hero.A==237 && hero.X==3 && hero.Y==2 && hero.Reserve==-1 &&
            setup.Heroes[1].B==2101 && setup.Heroes[1].Reserve==2 && hero.Recorded.StartingHealth==.9m &&
            hero.Recorded.DamageLevel==2 && hero.Equipment.SequenceEqual(new[]{40,0,40}),
            "Play preserves party and reserve positions, pre-retrain B ranks, A upgrades and empty slots");
        Check(hero.EquippedEffects[0].Quest==null && hero.EquippedEffects[2].Quest.Progress==3 &&
            hero.EquippedEffects[2].Data["bonus"]==180 && setup.History.Relics[1].Quest.Complete,
            "Play associates quests and bonuses with the correct copies");
        var plan=setup.RelicsToRestore(new[]{900}).ToArray();
        Check(!plan[0].Grant && plan[0].Recorded==setup.History.Relics[0] && plan[1].Grant &&
            setup.RelicsToRestore(new[]{900}).Count(r=>r.Grant && r.Id==900)==0 &&
            setup.RelicsToRestore(Array.Empty<int>()).All(r=>r.Grant),
            "Play reuses Guildrun's Red Rift on every retry and grants it when absent");
        setup.Save(null);
        hero.Equipment[0]=0;
        hero.EquippedEffects[2].Data["bonus"]=0;
        setup.Relics.Clear();
        Check(first.Party[0].Items[0]==40 && first.Party[0].ItemData[2]["bonus"]==180 && first.Relics.Length==2,
            "editing a history fight leaves the original equipment, bonuses and relics unchanged");

        var legacy=Battle(0,Outcome.Victory);
        legacy.Party[0].Rank=4;
        legacy.Party[0].Modifiers=new[]{237,421};
        legacy.Relics[0]=50;
        var old=HistoryBattle.Create(new Run(),legacy,h=>HistoryBattle.Pick(h.ChoiceHint,options));
        Check(old.Heroes[1].B==2103 && old.History.Fallbacks==1 && old.Heroes[0].S==421 &&
            old.History.Relics[0].Quest==null && old.History.Relics[1].Quest.Complete,
            "question mark selects first displayed choice, including non-numeric order, while keeping S and duplicate relics");
        var copies=old.RelicsToRestore(new[]{50}).ToArray();
        Check(!copies[0].Grant && copies[0].Recorded.Quest==null && copies[1].Grant &&
            copies[1].Recorded.Quest.Complete && old.RelicsToRestore(new[]{50,50}).All(r=>!r.Grant),
            "one starting copy covers only one saved relic and keeps each copy's quest state");
        var date=new DateTime(2026,12,15);
        var json=System.Text.Json.JsonSerializer.Serialize(new {
            CellSize="1.50",CurrentPlayerShards=18,HeroDtos=new[]{
                new { EntityId=Guid.Parse(legacy.Party[0].Entity),Position="3.90,0.00,6.75" }
            }
        });
        File.WriteAllText(Path.Combine(logs,"2026-12-14-game.3.log"),"Starting battle with config: "+json);
        HistoryBattle.RecoverLegacy(old,logs,date,0,111,CancellationToken.None);
        Check(old.Shards==-1 && old.Heroes[0].X==-1,"mismatched legacy fight cannot supply balance or positions");
        HistoryBattle.RecoverLegacy(old,logs,date,0,BattleFingerprint(json),CancellationToken.None);
        Check(old.Shards==18 && old.Heroes[0].X==1 && old.Heroes[0].Y==3 && old.Heroes[1].Reserve==0,
            "exact older fight across midnight restores the hex and balance without moving reserves");
        var imported=old.Heroes[0].Recorded;
        imported.Data=new() { ["attack"]=12,["casts"]=3,["unrelated"]=5 };
        imported.Stats=new() { [1]=19 };
        var gains=new Dictionary<int,decimal>{{1,4}};
        Check(HistoryBattle.ExtractCount(imported,new(){{"attack",4},{"casts",2}},gains)==0 &&
            imported.Stats[1]==19 && imported.Data.Count==3,"ambiguous trigger channels preserve the original bonuses");
        Check(HistoryBattle.ExtractCount(imported,new(){{"attack",4},{"casts",1}},gains)==3 &&
            imported.Stats[1]==7 && imported.Data.Single().Value==5,"editable triggers leave unrelated gains and avoid double-counting");
    }

    private static void TestPartyOrder(string logs)
    {
        var run=new Run { RecordingId=Guid.NewGuid().ToString("N"),Date=new DateTime(2026,12,18) };
        var fight=Battle(701,Outcome.Victory);
        fight.Party=new[]{Unit(18,1803),Unit(24,2402),Unit(20,2002)};
        fight.Reserve=new[]{Unit(7,701)};
        fight.Party[2].CellX=6;
        fight.Party[2].Items[0]=612;
        fight.Seed=17;
        fight.RewindActive=true;
        fight.Balance=3;
        fight.Relics[1]=1022;
        fight.Quests[1].Complete=false;
        fight.Quests[1].Progress=13;
        run.Fights.Add(fight);
        Setup Play()=>HistoryBattle.Create(run,fight,h=>(h.ChoiceHint,false));
        var roster=new[]{fight.Party[2],fight.Party[0],fight.Party[1]};
        fight.PartyOrder=fight.OrderFromRoster(roster.Prepend(fight.Reserve[0]).Select(h=>h.Entity));
        bool Correct(Setup s)=>s.Heroes.Select(h=>h.Id).SequenceEqual(new[]{20,18,24,7}) &&
            s.Heroes[0].X==6 && s.Heroes[0].B==2002 && s.Heroes[0].Equipment[0]==612 &&
            s.Heroes[3].Reserve==0 && s.Shards==3 &&
            s.History.Relics[1].Quest is { Complete:false,Progress:13 };
        Check(Correct(Play()) && !HistoryBattle.NeedsPartyOrder(fight) && fight.Party[0].Id==18,
            "recorded roster order keeps each hero's equipment, cell, reserve and independent quest state");
        Check(!Play().History.CombatEventsFor(fight.Stage).Any(),"missing event choices do not introduce Burn");
        fight.CombatEventEffects=new[]{5103,5114,5109,5502};
        var original=Play();
        Check(original.History.CombatEventsFor(fight.Stage).SequenceEqual(new[]{5103,5109}) &&
            !original.History.CombatEventsFor(fight.Stage+1).Any() && original.Relics.SequenceEqual(fight.Relics),
            "combat events stay on their own fight without granting event rewards or duplicating trials");
        fight.PartyOrder=new[]{1,1,0};
        Check(Play().Heroes[0].Id==18,"invalid order cannot duplicate a hero");
        fight.PartyOrder=null;
        string board="[BoardService.cs] [InitializeBoard:109] Initializing board for stage Stage_"+fight.Stage;
        string Placed(Hero h)=>"[BoardService.cs] [PlaceHeroOnPosition:177] Added new hero "+
            Guid.Parse(h.Entity)+" to position (0, 0)";
        string Config(int seed)=>"Starting battle with config: "+System.Text.Json.JsonSerializer.Serialize(new {
            Seed=seed,HeroDtos=fight.Party.Select(h=>new {EntityId=Guid.Parse(h.Entity)}),CurrentPlayerShards=999
        });
        Setup Recover(params string[] lines)
        {
            File.WriteAllLines(Path.Combine(logs,"2026-12-18-game.log"),lines);
            var setup=Play();
            HistoryBattle.RecoverLegacy(setup,logs,run.Date,0,0,CancellationToken.None,run,0);
            return setup;
        }
        Check(Correct(Recover(board,Placed(roster[0]),Placed(roster[1]),Placed(roster[2]),Config(17))),
            "old direct recordings recover campaign order without overriding captured values");
        Check(Recover(board,Placed(roster[0]),Placed(roster[1]),Placed(roster[2]),Config(18),
                board,Placed(roster[0]),Placed(roster[1]),Config(17)).Heroes[0].Id==18,
            "partial placements and a different fight cannot supply the roster");
        Check(HistoryBattle.BoardCell(5.20,9,1.50)==(2,4) && HistoryBattle.BoardCell(16.89,15.75,1.50)==(6,7),
            "enemy simulation coordinates restore even and odd hex rows");

        var spawns=new List<EnemyPlan> {
            new(){Id=42,X=4,Y=7},new(){Id=42,X=2,Y=7},new(){Id=1,X=3,Y=4}
        };
        var ids=spawns.Select(_=>Guid.NewGuid()).ToArray();
        string Enemy(int i)=>$"[BoardService.cs] [InitializeBoard:138] Placed enemy {ids[i]} at ({spawns[i].X}, {spawns[i].Y}) ";
        fight.PartyOrder=new[]{2,0,1};
        Check(Recover(board,Enemy(0),Enemy(1),Enemy(2),Config(17)).History.EnemyIdsFor(fight.Stage,spawns)
                ?.SequenceEqual(ids)==true,
            "old recordings recover the individual enemy IDs even when party order is known");
        Check(Recover(board,Enemy(0),Enemy(1),Enemy(2),Config(18),board,Enemy(0),Config(17))
                .History.EnemyIdsFor(fight.Stage,spawns)==null,
            "an incomplete board cannot borrow enemy IDs from a different fight");
        Check(Recover(board,Enemy(0),Enemy(0),Enemy(2),Config(17)).History.NeedsEnemyIds,
            "repeated placements do not reuse an enemy ID");
        fight.EnemyCells=new[]{2,7,3,4,4,7};
        fight.EnemyEntities=new[]{ids[1].ToString("N"),ids[2].ToString("N"),ids[0].ToString("N")};
        var direct=Play().History;
        Check(!direct.NeedsEnemyIds && direct.EnemyIdsFor(fight.Stage,spawns).SequenceEqual(ids),
            "new recordings match enemy IDs by tile across different spawn and simulation orders");
        Check(direct.EnemyIdsFor(fight.Stage+1,spawns)==null,"changing encounters releases original enemy identities");
        (spawns[1].Id,spawns[2].Id)=(spawns[2].Id,spawns[1].Id);
        Check(direct.EnemyIdsFor(fight.Stage,spawns)==null,"a changed enemy type cannot inherit the old occupant's identity");
        fight.EnemyEntities[0]=fight.Party[0].Entity;
        Check(Play().History.NeedsEnemyIds,"a corrupt enemy ID cannot collide with a hero");
    }

    private static void TestActBossEffects(string logs)
    {
        var run=new Run { RecordingId=Guid.NewGuid().ToString("N"),Date=new DateTime(2026,12,19),Difficulty=RedRift };
        var first=Battle(701,Outcome.Victory);
        first.Stage=30101;
        first.Act=1;
        var firstBoss=Battle(701,Outcome.Victory);
        firstBoss.Stage=30601;
        firstBoss.Act=1;
        var fifth=Battle(701,Outcome.Victory);
        fifth.Seed=842943141;
        fifth.Stage=301104;
        fifth.RewindActive=true;
        fifth.Global["act2ActBossStacks"]=23;
        var boss=Battle(701,Outcome.Victory);
        boss.Boss=true;
        run.Fights.AddRange(new[]{first,firstBoss,fifth,boss});
        HistoryBattle Open(Fight f)=>HistoryBattle.Create(run,f,h=>(h.ChoiceHint,false)).History;
        Check(Open(first).ActBossEffect==7000 && Open(fifth).ActBossEffect==7003 &&
            Open(fifth).Global["act2ActBossStacks"]==23,
            "Red Rift replay uses the correct act and restores 23 Frost on Act 2 Fight 5");
        Check(Open(firstBoss).ActBossEffect==0 && Open(boss).ActBossEffect==0,
            "neither boss inherits its own pre-boss modifier");
        run.Difficulty=SSS;
        firstBoss.Stage=30602;
        boss.Stage=301301;
        Check(Open(first).ActBossEffect==7001 && Open(fifth).ActBossEffect==7002,
            "SSS maps Hydra and Fire Dragon separately");
        boss.Stage=301302;
        Check(Open(fifth).ActBossEffect==7004,"Poison Dragon is not the third stage variant");
        run.Difficulty=SS;
        Check(Open(fifth).ActBossEffect==0,"shared SS stage IDs do not enable SSS effects");
        run.Difficulty=RedRift;
        fifth.ActBossEffect=7003;
        Check(Open(fifth).ActBossEffect==7003,"explicit native effect beats stage inference");
        fifth.ActBossEffect=0;
        Check(Open(fifth).ActBossEffect==0,"explicitly empty native slot overrides inference");
        fifth.ActBossEffect=null;
        run.Fights.Remove(boss);
        const string frost="[DifficultyService.cs] [OnActStarted:111] Act boss relic activated for stage (stage: Stage_301303, relic: Relic_7003).";
        string battle="Starting battle with config: "+System.Text.Json.JsonSerializer.Serialize(new {
            fifth.Seed,HeroDtos=new[]{new {EntityId=Guid.Parse(fifth.Party[0].Entity)}}
        });
        int? Recover(params string[] lines)
        {
            File.WriteAllLines(Path.Combine(logs,"2026-12-19-game.log"),lines);
            var s=HistoryBattle.Create(run,fifth,h=>(h.ChoiceHint,false));
            HistoryBattle.RecoverLegacy(s,logs,run.Date,0,0,CancellationToken.None,run,2);
            return s.History.ActBossEffect;
        }
        Check(Recover(frost,battle)==7003,"log activation restores a run lost before the boss");
        Check(Recover(frost,"[OnRunStarted:367] Recording run started",battle)==null &&
            Recover(frost.Replace("301303","30602").Replace("7003","7001"),battle)==null &&
            Recover(battle,frost)==null,"unrelated run, other act and later activations are ignored");
    }

    private static void TestRewind(string logs)
    {
        var run=new Run {Date=new DateTime(2026,12,17)};
        var lines=new List<string>();
        void Add(Outcome result,bool trial=false)
        {
            var f=Battle(2101,result);
            f.Seed=100+run.Fights.Count;
            f.Trial=trial;
            var json=System.Text.Json.JsonSerializer.Serialize(new {
                f.Seed, HeroDtos=new[]{new {EntityId=Guid.Parse(f.Party[0].Entity)}},CurrentPlayerShards=17
            });
            f.Fingerprint=BattleFingerprint(json);
            run.Fights.Add(f);
            lines.Add("Starting battle with config: "+json);
        }
        Add(Outcome.Victory);
        Add(Outcome.Defeat,true);
        Add(Outcome.Defeat);
        lines.Add("[DecrementLife:791] Stabilizer shards granted due to reaching final boss.");
        Add(Outcome.Victory);
        lines.Add("[RestoreShardStabilizer:775] Restoring stabilizer.");
        Add(Outcome.Victory);
        Add(Outcome.Victory);
        Add(Outcome.Victory);
        run.Last.Boss=true;
        File.WriteAllLines(Path.Combine(logs,"2026-12-17-game.1.log"),
            lines.Take(6).Prepend("[2026-12-17 12:00:00.0000] before restart"));
        File.WriteAllLines(Path.Combine(logs,"2026-12-17-game.log"),
            lines.Skip(6).Prepend("[2026-12-17 12:10:00.0000] after restart"));
        Setup Play(int index)
        {
            var f=run.Fights[index];
            var s=HistoryBattle.Create(run,f,h=>(h.ChoiceHint,false));
            HistoryBattle.RecoverLegacy(s,logs,run.Date,0,f.Fingerprint,CancellationToken.None,run,index);
            return s;
        }
        Check(Play(2).History.RewindActive && Play(2).History.RewindBank(10,10)==20 &&
              !Play(3).History.RewindActive && Play(3).Shards==17,
            "archived trial loss preserves rewind and a spent rewind only affects subsequent fights");
        Check(Play(4).History.RewindActive && Play(5).History.RewindBank(10,10)==10 &&
              !Play(6).History.RewindActive,"archived recharge, subsequent victory and final boss");
        run.RecordingId=Guid.NewGuid().ToString("N");
        foreach(var f in run.Fights){f.Fingerprint=0;f.Balance=4;}
        run.Fights[0].Relics=new[]{6010};
        Check(!Play(0).History.RewindActive && !Play(3).History.RewindActive &&
              Play(4).History.RewindActive && Play(4).Shards==4,"older direct recordings respect All In, recharges and recorded balance");
        run.Fights[4].Party[0].Entity=Guid.NewGuid().ToString("N");
        Check(!Play(4).History.RewindActive,"a matching seed from another hero cannot restore a rewind");
    }

    private static void TestEncounters()
    {
        var owner=Guid.NewGuid();
        var run=new Run();
        var log=new System.Text.StringBuilder();
        void Add(int stage,string choice,int act=0,int members=1)
        {
            var f=Battle(2101,Outcome.Victory);
            f.Seed=100+run.Fights.Count;
            f.Stage=stage;
            f.Trial=TrialGroup(stage)!=0;
            f.Party[0].Entity=owner.ToString("N");
            if (members==2) f.Party=new[]{ f.Party[0],Unit(12,1201) };
            run.Fights.Add(f);
            log.AppendLine(choice);
            log.AppendLine("Initializing board for stage Stage_"+stage);
            log.AppendLine("Starting battle with config: "+System.Text.Json.JsonSerializer.Serialize(new {
                f.Seed, CurrentChunkIndex=act,HeroDtos=f.Party.Select(h=>new { EntityId=Guid.Parse(h.Entity) })
            }));
        }
        const string path="[SetupSelectedCrossroadsPath:387] Selected crossroads path: [Challenge:]<bold> ";
        const string trial="[SetActiveEvent:102] Set active event to: Trial: ";
        Add(30304,path+"Heroes have [20% decreased basic stats]<basicstat>.");
        Add(30305,"[AddActiveEvent:132] Setting event: Trial: Rematch");
        Add(30901,path+"After [Stall (15),]<stall> enemies have 55% increased stats.",1);
        Add(50205,trial+"Endurance\nScheduling 20 delayed shards on NextCombatVictory (1 fights).");
        Add(50305,trial+"Demolition\nScheduling 30 delayed shards on NextCombatVictory (1 fights).");
        Add(50107,trial+"Single Combat\nScheduling delayed relic Example on NextCombatVictory (1 fights).");
        Add(50406,trial+"Rematch",1,2);
        Add(50405,trial+"Rematch",1);
        var index=new Dictionary<string,Encounter>();
        ReadEncounters(new StringReader(log.ToString()),index,default);
        ApplyEncounters(run,index);
        var fights=run.Fights;
        Check(fights[0].Encounter?.Rule==5004 && fights[0].Encounter.Description=="Heroes have 20% decreased basic stats." &&
            fights[1].Encounter==null && fights[2].Encounter?.Rule==5012,"selected challenge applies only to its battle and act, never an offered event");
        Setup Play(int n)=>HistoryBattle.Create(run,fights[n],h=>(h.ChoiceHint,false));
        Check(Play(0).Rule==5004 && Play(1).Rule==0 && !fights[0].Relics.Contains(5004),"temporary rules stay out of inventory and ordinary replays");
        Check(Play(3).Rule==5504 && Play(4).Rule==5508 && Play(5).Rule==5501 && Play(7).Rule==5509,
            "four trial families map to their recorded objectives");
        Check(Play(6).Rule==0 && Setup.FightRule(50406,2,3,Play(6).Rule)==5511,
            "missing Rematch objective uses the stage tier when loaded");
        Check(Setup.FightRule(50205,2,3,Play(3).Rule)==5504 && Setup.FightRule(50205,2,3,0)==5505,
            "recorded Endurance objective survives retries and manual tier selection can replace it");
        foreach(var (stage,group) in new[]{(50101,5500),(50201,5503),(50301,5506),(50401,5509)})
            Check(Enumerable.Range(1,3).All(t=>Setup.FightRule(stage,2,t,0)==group+t-1 &&
                Setup.FightRule(stage,2,t,5003)==group+t-1),TrialName(group)+" maps all three tiers independently of act challenges");
        Check(Setup.SoloRule(5500) && Setup.SoloRule(5502) && Setup.SoloRule(5509) &&
            !Setup.SoloRule(5510) && !Setup.SoloRule(5511),"only duel trials limit the party to one");
        Check(Enumerable.Range(0,6).All(i=>Setup.FightRule(30304,0,3,5000+i)==5000+i &&
            Setup.FightRule(30901,1,3,5011+i)==5011+i && ChallengeName(5000+i)==ChallengeName(5011+i) &&
            RuleText(5000+i).Length>0 && RuleText(5011+i).Length>0),"all six challenges have both act variants and descriptions");
        Check(Setup.FightRule(30304,0,3,5015)==0 && Setup.FightRule(30901,1,3,5004)==0 &&
            Setup.FightRule(30304,0,3,0)==0 && Setup.FightRule(30304,0,3,5510)==0 &&
            Setup.FightRule(50406,3,3,5510)==0,"changing acts, clearing a challenge and switching to Endless cannot leak a rule");
        var layout=new Setup { Stage=30304, Rule=5004 };
        var savedLayout=System.Text.Json.JsonSerializer.Serialize(layout);
        Check(System.Text.Json.JsonSerializer.Deserialize<Setup>(savedLayout).Rule==5004 &&
            layout.WithoutTeam(50).Rule==5004 && layout.Relics.Count==0,"chosen challenge survives a saved layout and clearing the team without adding a relic");
        Check(EncounterHint(fights[0]).Contains("Decay") && EncounterHint(fights[0]).Contains("20%") &&
            EncounterHint(fights[1])=="" && EncounterHint(fights[3]).Contains("Endurance · Survive 40s") &&
            EncounterHint(fights[6])=="Trial  •  Rematch","badges describe the selected rule and never label a guess as a confirmed objective");
        fights[6].Encounter=new Encounter { Rule=5511 };
        fights[0].Encounter=null;
        fights[0].Party[0].Entity=Guid.NewGuid().ToString("N");
        ApplyEncounters(run,index);
        Check(Play(6).Rule==5511 && fights[0].Encounter==null,
            "native trial choices win and the same seed on another hero cannot import a challenge");
    }

    private static void TestRiftOutcomes(string folder)
    {
        var summary=new Run { Rift=true };
        Check(!ApplyEndScreen(summary,false) && summary.Result==Outcome.Unknown,
            "an empty run summary cannot create a loss");
        var shopWin=Battle(2101,Outcome.Victory);
        summary.Fights.Add(shopWin);
        Check(ApplyEndScreen(summary,false) && summary.Result==Outcome.Defeat && shopWin.Result==Outcome.Victory,
            "a failed Red Rift shop requirement ends the run without changing the last won fight");
        Check(!ApplyEndScreen(summary,false) && !ApplyEndScreen(summary,true) && summary.Result==Outcome.Defeat,
            "repeat run summaries cannot re-save or reverse a failed requirement");
        var lostAfterRewind=new Run { Rift=true, Fights={Battle(2101,Outcome.Defeat),Battle(2101,Outcome.Defeat)} };
        Check(ApplyEndScreen(lostAfterRewind,false) && lostAfterRewind.Result==Outcome.Defeat &&
              lostAfterRewind.Fights.Count==2,"a run-ending loss after Emergency Rewind keeps both fights");
        var bossClear=Battle(2101,Outcome.Victory);
        bossClear.Boss=true;
        var riftClear=new Run {Rift=true,Fights={bossClear}};
        Check(ApplyEndScreen(riftClear,true) && riftClear.Result==Outcome.Victory &&
              !ApplyEndScreen(riftClear,true),"a Red Rift victory saves once");
        Check(ApplyEndScreen(riftClear,false) && riftClear.Result==Outcome.Defeat && bossClear.Result==Outcome.Victory,
            "late Red Rift death-limit failure overrides a won boss in the summary only");
        var normal=new Run { Fights={Battle(2101,Outcome.Defeat)} };
        Check(ApplyEndScreen(normal,false) && normal.Result==Outcome.Defeat && !ApplyEndScreen(normal,false),
            "standard defeat can finalize once from the run summary");
        var standardWin=new Run { Result=Outcome.Victory, Fights={bossClear} };
        Check(!ApplyEndScreen(standardWin,false) && standardWin.Result==Outcome.Victory,
            "late teardown cannot overwrite a standard victory");

        var fight=Battle(2101,Outcome.Victory);
        fight.Stage=301101;
        fight.Number=5;
        Check(RiftOutcome(fight,failed:true,ended:false)==Outcome.Defeat &&
              RiftOutcome(fight,failed:false,ended:true)==Outcome.Defeat && fight.Result==Outcome.Victory,
            "missing a fragment or taking a required skip ends Red Rift without changing the previous victory");
        var boss=Battle(2101,Outcome.Victory);
        boss.Boss=true;
        Check(RiftOutcome(boss,failed:true,ended:true)==Outcome.Defeat &&
              RiftOutcome(boss,failed:false,ended:true)==Outcome.Victory,
            "failing the death limit overrides even a won final boss, ordinary teardown does not");
        boss.Result=Outcome.Defeat;
        Check(RiftOutcome(boss,failed:false,ended:true)==Outcome.Defeat,
            "challenge finished after a lost boss is a loss");
        fight.Result=Outcome.Defeat;
        Check(RiftOutcome(fight,failed:false,ended:false)==Outcome.Unknown &&
              RiftOutcome(fight,failed:true,ended:false)==Outcome.Defeat,
            "rewinding alone keeps the run open, failing a requirement on that battle ends it");
        fight.Trial=true;
        Check(RiftOutcome(fight,failed:false,ended:false)==Outcome.Unknown,"lost trial alone stays open");

        var logs=Directory.CreateDirectory(Path.Combine(folder,"logs")).FullName;
        var source=Path.Combine(logs,"2025-01-01-game.log");
        void Append(int seed,bool endScreen,int year=2025)
        {
            string line=$"[{year}-01-01 01:01:{seed:00}.1234] [INFO] ";
            var json=System.Text.Json.JsonSerializer.Serialize(new {
                Seed=seed,CurrentChunkIndex=1,IsBossFloor=false,GlobalPermanentCustomData=new {},
                HeroDtos=Array.Empty<object>(),ReserveHeroDtos=Array.Empty<object>(),
                ActiveRelics=new[]{new {EntryRef="seq:Relic_900"}}
            });
            File.AppendAllLines(source,new[]{
                line+"[RunSessionService.cs] [Init:1] Run session initialized with seed "+seed+".",
                line+"[BattleSimulationService.cs] [LogBattle:1] Starting battle with config: "+json,
                line+"[EndConditionSystem.cs] [Tick:1] All enemies are dead",
                line+"[PersistenceService.cs] [DeleteRunData:1] Deleting run data..."
            });
            if (endScreen) File.AppendAllText(source,line+"[EndScreenDataProvider.cs] [GetEndScreenData:1] Results\n");
        }
        Append(1,false); // An abandoned run must stay hidden.
        Append(2,true);
        var v7=new MatchArchive(logs,folder);
        Check(v7.Refresh(default).Total==1,"a save deletion alone is not a Red Rift loss");
        Append(3,true);
        Append(4,true,2099);
        MatchArchive Open()=>new(logs,folder,record:true);
        var db=Open();
        var page=db.Refresh(default);
        Check(page.Runs.Select(r=>r.Seed).SequenceEqual(new[]{3,2}) &&
              page.Runs.All(r=>r.Result==Outcome.Defeat && r.Last.Result==Outcome.Victory),
            "upgrade recovers only confirmed pre-cutover endings, once, preserving won battles");
        Append(5,true);
        Check(Open().Refresh(default).Total==2,"upgraded archive stays frozen on restart");
        var run=db.Resume(Guid.NewGuid(),6,DateTime.Now);
        run.Difficulty=RedRift;
        run.Rift=true;
        run.Fights.Add(boss);
        run.Result=Outcome.Victory;
        db.SaveRecording(run);
        Check(db.Refresh(default).Runs[0].Result==Outcome.Defeat,
            "older false Red Rift victories are corrected on read");
        boss.Result=Outcome.Victory;
        db.SaveRecording(run);
        Check(db.Refresh(default).Runs[0].Result==Outcome.Victory,"won boss stays a victory");
        run.Result=Outcome.Defeat;
        db.SaveRecording(run);
        Check(db.Refresh(default).Runs[0].Result==Outcome.Defeat && Open().Refresh(default).Runs[0].Last.Result==Outcome.Victory,
            "late requirement failure updates the cached result and preserves the boss win after restart");
    }

    private static void TestCampaignBeforeEndless(string folder)
    {
        var logs=Directory.CreateDirectory(Path.Combine(folder,"logs")).FullName;
        var lines=new List<string>();
        void Log(string text)=>lines.Add($"[2025-01-01 01:01:{lines.Count:00}.1234] [INFO] "+text);
        var hero=new { CharacterRef="seq:Hero_7", EntityId=Guid.NewGuid(), Rank=1,
            CombatStartMaxHealthModifier=.9m, EquippedItems=Array.Empty<object>(), ActiveAbility=new { Id="seq:ActiveAbility_7" },
            HeroClasses=Array.Empty<object>(), AppliedRankModifiers=new {} };
        void FightAt(int stage,bool boss,bool won)
        {
            Log($"[BoardController.cs] [InitializeBoard:1] Initializing board for stage Stage_{stage}");
            var json=System.Text.Json.JsonSerializer.Serialize(new {
                Seed=stage,CurrentChunkIndex=stage==10000 ? 0 : 1,IsBossFloor=boss,GlobalPermanentCustomData=new {},
                HeroDtos=new[]{hero},ReserveHeroDtos=Array.Empty<object>(),ActiveRelics=Array.Empty<object>()
            });
            Log("[BattleSimulationService.cs] [LogBattle:1] Starting battle with config: "+json);
            Log("[EndConditionSystem.cs] [Tick:1] "+(won ? "All enemies are dead" : "All players are dead"));
        }
        Log("[RunSessionService.cs] [Init:1] Run session initialized with seed 42.");
        Log("[RunSessionService.cs] [OnActStarted:1] Act boss relic activated for stage");
        FightAt(10000,false,true);
        FightAt(301301,true,true);
        FightAt(101,false,true);
        FightAt(102,false,false);
        Log("[PlayerService.cs] [DecrementLife:1] Player has been defeated");
        File.WriteAllLines(Path.Combine(logs,"2025-01-01-game.log"),lines);
        var db=new MatchArchive(logs,folder,record:true);
        var page=db.Refresh(default);
        var totals=db.StatsFor(page,default).GetAwaiter().GetResult();
        Check(page.Total==1 && page.Runs[0].Result==Outcome.Victory && page.Runs[0].Last.Stage==301301 &&
            totals.Breakdown(false)==(0,1,0) && totals.Breakdown(true)==(0,1,0) && totals.HighestEndlessFloor==2,
            "a dragon victory followed by an Endless loss counts as one SSS game and one win");
    }

    private static void TestKeywordTotals()
    {
        var tally=new KeywordTotals();
        void Source(params int[] seconds)
        {
            foreach (var duration in seconds) tally.AddStall(false,duration);
            tally.FinishSource();
        }
        Source(10);             // Hearty
        Source(10,20,30);       // The Spark
        Source(15,30,45);       // Instacast
        Check(tally.Stall==7,"Rowan, Nyx and Sal have seven active Stalls including the 45s timer");
        Source(10,10,20,20,30,30);
        Check(tally.Stall==10,"multiple actions sharing a timer count once within a source");
        Source(20);
        Source(20);
        Check(tally.Stall==12,"two items firing at the same time both count");
        foreach (var reserve in new[]{false,true})
        {
            tally=new KeywordTotals();
            tally.AddStall(false,10);
            tally.AddStall(true,20);
            tally.AddStall(true,40);
            tally.AddRush(false);
            tally.FinishSource(reserve,backup:true,hasRush:true,hasStall:true);
            Check(tally.Stall==(reserve?2:1) && tally.Rush==1,
                "field and Backup Only timers stay separate, with no extra duration trigger");
        }
    }

    private sealed class GitHubResponse : HttpMessageHandler
    {
        internal string Json;
        internal HttpStatusCode Status = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (request.Method != HttpMethod.Get || request.RequestUri.AbsoluteUri !=
                "https://api.github.com/repos/dillyg10/dillyrun/releases/latest" ||
                request.Headers.UserAgent.Count == 0 || request.Headers.Authorization != null)
                throw new Exception("Unexpected release request");
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(Json) });
        }
    }

    private static void TestUpdateCheck()
    {
        var handler = new GitHubResponse();
        using var client = new HttpClient(handler);
        DillyRunRelease Fetch(string json)
        {
            handler.Json = json;
            return DillyRunRelease.FetchAsync(client, CancellationToken.None).GetAwaiter().GetResult();
        }
        var update = Fetch(@"{""tag_name"":""v1.4.10"",""draft"":false,""prerelease"":false,""html_url"":""https://example.com""}");
        Check(update.ShouldNotify("1.4.9","") && !update.ShouldNotify("1.4.10","") &&
              !update.ShouldNotify("1.5","") && !update.ShouldNotify("unknown",""),
            "GitHub update check compares numeric versions and requires a known installed version");
        Check(update.Page == "https://github.com/dillyg10/dillyrun/releases/tag/v1.4.10",
            "release link always targets the exact DillyRun tag");
        Check(!update.ShouldNotify("1.4.4",update.Tag) && !update.ShouldNotify("1.4.4","1.4.10.0") &&
              Fetch(@"{""tag_name"":""1.5""}").ShouldNotify("1.4.4",update.Tag),
            "skipping a release suppresses repeat alerts and allows the next version");
        Check(!Fetch(@"{""tag_name"":""v1.5""}").ShouldNotify("1.5.0","") &&
              Fetch(@"{""tag_name"":""1.5.1""}").Page.EndsWith("/tag/1.5.1"),
            "optional v prefix and missing patch do not change release ordering or tag links");
        Check(Fetch(@"{""tag_name"":""v2.0"",""draft"":true}") == null &&
              Fetch(@"{""tag_name"":""v2.0"",""prerelease"":true}") == null &&
              Fetch(@"{""tag_name"":""v2.0-beta""}") == null && Fetch("{}") == null &&
              Fetch(@"{""tag_name"":""v1.5/../../other""}") == null,
            "draft, preview, missing and invalid tags never produce an update");
        handler.Status = HttpStatusCode.Forbidden;
        try { Fetch(@"{""tag_name"":""v2.0""}"); throw new Exception("Accepted HTTP error as a release"); }
        catch (HttpRequestException) { Check(true, "GitHub rate limits cannot produce an update"); }
    }

    private static void TestShareCredit(int width,int height,int w,int h)
    {
        var data=new byte[width*height*4];
        Array.Fill(data,(byte)100);
        var dib=StatsBitmap.ForSharing(width,height,data);
        int gold=0,letters=0;
        for (int row=0;row<height;row++)
        for (int x=0;x<width;x++)
        {
            uint pixel=(uint)dib[10+width*row+x];
            if (row>=h || x<width-w)
            {
                if (pixel!=0xff646464) throw new Exception("Credit outside bottom-right corner");
                continue;
            }
            if (pixel>>24!=255) throw new Exception("Clipboard pixels must remain opaque");
            if (x<width-w+w/10 && ((pixel>>16)&255)>200 && (pixel&255)<125) gold++;
            if (x>=width-w+w/10 && (pixel&255)>160) letters++;
        }
        Check(gold>5 && letters>100 && (uint)dib[10+width-1]==0xff141414 && data.All(b=>b==100),
            $"clipboard credit at {width}x{height} has a gold hammer, light text and translucent background");
    }

    private static void TestOverview(string folder)
    {
        TestShareCredit(1147,575,240,21);
        TestShareCredit(1720,862,360,32);
        TestShareCredit(2293,1149,480,43);
        TestShareCredit(3440,1724,720,64);
        var pixels=StatsBitmap.FromRgba(1,2,new byte[]{1,2,3,0,4,5,6,255});
        Check(pixels.Length==12 && pixels[0]==40 && pixels[1]==1 && pixels[2]==2 && pixels[3]==0x200001 &&
            pixels[5]==8 && (uint)pixels[10]==0xff010203 && (uint)pixels[11]==0xff040506,
            "clipboard bitmap has the expected orientation, channel order and opaque pixels");
        string logs=Directory.CreateDirectory(Path.Combine(folder,"logs")).FullName;
        MatchArchive Open()=>new(logs,folder,record:true);
        var pool=new HashSet<int>{6001,1025,3037};
        StatsTotals Load(MatchArchive db) => db.StatsFor(db.Refresh(default),default,startingPool:pool).GetAwaiter().GetResult();
        var start=new DateTime(2026,12,15,16,0,0,DateTimeKind.Utc);
        var db=Open();
        var empty=Load(db);
        Check(empty.Games==0 && empty.Breakdown(false)==(0,0,0) && empty.Breakdown(true)==(0,0,0),"empty overview");
        Run Make(int offset,Outcome result)
        {
            var first=Battle(2101,Outcome.Defeat);
            first.Act=1;
            first.Number=1;
            first.Stage=10000;
            first.Relics=new[]{900,720,6001,1025};
            first.Party=new[]{Unit(8,801)};
            first.Reserve=Array.Empty<Hero>();
            first.Party[0].Items=new[]{99};
            first.DefeatedEnemies=new[]{42};
            first.ReadCounters();
            var last=Battle(2101,Outcome.Victory);
            last.ReadCounters();
            last.DamageDealt=3000000000L;
            last.DamageTaken=70;
            var run=new Run { Date=start.AddHours(offset),Difficulty=SSS,Result=result,
                RecordingId=Guid.NewGuid().ToString("N"),Fights=new(){first,last},Final=last.EndSnapshot() };
            run.Final.Reserve[0].ChoiceHint=2103;
            run.Final.Reserve[0].Items=new[]{0,45};
            run.Final.Party[0].Items=new[]{40,501,502,503,504,505,40};
            run.Final.Relics=new[]{900,720,782,50,50};
            run.Final.Rush=11;
            run.Final.Stall=5;
            run.Final.Shards=29;
            return run;
        }
        foreach (int i in new[]{2,0,1}) db.SaveRecording(Make(i,Outcome.Victory));
        var three=Load(db);
        var mixed=new StatsTotals();
        mixed.Merge(three);
        foreach (var (difficulty,result) in new[]{(RedRift,Outcome.Victory),(RedRift,Outcome.Defeat),
            (SSS,Outcome.Defeat),(SS,Outcome.Victory),(BOrA,Outcome.Defeat),(Base,Outcome.Defeat),
            (RedRift,Outcome.Unknown),(Unknown,Outcome.Victory)})
        {
            var run=Make(5,result);
            run.Difficulty=difficulty;
            mixed.Include(run);
        }
        Check(mixed.Breakdown(false)==(2,4,3) && mixed.Breakdown(true)==(1,3,1),
            "played and won breakdowns include SSS losses, group lower tiers and exclude incomplete runs");
        Check(three.Games==3 && three.Wins==3 && three.BestStreak==3,
            "overall streak continues across calendar weeks");
        Check(three.Heroes.Count==2 && three.Heroes[26]==3 && three.Heroes[21]==3 &&
              three.Items.Count==2 && three.Items[40]==3 && three.Items[45]==3 &&
              !three.Items.ContainsKey(0) && three.Relics.Count==1 && three.Relics[50]==3,
            "count only the final party, reserve, items and relics once per run, excluding Red Rift and starter kits");
        Check(three.Specializations[21].Count==1 && three.Specializations[21][2103]==3 &&
            three.Specializations[26][2601]==3,"count final B choices after retraining");
        var legacy=Make(6,Outcome.Victory);
        legacy.RecordingId=null;
        legacy.Final=null;
        legacy.Last.Party[0].ChoiceHint=0;
        legacy.Last.Party[0].Active=456;
        legacy.Last.Reserve[0].ChoiceHint=0;
        var choices=new Dictionary<int,HistoryChoices.Option[]> {
            [26]=new[]{new HistoryChoices.Option(2601,456,0,0)},
            [21]=new[]{new HistoryChoices.Option(2101,0,1,0),new HistoryChoices.Option(2102,0,2,0)}
        };
        legacy.Fights.RemoveAt(0);
        var inferred=new StatsTotals();
        inferred.Include(legacy,choices);
        Check(inferred.Specializations[26][2601]==1 && !inferred.Specializations.ContainsKey(21),
            "count resolved legacy upgrades and skip ambiguous choices");
        Check(three.Enemies["Enemy:42"]==9 && three.Enemies["Enemy:1"]==3 &&
              three.Dealt==9000000000L && three.Taken==210 && three.Measured==3 && three.Battles==6,
            "partial losses, duplicate opponents and missing historical damage");
        Check(three.Shards==87 && three.Rushes==33 && three.Stalls==15,"use one final set of counters per run");
        Check(three.MostRushes==11 && three.MostStalls==5 && three.StartingHeroes.Single().Key==8 &&
            three.StartingHeroes[8]==3 && three.StartingRelics.Single().Key==6001 && three.StartingRelics[6001]==3,
            "one opening pick per run, skipping the Rift, starter kits and a bonus relic granted by Starter Bundle");
        var late=Make(10,Outcome.Victory);
        late.Fights[0].Number=3;
        var openings=new StatsTotals();
        openings.Include(late,startingPool:pool);
        Check(openings.Games==1 && openings.StartingHeroes.Count==0 && openings.StartingRelics.Count==0,
            "mid-campaign logs cannot supply starting choices");
        var noRelic=Make(11,Outcome.Defeat);
        noRelic.Fights[0].Relics=new[]{900};
        noRelic.Final.Party[0].Items=new[]{500,501,502,503,504,505,506};
        openings.Include(noRelic,startingPool:pool);
        Check(openings.StartingHeroes[8]==1 && openings.StartingRelics.Count==0 &&
            openings.Items.Keys.OrderBy(id=>id).SequenceEqual(new[]{40,45,500,506}),
            "keep the starting hero without a relic and exclude only the Seal and temporary crystals from gear");
        Check(ReferenceEquals(three,Load(db)),"warm overview reuses its snapshot");
        var file=Path.Combine(folder,"MatchHistory","recorded","stats-v5.json");
        var reopened=Load(Open());
        Check(File.Exists(file) && reopened.BestStreak==3 && reopened.Breakdown(false)==(0,3,0) &&
            reopened.Breakdown(true)==(0,3,0) && reopened.StartingHeroes[8]==3 && reopened.StartingRelics[6001]==3 &&
            reopened.MostRushes==11 && reopened.MostShards==29 && reopened.MostStalls==5,"durable overview after restart");
        var revisedPool=db.StatsFor(db.Refresh(default),default,startingPool:new[]{1025}).GetAwaiter().GetResult();
        Check(revisedPool.StartingRelics.Single().Key==1025 && revisedPool.StartingRelics[1025]==3,
            "rebuild recorded starter picks when the selection pool changes");
        var changed=Make(3,Outcome.Defeat);
        changed.Difficulty=SS;
        changed.Fights[0].Relics=new[]{900,3037};
        changed.Final.Stall=88;
        changed.Final.Rush=278;
        changed.Final.Shards=345;
        db.SaveRecording(changed);
        db.SaveRecording(Make(4,Outcome.Victory));
        Check(Load(db).BestStreak==3 && Load(db).Wins==4 && Load(db).Breakdown(false)==(0,4,1) &&
              Load(db).Breakdown(true)==(0,4,0),"loss breaks streak and only counts toward games played");
        Check(Load(db).MostStalls==88 && Load(db).MostRushes==278 && Load(db).MostShards==345 &&
            Load(db).StartingRelics[3037]==1,
            "a loss can set a record and select a starter outside the 6000 series");
        changed.Result=Outcome.Victory;
        changed.Final.Rush=2;
        db.SaveRecording(changed);
        Check(Load(db).BestStreak==5 && Load(db).Breakdown(true)==(0,4,1) && Load(db).MostRushes==11 &&
            Load(db).MostStalls==88,"corrected run replaces existing contribution");
        File.Delete(Path.Combine(Path.GetDirectoryName(file),changed.RecordingId+".json.gz"));
        Check(Load(db).Games==4 && Load(db).BestStreak==4 && Load(db).Breakdown(true)==(0,4,0) &&
            Load(db).MostStalls==5 && Load(db).MostShards==29 && !Load(db).StartingRelics.ContainsKey(3037),"deleted runs no longer count");
        File.WriteAllText(file,"broken");
        Check(Load(Open()).Games==4 && File.ReadAllText(file)!="broken","rebuild damaged stats cache");
        var e=new EndlessProgress();
        e.Observe(Kind.Session,34);
        e.Observe(Kind.Board,101);
        e.Observe(Kind.Battle);
        e.Observe(Kind.Loss);
        e.Observe(Kind.Board,101);
        e.Observe(Kind.Battle);
        e.Observe(Kind.Win);
        e.Observe(Kind.Win);
        e.Observe(Kind.Board,102);
        e.Observe(Kind.Battle);
        e.Observe(Kind.Loss);
        e.Observe(Kind.Session,78);
        e.Observe(Kind.Board,101);
        e.Observe(Kind.Battle);
        Check(e.Best==2,"highest Endless floor includes the lost floor, ignoring retries and separate sessions");
        db.NoteEndlessFloor(6);
        db.NoteEndlessFloor(3);
        Check(Open().HighestLiveFloor==6 && Load(db).Games==4,"persist new Endless records separately from campaign runs");
    }

    // Optional integration check. Never build an index in the player's save directory.
    private static void CheckSavedOverview(string source,string folder,string optionsFile)
    {
        foreach (var dir in new[]{"v7","recorded"})
        {
            string dst=Directory.CreateDirectory(Path.Combine(folder,"MatchHistory",dir)).FullName;
            foreach (string path in Directory.GetFiles(Path.Combine(source,dir)))
            {
                string name=Path.GetFileName(path);
                if (name=="runs.idx" || (name.EndsWith(".json.gz") && name!="pending.json.gz"))
                    File.Copy(path,Path.Combine(dst,name));
            }
        }
        MatchArchive Open()=>new(Path.Combine(folder,"logs"),folder,record:true);
        var archive=Open();
        var page=archive.Refresh(default);
        // Optional snapshot of the game's B choices (ID, active, passive, class).
        var catalog=optionsFile==null ? null : File.ReadLines(optionsFile)
            .Select(line=>line.Split('\t').Select(int.Parse).ToArray())
            .GroupBy(row=>row[0]/100).ToDictionary(group=>group.Key,group=>group
                .Select(row=>new HistoryChoices.Option(row[0],row[1],row[2],row[3])).ToArray());
        var clock=System.Diagnostics.Stopwatch.StartNew();
        // Snapshot of the demo's Starting Pool, including Shard Maximizer and the Vessels.
        var starters=Enumerable.Range(6001,38).Except(new[]{6011}).Concat(new[]{3037,1018})
            .Concat(Enumerable.Range(1020,10)).ToHashSet();
        var totals=archive.StatsFor(page,default,catalog,starters).GetAwaiter().GetResult();
        var initial=clock.ElapsedMilliseconds;
        var reopened=Open();
        var head=reopened.Refresh(default);
        clock.Restart();
        var warm=reopened.StatsFor(head,default,catalog,starters).GetAwaiter().GetResult();
        var cached=clock.ElapsedMilliseconds;
        var finalHeroes=new Dictionary<int,int>();
        var finalGear=new Dictionary<int,int>();
        var finalRelics=new Dictionary<int,int>();
        var openingHeroes=new Dictionary<int,int>();
        var openingRelics=new Dictionary<int,int>();
        int mostRushes=0,mostShards=0,mostStalls=0;
        int wins=0, games=0, battles=0;
        var playedByMode=new int[3];
        var wonByMode=new int[3];
        long rush=0,stall=0,shards=0;
        for (int i=0;i<page.Count;i++)
        foreach (var run in archive.OpenPage(i,default).Runs)
        {
            games++;
            int mode=run.Difficulty==RedRift ? 0 : run.Difficulty==SSS ? 1 : 2;
            playedByMode[mode]++;
            if (run.Result==Outcome.Victory) { wins++; wonByMode[mode]++; }
            battles+=run.Fights.Count;
            var first=run.Fights.First();
            if (first.Act==1 && first.Number==1 && !first.Trial && !first.Boss)
            {
                if (first.Party.Length==1 && first.Party[0].Id>0) StatsTotals.Count(openingHeroes,first.Party[0].Id);
                int pick=first.Relics.FirstOrDefault(starters.Contains);
                if (pick>0) StatsTotals.Count(openingRelics,pick);
            }
            var board=run.Final??run.Fights.Last();
            mostRushes=Math.Max(mostRushes,board.Rush);
            mostShards=Math.Max(mostShards,board.Shards);
            mostStalls=Math.Max(mostStalls,board.Stall);
            var party=board.Party.Concat(board.Reserve);
            foreach (var id in party.Select(h=>h.Id).Where(id=>id>0).Distinct()) StatsTotals.Count(finalHeroes,id);
            foreach (var id in party.SelectMany(h=>h.Items).Where(id=>id>0 && (id<501 || id>505)).Distinct())
                StatsTotals.Count(finalGear,id);
            foreach (var id in board.Relics.Distinct())
                if (id>0 && id!=900 && (id<720 || id>782)) StatsTotals.Count(finalRelics,id);
            rush+=Math.Max(0,run.Last.Rush);
            stall+=Math.Max(0,run.Last.Stall);
            shards+=Math.Max(0,run.Last.Shards);
        }
        foreach (var s in new[]{totals,warm})
        {
            Check(s.StartingHeroes.OrderBy(x=>x.Key).SequenceEqual(openingHeroes.OrderBy(x=>x.Key)) &&
                s.StartingRelics.OrderBy(x=>x.Key).SequenceEqual(openingRelics.OrderBy(x=>x.Key)) &&
                s.MostRushes==mostRushes && s.MostShards==mostShards && s.MostStalls==mostStalls,
                $"opening picks match {openingHeroes.Values.Sum()} heroes and {openingRelics.Values.Sum()} relics, records {mostRushes} Rush / {mostShards} Shards / {mostStalls} Stall");
            Check(s.Breakdown(false)==(playedByMode[0],playedByMode[1],playedByMode[2]) &&
                s.Breakdown(true)==(wonByMode[0],wonByMode[1],wonByMode[2]),
                $"Red Rift / SSS / Other — played {s.Breakdown(false)}, wins {s.Breakdown(true)}");
            Check(s.Games==games && s.Wins==wins && s.Battles==battles && s.Rushes==rush &&
                s.Stalls==stall && s.Shards==shards && s.Heroes.Count==finalHeroes.Count && s.Items.Count==finalGear.Count &&
                finalHeroes.All(p=>s.Heroes.GetValueOrDefault(p.Key)==p.Value) && finalGear.All(p=>s.Items.GetValueOrDefault(p.Key)==p.Value) &&
                finalRelics.Count==s.Relics.Count && finalRelics.All(p=>s.Relics.GetValueOrDefault(p.Key)==p.Value),
                $"archive overview matches {games} runs, {wins} wins, {battles} battles");
        }
        Check(totals.BestStreak==warm.BestStreak && totals.HighestEndlessFloor==warm.HighestEndlessFloor &&
            totals.StageDeaths.Count==warm.StageDeaths.Count && totals.MissingKills==warm.MissingKills,
            "reopened archive retains streaks and enemy results");
        Check(totals.Specializations.Count==warm.Specializations.Count &&
            totals.Specializations.All(p=>warm.Specializations[p.Key].Count==p.Value.Count &&
                p.Value.All(q=>warm.Specializations[p.Key][q.Key]==q.Value) && p.Value.Values.Sum()<=warm.Heroes[p.Key]),
            "reopened archive retains final specialization frequencies");
        foreach (var pair in warm.Heroes.OrderByDescending(x=>x.Value).Take(4))
            Console.WriteLine($"Hero {pair.Key} on {pair.Value} boards, favorite B: {warm.Specializations.GetValueOrDefault(pair.Key)?.MaxBy(p=>p.Value)}");
        Console.WriteLine($"Starting heroes {string.Join(", ",warm.StartingHeroes.OrderByDescending(x=>x.Value).Take(4))}, " +
            $"starting relics {string.Join(", ",warm.StartingRelics.OrderByDescending(x=>x.Value).Take(4))}");
        Console.WriteLine($"Stats indexing {initial} ms, reopening {cached} ms. Endless floor {warm.HighestEndlessFloor}, streak {warm.BestStreak}, " +
            $"lead hero {warm.Heroes.MaxBy(p=>p.Value)}, items {string.Join(", ",warm.Items.OrderByDescending(x=>x.Value).Take(4))}, {warm.MissingKills} battles without kill data.");
    }

    // An optional copy of a v7 index exercises pagination across the legacy boundary.
    public static void Main(string[] args)
    {
        var folder=Path.Combine(Path.GetTempPath(),"dillyrun-tests-"+Guid.NewGuid().ToString("N"));
        var logs=Path.Combine(folder,"logs");
        Directory.CreateDirectory(logs);
        try
        {
            if (args.Length is 2 or 3 && args[0]=="--stats")
            {
                CheckSavedOverview(args[1],folder,args.ElementAtOrDefault(2));
                return;
            }
            TestUpdateCheck();
            TestEncounters();
            TestKeywordTotals();
            TestOverview(Path.Combine(folder,"overview"));
            TestRiftOutcomes(Path.Combine(folder,"rift"));
            TestCampaignBeforeEndless(Path.Combine(folder,"endless"));
            Check(CanRecord(false,false,false) && !CanRecord(false,true,false) &&
                !CanRecord(false,false,true) && !CanRecord(true,false,false),"exclude replays and Playground");
            var cleared=ResolveRunOutcome(Outcome.Unknown,Outcome.Victory);
            var teardown=ResolveRunOutcome(cleared,Outcome.Defeat);
            Check(ResolveRunOutcome(teardown,Outcome.Defeat)==Outcome.Victory &&
                ResolveRunOutcome(Outcome.Defeat,Outcome.Victory)==Outcome.Victory,
                "normal campaign victory survives teardown notifications in either order");
            Check(ResolveRunOutcome(Outcome.Unknown,Outcome.Defeat,wonFinalBoss:true)==Outcome.Victory,
                "winning the final boss takes precedence over the player teardown flag");
            Check(ResolveRunOutcome(Outcome.Unknown,Outcome.Defeat)==Outcome.Defeat &&
                ResolveRunOutcome(Outcome.Defeat,Outcome.Unknown)==Outcome.Defeat &&
                ResolveRunOutcome(Outcome.Unknown,Outcome.Unknown)==Outcome.Unknown,
                "real defeats remain losses and ordinary battles do not end the run");
            if (args.Length>0)
            {
                var legacy=Directory.CreateDirectory(Path.Combine(folder,"MatchHistory","v7")).FullName;
                File.Copy(args[0],Path.Combine(legacy,"runs.idx"));
            }
            MatchArchive Open() => new(logs,folder,record:true);
            var db=Open();
            var token=CancellationToken.None;
            var initial=db.Refresh(token);
            var id=Guid.NewGuid();
            var run=db.Resume(id,123,DateTime.Today);
            run.Difficulty=RedRift;
            run.Rift=true;
            var rewind=Battle(2101,Outcome.Defeat);
            rewind.Seed=412;
            rewind.Encounter=new Encounter { Rule=5013 };
            rewind.ActBossEffect=7003;
            rewind.Balance=9;
            rewind.RewindActive=true;
            rewind.RewindShards=57;
            rewind.EnemyCells=new[]{0,4,1,6,2,5};
            rewind.Party[0].StartingHealth=.9m;
            rewind.Party[0].DamageLevel=2;
            rewind.Reserve[0].ReserveSlot=2;
            rewind.Party[0].Dead=true;
            rewind.ReadCounters();
            run.Fights.Add(rewind);
            db.SaveRecording(run);
            Check(db.Refresh(token).Total==initial.Total,"unfinished campaign hidden after a rewind");
            db=Open();
            Check(db.Resume(Guid.NewGuid(),123,DateTime.Today).Fights.Count==0,"same seed cannot inherit another campaign");
            run=db.Resume(id,123,DateTime.Today);
            Check(run.Last.ActBossEffect==7003,"native act boss effect survives recording and resume");
            Check(run.Fights.Count==1 && run.Last.Party[0].Dead && run.Last.Reserve[0].ChoiceHint==2101,
                "resume retains reserve specialization and party death");
            var finish=Battle(2102,Outcome.Victory);
            finish.Boss=true;
            finish.RewindActive=false;
            finish.RewindShards=0;
            finish.ReadCounters();
            run.Fights.Add(finish);
            run.Final=finish.EndSnapshot();
            run.Final.Global["totalRushTriggers"]=11;
            run.Final.Global["globalShardsGenerated"]=29;
            run.Final.ReadCounters();
            run.Final.Quests=new[]{new Quest {Item="two",Complete=true,Progress=5}};
            run.Result=Outcome.Victory;
            db.SaveRecording(run);
            Check(db.Resume(id,123,DateTime.Today)==null,"resolved run cannot be resumed by replay");
            File.WriteAllText(Path.Combine(logs,"late-game.log"),"[2050-01-01 01:01:01.001] [INFO] [RunSessionService.cs] [Init:1] Run session initialized with seed 123");
            db=Open();
            var page=db.Refresh(token);
            Check(page.Total==initial.Total+1 && db.Files==0 && db.Rebuilt==0 && ReferenceEquals(page,db.Refresh(token)),
                "direct record survives restart without log refresh");
            var saved=page.Runs.First();
            var first=saved.Fights[0];
            Check(first.Encounter?.Rule==5013 && saved.Fights[1].Encounter==null,"new encounter rules persist through save and resume without leaking to later fights");
            Check(saved.Last.Rush==11 && saved.Last.Stall==3 && saved.Last.Shards==29 &&
                saved.Fights[1].Rush==8 && saved.Fights[1].Shards==25,"end counters separate from battle start");
            Check(first.Party[0].ItemData[2]["bonus"]==180 && first.Party[0].ItemIds[0]=="one" &&
                first.Party[0].Modifiers[0]==237 && first.Party[0].CellX==3 && first.Quests[1].Complete &&
                first.Enemies.SequenceEqual(new[]{42,1,42}) && saved.Last.Quests[0].Complete && !saved.Fights[1].Quests[0].Complete,
                "equipment instances, modifiers, placement, enemy duplicates and quest state");
            var choices=HistoryChoices.Resolve(saved,_=>throw new Exception("log inference ran")).ToDictionary(x=>x.Hero,x=>x.Choices.Single().Id);
            Check(choices[first.Reserve[0]]==2101 && choices[saved.Last.Reserve[0]]==2102 && choices[first.Party[0]]==2601,
                "retrains stay with the right fight without inference");
            TestPlay(saved,logs);
            TestRewind(logs);
            TestPartyOrder(logs);
            TestActBossEffects(logs);
            for (int n=0;n<PageSize+2;n++)
            {
                run=db.Resume(Guid.NewGuid(),123,DateTime.Today);
                run.Difficulty=SS;
                run.Fights.Add(Battle(2103,Outcome.Defeat));
                run.Result=Outcome.Defeat;
                db.SaveRecording(run);
            }
            page=db.Refresh(token);
            var all=Enumerable.Range(0,page.Count).SelectMany(i=>db.OpenPage(i,token).Runs).ToList();
            var native=all.Where(r=>r.RecordingId!=null).ToList();
            Check(all.Count==initial.Total+PageSize+3 && native.Select(r=>r.RecordingId).Distinct().Count()==PageSize+3 &&
                all.Skip(native.Count).Take(initial.Runs.Count).Select(r=>r.Seed).SequenceEqual(initial.Runs.Select(r=>r.Seed)),
                $"combined scrolling across {native.Count} recordings and {initial.Total} archived runs");
            var search=HistorySearch.Build(db,page,new(),token);
            var filtered=search.Filter("",new(){new(HistorySearch.Kind.Specialization,2102)},false);
            Check(filtered.Length==1 && !filtered[0].Possible && all[filtered[0].Index].RecordingId==id.ToString("N"),
                "confirmed specialization filter uses final choice");
            var earlier=new HistorySearch.Key(HistorySearch.Kind.Specialization,2101);
            var later=new HistorySearch.Key(HistorySearch.Kind.Specialization,2102);
            var lost=new HistorySearch.Key(HistorySearch.Kind.Result,(int)Outcome.Defeat);
            search.Catalog[earlier].Name="Earlier choice";
            var encounter=search.Catalog.Values.Single(e=>e.Encounter?.EncounterKey=="Enemy:42,1,42");
            encounter.Name="Test Hydra";
            Check(search.Filter("Challenge, Pain",new(){earlier},false,true).SequenceEqual(filtered) &&
                search.Filter("Challenge, Pain",new(){later},false,true).Length==0,
                "challenge names and modifiers are searchable only on the matching fight");
            Check(!search.Catalog[earlier].InSummary && search.Catalog[later].InSummary &&
                search.Filter("",new(){earlier},true).Length==0 && search.Filter("Earlier choice",new(),true).Length==0,
                "fight-only choices excluded from default search and picker");
            Check(search.Filter("Earlier choice, Act 2, Test Hydra",new(){lost},false,true).SequenceEqual(filtered),
                "fight search combines reserve choice, encounter and individual loss in a winning run");
            Check(search.Filter("",new(){earlier,later},true,true).Length==0 &&
                search.Filter("Earlier choice, Shards 29",new(),true,true).Length==0,
                "terms cannot be combined across fights or with run-end counters");
            Check(search.Filter("Test Hydra",new(),false,true).Count(m=>m.Index==filtered[0].Index)==1 &&
                search.Filter("Shards 29",new(){later},false,true).SequenceEqual(filtered),
                "matching fights return the run once and preserve run summary matches");
        }
        finally { Directory.Delete(folder,true); }
    }
}
