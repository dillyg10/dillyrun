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

    // Challenge completion and player teardown can arrive in either order
    // while the last fight is being copied. A confirmed win takes precedence.
    internal static Outcome ResolveRunOutcome(Outcome pending,Outcome signal,bool wonFinalBoss=false)
    {
        if (wonFinalBoss || pending==Outcome.Victory) return Outcome.Victory;
        return signal==Outcome.Unknown ? pending : signal;
    }

    // Keep the old paged archive as an immutable tail. Never feed a new game
    // session (including the Playground) back through the text importer.
    private readonly MatchArchive legacy;
    private readonly long installedAt=DateTime.Now.Ticks;
    private volatile string[] completed;
    private string PendingFile => Path.Combine(directory,"pending.json.gz");
    private string CompletedFile(Guid id) => Path.Combine(directory,id.ToString("N")+".json.gz");

    private void LoadLegacy(CancellationToken cancel)
    {
        if (legacy.Cached!=null) return;
        Directory.CreateDirectory(directory);
        var marker=Path.Combine(directory,"cutover.txt");
        if (!File.Exists(marker)) File.WriteAllText(marker,installedAt.ToString(CultureInfo.InvariantCulture));
        var cutoff=long.Parse(File.ReadAllText(marker),CultureInfo.InvariantCulture);
        if (File.Exists(legacy.PageFile))
        {
            try { legacy.firstPage=legacy.ReadPage(0,out _); return; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or FormatException)
            { Errors++; }
        }
        // First install without an index. Include only events from before the
        // recorder was enabled, even when an interrupted import is retried.
        var runs=legacy.Load(cancel,cutoff);
        var heroIds=new HashSet<int>();
        foreach (var run in runs)
            foreach (var h in run.Last.Party.Concat(run.Last.Reserve)) heroIds.Add(h.Id);
        var ids=heroIds.ToArray();
        legacy.WritePages(runs,"frozen",ids,cancel);
        legacy.firstPage=Slice(runs,0);
        legacy.firstPage.HeroIds=ids;
        legacy.parts.Clear();
    }

    private Page RefreshRecordings(CancellationToken cancel)
    {
        LoadLegacy(cancel);
        LoadEncounterIndex(cancel);
        cancel.ThrowIfCancellationRequested();
        var files=new DirectoryInfo(directory).GetFiles("*.json.gz")
            .Where(f=>Guid.TryParseExact(f.Name.Split('.')[0],"N",out _))
            .OrderByDescending(f=>f.LastWriteTimeUtc).ThenBy(f=>f.Name,StringComparer.Ordinal)
            .Select(f=>f.FullName).ToArray();
        if (firstPage!=null && files.SequenceEqual(completed)) return firstPage;
        completed=files;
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
        File.Move(temp,path,true);
        if (final) File.Delete(PendingFile);
    }
}
