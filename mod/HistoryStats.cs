using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Dillyrun;

// No Unity objects here. A completed-run observation is independent of the display,
// filters, and game catalog. The catalog determines which relic rarities qualify.
internal sealed partial class MatchArchive
{
    internal sealed class StatsTotals
    {
        public int Games, Wins, BestStreak, Battles, Measured, MissingKills, HighestEndlessFloor;
        public int MostRushes, MostShards, MostStalls;
        public long Rushes, Shards, Stalls, Dealt, Taken;
        public Dictionary<int,int> GamesByDifficulty=new(), WinsByDifficulty=new();
        public Dictionary<int,int> Heroes=new(), Items=new(), Relics=new(), Stages=new();
        public Dictionary<int,int> StartingHeroes=new(), StartingRelics=new();
        public Dictionary<int,Dictionary<int,int>> Specializations=new();
        public Dictionary<string,int> Enemies=new();
        public Dictionary<int,Dictionary<string,int>> StageDeaths=new();
        public List<long> Results=new(); // signed UTC start ticks, positive for a win

        internal static void Count<T>(Dictionary<T,int> map,T key,int n=1) =>
            map[key]=map.GetValueOrDefault(key)+n;

        internal (int Rift,int Sss,int Other) Breakdown(bool wins)
        {
            // Group by campaign difficulty. Endless floors follow a campaign win.
            var counts=wins ? WinsByDifficulty : GamesByDifficulty;
            int rift=counts.GetValueOrDefault(RedRift), sss=counts.GetValueOrDefault(SSS);
            return (rift,sss,(wins ? Wins : Games)-rift-sss);
        }

        internal void Include(Run run,Dictionary<int,HistoryChoices.Option[]> catalog=null,
            IReadOnlySet<int> startingPool=null)
        {
            if (run.Result==Outcome.Unknown || run.Fights.Count==0 || run.Difficulty==Unknown) return;
            Games++;
            Count(GamesByDifficulty,run.Difficulty);
            bool won=run.Result==Outcome.Victory;
            if (won)
            {
                Wins++;
                Count(WinsByDifficulty,run.Difficulty);
            }
            long stamp=Math.Max(1,run.Date.ToUniversalTime().Ticks);
            Results.Add(won ? stamp : -stamp);
            // The global counters are cumulative, not per-battle increments.
            Rushes+=Math.Max(0,run.Last.Rush);
            Shards+=Math.Max(0,run.Last.Shards);
            Stalls+=Math.Max(0,run.Last.Stall);
            MostRushes=Math.Max(MostRushes,run.Last.Rush);
            MostShards=Math.Max(MostShards,run.Last.Shards);
            MostStalls=Math.Max(MostStalls,run.Last.Stall);
            // A resumed log can start mid-campaign. The opening fight has one
            // selected hero. A rewind of that fight must not count a second time.
            var opening=run.Fights[0];
            if (opening is { Act:1, Number:1, Trial:false, Boss:false })
            {
                if (opening.Party is { Length:1 } && opening.Party[0].Id>0)
                    Count(StartingHeroes,opening.Party[0].Id);
                // ActiveRelics preserves acquisition order. Starter Bundle can
                // grant a second eligible relic before combat even begins.
                if (startingPool!=null)
                    foreach (int id in opening.Relics)
                        if (id>0 && id!=RedRift && startingPool.Contains(id))
                        {
                            Count(StartingRelics,id);
                            break;
                        }
            }
            // Same final snapshot as the top-level history row. A build with
            // three copies of an item still represents one run with that item.
            var board=run.Last;
            var lineup=board.Party.Concat(board.Reserve).ToArray();
            var heroes=new HashSet<int>();
            var items=new HashSet<int>();
            var choices=new Dictionary<Hero,int>();
            if (run.RecordingId==null && catalog is { Count:>0 })
            {
                // Only unique results from the same resolver as Match History.
                // It can use earlier fights as evidence for a final passive.
                foreach (var (hero,options) in HistoryChoices.Resolve(run,
                    id=>catalog.GetValueOrDefault(id)??Array.Empty<HistoryChoices.Option>()))
                    if (options.Length==1 && Array.IndexOf(lineup,hero)>=0) choices[hero]=options[0].Id;
            }
            foreach (var hero in lineup)
            {
                if (hero.Id>0 && heroes.Add(hero.Id))
                {
                    Count(Heroes,hero.Id);
                    int choice=hero.ChoiceHint>0 ? hero.ChoiceHint : choices.GetValueOrDefault(hero);
                    if (hero.Rank>=2 && choice>0)
                    {
                        if (!Specializations.TryGetValue(hero.Id,out var counts)) Specializations[hero.Id]=counts=new();
                        Count(counts,choice);
                    }
                }
                // Rift Seal, Power Crystal (both sizes), Protection Crystal
                // and Force Crystal all use the same Unique rarity as real gear.
                foreach (var item in hero.Items??Array.Empty<int>())
                    if (item>0 && item is not (>=501 and <=505) && items.Add(item)) Count(Items,item);
            }
            foreach (var id in board.Relics.Distinct())
                if (id>0 && id!=RedRift && id is not (>=720 and <=782)) Count(Relics,id);

            foreach (var f in run.Fights)
            {
                Battles++;
                if (f.DamageDealt.HasValue && f.DamageTaken.HasValue)
                {
                    Dealt+=f.DamageDealt.Value;
                    Taken+=f.DamageTaken.Value;
                    Measured++;
                }
                if (f.DefeatedEnemies is {} kills)
                {
                    foreach (var id in kills) Count(Enemies,(f.EnemyPrefix??"Enemy")+":"+id);
                }
                else if (f.Result==Outcome.Victory)
                {
                    if (f.HasEnemyList)
                        foreach (var id in f.Enemies) Count(Enemies,f.EnemyPrefix+":"+id);
                    else if (f.Stage>0) Count(Stages,f.Stage);
                    else MissingKills++;
                }
                else MissingKills++;
            }
        }

