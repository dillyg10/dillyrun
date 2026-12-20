using System;
using System.Collections.Generic;
using System.Linq;

namespace Dillyrun;

// LogBattle includes the active skill and classes, but does not serialize passive
// choice IDs. Only use evidence belonging to this particular hero in this run.
internal static class HistoryChoices
{
    internal readonly struct Option
    {
        internal readonly int Id,Active,Passive,Class;
        internal Option(int id,int active,int passive,int extraClass)
        { Id=id; Active=active; Passive=passive; Class=extraClass; }
    }
    private static IEnumerable<MatchArchive.Hero> Heroes(MatchArchive.Run run)
    {
        foreach (var fight in run.Fights)
        foreach (var h in fight.Party.Concat(fight.Reserve))
            if (h.Rank>=2) yield return h;
    }

    // These fields are set by specific passives. No inference from a missing
    // counter: it might simply be the first fight since the upgrade.
    private static int Signature(MatchArchive.Hero h)
    {
        bool Has(string key) => h.Data!=null && h.Data.TryGetValue(key,out var n) && n>0;
        bool Stat(int n) => Has("customDataTracking"+n);
        return h.Id switch
        {
            3 when Has("reynaIsBrawler")=>302,
            4 when Has("yuunaIsNightshade")=>403,
            4 when Has("yuunaIsKiller") || Has("ayakaKillerCount")=>402,
            4 when Stat(1)=>401,
            6 when Has("arialIsCrescendo")=>601,
            6 when Has("arialIsHarmony")=>603,
            10 when Has("fionaIsRightHand") || (Stat(1) && Stat(3))=>1001,
            10 when Has("fionaIsExecutive") || (Stat(2) && Has("abilityStackTracker"))=>1003,
            11 when Stat(1) && Stat(2) && Stat(4)=>1103,
            13 when Stat(2) && Stat(3)=>1303,
            16 when Has("gustavInvestorStacks")=>1601,
            16 when Has("gustavIsGlacier")=>1602,
            16 when Stat(2)=>1603,
            17 when Has("ratnaIsMagnanimous")=>1703,
            20 when Has("javrynIsSnow")=>2001,
            20 when Stat(1) && Stat(2) && Stat(3)=>2002,
            // Intrepid commits one rank-sized Attack gain per qualifying crit.
            // The final payout may have no subsequent counter snapshot.
            26 when Stat(1) || h.RankAttackGain=>2603,
            27 when Stat(1)=>2702,
            _=>0
        };
    }

    // Match on the added class, not the last class in the array. Some choices
    // don't add a class at all. A hero's base active can coexist with a passive B.
    internal static Option[] Candidates(MatchArchive.Hero h,Option[] options)
    {
        if (h.Rank<2) return Array.Empty<Option>();
        if (h.ChoiceHint>0 && Array.Exists(options,o=>o.Id==h.ChoiceHint))
            return options.Where(o=>o.Id==h.ChoiceHint).ToArray();
        var active=options.Where(o=>o.Active>0 && o.Active==h.Active).ToArray();
        if (active.Length>0) return active;
        var passives=options.Where(o=>o.Passive>0 && o.Active<=0).ToArray();
        var added=passives.Where(o=>o.Class>0 && h.Classes!=null && Array.IndexOf(h.Classes,o.Class)>=0).ToArray();
        if (added.Length>0) return added;
        var plain=passives.Where(o=>o.Class<=0).ToArray();
        int signature=Signature(h);
        if (signature!=0 && Array.Exists(plain,o=>o.Id==signature))
            return plain.Where(o=>o.Id==signature).ToArray();
        return plain;
    }

