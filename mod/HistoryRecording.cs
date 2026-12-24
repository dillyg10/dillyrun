using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Dillyrun;

internal sealed partial class MatchArchive
{
    internal static bool CanRecord(bool playground,bool startingReplay,bool playing) =>
        !playground && !startingReplay && !playing;

    // The player teardown signal can follow a normal campaign victory.
    internal static Outcome ResolveRunOutcome(Outcome pending,Outcome signal,bool wonFinalBoss=false)
    {
        if (wonFinalBoss || pending==Outcome.Victory) return Outcome.Victory;
        return signal==Outcome.Unknown ? pending : signal;
    }

    // A Red Rift can end in the shop or immediately after a won battle.
    // Only a won final boss with no failed requirement clears the run.
    internal static Outcome RiftOutcome(Fight last,bool failed,bool ended)
    {
        if (failed) return Outcome.Defeat;
        if (last is { Act:2,Boss:true,Trial:false,Result:Outcome.Victory }) return Outcome.Victory;
        return ended ? Outcome.Defeat : Outcome.Unknown;
    }

    // The run summary can be shown again. Save only a new outcome or a
    // late Red Rift failure, leaving the actual battle result untouched.
    internal static bool ApplyEndScreen(Run run,bool isVictory)
    {
        if (run.Fights.Count==0 || run.Fights[^1].Result==Outcome.Unknown) return false;
        if (run.Result!=Outcome.Unknown &&
            !(run.Rift && run.Result==Outcome.Victory && !isVictory)) return false;
        run.Result=run.Rift
            ? RiftOutcome(run.Fights[^1],failed:!isVictory,ended:true)
            : isVictory ? Outcome.Victory : Outcome.Defeat;
        return true;
    }

    private static void CorrectRiftVictory(Run run)
    {
        // Older recorders interpreted "challenge finished" as a win even
        // when the last battle was lost. Leave checkpoints and fight data alone.
        if (run.Rift && run.Result==Outcome.Victory && run.Fights[^1].Result!=Outcome.Unknown)
            run.Result=RiftOutcome(run.Fights[^1],failed:false,ended:true);
    }

    // The original cutover stays fixed across upgrades. Never import a new
    // session (including the Playground) into the legacy archive.
    private const string FrozenStamp="frozen-rift-endings-v1";
    private readonly MatchArchive legacy;
    private readonly long installedAt=DateTime.Now.Ticks;
    private volatile string[] completed;
    private string[] completedStamps;
    private string PendingFile => Path.Combine(directory,"pending.json.gz");
    private string CompletedFile(Guid id) => Path.Combine(directory,id.ToString("N")+".json.gz");

    private void LoadLegacy(CancellationToken cancel)
    {
        if (legacy.Cached!=null) return;
        Directory.CreateDirectory(directory);
        var marker=Path.Combine(directory,"cutover.txt");
        if (!File.Exists(marker)) File.WriteAllText(marker,installedAt.ToString(CultureInfo.InvariantCulture));
        var cutoff=long.Parse(File.ReadAllText(marker),CultureInfo.InvariantCulture);
        Page prior=null;
        if (File.Exists(legacy.PageFile))
        {
            try
            {
                prior=legacy.ReadPage(0,out var stamp);
                if (stamp==FrozenStamp) { legacy.firstPage=prior; return; }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or FormatException)
            { Errors++; }
        }
        var runs=legacy.Load(cancel,cutoff);
        legacy.parts.Clear();
        if (prior!=null)
        {
            // Retain the actual frozen rows, including runs whose logs rotated
            // away. Only fill gaps confirmed by the previously ignored end screen.
            runs.RemoveAll(r=>!r.RecoveredRiftLoss);
            var saved=new List<Run>(prior.Runs);
            for (int i=1;i<prior.Count;i++)
            {
                cancel.ThrowIfCancellationRequested();
                saved.AddRange(legacy.ReadPage(i,out _).Runs);
            }
            var existing=saved.Select(r=>(r.Seed,r.Date)).ToHashSet();
            saved.AddRange(runs.Where(r=>existing.Add((r.Seed,r.Date))));
            runs=saved.OrderByDescending(r=>r.Date).ToList();
        }
        var heroIds=new HashSet<int>();
        foreach (var run in runs)
            foreach (var h in run.Last.Party.Concat(run.Last.Reserve)) heroIds.Add(h.Id);
        var ids=heroIds.ToArray();
        legacy.WritePages(runs,FrozenStamp,ids,cancel);
        legacy.firstPage=Slice(runs,0);
        legacy.firstPage.HeroIds=ids;
    }

