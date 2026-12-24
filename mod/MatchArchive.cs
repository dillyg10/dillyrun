using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Dillyrun;

// This importer is deliberately independent of Unity. Only the finished index crosses
// to the main thread. Keep enough boundaries to join midnight rotations and resumes.
internal sealed partial class MatchArchive
{
    internal enum Outcome { Unknown, Victory, Defeat }
    // Numeric values follow difficulty selection in the demo. The Rift is a
    // separate contract, identified by its starting relic.
    internal const int Base=0, C=1, B=2, A=3, S=4, SS=5, SSS=6, RedRift=900, Unknown=-1, BOrA=-2;
    internal static readonly int[] Difficulties={Base,C,B,A,S,SS,SSS,RedRift};
    internal static string DifficultyName(int id)=>id switch {
        Base=>"Base", C=>"C", B=>"B", A=>"A", S=>"S", SS=>"SS", SSS=>"SSS",
        RedRift=>"Red Rift", BOrA=>"B / A", _=>"Unknown" };
    internal sealed class Quest
    {
        public string Name, Item;
        public bool Relic, Complete;
        public int Progress;
        public Quest Copy() => (Quest)MemberwiseClone();
    }
    internal sealed class Hero
    {
        public int Id, Rank, Active;
        public int ChoiceRevision, ChoiceHint;
        public int[] Modifiers, Items, Classes;
        public Dictionary<string,decimal> Data;
        public Dictionary<string,decimal>[] ItemData;
        public Dictionary<int,decimal> Stats;
        public string Entity;
        public int CellX, CellY;
        public int ReserveSlot=-1, DamageLevel;
        public decimal StartingHealth;
        public string[] ItemIds;
        public bool Dead, RankAttackGain;
        public Hero Copy() => (Hero)MemberwiseClone();
    }
    internal sealed class Fight
    {
        public int Seed, Act, Number, Stage;
        public ulong Fingerprint;
        public int Rush = -1, Stall = -1, Shards = -1;
        public bool Boss, Trial;
        public Encounter Encounter;
        public int[] CombatEventEffects;
        // Separate from owned and limited relics. Zero means explicitly inactive.
        public int? ActBossEffect;
        public int StartingHealthPercent, BackupRushChecks;
        public Hero[] Party, Reserve;
        // Indices into Party in campaign roster order. Battle DTOs are in tile order.
        public int[] PartyOrder;
        internal int[] OrderFromRoster(IEnumerable<string> roster)
        {
            var indices=new List<int>();
            foreach (string entity in roster)
            {
                int i=Array.FindIndex(Party,h=>string.Equals(h.Entity,entity,StringComparison.OrdinalIgnoreCase));
                if (i>=0 && !indices.Contains(i)) indices.Add(i);
            }
            return indices.Count==Party.Length ? indices.ToArray() : null;
        }
        public int[] Relics;
        public int[] Enemies;
        public int[] EnemyCells;
        // Same indices as Enemies and EnemyCells, not necessarily stage spawn order.
        public string[] EnemyEntities;
        // Null identifies a battle recorded before detailed contribution tracking.
        public int[] DefeatedEnemies;
        public long? DamageDealt, DamageTaken;
        public int Balance=-1;
        // Missing in older histories. A spent rewind and a zero bank are both valid snapshots.
        public bool? RewindActive;
        public int? RewindShards;
        public string EnemyPrefix;
        internal bool HasEnemyList => Enemies is { Length:>0 } && !string.IsNullOrEmpty(EnemyPrefix);
        internal string EncounterKey => HasEnemyList ? EnemyPrefix+":"+string.Join(",",Enemies) : Stage.ToString();
        public string[] RelicIds;
        public Dictionary<string,decimal> Global;
        public Dictionary<string,decimal>[] RelicData;
        public Quest[] Quests;
        public long Elapsed;
        public Outcome Result;
        internal void ReadCounters()
        {
            Rush=(int)Global.GetValueOrDefault("totalRushTriggers");
            Stall=(int)Global.GetValueOrDefault("totalStallTriggers");
            Shards=(int)Global.GetValueOrDefault("globalShardsGenerated");
        }
        internal Fight EndSnapshot()
        {
            var end=(Fight)MemberwiseClone();
            Hero Copy(Hero hero)
            {
                var copy=hero.Copy();
                copy.ItemData=hero.ItemData.ToArray();
                if (hero.Stats!=null) copy.Stats=new(hero.Stats);
                return copy;
            }
            end.Party=Party.Select(Copy).ToArray();
            end.Reserve=Reserve.Select(Copy).ToArray();
            end.RelicData=RelicData.ToArray();
            end.Global=new(Global);
            return end;
        }
    }
    internal sealed class Run
    {
        public string RecordingId;
        public Fight Final;
        public DateTime Date;
        public long Elapsed;
        public int Seed;
        public Outcome Result;
        public bool Rift;
        internal bool RecoveredRiftLoss;
        public int Difficulty=Unknown;
        public bool ActBossRelic;
        public Quest[] FinalQuests;
        public List<Fight> Fights = new();
        internal Fight Last => Final ?? Fights[^1];
    }