    private static IEnumerable<(MatchArchive.Hero Hero,Option[] Choices)> InitialChoices(
        MatchArchive.Run run,Func<int,Option[]> options)
    {
        // The Olympic creates a unique quest item. It may be equipped on a
        // different hero, so only use it when there is one possible owner.
        var groups=Heroes(run).GroupBy(h=>(h.Id,h.Entity,h.ChoiceRevision)).ToArray();
        bool olympic=groups.Count(g=>g.Key.Id==1)==1 &&
            run.Fights.Any(f=>f.Quests?.Any(q=>!q.Relic && q.Name=="Zeus's Thunder")==true ||
                              f.Party.Concat(f.Reserve).Any(h=>h.Items!=null && Array.IndexOf(h.Items,500)>=0));
        // A later snapshot can identify the passive before it first triggered.
        // Never borrow from a different copy, a new purchase, or another run.
        foreach (var group in groups)
        {
            var choices=options(group.Key.Id);
            var states=group.Select(h=>(hero:h,possible:Candidates(h,choices))).ToArray();
            var certain=states.Where(s=>s.possible.Length==1).Select(s=>s.possible[0]).Distinct().ToArray();
            foreach (var state in states)
            {
                var possible=state.possible;
                // The Stylish always creates an extra slot. Having extra slots
                // alone proves nothing, since events can also grant them.
                if (state.hero.Id==15 && possible.Length>1 && state.hero.Items?.Length==state.hero.Rank)
                    possible=possible.Where(o=>o.Id!=1501).ToArray();
                if (olympic && state.hero.Id==1 && possible.Length>1 && Array.Exists(possible,o=>o.Id==103))
                    possible=possible.Where(o=>o.Id==103).ToArray();
                if (!string.IsNullOrEmpty(group.Key.Entity) && certain.Length==1 &&
                    possible.Length>1 && Array.IndexOf(possible,certain[0])>=0) possible=certain;
                yield return (state.hero,possible);
            }
        }
    }
    private sealed class Selection
    {
        internal Option[] Choices;
        internal readonly HashSet<int> Excluded=new();
        internal bool NoExtraSlot;
    }

    // Historical source IDs from the demo's ability, item, rank and relic
    // sheets. A reaction ("on Rush trigger") is not itself a source. Count
    // only starts for Rush and allow each individual Stall threshold to fire
    // anywhere from zero to once. Wall-clock battle time includes pauses.
    private readonly record struct Bounds(int MinRush,int MaxRush,int MaxStall)
    {
        internal Bounds Plus(Bounds b)=>new(MinRush+b.MinRush,MaxRush+b.MaxRush,MaxStall+b.MaxStall);
        internal Bounds Without(Bounds b)=>new(MinRush-b.MinRush,MaxRush-b.MaxRush,MaxStall-b.MaxStall);
        internal bool Allows(int rush,int stall)=>rush>=MinRush && rush<=MaxRush && stall<=MaxStall;
    }
    private static readonly Bounds Rush=new(1,1,0), Stall=new(0,0,1), OptionalRush=new(0,1,0);
    private static Bounds Special(int id,bool reserve) => id switch
    {
        102 or 2202=>Stall, // Mighty, Seasoned
        301 or 903 or 1301 or 2102 or 2403=>Rush,
        1502=>new(1,1,1), // Sharp works in both positions
        2701=>new(0,0,reserve ? 2 : 1),
        802=>new(0,0,reserve ? 1 : 2),
        2603 when reserve=>OptionalRush, // Only the defense reduction clause says Backup.
        _ when reserve=>default,
        503=>new(1,1,1),
        601 or 703=>new(0,0,3),
        1602=>new(0,0,2),
        801 or 803 or 1402 or 2001 or 2602 or 2702=>Stall,
        902 or 2103 or 2603=>Rush,
        _=>default
    };

