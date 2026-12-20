using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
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

    // An optional copy of a v7 index exercises pagination across the legacy boundary.
    public static void Main(string[] args)
    {
        var folder=Path.Combine(Path.GetTempPath(),"dillyrun-tests-"+Guid.NewGuid().ToString("N"));
        var logs=Path.Combine(folder,"logs");
        Directory.CreateDirectory(logs);
        try
        {
            Check(CanRecord(false,false,false) && !CanRecord(false,true,false) &&
                !CanRecord(false,false,true) && !CanRecord(true,false,false),"exclude replays and Playground");
            var cleared=ResolveRunOutcome(Outcome.Unknown,Outcome.Victory);
            var teardown=ResolveRunOutcome(cleared,Outcome.Defeat);
            Check(ResolveRunOutcome(teardown,Outcome.Defeat)==Outcome.Victory &&
                ResolveRunOutcome(Outcome.Defeat,Outcome.Victory)==Outcome.Victory,
                "challenge completion survives defeat notifications in either order");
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
            Check(run.Fights.Count==1 && run.Last.Party[0].Dead && run.Last.Reserve[0].ChoiceHint==2101,
                "resume retains reserve specialization and party death");
            var finish=Battle(2102,Outcome.Victory);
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
