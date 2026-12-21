using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace Dillyrun.Playground;

// These values follow the particular item or relic, even when two copies
// share a balancing ID. No live campaign objects are transferred.
internal sealed class RecordedEffect
{
    internal Dictionary<string,decimal> Data;
    internal MatchArchive.Quest Quest;
}

// Detached, editable copy of a single fight's opening state.
internal sealed class HistoryBattle
{
    internal int Stage,Seed,Difficulty;
    internal int? ActBossEffect { get; private set; }
    internal int[] Enemies,EnemyCells;
    private readonly Dictionary<(int X,int Y),(int Type,Guid Entity)> enemyInstances=new();
    private readonly HashSet<Guid> heroInstances=new();
    internal bool NeedsEnemyIds=>enemyInstances.Count==0;
    internal bool HasHero(Guid id)=>heroInstances.Contains(id);
    internal bool HasEnemy(int x,int y,Guid id)=>enemyInstances.TryGetValue((x,y),out var saved) && saved.Entity==id;

    // The simulation can use entity IDs to break targeting ties. IDs belong
    // to individual units, even when several copies have the same stats.
    private void ReadCombatants(MatchArchive.Fight fight)
    {
        foreach(var hero in fight.Party.Concat(fight.Reserve))
            if(Guid.TryParse(hero.Entity,out var id) && id!=Guid.Empty) heroInstances.Add(id);
        if(Enemies==null || EnemyCells?.Length!=Enemies.Length*2 ||
            fight.EnemyEntities?.Length!=Enemies.Length) return;
        var used=new HashSet<Guid>(heroInstances);
        for(int i=0;i<Enemies.Length;i++)
        {
            if(!Guid.TryParse(fight.EnemyEntities[i],out var id) || id==Guid.Empty || !used.Add(id) ||
                !enemyInstances.TryAdd((EnemyCells[i*2],EnemyCells[i*2+1]),(Enemies[i],id)))
            {
                enemyInstances.Clear();
                return;
            }
        }
    }

    // BoardService logs placements in stage order. Match by tile, since
    // the simulation can enumerate the same monsters in a different order.
    private static bool ReadEnemyPlacement(string line,out (int X,int Y,Guid Entity) placement)
    {
        placement=default;
        const string marker="Placed enemy ";
        int at=line.IndexOf(marker,StringComparison.Ordinal);
        if(at<0) return false;
        var text=line.AsSpan(at+marker.Length).TrimEnd();
        const string separator=" at (";
        int end=text.IndexOf(separator,StringComparison.Ordinal);
        if(end<0 || text[^1]!=')' || !Guid.TryParseExact(text[..end],"D",out var id)) return false;
        var tile=text[(end+separator.Length)..^1];
        int comma=tile.IndexOf(',');
        if(comma<=0 || !int.TryParse(tile[..comma],out int x) || !int.TryParse(tile[(comma+1)..],out int y)) return false;
        placement=(x,y,id);
        return true;
    }

    private void ReadEnemyLog(List<(int X,int Y,Guid Entity)> placed)
    {
        if(placed==null || (Enemies is {Length:>0} && placed.Count!=Enemies.Length)) return;
        var used=new HashSet<Guid>(heroInstances);
        foreach(var (x,y,id) in placed)
            if(id==Guid.Empty || !used.Add(id) || !enemyInstances.TryAdd((x,y),(0,id)))
            {
                enemyInstances.Clear();
                return;
            }
    }

