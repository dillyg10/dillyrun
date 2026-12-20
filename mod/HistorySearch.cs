using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace Dillyrun;

// Index the summary and each fight separately, retaining catalog references
// and searchable text instead of the archived battle objects.
internal sealed class HistorySearch
{
    internal enum Kind { Result, Difficulty, Hero, Item, Relic, Specialization, Upgrade, Active, Passive, Encounter }
    internal readonly record struct Key(Kind Kind,int Id);
    internal readonly record struct Match(int Index,bool Possible);
    internal sealed class Entry
    {
        internal Key Key;
        internal int Owner;
        internal bool InSummary;
        internal MatchArchive.Fight Encounter;
        internal string Name, Aliases, Description;
        internal bool Contains(string term) => Name?.Contains(term,StringComparison.OrdinalIgnoreCase)==true ||
            Aliases?.Contains(term,StringComparison.OrdinalIgnoreCase)==true;
    }
    private sealed class Row
    {
        internal string Summary;
        internal Entry[] Known;
        internal Entry[][] Alternatives;
    }
    internal readonly Dictionary<Key,Entry> Catalog=new();
    private readonly List<(Row Final,Row[] Fights)> rows=new();
    private readonly Dictionary<string,Entry> encounters=new();

    internal static HistorySearch Build(MatchArchive archive,MatchArchive.Page first,
        Dictionary<int,HistoryChoices.Option[]> choices,CancellationToken cancel)
    {
        var search=new HistorySearch();
        foreach (int id in MatchArchive.Difficulties)
        {
            var key=new Key(Kind.Difficulty,id);
            search.Catalog[key]=new Entry{Key=key,Name=MatchArchive.DifficultyName(id),InSummary=true};
        }
        HistoryChoices.Option[] Options(int id)=>choices.GetValueOrDefault(id)??Array.Empty<HistoryChoices.Option>();
        for (int i=0;i<first.Count;i++)
        {
            cancel.ThrowIfCancellationRequested();
            var page=i==0 ? first : archive.OpenPage(i,cancel);
            if (page.Index!=i || page.Total!=first.Total || archive.Cached!=first)
                throw new OperationCanceledException("Archive changed while searching.");
            foreach (var run in page.Runs) search.Add(run,Options);
        }
        return search;
    }

    private void Add(MatchArchive.Run run,Func<int,HistoryChoices.Option[]> options)
    {
        var choices=new Dictionary<MatchArchive.Hero,HistoryChoices.Option[]>();
        foreach (var (hero,possible) in HistoryChoices.Resolve(run,options)) choices[hero]=possible;
        string date=run.Date.ToString("dd MMM yyyy",CultureInfo.InvariantCulture);
        var final=Snapshot(run.Last,run.Result,-1);
        var fights=new Row[run.Fights.Count];
        for (int i=0;i<fights.Length;i++) fights[i]=Snapshot(run.Fights[i],run.Fights[i].Result,i);
        rows.Add((final,fights));

        Row Snapshot(MatchArchive.Fight f,MatchArchive.Outcome result,int index)
        {
            bool detail=index>=0;
            var known=new HashSet<Entry>();
            var alternatives=new List<Entry[]>();
            if (result!=MatchArchive.Outcome.Unknown) known.Add(Find(Kind.Result,(int)result));
            if (run.Difficulty==MatchArchive.BOrA)
                alternatives.Add(new[]{Find(Kind.Difficulty,MatchArchive.B),Find(Kind.Difficulty,MatchArchive.A)});
            else known.Add(Find(Kind.Difficulty,run.Difficulty));
            foreach (int id in f.Relics) if (id>0) known.Add(Find(Kind.Relic,id));
            foreach (var h in f.Party.Concat(f.Reserve))
            {
                known.Add(Find(Kind.Hero,h.Id,h.Id));
                if (h.Active>0) known.Add(Find(Kind.Active,h.Active,h.Id));
                known.Add(Find(Kind.Passive,h.Id,h.Id));
                foreach (int id in h.Items) if (id>0) known.Add(Find(Kind.Item,id,h.Id));
                foreach (int id in h.Modifiers) if (id>0) known.Add(Find(Kind.Upgrade,id,h.Id));
                if (!choices.TryGetValue(h,out var possible) || possible.Length==0) continue;
                if (possible.Length==1) known.Add(Find(Kind.Specialization,possible[0].Id,h.Id));
                else alternatives.Add(possible.Select(o=>Find(Kind.Specialization,o.Id,h.Id)).ToArray());
            }

            var time=TimeSpan.FromTicks(detail ? f.Elapsed : run.Elapsed);
            string description;
            if (detail)
            {
                string key=f.EncounterKey;
                if (!encounters.TryGetValue(key,out var encounter))
                {
                    encounters[key]=encounter=Find(Kind.Encounter,encounters.Count);
                    encounter.Encounter=new MatchArchive.Fight { Stage=f.Stage,EnemyPrefix=f.EnemyPrefix,Enemies=f.Enemies };
                }
                known.Add(encounter);
                string location=f.Trial ? "Trial" : $"Fight {f.Number}";
                string duration=f.Elapsed<=0 ? "" : time.TotalMinutes>=1 ? $"{(int)time.TotalMinutes}m {time.Seconds:00}s" : $"{time.TotalSeconds:0.#}s";
                description=$"Act {f.Act} {location} Battle {index+1} {(f.Boss?"Boss":"")} {duration} {MatchArchive.EncounterHint(f)}";
            }
            else
            {
                foreach (var entry in known) entry.InSummary=true;
                foreach (var group in alternatives) foreach (var entry in group) entry.InSummary=true;
                string duration=time.TotalHours>=1 ? $"{(int)time.TotalHours}h {time.Minutes}m" :
                    time.TotalMinutes>=1 ? $"{(int)time.TotalMinutes}m" : $"{time.Seconds}s";
                string loss=result==MatchArchive.Outcome.Defeat ? $"Act {f.Act} Fight {f.Number}" : "";
                description=$"{duration} {run.Fights.Count} fights {loss}";
            }
            return new Row {
                Summary=$"{date} {description} Rush {f.Rush} Stall {f.Stall} Shards {f.Shards}",
                Known=known.ToArray(),Alternatives=alternatives.ToArray()
            };
        }

        Entry Find(Kind kind,int id,int owner=0)
        {
            var key=new Key(kind,id);
            if (!Catalog.TryGetValue(key,out var entry))
                Catalog[key]=entry=new Entry{Key=key,Owner=owner};
            return entry;
        }
    }