        internal void Merge(StatsTotals other)
        {
            Games+=other.Games;
            Wins+=other.Wins;
            Rushes+=other.Rushes;
            Stalls+=other.Stalls;
            MostRushes=Math.Max(MostRushes,other.MostRushes);
            MostShards=Math.Max(MostShards,other.MostShards);
            MostStalls=Math.Max(MostStalls,other.MostStalls);
            Shards+=other.Shards;
            Dealt+=other.Dealt;
            Taken+=other.Taken;
            Measured+=other.Measured;
            Battles+=other.Battles;
            MissingKills+=other.MissingKills;
            HighestEndlessFloor=Math.Max(HighestEndlessFloor,other.HighestEndlessFloor);
            foreach (var (hero,counts) in other.Specializations)
            {
                if (!Specializations.TryGetValue(hero,out var combined)) Specializations[hero]=combined=new();
                Add(combined,counts);
            }
            Results.AddRange(other.Results);
            static void Add<T>(Dictionary<T,int> a,Dictionary<T,int> b)
            { foreach (var p in b) Count(a,p.Key,p.Value); }
            Add(GamesByDifficulty,other.GamesByDifficulty);
            Add(WinsByDifficulty,other.WinsByDifficulty);
            Add(Heroes,other.Heroes);
            Add(StartingHeroes,other.StartingHeroes);
            Add(StartingRelics,other.StartingRelics);
            Add(Items,other.Items);
            Add(Relics,other.Relics);
            Add(Enemies,other.Enemies);
            Add(Stages,other.Stages);
            foreach (var (stage,deaths) in other.StageDeaths)
            {
                if (!StageDeaths.TryGetValue(stage,out var names)) StageDeaths[stage]=names=new();
                Add(names,deaths);
            }
        }

        internal void Finish()
        {
            // Only the all-time streak is derived from runs. The game's profile
            // owns the Red Rift weekly record, including past reset schedules.
            int overall=0;
            foreach (long tick in Results.OrderBy(t=>Math.Abs(t)))
            {
                if (tick<0) { overall=0; continue; }
                BestStreak=Math.Max(BestStreak,++overall);
            }
            Results.Clear();
        }
    }

    private const int StatsVersion=5;
    private sealed class StatsIndex
    {
        public int Version;
        public string Archive;
        public string StartingPool;
        public StatsTotals Imported, Total;
        public Dictionary<string,StatsTotals> Recorded=new();
    }

    private readonly object statsGate=new();
    private Page statsPage;
    private string statsCatalog;
    private int? highestLiveFloor;
    private string EndlessRecordPath=>Path.Combine(directory,"endless-best.txt");

    internal int HighestLiveFloor
    {
        get
        {
            if (highestLiveFloor.HasValue) return highestLiveFloor.Value;
            int best=0;
            if (File.Exists(EndlessRecordPath)) int.TryParse(File.ReadAllText(EndlessRecordPath),out best);
            highestLiveFloor=Math.Max(0,best);
            return highestLiveFloor.Value;
        }
    }