    public enum Kind { Start, Session, Board, Battle, Death, Win, Loss, Cleared, Defeated, Deleted, HeroName,
        QuestStart, QuestItem, QuestProgress, QuestDone, HeroDiscard, ResetChoice, RankB, SlotAdded, KnownChoice,
        BossModifier, NewProfile, CheckBackup, AttackGain, EndScreen }
    internal sealed class Entry
    {
        public Kind Type;
        public long Stamp;
        public int Value;
        public string Text;
        public Fight Setup;
    }
    internal sealed class Part
    {
        public long First, Length, Written;
        public bool TracksEndScreens;
        public int Invalid;
        public List<Entry> Entries = new();
    }
    private static readonly JsonSerializerOptions Format = new() { IncludeFields = true, IgnoreReadOnlyProperties = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private readonly Dictionary<long, Part> parts = new();
    private readonly string logs, directory;
    private bool restored;
    internal int Scanned, Files;
    internal int Errors, Rebuilt, Invalid;
    internal const int PageSize=20;
    internal sealed class Page
    {
        internal int Index, Total;
        internal int[] HeroIds;
        internal List<Run> Runs;
        internal int Count => Math.Max(1,(Total+PageSize-1)/PageSize);
    }
    private const int PageVersion=7;
    private string PageFile => Path.Combine(directory,"runs.idx");
    private volatile Page firstPage;
    internal Page Cached => firstPage;
    private volatile List<Run> unsaved;
    private string indexedStamp;

    private string LogStamp()
    {
        if (!Directory.Exists(logs)) return "";
        var files=new DirectoryInfo(logs).GetFiles("*-game*.log");
        Files=files.Length;
        return string.Join("|",files.OrderBy(f=>f.Name,StringComparer.Ordinal)
            .Select(f=>$"{f.Name}/{f.Length}/{f.LastWriteTimeUtc.Ticks}"));
    }

    // NLog starts a fresh file and renames old ones each time the game opens.
    // Ignore those changes until a new file actually contains run history.
    private bool HasRunChanges(string stamp,CancellationToken cancel)
    {
        if (indexedStamp==null) return true;
        var known=new HashSet<string>(indexedStamp.Split('|').Select(s=>s[(s.IndexOf('/')+1)..]));
        foreach (string record in stamp.Split('|',StringSplitOptions.RemoveEmptyEntries))
        {
            int slash=record.IndexOf('/');
            if (known.Contains(record[(slash+1)..])) continue;
            try
            {
                using var stream=new FileStream(Path.Combine(logs,record[..slash]),FileMode.Open,
                    FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var reader=new StreamReader(stream);
                while (reader.ReadLine() is string line)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (line.Contains("[LogBattle:") || line.Contains("[EndConditionSystem.cs]") ||
                        line.Contains("[OnChallengeRunFinished:") || line.Contains("[DecrementLife:") ||
                        line.Contains("[DeleteRunData:") || line.Contains("[GetEndScreenData:") || line.Contains("[CompletePendingQuestEffects:") ||
                        line.Contains("[IncrementQuestEffectProgress:")) return true;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
        }
        return false;
    }

    // Each page is its own gzip member. An offset table lets the viewer open any
    // page without deserializing the other runs. Replace the index atomically.
    private void WritePages(List<Run> runs,string stamp,int[] heroIds,CancellationToken cancel)
    {
        Directory.CreateDirectory(directory);
        var temp=PageFile+".tmp";
        using (var file=File.Create(temp))
        using (var writer=new BinaryWriter(file))
        {
            writer.Write(PageVersion);
            writer.Write(stamp);
            writer.Write(runs.Count);
            writer.Write(heroIds.Length);
            foreach (int hero in heroIds) writer.Write(hero);
            var table=file.Position;
            int count=Math.Max(1,(runs.Count+PageSize-1)/PageSize);
            file.Position+=count*sizeof(long);
            for (int i=0;i<count;i++)
            {
                cancel.ThrowIfCancellationRequested();
                long pos=file.Position;
                file.Position=table+i*sizeof(long);
                writer.Write(pos);
                file.Position=pos;
                using var zip=new GZipStream(file,CompressionLevel.Fastest,true);
                JsonSerializer.Serialize(zip,runs.GetRange(i*PageSize,Math.Min(PageSize,runs.Count-i*PageSize)),Format);
            }
        }
        File.Move(temp,PageFile,true);
    }

    private Page ReadPage(int index,out string stamp)
    {
        using var file=new FileStream(PageFile,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        using var reader=new BinaryReader(file);
        if (reader.ReadInt32()!=PageVersion) throw new InvalidDataException();
        stamp=reader.ReadString();
        int total=reader.ReadInt32();
        int heroCount=reader.ReadInt32();
        if (heroCount<0 || heroCount>4096) throw new InvalidDataException();
        var heroIds=new int[heroCount];
        for (int i=0;i<heroCount;i++) heroIds[i]=reader.ReadInt32();
        if (total<0 || index<0 || index>Math.Max(0,(total-1)/PageSize)) throw new InvalidDataException();
        file.Position+=index*sizeof(long);
        long pos=reader.ReadInt64();
        if (pos<file.Position || pos>=file.Length) throw new InvalidDataException();
        // Limit the decompressor to this member even on runtimes supporting
        // concatenated gzip streams.
        int expected=Math.Min(PageSize,total-index*PageSize);
        long end=total-index*PageSize>PageSize ? reader.ReadInt64() : file.Length;
        if (end<=pos || end>file.Length || end-pos>int.MaxValue) throw new InvalidDataException();
        file.Position=pos;
        using var block=new MemoryStream(reader.ReadBytes((int)(end-pos)),false);
        using var zip=new GZipStream(block,CompressionMode.Decompress);
        var runs=JsonSerializer.Deserialize<List<Run>>(zip,Format);
        if (runs==null || runs.Count!=expected || runs.Any(r=>r==null || r.Difficulty==Unknown || r.Result==Outcome.Unknown || r.Fights?.Count is null or 0 ||
            r.Fights.Any(f=>f?.Party==null || f.Reserve==null || f.Relics==null))) throw new InvalidDataException();
        foreach (var run in runs) CorrectRiftVictory(run);
        return new Page { Runs=runs, Index=index, Total=total, HeroIds=heroIds };
    }

    private static Page Slice(List<Run> runs,int index) => new() {
        Total=runs.Count,Index=index,Runs=runs.GetRange(index*PageSize,Math.Min(PageSize,runs.Count-index*PageSize)) };

    internal Page OpenPage(int index,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (index==0 && firstPage!=null) return firstPage;
        if (legacy!=null) return RecordedPage(index,cancel);
        var available=unsaved;
        if (available!=null) return Slice(available,index);
        try { return ReadPage(index,out _); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or FormatException or UnauthorizedAccessException)
        {
            lock (this)
            {
                indexedStamp=null;
                var page=Refresh(cancel);
                return index>=page.Count ? page : unsaved!=null ? Slice(unsaved,index) : ReadPage(index,out _);
            }
        }
    }

    internal Page Refresh(CancellationToken cancel)
    {
        if (legacy!=null) return RefreshRecordings(cancel);
        if (firstPage==null && File.Exists(PageFile))
        {
            try { firstPage=ReadPage(0,out indexedStamp); }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or FormatException or UnauthorizedAccessException)
            { indexedStamp=null; }
        }
        var stamp=LogStamp();
        if (firstPage!=null && (indexedStamp==stamp || !HasRunChanges(stamp,cancel)))
        {
            indexedStamp=stamp;
            return firstPage;
        }
        var runs=Load(cancel);
        var page=Slice(runs,0);
        var heroes=new HashSet<int>();
        foreach (var run in runs)
        foreach (var h in run.Last.Party.Concat(run.Last.Reserve)) heroes.Add(h.Id);
        page.HeroIds=heroes.ToArray();
        unsaved=runs;
        firstPage=page;
        try
        {
            WritePages(runs,stamp,page.HeroIds,cancel);
            unsaved=null;
            if (Errors==0)
            {
                indexedStamp=stamp;
                parts.Clear();
                restored=false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unsaved=runs; Errors++; }
        return page;
    }
    internal MatchArchive(string source, string destination,bool record=false)
    {
        logs = source;
        directory = Path.Combine(destination, "MatchHistory", record ? "recorded" : "v"+PageVersion);
        if (record) legacy=new MatchArchive(source,destination);
    }

    internal static long Timestamp(string line)
    {
        if (line.Length < 25 || line[0] != '[') return 0;
        int end = line.IndexOf(']', 1);
        return end >= 20 && DateTime.TryParseExact(line.AsSpan(1, end - 1),
            "yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time.Ticks : 0;
    }

    private void Restore(CancellationToken cancel)
    {
        if (restored) return;
        // Older imports may be the only remaining copy of rotated logs.
        foreach (var folder in new[] {directory, Path.Combine(Path.GetDirectoryName(directory),"v6"),
            Path.Combine(Path.GetDirectoryName(directory),"v5"),
            Path.Combine(Path.GetDirectoryName(directory),"v4"),
            Path.Combine(Path.GetDirectoryName(directory),"v3"),
            Path.Combine(Path.GetDirectoryName(directory),"v2")})
        {
            if (!Directory.Exists(folder)) continue;
            foreach (string path in Directory.EnumerateFiles(folder, "*.json.gz"))
            {
                cancel.ThrowIfCancellationRequested();
                if (folder!=directory && long.TryParse(Path.GetFileName(path).Split('.')[0],out long first) &&
                    parts.ContainsKey(first)) continue;
                try
                {
                    using var input = File.OpenRead(path);
                    using var zip = new GZipStream(input, CompressionMode.Decompress);
                    var part = JsonSerializer.Deserialize<Part>(zip, Format);
                    if (part?.Entries == null || part.First == 0 || part.Entries.Any(e => e == null ||
                        e.Type == Kind.Battle && (e.Setup?.Party == null || e.Setup.Reserve == null || e.Setup.Relics == null)))
                        throw new InvalidDataException();
                    if (folder!=directory) part.Written=-1; // Refresh tracked stats where originals survive.
                    parts.TryAdd(part.First,part);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
                { Errors++; } // Re-read the original log if this cache entry is damaged.
            }
        }
        restored = true;
    }

    private void Store(Part part)
    {
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory, part.First.ToString(CultureInfo.InvariantCulture) + ".json.gz");
        string temp = file + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var zip = new GZipStream(stream, CompressionLevel.Fastest))
            JsonSerializer.Serialize(zip, part, Format);
        File.Move(temp, file, true);
    }

    internal List<Run> Load(CancellationToken cancel,long before=long.MaxValue)
    {
        Errors = Scanned = Rebuilt = Files = 0;
        Restore(cancel);
        var files = Directory.Exists(logs) ? Directory.GetFiles(logs, "*-game*.log") : Array.Empty<string>();
        Files = files.Length;
        foreach (string file in files)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                using var input = new FileStream(file, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);
                using var reader = new StreamReader(input);
                long size = input.Length, modified = File.GetLastWriteTimeUtc(file).Ticks;
                string line;
                long first = 0;
                while ((line = reader.ReadLine()) != null && (first = Timestamp(line)) == 0) { }
                if (first == 0 || first>=before) continue;
                // NLog renames yesterday's and earlier sessions' files as it rotates them.
                // The timestamp of the first record follows the contents across renames.
                if (parts.TryGetValue(first, out var known) && known.Length == size && known.Written == modified &&
                    known.TracksEndScreens) continue;
                var part = new Part { First = first, Length = size, Written = modified, TracksEndScreens=true };
                int count = 0;
                do
                {
                    if ((++count & 1023) == 0) cancel.ThrowIfCancellationRequested();
                    Parse(part, line);
                } while ((line = reader.ReadLine()) != null);
                parts[first] = part;
                Rebuilt++;
                Store(part);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Errors++; }
            finally { Interlocked.Increment(ref Scanned); }
        }
        if (before!=long.MaxValue)
            foreach (var part in parts.Values) part.Entries.RemoveAll(e=>e.Stamp>=before);
        Invalid = parts.Values.Sum(p => p.Invalid);
        return Merge(parts.Values.OrderBy(p => p.First));
    }

    private static int LeadingInt(string value)
    {
        int n = 0;
        while (n < value.Length && (value[n] >= '0' && value[n] <= '9' || n == 0 && value[n] == '-')) n++;
        return int.TryParse(value.AsSpan(0,n), out int num) ? num : 0;
    }

    private static void Parse(Part part, string line)
    {
        if (line.Length < 50 || line[0] != '[') return;
        int at = line.IndexOf(".cs] [", StringComparison.Ordinal);
        if (at < 0) return;
        int end = line.IndexOf("] ", at+6, StringComparison.Ordinal);
        if (end < 0) return;
        var method = line.AsSpan(at+6, end-at-6);
        int colon = method.IndexOf(':');
        if (colon < 0) return;
        var sourceLine=method[(colon+1)..];
        method = method[..colon];
        void Add(Kind type, int value = 0, string text = null, Fight setup = null) =>
            part.Entries.Add(new Entry { Type = type, Value = value, Text = text, Setup = setup, Stamp = Timestamp(line) });
        string Message() => line[(end+2)..].Trim();
        if (method.SequenceEqual("LogBattle"))
        {
            int start = line.IndexOf('{',end);
            if (start < 0 || !line.Contains("Starting battle with config:",StringComparison.Ordinal)) return;
            try
            {
                using var doc = JsonDocument.Parse(line.AsMemory(start));
                var fight = ReadFight(doc.RootElement);
                fight.Fingerprint = BattleFingerprint(line.AsSpan(start));
                Add(Kind.Battle, setup: fight);
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
            { part.Invalid++; }
        }
        else if (method.SequenceEqual("ShouldTriggerStallAndRushEffects") && line.Contains("[EffectHandler.cs]"))
        {
            // These demo builds report an unresolved combat entity when a
            // reserve effect starts. Older handlers (notably :745) also emitted
            // this message for non-backup effects. Fail closed on unknown builds.
            if ((sourceLine.SequenceEqual("806") || sourceLine.SequenceEqual("767")) &&
                Message()=="Could not find owner entity for effect when checking if stall/rush effects should trigger.")
                Add(Kind.CheckBackup);
        }
        else if (method.SequenceEqual("AddPermanentStatBonus") && line.Contains("[HeroData.cs]"))
        {
            var msg=line.AsSpan(end+2).Trim();
            const string gain="Adding permanent stat bonus ", target=" to Attack for hero ";
            if (msg.Length>gain.Length && msg.StartsWith(gain,StringComparison.Ordinal) &&
                msg[gain.Length] is >= '2' and <= '4' &&
                msg[(gain.Length+1)..].StartsWith(target,StringComparison.Ordinal) &&
                Guid.TryParse(msg[(gain.Length+1+target.Length)..].TrimEnd('.'),out var recipient))
                Add(Kind.AttackGain,msg[gain.Length]-'0',recipient.ToString("N"));
        }
        else if (method.SequenceEqual("Tick") && line.Contains("[EndConditionSystem.cs]"))
        {
            string msg = Message();
            if (msg is "All enemies are dead" or "Forced end of combat: Victory") Add(Kind.Win);
            if (msg is "All players are dead" or "Forced end of combat: Defeat") Add(Kind.Loss);
        }
        else if (line.Contains("[EffectsService.cs]") && (method.SequenceEqual("AddEffects") ||
            method.SequenceEqual("CreateItemEffects") || method.SequenceEqual("IncrementQuestEffectProgress") ||
            method.SequenceEqual("CompletePendingQuestEffects")))
        {
            // Preview increments are speculative. Only the committed progress and
            // completion messages describe quest state carried to the next fight.
            var msg=Message();
            const string begin="Adding ongoing quest effect ", progress="Incremented quest effect ",
                done="Completing quest effect ", owner=" already has effects created: ";
            static string Effect(string msg,int offset) => msg.Length>=offset+36 &&
                Guid.TryParse(msg.AsSpan(offset,36),out var id) ? id.ToString("N") : null;
            if (msg.StartsWith(begin,StringComparison.Ordinal) && Effect(msg,begin.Length) is string started)
            {
                var tail=msg[(begin.Length+36)..];
                bool relic=tail.StartsWith(" for relic ",StringComparison.Ordinal);
                if (relic || tail.StartsWith(" for item ",StringComparison.Ordinal))
                    Add(Kind.QuestStart,relic?1:0,started+tail[(relic?11:10)..].TrimEnd('.'));
            }
            else if (msg.StartsWith("Item ",StringComparison.Ordinal) && msg.Contains(owner) &&
                Effect(msg,5) is string itemId)
            {
                string ids=msg[(msg.IndexOf(owner,StringComparison.Ordinal)+owner.Length)..].Split('.')[0];
                foreach (string id in ids.Split(',',StringSplitOptions.TrimEntries))
                    if (Guid.TryParse(id,out var effect)) Add(Kind.QuestItem,text:effect.ToString("N")+itemId);
            }
            else if (msg.StartsWith(progress,StringComparison.Ordinal) && Effect(msg,progress.Length) is string updated)
            {
                int split=msg.LastIndexOf("new total progress: ",StringComparison.Ordinal);
                if (split>=0) Add(Kind.QuestProgress,LeadingInt(msg[(split+"new total progress: ".Length)..]),updated);
            }
            else if (msg.StartsWith(done,StringComparison.Ordinal) && Effect(msg,done.Length) is string completed)
                Add(Kind.QuestDone,text:completed);
        }
        else if (method.SequenceEqual("KillEntity"))
        {
            string name = Message();
            if (name.EndsWith(" has died",StringComparison.Ordinal)) Add(Kind.Death,text:name[..^9]);
        }
        else if (method.SequenceEqual("CreateHero"))
        {
            string msg = Message();
            int bracket = msg.LastIndexOf(" (",StringComparison.Ordinal);
            const string prefix = "Added new hero ";
            if (bracket > prefix.Length && msg.StartsWith(prefix,StringComparison.Ordinal) &&
                Guid.TryParse(msg.AsSpan(bracket+2).TrimEnd('.').TrimEnd(')'),out var guid))
                Add(Kind.HeroName,text:guid.ToString("N")+msg[prefix.Length..bracket]);
        }
        else if (method.SequenceEqual("RankUpHeroIfPending"))
        {
            const string start="Ranked up hero ", suffix=" to rank B.";
            string msg=Message();
            if (msg.StartsWith(start,StringComparison.Ordinal) && msg.EndsWith(suffix,StringComparison.Ordinal))
                Add(Kind.RankB,text:msg[start.Length..^suffix.Length]);
        }
        else if (method.SequenceEqual("DiscardHero") || method.SequenceEqual("RemoveSpecializationHeroEffects") ||
            method.SequenceEqual("IncrementItemSlots") || method.SequenceEqual("SetSpecialization"))
        {
            string msg=Message();
            int hero=msg.IndexOf("hero ",StringComparison.Ordinal);
            if (hero<0 || msg.Length<hero+41 || !Guid.TryParse(msg.AsSpan(hero+5,36),out var entity)) return;
            string guid=entity.ToString("N");
            if (method.SequenceEqual("SetSpecialization"))
            {
                // A rare duplicate-choice diagnostic names the existing choice.
                const string marker="already set to HeroSpecializations.HeroSpecialization_";
                int pos=msg.IndexOf(marker,StringComparison.Ordinal);
                if (pos>=0) Add(Kind.KnownChoice,LeadingInt(msg[(pos+marker.Length)..]),guid);
            }
            else Add(method.SequenceEqual("DiscardHero") ? Kind.HeroDiscard :
                method.SequenceEqual("IncrementItemSlots") ? Kind.SlotAdded : Kind.ResetChoice,text:guid);
        }
        else if (method.SequenceEqual("OnActStarted") && line.Contains("Act boss relic activated for stage"))
            Add(Kind.BossModifier);
        else if (method.SequenceEqual("TryLoadProgressionData") && line.Contains("No saved progression data"))
            Add(Kind.NewProfile);
        else if (method.SequenceEqual("InitializeBoard") && line.Contains("Initializing board for stage Stage_"))
            Add(Kind.Board,LeadingInt(line[(line.LastIndexOf("Stage_",StringComparison.Ordinal)+6)..]));
        else if (method.SequenceEqual("OnRunStarted") && line.Contains("Recording run started")) Add(Kind.Start);
        else if (method.SequenceEqual("Init") && line.Contains("[RunSessionService.cs]"))
        {
            const string prefix = "Run session initialized with seed ";
            if (Message().StartsWith(prefix,StringComparison.Ordinal)) Add(Kind.Session,LeadingInt(Message()[prefix.Length..]));
        }
        else if (method.SequenceEqual("DecrementLife") && line.Contains("has been defeated")) Add(Kind.Defeated);
        else if (method.SequenceEqual("OnChallengeRunFinished")) Add(Kind.Cleared);
        else if (method.SequenceEqual("DeleteRunData")) Add(Kind.Deleted);
        else if (method.SequenceEqual("GetEndScreenData") && line.Contains("[EndScreenDataProvider.cs]")) Add(Kind.EndScreen);
    }

    private static int Id(JsonElement element)
    {
        string key = element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        if (key == null || !key.StartsWith("seq:",StringComparison.Ordinal)) return 0;
        return LeadingInt(key[(key.LastIndexOf('_')+1)..]);
    }

    private static int Counter(JsonElement data, string name)
    {
        if (!data.TryGetProperty(name,out var val)) return -1;
        return int.TryParse(val.ToString().Split('.')[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int n) ? n : -1;
    }

    private static decimal Number(JsonElement val) => decimal.TryParse(val.ToString(),NumberStyles.Float,
        CultureInfo.InvariantCulture,out var value) ? value : 0;

    private static Dictionary<string,decimal> Data(JsonElement element,string key="PermanentCustomData")
    {
        if (element.ValueKind!=JsonValueKind.Object || !element.TryGetProperty(key,out var data) ||
            data.ValueKind!=JsonValueKind.Object) return null;
        Dictionary<string,decimal> values=null;
        foreach (var prop in data.EnumerateObject()) (values??=new())[prop.Name]=Number(prop.Value);
        return values;
    }

    private static Dictionary<int,decimal> Stats(JsonElement hero)
    {
        if (!hero.TryGetProperty("StatModifications",out var stats) || stats.ValueKind!=JsonValueKind.Array) return null;
        var result=new Dictionary<int,decimal>();
        foreach (var mod in stats.EnumerateArray())
            if (mod.TryGetProperty("Type",out var stat) && stat.TryGetInt32(out int key) && mod.TryGetProperty("Value",out var amount))
                result[key]=result.GetValueOrDefault(key)+Number(amount);
        return result;
    }

    internal static ulong BattleFingerprint(ReadOnlySpan<char> json)
    {
        ulong hash=14695981039346656037UL;
        foreach (char ch in json.TrimEnd()) hash=unchecked((hash^ch)*1099511628211UL);
        return hash;
    }

    private static Fight ReadFight(JsonElement config)
    {
        Hero[] Team(string name) => config.GetProperty(name).EnumerateArray()
            .Where(h => h.ValueKind == JsonValueKind.Object).Select(h => new Hero {
                Id = Id(h.GetProperty("CharacterRef")), Rank = h.GetProperty("Rank").GetInt32(),
                Entity = h.GetProperty("EntityId").GetGuid().ToString("N"),
                Data = Data(h), Stats = Stats(h),
                ItemData = h.GetProperty("EquippedItems").EnumerateArray().Select(item => Data(item)).ToArray(),
                ItemIds = h.GetProperty("EquippedItems").EnumerateArray().Select(item =>
                    item.ValueKind==JsonValueKind.Object && item.TryGetProperty("Id",out var id) &&
                    id.ValueKind==JsonValueKind.Object && id.TryGetProperty("Guid",out var guid) &&
                    guid.ValueKind==JsonValueKind.String && guid.TryGetGuid(out var g) ? g.ToString("N") : null).ToArray(),
                Active = Id(h.GetProperty("ActiveAbility").GetProperty("Id")),
                Classes = h.GetProperty("HeroClasses").EnumerateArray().Select(v => Id(v.GetProperty("Id"))).ToArray(),
                Modifiers = h.GetProperty("AppliedRankModifiers").EnumerateObject().OrderBy(p=>p.Name,StringComparer.Ordinal)
                    .Select(p => Id(p.Value)).ToArray(),
                Items = h.GetProperty("EquippedItems").EnumerateArray()
                    .Select(item => item.ValueKind == JsonValueKind.Object ? Id(item.GetProperty("ItemRef")) : 0).ToArray()
            }).ToArray();
        var totals = config.GetProperty("GlobalPermanentCustomData");
        int startingHealth=0;
        foreach (var h in config.GetProperty("HeroDtos").EnumerateArray())
            if (h.ValueKind==JsonValueKind.Object && h.TryGetProperty("CombatStartMaxHealthModifier",out var hp))
            { startingHealth=(int)(100*Number(hp)); break; }
        return new Fight {
            StartingHealthPercent=startingHealth,
            Party = Team("HeroDtos"), Reserve = Team("ReserveHeroDtos"),
            Global = Data(config,"GlobalPermanentCustomData"),
            RelicData = config.GetProperty("ActiveRelics").EnumerateArray().Select(r => Data(r)).ToArray(),
            Relics = config.GetProperty("ActiveRelics").EnumerateArray().Select(r => Id(r.GetProperty("EntryRef"))).ToArray(),
            Act = config.GetProperty("CurrentChunkIndex").GetInt32()+1, Boss = config.GetProperty("IsBossFloor").GetBoolean(),
            Seed = config.GetProperty("Seed").GetInt32(), Rush = Counter(totals,"totalRushTriggers"),
            Stall = Counter(totals,"totalStallTriggers"), Shards = Counter(totals,"globalShardsGenerated")
        };
    }

    // The first demo encounter is 10000. Stages 30{floor}{variant} (and the
    // 10/20 families) skip the campfire nodes. Trials have their own 50xxx IDs.
    internal static int StageNumber(int stage)
    {
        if (stage == 10000) return 1;
        if (stage < 10000) return 0;
        int floor = stage / 100;
        int family = floor >= 1000 ? floor/100 : floor/10;
        if (family != 10 && family != 20 && family != 30) return 0;
        int index = floor >= 1000 ? floor%100 : floor%10;
        return index switch {
            >=1 and <=4 => floor%10+1, 6 or 13 => 6, >=7 and <=11 => index-6, _ => 0 };
    }

    private static int IdentifyDifficulty(Run run)
    {
        if (run.Rift) return RedRift;
        // The intro and trials share stage IDs across modes. Require a normal
        // campaign start and a subsequent difficulty-specific board, which
        // also keeps isolated sandbox simulations out of the history.
        var first=run.Fights[0];
        if (first.Stage!=10000 || first.StartingHealthPercent is not (90 or 100)) return Unknown;
        int family=0;
        foreach (var fight in run.Fights)
        {
            if (fight.Stage<=10000 || fight.Trial) continue;
            int tier=fight.Stage>=100000 ? fight.Stage/10000 : fight.Stage/1000;
            if (tier is not (10 or 20 or 30)) continue;
            if (family!=0 && family!=tier) return Unknown;
            family=tier;
        }
        if (family==10) return first.StartingHealthPercent==100 ? Base : C;
        if (family==30) return run.ActBossRelic ? SSS : SS;
        if (family!=20) return Unknown;
        // S limits slots to one per rank. Before S, a C hero has three.
        // A differs from B only in the survivor payout, not the board.
        foreach (var fight in run.Fights)
        foreach (var hero in fight.Party.Concat(fight.Reserve))
            if (hero.Rank<3 && hero.Items.Length==hero.Rank) return S;
        return first.Party.Any(h=>h.Rank==1 && h.Items.Length>=3) ? BOrA : Unknown;
    }

    private static List<Run> Merge(IEnumerable<Part> parts)
    {
        var runs = new List<Run>();
        var names = new Dictionary<string,string>();
        var byId = new Dictionary<int,string>();
        var deaths = new Dictionary<Fight,HashSet<string>>();
        var quests = new Dictionary<string,Quest>();
        var owners = new Dictionary<string,string>();
        var revisions=new Dictionary<string,int>();
        var choices=new Dictionary<string,int>();
        string upgraded=null;
        long upgradeTime=0;
        void ResetChoice(string entity)
        {
            revisions[entity]=revisions.GetValueOrDefault(entity)+1;
            choices.Remove(entity);
        }
        Hero Capture(Hero source)
        {
            var h=source.Copy();
            if (string.IsNullOrEmpty(h.Entity)) return h;
            h.ChoiceRevision=revisions.GetValueOrDefault(h.Entity);
            h.ChoiceHint=choices.GetValueOrDefault(h.Entity);
            return h;
        }
        Quest[] Snapshot() => quests.Count==0 ? null : quests.Values.Select(q=>q.Copy()).ToArray();
        Run questRun=null;
        void ResetQuests()
        {
            if (questRun!=null) questRun.FinalQuests=Snapshot();
            quests.Clear();
            owners.Clear();
            questRun=null;
        }
        Run current = null;
        Run deletedRift = null;
        bool actBossRelic=false;
        Part freshProfile=null;
        var firstSession=new HashSet<Run>();
        var campaignTimes=new Dictionary<Run,long>();
        Fight pending = null, finished = null;
        long battleStart = 0, finishedAt = 0;
        int stage = 0;
        void End()
        {
            current = null;
            pending = null;
            stage = 0;
            actBossRelic=false;
            names.Clear();
            choices.Clear();
            revisions.Clear();
            upgraded=null;
        }
        foreach (var part in parts)
        foreach (var e in part.Entries)
        {
            if (e.Type is Kind.Start or Kind.Session or Kind.Board or Kind.Battle or Kind.Deleted)
                finished=null;
            if (e.Type is Kind.Start or Kind.Session or Kind.Board or Kind.Battle)
                deletedRift=null;
            switch (e.Type)
            {
                case Kind.Start: End(); ResetQuests(); break;
                case Kind.NewProfile: freshProfile=part; break;
                case Kind.BossModifier: actBossRelic=true; break;
                case Kind.Session:
                    if (current != null && current.Seed != e.Value) End();
                    if (current==null && questRun!=null) ResetQuests();
                    current ??= new Run { Date = new DateTime(e.Stamp), Seed = e.Value };
                    break;
                case Kind.QuestStart:
                    var key=e.Text[..32];
                    if (!quests.ContainsKey(key)) quests[key]=new Quest {Name=e.Text[32..],
                        Relic=e.Value==1,Item=owners.GetValueOrDefault(key)};
                    break;
                case Kind.QuestItem:
                    string effect=e.Text[..32], item=e.Text[32..];
                    owners[effect]=item;
                    if (quests.TryGetValue(effect,out var bound)) bound.Item=item;
                    break;
                case Kind.QuestProgress:
                    if (quests.TryGetValue(e.Text,out var quest)) quest.Progress=e.Value;
                    break;
                case Kind.QuestDone:
                    if (quests.TryGetValue(e.Text,out var done)) done.Complete=true;
                    break;
                case Kind.HeroName:
                    if (e.Text?.Length > 32) names[e.Text[..32]]=e.Text[32..];
                    break;
                case Kind.HeroDiscard:
                    names.Remove(e.Text);
                    ResetChoice(e.Text);
                    break;
                case Kind.ResetChoice: ResetChoice(e.Text); break;
                case Kind.KnownChoice: choices[e.Text]=e.Value; break;
                case Kind.RankB:
                    upgraded=e.Text;
                    upgradeTime=e.Stamp;
                    // A second B selection on the same instance is a new build.
                    var ids=names.Where(pair=>pair.Value==upgraded).Select(pair=>pair.Key).Take(2).ToArray();
                    if (ids.Length==1) ResetChoice(ids[0]);
                    break;
                case Kind.SlotAdded:
                    // Tilly's Stylish and Logan's Iron add a slot at selection.
                    // Ignore unrelated purchases, event slots and later equipment.
                    if (upgraded!=null && e.Stamp>=upgradeTime && e.Stamp-upgradeTime<=TimeSpan.TicksPerMillisecond*100 &&
                        names.GetValueOrDefault(e.Text)==upgraded && upgraded is "Tilly" or "Logan")
                        choices[e.Text]=upgraded=="Tilly"?1501:1301;
                    break;
                case Kind.Board: stage = e.Value; break;
                case Kind.Battle:
                    var f = e.Setup;
                    if (current==null && questRun!=null) ResetQuests();
                    current ??= new Run { Date = new DateTime(e.Stamp) };
                    questRun=current;
                    if (current.Fights.Count == 0)
                    {
                        runs.Add(current);
                        if (part==freshProfile) firstSession.Add(current);
                    }
                    // Replaying a log segment after a resume can repeat the same fight.
                    if (current.Fights.Count > 0 && current.Last.Stage == stage && current.Last.Fingerprint == f.Fingerprint &&
                        current.Last.Result == Outcome.Victory)
                    { pending = null; break; }
                    if (current.Fights.Count > 0 && current.Last.Result == Outcome.Unknown && current.Last.Fingerprint == f.Fingerprint)
                        current.Fights.RemoveAt(current.Fights.Count-1);
                    battleStart=e.Stamp;
                    upgraded=null;
                    pending = new Fight { Party=f.Party.Select(Capture).ToArray(), Reserve=f.Reserve.Select(Capture).ToArray(),
                        StartingHealthPercent=f.StartingHealthPercent,
                        Global=f.Global, RelicData=f.RelicData, Quests=Snapshot(),
                        Act=f.Act, Boss=f.Boss, Stage=stage, Seed=f.Seed, Fingerprint=f.Fingerprint, Relics=f.Relics,
                        Rush=f.Rush, Stall=f.Stall, Shards=f.Shards, Trial=stage/1000 == 50 };
                    foreach (var hero in f.Party.Concat(f.Reserve))
                        if (names.TryGetValue(hero.Entity,out var name)) byId[hero.Id]=name;
                    pending.Number=StageNumber(stage);
                    if (pending.Number==0)
                    {
                        var prev=current.Fights.LastOrDefault(b=>b.Act==f.Act && !b.Trial);
                        pending.Number=prev==null ? 1 : prev.Number+(prev.Result==Outcome.Defeat || pending.Trial ? 0 : 1);
                    }
                    current.Rift |= f.Relics.Contains(900);
                    current.ActBossRelic |= actBossRelic;
                    current.Fights.Add(pending);
                    break;
                case Kind.CheckBackup:
                    // Ignore delayed Stall checks, replay messages and anything
                    // outside the initialization of a logged fight.
                    if (pending!=null && pending.Reserve.Length>0 && battleStart>0 && e.Stamp>=battleStart &&
                        e.Stamp-battleStart<=200*TimeSpan.TicksPerMillisecond) pending.BackupRushChecks++;
                    break;
                case Kind.AttackGain:
                    // Rewards can be committed just after OnChallengeRunFinished.
                    // Attach only to the party that fought, never the next shop.
                    if (finished==null || finishedAt<=0 || e.Stamp<finishedAt ||
                        e.Stamp-finishedAt>3*TimeSpan.TicksPerSecond) break;
                    foreach (var hero in finished.Party)
                        if (hero.Id==26 && hero.Entity==e.Text && hero.Rank==e.Value &&
                            !(e.Value==2 && hero.Modifiers!=null && Array.IndexOf(hero.Modifiers,47)>=0))
                            hero.RankAttackGain=true;
                    break;
                case Kind.Death:
                    if (pending == null) break;
                    if (!deaths.TryGetValue(pending,out var victims)) deaths[pending] = victims = new(StringComparer.OrdinalIgnoreCase);
                    victims.Add(e.Text);
                    break;
                case Kind.Win:
                case Kind.Loss:
                    if (pending == null) break; // End messages during replay have no new battle configuration.
                    pending.Result = e.Type == Kind.Win ? Outcome.Victory : Outcome.Defeat;
                    if (battleStart>0 && e.Stamp>battleStart) pending.Elapsed=e.Stamp-battleStart;
                    if (current.Date.Ticks>0 && e.Stamp>current.Date.Ticks) current.Elapsed=e.Stamp-current.Date.Ticks;
                    if (pending.Boss && pending.Act==2 && pending.Result==Outcome.Victory)
                        campaignTimes[current]=current.Elapsed;
                    finished=pending;
                    finishedAt=e.Stamp;
                    pending = null;
                    break;
                case Kind.Cleared:
                    // OnChallengeRunFinished fires on both final boss outcomes.
                    if (current?.Fights.Count>0)
                        current.Result=current.Rift ? RiftOutcome(current.Last,failed:false,ended:true) : Outcome.Victory;
                    End();
                    break;
                case Kind.Defeated:
                    if (current != null) current.Result = Outcome.Defeat;
                    End();
                    break;
                case Kind.Deleted:
                    if (current?.Fights.Count>0)
                    {
                        if (current.Rift && current.Last.Result!=Outcome.Unknown)
                        {
                            if (RiftOutcome(current.Last,failed:false,ended:false)==Outcome.Victory)
                                current.Result=Outcome.Victory;
                            else deletedRift=current;
                        }
                        else if (current.Last.Boss && current.Last.Result==Outcome.Victory)
                            current.Result=Outcome.Victory;
                    }
                    End();
                    break;
                case Kind.EndScreen:
                    // Abandoning also deletes the save. A run results screen
                    // confirms an actual ending even after a won fight or rewind.
                    if (deletedRift!=null)
                    {
                        deletedRift.Result=Outcome.Defeat;
                        deletedRift.RecoveredRiftLoss=true;
                        deletedRift=null;
                    }
                    break;
            }
        }
        ResetQuests();
        foreach (var pair in deaths)
            foreach (var hero in pair.Key.Party)
                hero.Dead = byId.TryGetValue(hero.Id,out var name) && pair.Value.Contains(name);
        bool clearedB=false;
        var possibleAWins=new List<Run>();
        foreach (var run in runs)
        {
            run.Difficulty=IdentifyDifficulty(run);
            if (run.Difficulty!=RedRift)
            {
                // Endless floors occur after a successful campaign. An eventual
                // endless death must not turn the campaign into a defeat.
                int final=run.Fights.FindIndex(f=>f.Boss && f.Act==2 && f.Result==Outcome.Victory);
                if (final>=0 && run.Fights.Skip(final+1).Any(f=>f.Stage is >=101 and <=103))
                {
                    run.Elapsed=campaignTimes.GetValueOrDefault(run,run.Elapsed);
                    run.FinalQuests=run.Fights[final+1].Quests;
                    run.Fights.RemoveRange(final+1,run.Fights.Count-final-1);
                    run.Result=Outcome.Victory;
                }
            }
            // Only use unlock order inside a continuous session starting with
            // an empty save. A prior win on B is required to play A, and a
            // prior win on A is required to play S. Repeated losses can be either.
            if (!firstSession.Contains(run)) continue;
            if (run.Difficulty==BOrA && !clearedB)
            {
                run.Difficulty=B;
                if (run.Result==Outcome.Victory) clearedB=true;
            }
            else if (run.Difficulty==BOrA && run.Result==Outcome.Victory) possibleAWins.Add(run);
            else if (run.Difficulty==S && possibleAWins.Count==1) possibleAWins[0].Difficulty=A;
        }
        runs.RemoveAll(r=>r.Difficulty==Unknown || r.Result==Outcome.Unknown);
        runs.Reverse();
        return runs;
    }
}