    private static Bounds FixedSources(MatchArchive.Fight f,int observedRush)
    {
        Bounds total=default;
        foreach (int id in f.Relics)
            total=total.Plus(id switch
            {
                511 or 538 or 1009 or 1012 or 2025 or 2037 or 2040 or 3001 or 3005 or 3007 or 3010
                    or 3026 or 3029 or 3030 or 4025 or 4026 or 5000 or 5005 or 5011 or 5016=>Rush,
                521 or 601 or 1011 or 2028 or 2031 or 2039 or 2043 or 3003 or 3009 or 3012
                    or 3036 or 4023 or 4024 or 5001 or 5012=>Stall,
                604 or 1007 or 2057 or 3024 or 4035=>new(0,0,2),
                2034 or 3021 or 3022 or 3023=>new(0,0,3),
                _=>default
            });
        foreach (var h in f.Party)
        {
            total=total.Plus(h.Id switch
            {
                7 or 18=>new(1,Math.Max(1,observedRush),0), // Nyx and Rip can refresh Rush.
                9 or 21=>Rush,
                1 or 11 or 12=>Stall,
                _=>default
            });
            if (h.Active is 8 or 22 or 29) total=total.Plus(Stall);
            foreach (int id in h.Items??Array.Empty<int>())
                total=total.Plus(id switch {
                    627 or 728=>Rush, 629=>OptionalRush, // Viscera Collector needs its quest.
                    609 or 611 or 622 or 624 or 626 or 725=>Stall, _=>default });
            foreach (int id in h.Modifiers??Array.Empty<int>())
                total=total.Plus(id switch {
                    9=>new(1,1,1), 48 or 52 or 54 or 187 or 234 or 237=>Rush,
                    91 or 140 or 278 or 282 or 283=>Stall,
                    95=>new(0,0,5),284=>new(0,0,3),_=>default });
        }
        foreach (var h in f.Reserve)
            if (h.Modifiers!=null && Array.IndexOf(h.Modifiers,237)>=0) total=total.Plus(Rush);
        return total;
    }

    private static Bounds Range(Selection slot,bool reserve)
    {
        var b=Special(slot.Choices[0].Id,reserve);
        for (int i=1;i<slot.Choices.Length;i++)
        {
            var next=Special(slot.Choices[i].Id,reserve);
            b=new(Math.Min(b.MinRush,next.MinRush),Math.Max(b.MaxRush,next.MaxRush),Math.Max(b.MaxStall,next.MaxStall));
        }
        return b;
    }

    internal static IEnumerable<(MatchArchive.Hero Hero,Option[] Choices)> Resolve(
        MatchArchive.Run run,Func<int,Option[]> options,Dictionary<MatchArchive.Hero,int> estimates=null)
    {
        // The recorder knows which choice was equipped at each instant, even
        // when the same hero was retrained between fights. Never infer these.
        if (run.RecordingId!=null)
        {
            foreach (var fight in run.Final==null ? run.Fights.AsEnumerable() : run.Fights.Append(run.Final))
            foreach (var hero in fight.Party.Concat(fight.Reserve))
                if (hero.Rank>=2)
                    yield return (hero,hero.ChoiceHint>0 ? new[]{new Option(hero.ChoiceHint,0,0,0)} : Array.Empty<Option>());
            yield break;
        }
        // Reuse evidence between fights, including moves to/from the bench,
        // but never across a sale, new B selection or retrain.
        var slots=new Dictionary<MatchArchive.Hero,Selection>();
        var lifetimes=new Dictionary<(string,int,int),Selection>();
        foreach (var (hero,choices) in InitialChoices(run,options))
        {
            var key=(hero.Entity,hero.Id,hero.ChoiceRevision);
            if (string.IsNullOrEmpty(hero.Entity) || !lifetimes.TryGetValue(key,out var slot))
            {
                slot=new Selection{Choices=choices};
                if (!string.IsNullOrEmpty(hero.Entity)) lifetimes[key]=slot;
            }
            else if (choices.Length==1 && slot.Choices.Length>1 && Array.IndexOf(slot.Choices,choices[0])>=0)
                slot.Choices=choices;
            else if (!slot.Choices.SequenceEqual(choices) &&
                !(slot.Choices.Length==1 && Array.IndexOf(choices,slot.Choices[0])>=0))
                slot=new Selection{Choices=choices};
            if (hero.Id==13 && hero.Rank is 2 or 3 && hero.Items?.Length==hero.Rank)
                slot.NoExtraSlot=true;
            slots[hero]=slot;
        }
        // Resolve all fights in a pass before applying exclusions. Learning a
        // teammate's choice in a later battle can disambiguate an earlier one.
        bool narrowed,checkedSlots=false;
        do
        {
            CollectEvidence(run,slots);
            narrowed=false;
            foreach (var slot in lifetimes.Values)
            {
                if (slot.Excluded.Count==0 || slot.Excluded.Count>=slot.Choices.Length) continue;
                var remaining=slot.Choices.Where(o=>!slot.Excluded.Contains(o.Id)).ToArray();
                if (remaining.Length==0 || remaining.Length==slot.Choices.Length) continue;
                slot.Choices=remaining;
                slot.Excluded.Clear();
                narrowed=true;
            }
            if (!narrowed && !checkedSlots)
            {
                // The Iron grants an extra slot. Apply this only to unresolved
                // Logans: older logs can prove an Iron Rush without the extra
                // slot. Then recount, since the Rush may belong to a backup.
                checkedSlots=true;
                foreach (var slot in lifetimes.Values)
                {
                    if (!slot.NoExtraSlot || slot.Choices.Length<2 || !Array.Exists(slot.Choices,o=>o.Id==1301)) continue;
                    slot.Choices=slot.Choices.Where(o=>o.Id!=1301).ToArray();
                    narrowed=true;
                }
            }
        } while (narrowed);
        if (estimates!=null) EstimateLogan(run,slots,estimates);
        foreach (var pair in slots) yield return (pair.Key,pair.Value.Choices);
    }

