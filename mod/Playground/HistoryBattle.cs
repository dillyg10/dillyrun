using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Dillyrun.Playground;

// These values follow the particular item or relic, even when two copies
// share a balancing ID. No native objects or live campaign IDs are transferred.
internal sealed class RecordedEffect
{
    internal Dictionary<string,decimal> Data;
    internal MatchArchive.Quest Quest;
}

// Detached, editable copy of a single fight's opening state.
internal sealed class HistoryBattle
{
    internal int Stage,Seed,Difficulty;
    internal int[] Enemies,EnemyCells;
    internal Dictionary<string,decimal> Global;
    // Aligned with Setup.Relics. Even two copies of one relic can have
    // different custom data and quest progress.
    internal readonly List<RecordedEffect> Relics=new();
    internal MatchArchive.Quest[] Quests;
    internal int Fallbacks;
    internal bool DefaultPlacement;
    internal bool RewindActive;
    internal int? RewindShards;
    private int rewindWins;
    private bool recharged;

    // Old battle configs omit the stabilizer. Count only completed fights
    // before the selected one, with explicit between-fight events taking priority.
    private void ReadRewind(MatchArchive.Run run,MatchArchive.Fight fight,Dictionary<int,bool> changes=null)
    {
        RewindShards=fight.RewindShards;
        if(fight.RewindActive is bool active)
        {
            RewindActive=active;
            return;
        }
        RewindActive=!(run.Fights.FirstOrDefault()??fight).Relics.Contains(6010); // All In
        rewindWins=0;
        recharged=false;
        for(int i=0;i<run.Fights.Count && run.Fights[i]!=fight;i++)
        {
            var prior=run.Fights[i];
            if(prior.Result==MatchArchive.Outcome.Victory && RewindActive) rewindWins++;
            if(prior.Result==MatchArchive.Outcome.Defeat && !prior.Trial) RewindActive=false;
            if(changes!=null && changes.TryGetValue(i,out bool restored))
            {
                RewindActive=restored;
                rewindWins=0;
                recharged=restored;
            }
        }
        if(fight.Boss && fight.Act>=2 && !fight.Trial) RewindActive=false;
    }

    internal int RewindBank(int starting,int perWin) =>
        RewindShards ?? (!RewindActive ? 0 : (recharged ? 0 : starting)+rewindWins*perWin);

    internal static (int Choice,bool Fallback) Pick(int known,HistoryChoices.Option[] candidates)
        => known>0 ? (known,false) : (candidates is {Length:>0} ? candidates[0].Id : 0,true);

    // Split a known, editable ability bonus out of the recorded totals.
    // Leave ambiguous or partial counters intact as raw permanent bonuses.
    internal static int ExtractCount(MatchArchive.Hero hero,Dictionary<string,int> tracking,
        Dictionary<int,decimal> gains)
    {
        if (hero.Data==null || tracking.Count==0) return 0;
        int count=0;
        foreach (var (key,step) in tracking)
        {
            if (step<=0 || !hero.Data.TryGetValue(key,out var value) || value<=0 ||
                value%step!=0 || value/step>int.MaxValue) return 0;
            int n=(int)(value/step);
            if (count!=0 && count!=n) return 0;
            count=n;
        }
        foreach (var (stat,gain) in gains)
            if (gain<0 || (hero.Stats?.GetValueOrDefault(stat)??0)<gain*count) return 0;
        foreach (var (stat,gain) in gains)
            if (gain>0) hero.Stats[stat]-=gain*count;
        foreach (var key in tracking.Keys) hero.Data.Remove(key);
        return count;
    }

