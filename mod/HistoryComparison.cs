using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing.SimulationBridge;
using Il2CppEmber.Simulation.Core.Config;
using Il2CppEmber.Simulation.Core.Dto;
using Il2CppEmber.Simulation.Core.State;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    // Compare at the simulation's damage callback. Render updates can cover
    // different numbers of ticks. This is read-only and never reconciles hits.
    private readonly record struct HistoryHitSample(long Time,string Source,string Target,
        int Kind,int Key,int Amount,bool Crit,ulong? Rng)
    {
        internal string Describe()=>
            $"{Time/65536d:F3}s {Source} -> {Target}, {Kind}/{Key}, {Amount} damage, crit {Crit}, RNG {Rng:X}";
    }

    private sealed class HistoryComparison
    {
        internal int Stage,Seed;
        internal Dictionary<EntityId,string> Units=new();
        internal List<HistoryHitSample> Samples=new();
    }
    private HistoryComparison historyComparison,previousHistoryComparison;

    private void BeginHistoryComparison(BattleConfig config)
    {
        historyComparison=null;
        var replay=Playground.Editor.ReplayingHistory;
        if(replay==null || replay.Seed!=config.Seed) { previousHistoryComparison=null; return; }
        try
        {
            var trace=new HistoryComparison { Stage=replay.Stage,Seed=config.Seed };
            int heroes=0,enemies=0,matchedHeroes=0,matchedEnemies=0;
            void Check(Il2CppReferenceArray<CharacterDto> team,bool enemy)
            {
                if(team==null) return;
                foreach(var unit in team)
                {
                    if(unit==null) continue;
                    var id=Guid.Parse(unit.EntityId.Guid.ToString("N"));
                    if(enemy)
                    {
                        var p=unit.Position;
                        var (x,y)=Playground.HistoryBattle.BoardCell(p.X.AsDouble,p.Z.AsDouble,config.CellSize.AsDouble);
                        trace.Units[unit.EntityId]=$"enemy({x},{y})";
                        enemies++;
                        if(replay.HasEnemy(x,y,id)) matchedEnemies++;
                    }
                    else
                    {
                        trace.Units[unit.EntityId]=$"hero {unit.CharacterRef.Id.SequentialId}";
                        heroes++;
                        if(replay.HasHero(id)) matchedHeroes++;
                    }
                }
            }
            Check(config.HeroDtos,false);
            Check(config.ReserveHeroDtos,false);
            Check(config.EnemyDtos,true);
            LoggerInstance.Msg($"History seed {config.Seed}, original combatant IDs in simulation: heroes {matchedHeroes}/{heroes}, enemies on original tiles {matchedEnemies}/{enemies}.");
            historyComparison=trace;
        }
        catch(Exception ex) { LoggerInstance.Warning("Replay comparison unavailable. "+ex.Message); }
    }

    private void NoteHistoryHit(Frame frame)
    {
        try
        {
            var trace=historyComparison;
            if(trace.Samples.Count>=32768) return;
            var h=hits[^1];
            trace.Samples.Add(new(frame.TimeSinceStart.RawValue,trace.Units.GetValueOrDefault(h.Source,"effect"),
                trace.Units.GetValueOrDefault(h.Target,"other"),(int)h.Kind,h.SourceKey,h.Damage,h.Crit,
                originalRng==null ? null : originalRng._session.state));
        }
        catch(Exception ex) { historyComparison=null; LoggerInstance.Warning("Replay comparison stopped. "+ex.Message); }
    }

    private void EndHistoryComparison()
    {
        var current=historyComparison;
        historyComparison=null;
        var prior=previousHistoryComparison;
        previousHistoryComparison=current;
        current.Units.Clear();
        if(prior==null || prior.Seed!=current.Seed || prior.Stage!=current.Stage) return;
        var a=prior.Samples;
        var b=current.Samples;
        int i=0;
        while(i<a.Count && i<b.Count && a[i]==b[i]) i++;
        string At(List<HistoryHitSample> list)=>i<list.Count ? list[i].Describe() : "end";
        var change=i==a.Count && i==b.Count ? "No differences in captured hits." :
            $"Previous [{At(a)}], current [{At(b)}].";
        LoggerInstance.Msg($"History seed {current.Seed}, {result}, {i} matching hits with previous attempt. {change}");
    }
}