    internal void NoteEndlessFloor(int floor)
    {
        if (floor<=HighestLiveFloor) return;
        Directory.CreateDirectory(directory);
        string temp=EndlessRecordPath+".tmp";
        File.WriteAllText(temp,floor.ToString());
        File.Move(temp,EndlessRecordPath,true);
        highestLiveFloor=floor;
    }
    private Task<StatsTotals> statsTask;

    internal Task<StatsTotals> StatsFor(Page page,CancellationToken token,
        Dictionary<int,HistoryChoices.Option[]> catalog=null,IEnumerable<int> startingPool=null)
    {
        // The snapshot contains only value types, never native objects.
        // Recompute inferred choices when the specialization sheet changes.
        var signature=catalog==null ? "" : string.Join(";",catalog.OrderBy(x=>x.Key)
            .Select(p=>p.Key+":"+string.Join(",",p.Value.Select(o=>$"{o.Id}/{o.Active}/{o.Passive}/{o.Class}"))));
        var pool=startingPool?.ToHashSet()??new HashSet<int>();
        string poolKey=string.Join(",",pool.OrderBy(id=>id));
        signature+="|"+poolKey;
        lock (statsGate)
        {
            if (page==statsPage && statsCatalog==signature && statsTask!=null && !statsTask.IsFaulted && !statsTask.IsCanceled)
                return statsTask;
            statsPage=page;
            statsCatalog=signature;
            var paths=completed;
            return statsTask=Task.Run(()=>BuildStats(page,paths,catalog,signature,pool,poolKey,token),token);
        }
    }

    private static string StatsStamp(FileInfo file) =>
        $"{file.Name}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";