    // Only a display hint. The archived kill messages omit the killer, so
    // absence of Momentous stacks cannot prove Juggernaut or alter search.
    private static void EstimateLogan(MatchArchive.Run run,Dictionary<MatchArchive.Hero,Selection> slots,
        Dictionary<MatchArchive.Hero,int> estimates)
    {
        static decimal Value(MatchArchive.Hero h,string key)=>h.Data?.GetValueOrDefault(key)??0;
        var wins=new Dictionary<Selection,int>();
        var likely=new HashSet<Selection>();
        for (int i=0;i+1<run.Fights.Count;i++)
        {
            var fight=run.Fights[i];
            if (fight.Trial || fight.Result!=MatchArchive.Outcome.Victory) continue;
            foreach (var h in fight.Party)
            {
                if (h.Id!=13 || h.Dead || !slots.TryGetValue(h,out var slot) || slot.Choices.Length!=2 ||
                    !Array.Exists(slot.Choices,o=>o.Id==1302) || !Array.Exists(slot.Choices,o=>o.Id==1303)) continue;
                var next=run.Fights[i+1];
                var after=next.Party.Concat(next.Reserve).FirstOrDefault(n=>
                    slots.TryGetValue(n,out var same) && same==slot);
                if (after==null || Value(after,"loganTotalAbilityDamageDealt")<=Value(h,"loganTotalAbilityDamageDealt"))
                    continue;
                // Require repeated wins with fresh Execution damage and at
                // least the second damage milestone, not a single large cast.
                wins[slot]=wins.GetValueOrDefault(slot)+1;
                if (wins[slot]>=3 && Value(after,"loganAbilityThreshold")>=2) likely.Add(slot);
            }
        }
        if (likely.Count==0) return;
        foreach (var (hero,slot) in slots)
            if (likely.Contains(slot) && (Value(hero,"customDataTracking2")>0 || Value(hero,"customDataTracking3")>0))
                likely.Remove(slot);
        foreach (var (hero,slot) in slots)
            if (likely.Contains(slot)) estimates[hero]=1302;
    }

