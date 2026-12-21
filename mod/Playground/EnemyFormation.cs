using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Balancing.Sheets;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Balancing.Sheets.Encounters;
using Il2CppEmber.Balancing.Sheets.Encounters.Stages;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Services;
using Il2CppEmber.Scopes.Battle.Board.Services;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private List<EnemyPlan> formation;
    private readonly Dictionary<EnemyId,EnemyPlan> enemyBindings=new();
    private bool formationReady;
    private StageEntry sandboxStage;
    private StageEntry Stage=>(StageEntry)catalog.Stages[setup.Stage].Entry;

    private EnemyPlan MakeEnemy(Option choice,Option target)
    {
        // A non-Endless species has no cycle row of its own. Use temporary
        // native stat calculations for the selected floor's original lineup.
        // These objects are never registered and do not consume combat IDs.
        EnemyData[] reference=null;
        double EndlessMedian(TargetStatType type)
        {
            reference??=Stage.EnemyPlacements.Select(spawn=>{
                var row=spawn.EnemyRef;
                return registry.Data.EnemyScalings.TryGetValue(row,out var scaling)
                    ? new EnemyData(default,row,scaling,field._runSessionDataReader.CurrentEndlessCycle.CurrentValue)
                    : new EnemyData(default,row);
            }).ToArray();
            var values=reference.Select(e=>CardStat(e._stats,type)?.IntValue??0)
                .Where(x=>x>0).OrderBy(x=>x).ToArray();
            return values.Length==0?0:((double)values[(values.Length-1)/2]+values[values.Length/2])/2;
        }
        return catalog.NewEnemy(choice,target,EndlessMedian);
    }

    private IEncounterEntry BuildEncounter(StageEntry original)
    {
        formationReady=false;
        if(setup.Enemies!=null && (!EnemyPlan.Valid(setup.Enemies,original.Width,original.Height) ||
            setup.Enemies.Any(p=>!catalog.Enemies.ContainsKey(p.Id))))
        {
            log("A saved enemy or tile is unavailable. Restoring the selected formation.");
            setup.Enemies=null;
        }
        if(setup.Enemies==null)
        {
            formation=original.EnemyPlacements.Select(p=>new EnemyPlan {
                Id=p.EnemyRef.Id.SequentialId, X=p.Position.x, Y=p.Position.y, Direction=(int)p.Direction
            }).ToList();
        }
        else formation=setup.Enemies;
        // BoardService.Init reads these placements to construct the actual
        // enemies, occupancy, adjacency flags and simulation position data.
        // Only replace the array on a private clone, never the balancing row.
        var copy=original.MemberwiseClone().Cast<StageEntry>();
        if(copy.Pointer==original.Pointer) throw new InvalidOperationException("Cannot copy sandbox encounter.");
        if(setup.Enemies!=null) copy._EnemyPlacements_k__BackingField=Placements(formation);
        sandboxStage=copy;
        return copy.Cast<IEncounterEntry>();
    }

    private Il2CppReferenceArray<EnemyPlacement> Placements(List<EnemyPlan> plans)
    {
        var entries=new Il2CppReferenceArray<EnemyPlacement>(plans.Count);
        for(int i=0;i<plans.Count;i++)
        {
            var plan=plans[i];
            var enemy=(EnemyEntry)catalog.Enemies[plan.Id].Entry;
            entries[i]=new EnemyPlacement(enemy.Id,new Vector2Int(plan.X,plan.Y),(HexDirection)plan.Direction);
        }
        return entries;
    }

    // BoardService allocates an ID before calling CreateEnemy, then uses it
    // again for tile occupancy. Supply the value there, never rename a unit
    // after registration. Only this board's synchronous spawn loop can opt in.
    [ThreadStatic] private static SpawnSequence spawning;
    private sealed class SpawnSequence
    {
        internal IntPtr Factory;
        internal Guid[] Ids;
        internal int Next;
        internal bool Pending;
    }

    private static void BeginEnemyIds(BoardService __instance,out SpawnSequence __state)
    {
        __state=spawning;
        spawning=null;
        var e=live;
        if(e?.setup.History==null || e.editing || e.finishing || e.reloading ||
            e.board?.Pointer!=__instance.Pointer || e.registry==null) return;
        try
        {
            if(__instance._gameRegistryService.Pointer!=e.registry.Pointer || e.registry.Data.Enemies.Count!=0) return;
            var ids=e.setup.History.EnemyIdsFor(e.setup.Stage,e.formation);
            if(ids!=null) spawning=new SpawnSequence { Factory=__instance._guidFactory.Pointer,Ids=ids };
        }
        catch(Exception ex) { e.log("Using fresh sandbox enemy IDs. "+ex.Message); }
    }

    private static void EndEnemyIds(SpawnSequence __state)=>spawning=__state;

    internal static bool TryEnemyId(IntPtr factory,ref Il2CppSystem.Guid result)
    {
        var s=spawning;
        if(s==null || s.Factory!=factory || s.Pending || s.Next>=s.Ids.Length) return false;
        result=new Il2CppSystem.Guid(s.Ids[s.Next].ToString("D"));
        s.Pending=true;
        return true;
    }

    private static void EnemyCreated(GameRegistryService __instance,EnemyId __0)
    {
        var e=live;
        if(e?.formation==null || e.registry?.Pointer!=__instance.Pointer || e.editing || e.finishing || e.reloading) return;
        try
        {
            if(!__instance.Data.Enemies.TryGetValue(__0,out var enemy)) return;
            e.BindEnemy(enemy);
            if(spawning is {} s)
            {
                // Do not advance on other GUID requests (e.g. nested effects).
                if(!s.Pending || enemy.EnemyRef.Id.SequentialId!=e.formation[s.Next].Id ||
                    __0.Guid.ToString("N")!=s.Ids[s.Next].ToString("N"))
                {
                    spawning=null;
                    e.log("Sandbox enemy creation order changed. Using native IDs for remaining enemies.");
                }
                else { s.Next++; s.Pending=false; }
            }
        }
        catch(Exception ex){ e.log("Could not initialize sandbox enemy. "+ex); }
    }

    private void BindEnemy(EnemyData enemy)
    {
        if(enemyBindings.ContainsKey(enemy.EnemyId)) return;
        // InitializeBoard creates enemies in placement order. Only match
        // unused occurrences of this variant, including identical duplicates.
        int id=enemy.EnemyRef.Id.SequentialId;
        var plan=formation.Find(p=>p.Id==id && !enemyBindings.ContainsValue(p));
        if(plan==null) return;
        enemyBindings.Add(enemy.EnemyId,plan);
        ApplyEnemyBonuses(enemy,plan);
    }

    private static void ApplyEnemyBonuses(EnemyData enemy,EnemyPlan plan)
    {
        if(plan.Scaling.Count==0 && plan.Bonuses.Count==0) return;
        foreach(var (key,delta) in plan.Scaling.Concat(plan.Bonuses))
        {
            var type=(TargetStatType)key;
            if(delta!=0 && CardStat(enemy._stats,type).HasValue)
                enemy.AddConstantStatBonus(type,WholeBonus(delta));
        }
        RefreshEnemyStats(enemy);
    }

    private static void RefreshEnemyStats(EnemyData enemy)
    {
        var stats=enemy._stats;
        stats.RecalculateConnectedStats();
        stats.Health=stats.MaxHealth.IntValue;
        enemy._stats=stats;
    }

    private void VerifyEnemies(StageEntry current)
    {
        foreach(var enemy in registry.Data.Enemies.Values) BindEnemy(enemy);
        formationReady=enemyBindings.Count==formation.Count && registry.Data.Enemies.Count==formation.Count;
        if(setup.Enemies!=null)
        {
            var positions=current?.EnemyPlacements;
            formationReady&=positions!=null && positions.Length==formation.Count &&
                positions.All(s=>formation.Exists(e=>e.X==s.Position.x && e.Y==s.Position.y &&
                    e.Id==s.EnemyRef.Id.SequentialId));
        }
        if(!formationReady)
        {
            log($"Enemy placement mismatch. Requested {formation.Count}, found {registry.Data.Enemies.Count}, bound {enemyBindings.Count}.");
            Notice("Enemy formation could not load. Restore it under Change Fight.");
        }
    }

}