    internal static Setup Create(MatchArchive.Run run,MatchArchive.Fight fight,
        Func<MatchArchive.Hero,(int Choice,bool Fallback)> choose)
    {
        var history=new HistoryBattle {
            Stage=fight.Stage,Seed=fight.Seed,Difficulty=run.Difficulty,
            Enemies=fight.Enemies,EnemyCells=fight.EnemyCells,Global=fight.Global,Quests=fight.Quests
        };
        history.ReadRewind(run,fight);
        int group=MatchArchive.TrialGroup(fight.Stage);
        int rule=fight.Encounter?.Rule??0;
        if (group!=0 && (rule<group || rule>=group+3)) rule=0;
        if (group==0 && (fight.Trial || !MatchArchive.IsChallenge(rule))) rule=0;
        var setup=new Setup {
            History=history,Stage=fight.Stage,Rule=rule,Shards=fight.Balance,Relics=new(fight.Relics),
            Counters=new[]{Math.Max(0,fight.Rush),Math.Max(0,fight.Stall),Math.Max(0,fight.Shards),
                (int)(fight.Global?.GetValueOrDefault("globalRerolls")??0)}
        };
        RecordedEffect Source(bool relic,string id,Dictionary<string,decimal> data) => new() {
            Data=data==null ? null : new(data),
            Quest=id==null ? null : fight.Quests?.FirstOrDefault(q=>q.Relic==relic && q.Item==id)
        };
        for (int i=0;i<fight.Relics.Length;i++)
            history.Relics.Add(Source(true,fight.RelicIds?.ElementAtOrDefault(i),fight.RelicData?.ElementAtOrDefault(i)));
        void Add(MatchArchive.Hero h,int reserve)
        {
            var plan=new UnitPlan {
                Recorded=h.Copy(),Id=h.Id,Reserve=reserve,Equipment=h.Items.ToArray(),
                EquipmentTriggers=new int[h.Items.Length],EquippedEffects=new RecordedEffect[h.Items.Length]
            };
            if (h.Data!=null) plan.Recorded.Data=new(h.Data);
            if (h.Stats!=null) plan.Recorded.Stats=new(h.Stats);
            if (reserve<0 && plan.Recorded.StartingHealth==0 && fight.StartingHealthPercent>0)
                plan.Recorded.StartingHealth=fight.StartingHealthPercent/100m;
            if (h.Rank>=2)
            {
                var pick=choose(h);
                plan.B=pick.Choice;
                if (pick.Fallback) history.Fallbacks++;
            }
            if (h.Rank>=3) plan.A=h.Modifiers.ElementAtOrDefault(0);
            if (h.Rank>=4) plan.S=h.Modifiers.ElementAtOrDefault(1);
            if (reserve<0 && run.RecordingId!=null) { plan.X=h.CellX; plan.Y=h.CellY; }
            for (int i=0;i<h.Items.Length;i++)
                if (h.Items[i]>0) plan.EquippedEffects[i]=Source(false,h.ItemIds?.ElementAtOrDefault(i),h.ItemData?.ElementAtOrDefault(i));
            setup.Heroes.Add(plan);
        }
        foreach (var hero in fight.Party) Add(hero,-1);
        for (int i=0;i<fight.Reserve.Length;i++)
        {
            var h=fight.Reserve[i];
            Add(h,h.ReserveSlot>=0 ? h.ReserveSlot : i);
        }
        return setup;
    }

    // Early mod recordings have no log fingerprint. Require both the seed and
    // the campaign hero's instance ID before accepting events for those fights.
    private static bool MatchesFight(string json,ulong hash,MatchArchive.Fight fight)
    {
        if(fight.Fingerprint!=0) return fight.Fingerprint==hash;
        return Guid.TryParse(fight.Party.FirstOrDefault()?.Entity,out var id) &&
            json.Contains("\"Seed\":"+fight.Seed.ToString(CultureInfo.InvariantCulture)+",",StringComparison.Ordinal) &&
            json.Contains(id.ToString("D"),StringComparison.OrdinalIgnoreCase);
    }