    private StatsTotals BuildStats(Page page,string[] paths,Dictionary<int,HistoryChoices.Option[]> catalog,
        string signature,HashSet<int> pool,string poolKey,CancellationToken token)
    {
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (Cached!=page || completed!=paths) throw new OperationCanceledException("History changed.");
        }
        Check();
        var path=Path.Combine(directory,$"stats-v{StatsVersion}.json");
        var stamp=StatsStamp(new FileInfo(legacy.PageFile))+"|"+signature;
        var recordings=paths.ToDictionary(p=>StatsStamp(new FileInfo(p)),p=>p);
        StatsIndex prior=null;
        try
        {
            if (File.Exists(path)) prior=JsonSerializer.Deserialize<StatsIndex>(File.ReadAllBytes(path),Format);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        static bool Valid(StatsTotals value,int count) =>
            value!=null && value.Results?.Count==count && value.Heroes!=null && value.Items!=null &&
            value.StartingHeroes!=null && value.StartingRelics!=null &&
            value.GamesByDifficulty?.Values.Sum(x=>(long)x)==value.Games &&
            value.WinsByDifficulty?.Values.Sum(x=>(long)x)==value.Wins &&
            value.Stages!=null && value.Relics!=null && value.Enemies!=null &&
            value.Specializations!=null && value.Specializations.Values.All(counts=>counts!=null) &&
            value.StageDeaths!=null && value.StageDeaths.Values.All(names=>names!=null) &&
            value.Results.All(x=>x!=long.MinValue && Math.Abs(x)<=DateTime.MaxValue.Ticks);
        if (prior?.Version!=StatsVersion || prior.StartingPool!=poolKey || prior.Recorded==null || !Valid(prior.Total,0) ||
            !Valid(prior.Imported,legacy.Cached.Total) || prior.Recorded.Values.Any(x=>!Valid(x,1))) prior=null;
        bool same=prior?.Archive==stamp;
        if (same && prior.Total?.Games==page.Total && recordings.Count==prior.Recorded.Count &&
            recordings.Keys.All(prior.Recorded.ContainsKey)) return prior.Total;

        var next=new StatsIndex { Version=StatsVersion,Archive=stamp,StartingPool=poolKey,Imported=same?prior.Imported:new(),Total=new() };
        if (!same)
        {
            var losses=new Dictionary<(int,ulong),int>();
            for (int i=0;i<legacy.Cached.Count;i++)
            {
                Check();
                var batch=i==0 ? legacy.Cached : legacy.ReadPage(i,out _);
                foreach (var run in batch.Runs)
                {
                    next.Imported.Include(run,catalog,pool);
                    foreach (var fight in run.Fights)
                        if (fight.Result==Outcome.Defeat && fight.DefeatedEnemies==null && fight.Stage>0 && fight.Fingerprint!=0)
                            losses.TryAdd((fight.Seed,fight.Fingerprint),fight.Stage);
                }
            }
            legacy.RecoverBattleRecords(next.Imported,losses,token);
        }
        next.Total.Merge(next.Imported);
        foreach (var pair in recordings)
        {
            Check();
            if (prior==null || !prior.Recorded.TryGetValue(pair.Key,out var piece))
            {
                piece=new StatsTotals();
                piece.Include(ReadRecording(pair.Value),startingPool:pool);
            }
            next.Recorded.Add(pair.Key,piece);
            next.Total.Merge(piece);
        }
        next.Total.Finish();
        Check();
        // Cache failure never affects a recording or an existing usable index.
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(next,Format));
            lock (statsGate)
            {
                Check();
                if (statsPage==page && statsCatalog==signature) File.Move(temp,path,true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return next.Total;
    }

    internal sealed class EndlessProgress
    {
        private int seed,cleared;
        private bool onBoard,playing;
        internal int Best { get; private set; }

        internal void Observe(Kind kind,int value=0)
        {
            switch (kind)
            {
                case Kind.Session:
                    if (seed!=value) cleared=0;
                    seed=value;
                    onBoard=playing=false;
                    break;
                case Kind.Start: case Kind.Deleted:
                    cleared=0;
                    onBoard=playing=false;
                    break;
                case Kind.Board:
                    onBoard=value is >=101 and <=103;
                    if (!onBoard) cleared=0;
                    playing=false;
                    break;
                case Kind.Battle when onBoard:
                    playing=true;
                    Best=Math.Max(Best,cleared+1);
                    break;
                case Kind.Win when playing:
                    cleared++;
                    playing=false;
                    break;
                case Kind.Loss: playing=false; break;
            }
        }
    }

    // The frozen run pages predate per-enemy results. The importer's compact
    // event files retain individual deaths, including repeated names. Join
    // only battles present in the frozen archive, never a later replay.
    private void RecoverBattleRecords(StatsTotals totals,Dictionary<(int,ulong),int> losses,CancellationToken token)
    {
        // Campaign rows stop at the boss. The importer's compact events also
        // preserve the three repeating Endless boards. Only a win advances a
        // floor, so retrying a board cannot inflate the record.
        var endless=new EndlessProgress();
        foreach (var file in Directory.EnumerateFiles(directory,"*.json.gz").OrderBy(p=>p,StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var input=File.OpenRead(file);
                using var zip=new GZipStream(input,CompressionMode.Decompress);
                using var doc=JsonDocument.Parse(zip);
                if (!doc.RootElement.TryGetProperty("Entries",out var entries)) continue;
                (int,ulong) key=default;
                var names=new List<string>();
                foreach (var row in entries.EnumerateArray())
                {
                    var kind=(Kind)row.GetProperty("Type").GetInt32();
                    if (kind is Kind.Session or Kind.Board or Kind.Battle or Kind.Win or Kind.Loss or Kind.Start or Kind.Deleted)
                    {
                        int value=kind is Kind.Board or Kind.Session ? row.GetProperty("Value").GetInt32() : 0;
                        endless.Observe(kind,value);
                        totals.HighestEndlessFloor=Math.Max(totals.HighestEndlessFloor,endless.Best);
                    }
                    if (losses.Count==0) continue;
                    switch (kind)
                    {
                        case Kind.Battle:
                            var fight=row.GetProperty("Setup");
                            key=(fight.GetProperty("Seed").GetInt32(),fight.GetProperty("Fingerprint").GetUInt64());
                            names.Clear();
                            break;
                        case Kind.Death when losses.ContainsKey(key):
                            if (row.TryGetProperty("Text",out var text) && !string.IsNullOrWhiteSpace(text.GetString()))
                                names.Add(text.GetString());
                            break;
                        case Kind.Loss:
                            if (losses.Remove(key,out int stage))
                            {
                                if (!totals.StageDeaths.TryGetValue(stage,out var killed)) totals.StageDeaths[stage]=killed=new();
                                foreach (string name in names) StatsTotals.Count(killed,name);
                                totals.MissingKills--;
                            }
                            key=default;
                            break;
                        case Kind.Start: case Kind.Win: case Kind.Board: key=default; break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or JsonException or InvalidOperationException
                or KeyNotFoundException or FormatException or UnauthorizedAccessException) { /* Optional older cache. */ }
        }
    }
}