    internal Guid[] EnemyIdsFor(int stage,List<EnemyPlan> formation)
    {
        if(stage!=Stage || NeedsEnemyIds || formation==null || formation.Count!=enemyInstances.Count) return null;
        if(Enemies is {Length:>0} && !Enemies.OrderBy(i=>i).SequenceEqual(formation.Select(p=>p.Id).OrderBy(i=>i)))
            return null;
        var ids=new Guid[formation.Count];
        for(int i=0;i<formation.Count;i++)
        {
            var unit=formation[i];
            if(!enemyInstances.TryGetValue((unit.X,unit.Y),out var saved) ||
                (saved.Type!=0 && saved.Type!=unit.Id)) return null;
            ids[i]=saved.Entity;
        }
        return ids.Distinct().Count()==ids.Length ? ids : null;
    }
    private int[] eventEffects;
    internal IEnumerable<int> CombatEventsFor(int stage) =>
        stage==Stage ? eventEffects??Array.Empty<int>() : Array.Empty<int>();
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

    // On SSS and Red Rift the boss affects every encounter leading up to
    // its own stage. Guildrun's battle JSON omits this separate relic slot.
    private static int BossEffectForStage(int stage) => stage switch
    {
        30601=>7000, 30602=>7001,                        // Demon, Hydra
        301301=>7002, 301302=>7004, 301303=>7003,      // Fire, Poison, Frost
        _=>0
    };

    private static int? ResolveBossEffect(MatchArchive.Run run,MatchArchive.Fight fight)
    {
        if(fight.ActBossEffect is 0 or (>=7000 and <=7004)) return fight.ActBossEffect;
        if(!run.ActBossRelic && !run.Rift && run.Difficulty is not (MatchArchive.RedRift or MatchArchive.SSS))
            return 0;
        // The first act boss is not marked IsBossFloor in the battle JSON.
        if(!fight.Trial && (fight.Boss || BossEffectForStage(fight.Stage)!=0)) return 0;
        foreach(var other in run.Fights)
        {
            if(other.Act!=fight.Act || other.Trial) continue;
            int effect=BossEffectForStage(other.Stage);
            if(effect!=0) return effect;
        }
        // Ended before reaching this boss. Look for the activation in the log.
        return null;
    }