    // Recover rewind events while looking up an older snapshot. Never apply
    // an event from after the selected battle or from an unrelated run.
    internal static void RecoverLegacy(Setup setup,string logs,DateTime date,long duration,
        ulong fingerprint,CancellationToken cancel,MatchArchive.Run run=null,int selected=-1)
    {
        bool recoverRewind=run!=null && selected>=0 && selected<run.Fights.Count &&
            !run.Fights[selected].RewindActive.HasValue;
        if ((!recoverRewind && fingerprint==0) || date==default || !Directory.Exists(logs)) return;
        var end=date.AddTicks(Math.Max(0,duration)).Date;
        // Log rotation renames earlier sessions. Follow the first timestamp
        // so a recharge can be saved before quitting and replayed after resume.
        string[] files;
        try { files=Directory.GetFiles(logs,"*-game*.log"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        var previous=date.Date.AddDays(-1);
        var sessions=new List<(long Start,string Path)>();
        foreach (var file in files)
        {
            cancel.ThrowIfCancellationRequested();
            string name=Path.GetFileName(file);
            if (name.Length<10 || !DateTime.TryParseExact(name[..10],"yyyy-MM-dd",CultureInfo.InvariantCulture,
                DateTimeStyles.None,out var day) || day<previous || day>end) continue;
            try
            {
                using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var reader=new StreamReader(stream);
                long first=MatchArchive.Timestamp(reader.ReadLine()??"");
                sessions.Add((first==0 ? day.Ticks : first,file));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var changes=new Dictionary<int,bool>();
        int previousFight=-1;
        foreach (var (_,file) in sessions.OrderBy(s=>s.Start))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,
                    FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.SequentialScan);
                using var reader=new StreamReader(stream);
                while (reader.ReadLine() is string line)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(previousFight>=0)
                    {
                        if(line.Contains("[RestoreShardStabilizer:") && line.Contains("Restoring stabilizer."))
                            changes[previousFight]=true;
                        else if(line.Contains("[DecrementLife:") && line.Contains("Stabilizer",StringComparison.OrdinalIgnoreCase))
                            changes[previousFight]=false;
                    }
                    if (!line.Contains("Starting battle with config:",StringComparison.Ordinal)) continue;
                    int start=line.IndexOf('{');
                    if (start<0) continue;
                    ulong hash=fingerprint!=0 ? MatchArchive.BattleFingerprint(line.AsSpan(start)) : 0;
                    if(recoverRewind)
                    {
                        int found=-1;
                        for(int i=0;i<=selected;i++)
                            if(MatchesFight(line,hash,run.Fights[i])) {found=i;break;}
                        if(previousFight>=0 && found!=previousFight+1) changes.Remove(previousFight);
                        previousFight=found;
                        if(found!=selected) continue;
                        setup.History.ReadRewind(run,run.Fights[selected],changes);
                        // Direct recordings already have their original placement and balance.
                        if(run.RecordingId!=null) return;
                    }
                    if(fingerprint==0 || hash!=fingerprint) continue;
                    using var doc=JsonDocument.Parse(line.AsMemory(start));
                    var config=doc.RootElement;
                    if (config.TryGetProperty("CurrentPlayerShards",out var balance) && int.TryParse(balance.ToString(),out int amount))
                        setup.Shards=amount;
                    if (!config.TryGetProperty("CellSize",out var cell) || !double.TryParse(cell.ToString(),
                        NumberStyles.Float,CultureInfo.InvariantCulture,out double size) || !(size>0)) return;
                    if (!config.TryGetProperty("HeroDtos",out var team) || team.ValueKind!=JsonValueKind.Array) return;
                    foreach (var unit in team.EnumerateArray())
                    {
                        if (unit.ValueKind!=JsonValueKind.Object || !unit.TryGetProperty("Position",out var position) ||
                            !unit.TryGetProperty("EntityId",out var entity) || !Guid.TryParse(entity.ToString(),out var id)) continue;
                        var hero=setup.Heroes.Find(h=>h.Reserve<0 && h.Recorded.Entity==id.ToString("N"));
                        if (hero==null) continue;
                        if (unit.TryGetProperty("CombatStartMaxHealthModifier",out var hp) &&
                            decimal.TryParse(hp.ToString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var health))
                            hero.Recorded.StartingHealth=health;
                        if (unit.TryGetProperty("DamageLevel",out var level) && int.TryParse(level.ToString(),out int damage))
                            hero.Recorded.DamageLevel=damage;
                        var coords=position.ToString().Split(',');
                        if (coords.Length!=3 || !double.TryParse(coords[0],NumberStyles.Float,CultureInfo.InvariantCulture,out double x)
                            || !double.TryParse(coords[2],NumberStyles.Float,CultureInfo.InvariantCulture,out double z)) continue;
                        int row=(int)Math.Round(z/(size*1.5));
                        int col=(int)Math.Round(x/(size*Math.Sqrt(3))-.5*(row&1));
                        hero.X=col; hero.Y=row;
                    }
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
    }
}