    internal Match[] Filter(string input,List<Key> filters,bool includePossible,bool includeFights=false)
    {
        // Resolve each substring against each name once, rather than once per
        // occurrence of that item/hero across thousands of loadouts.
        var needs=new List<(string Term,HashSet<Entry> Choices)>();
        foreach (var key in filters)
        {
            if (!Catalog.TryGetValue(key,out var required)) return Array.Empty<Match>();
            needs.Add((null,new HashSet<Entry>{required}));
        }
        foreach (var term in input.Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
                                  .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var hits=new HashSet<Entry>();
            bool tier=term.ToUpperInvariant() is "C" or "B" or "A" or "S" or "SS" or "SSS" or "BASE";
            foreach (var entry in Catalog.Values)
                if (tier ? entry.Key.Kind==Kind.Difficulty && term.Equals(entry.Name,StringComparison.OrdinalIgnoreCase) :
                    entry.Contains(term)) hits.Add(entry);
            needs.Add((tier?null:term,hits));
        }
        var result=new List<Match>();
        var unmet=new List<HashSet<Entry>>();
        for (int i=0;i<rows.Count;i++)
        {
            var (final,fights)=rows[i];
            bool possible=false;
            bool confirmed=Matches(final,ref possible);
            if (includeFights && !confirmed)
                foreach (var fight in fights)
                    if (Matches(fight,ref possible)) { confirmed=true; break; }
            if (confirmed || possible) result.Add(new(i,!confirmed));
        }
        return result.ToArray();

        // Require the full query in one snapshot. A confirmed match anywhere
        // takes precedence over a possible match in another snapshot.
        bool Matches(Row row,ref bool possible)
        {
            unmet.Clear();
            foreach (var (term,choices) in needs)
            {
                if (term!=null && row.Summary.Contains(term,StringComparison.OrdinalIgnoreCase)) continue;
                bool found=false;
                foreach (var known in row.Known) if (choices.Contains(known)) { found=true; break; }
                if (found) continue;
                if (!includePossible || possible || row.Alternatives.Length==0 || choices.Count==0) return false;
                unmet.Add(choices);
            }
            if (unmet.Count==0) return true;
            possible=Possible(row,unmet);
            return false;
        }
    }

    // A single unknown B slot can satisfy several terms for the same choice,
    // but cannot be both The Tempered and The Enlightened in one match.
    private static bool Possible(Row row,List<HashSet<Entry>> unmet)
    {
        var used=new Entry[row.Alternatives.Length];
        bool Assign(int n)
        {
            if (n==unmet.Count) return true;
            var choices=unmet[n];
            for (int j=0;j<used.Length;j++)
            {
                if (used[j]!=null) { if (choices.Contains(used[j])) return Assign(n+1); continue; }
                foreach (var choice in row.Alternatives[j])
                {
                    if (!choices.Contains(choice)) continue;
                    used[j]=choice;
                    if (Assign(n+1)) return true;
                    used[j]=null;
                }
            }
            return false;
        }
        return Assign(0);
    }

    internal static MatchArchive.Page ReadPage(MatchArchive archive,Match[] matches,int index,CancellationToken cancel)
    {
        if (matches==null) return archive.OpenPage(index,cancel);
        var page=new MatchArchive.Page{Index=index,Total=matches.Length,Runs=new()};
        MatchArchive.Page source=null;
        for (int i=index*MatchArchive.PageSize;i<Math.Min((index+1)*MatchArchive.PageSize,matches.Length);i++)
        {
            int n=matches[i].Index;
            int p=n/MatchArchive.PageSize;
            if (source?.Index!=p) source=archive.OpenPage(p,cancel);
            page.Runs.Add(source.Runs[n%MatchArchive.PageSize]);
        }
        return page;
    }
}