    private Page RefreshRecordings(CancellationToken cancel)
    {
        LoadLegacy(cancel);
        LoadEncounterIndex(cancel);
        cancel.ThrowIfCancellationRequested();
        var files=new DirectoryInfo(directory).GetFiles("*.json.gz")
            .Where(f=>Guid.TryParseExact(f.Name.Split('.')[0],"N",out _))
            .OrderByDescending(f=>f.LastWriteTimeUtc).ThenBy(f=>f.Name,StringComparer.Ordinal)
            .ToArray();
        var stamps=files.Select(StatsStamp).ToArray();
        if (firstPage!=null && completedStamps!=null && stamps.SequenceEqual(completedStamps)) return firstPage;
        completed=files.Select(f=>f.FullName).ToArray();
        completedStamps=stamps;
        return firstPage=RecordedPage(0,cancel);
    }

    private Page RecordedPage(int index,CancellationToken cancel)
    {
        var files=completed;
        var old=legacy.Cached;
        int total=old.Total+files.Length;
        int offset=index*PageSize;
        var page=new Page { Index=index,Total=total,HeroIds=old.HeroIds,Runs=new List<Run>() };
        // Recorded choices are exact, so only legacy heroes need the catalog
        // snapshot used by the background inference pass.
        while (offset<total && page.Runs.Count<PageSize)
        {
            cancel.ThrowIfCancellationRequested();
            if (offset<files.Length)
            {
                page.Runs.Add(ReadRecording(files[offset++]));
                continue;
            }
            int pos=offset-files.Length;
            var source=pos<PageSize ? old : legacy.ReadPage(pos/PageSize,out _);
            int count=Math.Min(source.Runs.Count-pos%PageSize,PageSize-page.Runs.Count);
            page.Runs.AddRange(source.Runs.GetRange(pos%PageSize,count));
            offset+=count;
        }
        foreach (var run in page.Runs) ApplyEncounters(run,oldEncounters);
        return page;
    }

    private static Run ReadRecording(string path)
    {
        using var input=File.OpenRead(path);
        using var zip=new GZipStream(input,CompressionMode.Decompress);
        var run=JsonSerializer.Deserialize<Run>(zip,Format);
        if (run?.Fights is not { Count:>0 } || !Guid.TryParseExact(run.RecordingId,"N",out _))
            throw new InvalidDataException($"Invalid recording {Path.GetFileName(path)}");
        CorrectRiftVictory(run);
        return run;
    }

    // Only one campaign can be continued. Key the checkpoint by native RunId,
    // never by seed (two runs can have identical seeds and different choices).
    internal Run Resume(Guid id,int seed,DateTime started)
    {
        if (id==Guid.Empty || File.Exists(CompletedFile(id))) return null;
        var key=id.ToString("N");
        if (File.Exists(PendingFile))
        {
            var saved=ReadRecording(PendingFile);
            if (saved.RecordingId==key && saved.Result==Outcome.Unknown) return saved;
        }
        return new Run { RecordingId=key,Seed=seed,Date=started };
    }

    internal void SaveRecording(Run run)
    {
        if (run.Fights.Count==0 || run.Fights[^1].Result==Outcome.Unknown) return;
        var id=Guid.ParseExact(run.RecordingId,"N");
        if (id==Guid.Empty) throw new InvalidDataException("Missing run ID");
        bool final=run.Result!=Outcome.Unknown;
        var path=final ? CompletedFile(id) : PendingFile;
        Directory.CreateDirectory(directory);
        var temp=path+".tmp";
        using (var file=File.Create(temp))
        using (var zip=new GZipStream(file,CompressionLevel.Fastest))
            JsonSerializer.Serialize(zip,run,Format);
        bool corrected=final && File.Exists(path);
        File.Move(temp,path,true);
        if (corrected) firstPage=null; // Same filename, different result.
        if (final) File.Delete(PendingFile);
    }
}