    private static void CheckReserve(MatchArchive.Fight fight,Dictionary<MatchArchive.Hero,Selection> slots)
    {
        // The initialization diagnostic has no owner ID. It can identify a
        // choice only when every possible reserve Rush source is required.
        // Never use a missing diagnostic as evidence against a specialization.
        if (fight.BackupRushChecks<=0 || fight.Trial || fight.Result==MatchArchive.Outcome.Unknown) return;
        // Only a Rush that itself works from reserve produces this signal.
        // Intrepid's backup effect is the separate Warrior crit reaction.
        static bool StartsRush(Option choice)=>Special(choice.Id,true).MinRush>0;
        int possible=0;
        foreach (var hero in fight.Reserve)
        {
            if (hero.Modifiers!=null && Array.IndexOf(hero.Modifiers,237)>=0) possible++;
            if (hero.Rank<2) continue;
            if (!slots.TryGetValue(hero,out var slot) || slot.Choices.Length==0) return;
            if (Array.Exists(slot.Choices,StartsRush)) possible++;
        }
        if (possible!=fight.BackupRushChecks) return;
        foreach (var hero in fight.Reserve)
        {
            if (hero.Rank<2) continue;
            var slot=slots[hero];
            if (slot.Choices.Length<2 || !Array.Exists(slot.Choices,StartsRush)) continue;
            foreach (var choice in slot.Choices)
                if (!StartsRush(choice)) slot.Excluded.Add(choice.Id);
        }
    }

    private static void CollectEvidence(MatchArchive.Run run,Dictionary<MatchArchive.Hero,Selection> slots)
    {
        // Counter values are captured at battle start. Only compare two
        // consecutive snapshots. A missing first counter means no triggers yet.
        for (int i=0;i<run.Fights.Count;i++)
        {
            var f=run.Fights[i];
            CheckReserve(f,slots);
            if (i+1==run.Fights.Count) break;
            var next=run.Fights[i+1];
            if (f.Result!=MatchArchive.Outcome.Victory || f.Trial || next.Rush<f.Rush || next.Stall<f.Stall ||
                (f.Rush<0 && f.Stall<0 && next.Rush<0 && next.Stall<0)) continue;
            int rush=Math.Max(0,next.Rush)-Math.Max(0,f.Rush);
            int stall=Math.Max(0,next.Stall)-Math.Max(0,f.Stall);
            var total=FixedSources(f,rush);
            bool missing=false;
            var open=new List<(Selection Slot,bool Reserve,Bounds Range)>();
            void Add(MatchArchive.Hero[] team,bool reserve)
            {
                foreach (var h in team)
                {
                    if (h.Rank<2) continue;
                    if (!slots.TryGetValue(h,out var slot) || slot.Choices.Length==0) {missing=true;continue;}
                    // The Friend records one stack per Stall even in reserve.
                    // Only use absence after an observed trigger, with an
                    // uninterrupted, surviving Rowan in the following snapshot.
                    if (h.Id==11 && stall>0 && !h.Dead && slot.Choices.Length>1 &&
                        Array.Exists(slot.Choices,o=>o.Id==1103))
                    {
                        var after=next.Party.Concat(next.Reserve).FirstOrDefault(n=>
                            slots.TryGetValue(n,out var other) && other==slot);
                        if (after!=null && (after.Data==null || !after.Data.ContainsKey("customDataTracking4")))
                            slot.Excluded.Add(1103);
                    }
                    var amount=Range(slot,reserve);
                    total=total.Plus(amount);
                    if (slot.Choices.Length>1) open.Add((slot,reserve,amount));
                }
            }
            Add(f.Party,false); Add(f.Reserve,true);
            if (missing || !total.Allows(rush,stall)) continue;
            foreach (var (slot,reserve,range) in open)
            {
                var rest=total.Without(range);
                foreach (var option in slot.Choices)
                    if (!rest.Plus(Special(option.Id,reserve)).Allows(rush,stall))
                        slot.Excluded.Add(option.Id);
            }
        }
    }

}