    private static int? LoggedBossEffect(string line,int act)
    {
        const string marker="Act boss relic activated for stage (stage: Stage_";
        int at=line.IndexOf(marker,StringComparison.Ordinal);
        if(at<0) return null;
        var text=line.AsSpan(at+marker.Length);
        int comma=text.IndexOf(',');
        if(comma<0 || !int.TryParse(text[..comma],out int stage)) return null;
        int effect=BossEffectForStage(stage);
        if(effect==0 || act!=(effect<=7001 ? 1 : 2)) return null;
        return text[comma..].StartsWith($", relic: Relic_{effect})",StringComparison.Ordinal) ? effect : null;
    }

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
            ActBossEffect=ResolveBossEffect(run,fight),
            eventEffects=fight.CombatEventEffects?.Where(MatchArchive.IsCombatEventEffect).ToArray(),
            Enemies=fight.Enemies,EnemyCells=fight.EnemyCells,Global=fight.Global,Quests=fight.Quests
        };
        history.ReadCombatants(fight);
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
        ApplyPartyOrder(setup,fight.PartyOrder);
        for (int i=0;i<fight.Reserve.Length;i++)
        {
            var h=fight.Reserve[i];
            Add(h,h.ReserveSlot>=0 ? h.ReserveSlot : i);
        }
        return setup;
    }

    internal static bool NeedsPartyOrder(MatchArchive.Fight fight) =>
        fight.PartyOrder==null && fight.Party.Length>1 &&
        fight.Party.All(h=>Guid.TryParse(h.Entity,out _));

    private static void ApplyPartyOrder(Setup setup,int[] order)
    {
        if(order==null || order.Length!=setup.Heroes.Count(h=>h.Reserve<0) ||
            order.Any(i=>i<0 || i>=order.Length) || order.Distinct().Count()!=order.Length) return;
        // Move the entire plan, including its cell, equipment and per-copy quest data.
        var party=order.Select(i=>setup.Heroes[i]).ToArray();
        for(int i=0;i<party.Length;i++) setup.Heroes[i]=party[i];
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

    // Recover context while looking up an older snapshot. Never apply an
    // event from after the selected battle or from an unrelated run.
    internal static void RecoverLegacy(Setup setup,string logs,DateTime date,long duration,
        ulong fingerprint,CancellationToken cancel,MatchArchive.Run run=null,int selected=-1)
    {
        var target=run!=null && selected>=0 && selected<run.Fights.Count ? run.Fights[selected] : null;
        bool recoverRewind=target!=null && !target.RewindActive.HasValue;
        bool recoverOrder=target!=null && NeedsPartyOrder(target);
        bool recoverEnemies=target!=null && setup.History.NeedsEnemyIds;
        bool recoverBoss=target!=null && !setup.History.ActBossEffect.HasValue;
        if ((!recoverRewind && !recoverOrder && !recoverBoss && !recoverEnemies && fingerprint==0) || date==default || !Directory.Exists(logs)) return;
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
                List<string> roster=null;
                List<(int X,int Y,Guid Entity)> enemyTiles=null;
                int? loggedBoss=null;
                while (reader.ReadLine() is string line)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(recoverBoss)
                    {
                        if(line.Contains("[OnRunStarted:") || line.Contains("[DeleteRunData:") ||
                            line.Contains("Building GameRunScope...")) loggedBoss=null;
                        else if(line.Contains("[OnActStarted:") && line.Contains("[DifficultyService.cs]"))
                            loggedBoss=LoggedBossEffect(line,target.Act);
                    }
                    if((recoverOrder || recoverEnemies) && line.Contains("[BoardService.cs]",StringComparison.Ordinal))
                    {
                        // A placement block belongs only to the immediately following
                        // battle. Don't let prior attempts or other runs supply IDs.
                        const string added="Added new hero ";
                        if(line.Contains("Initializing board for stage ",StringComparison.Ordinal))
                        {
                            roster=line.AsSpan().TrimEnd().EndsWith("Stage_"+target.Stage,StringComparison.Ordinal)
                                ? new List<string>() : null;
                            enemyTiles=roster!=null && recoverEnemies ? new() : null;
                        }
                        else if(roster!=null)
                        {
                            if(enemyTiles!=null && ReadEnemyPlacement(line,out var placement)) enemyTiles.Add(placement);
                            int at=line.IndexOf(added,StringComparison.Ordinal);
                            if(at>=0 && line.Length>=at+added.Length+36 &&
                                Guid.TryParseExact(line.AsSpan(at+added.Length,36),"D",out var heroId))
                                roster.Add(heroId.ToString("N"));
                        }
                    }
                    if(previousFight>=0)
                    {
                        if(line.Contains("[RestoreShardStabilizer:") && line.Contains("Restoring stabilizer."))
                            changes[previousFight]=true;
                        else if(line.Contains("[DecrementLife:") && line.Contains("Stabilizer",StringComparison.OrdinalIgnoreCase))
                            changes[previousFight]=false;
                    }
                    if (!line.Contains("Starting battle with config:",StringComparison.Ordinal)) continue;
                    var placed=roster;
                    roster=null;
                    var enemies=enemyTiles;
                    enemyTiles=null;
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
                    }
                    else if(target!=null && !MatchesFight(line,hash,target)) continue;
                    if(recoverBoss) setup.History.ActBossEffect=loggedBoss;
                    if(recoverOrder && placed!=null) ApplyPartyOrder(setup,target.OrderFromRoster(placed));
                    if(recoverEnemies) setup.History.ReadEnemyLog(enemies);
                    // Direct recordings already have exact cells, health and balance.
                    if(run?.RecordingId!=null) return;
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
                        (hero.X,hero.Y)=BoardCell(x,z,size);
                    }
                    return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
    }

    internal static (int X,int Y) BoardCell(double x,double z,double size)
    {
        if(!(size>0)) return (-1,-1);
        int row=(int)Math.Round(z/(size*1.5));
        return ((int)Math.Round(x/(size*Math.Sqrt(3))-.5*(row&1)),row);
    }
}
