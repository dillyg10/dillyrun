using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Scopes.Battle.Characters;
using Il2CppEmber.Scopes.Battle.UI;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Simulation.UnityRuntime.Entities;
using Il2CppEmber.Simulation.UnityRuntime.Entities.View;
using Il2CppEmber.Utilities;
using Il2Cppgg.leyline.balancing.Data;
using Il2CppPhoton.Deterministic;
using UnityEngine;
using Object=UnityEngine.Object;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    // Placement uses the live tile map for combat setup. The private encounter
    // array is also kept current for consumers that read the stage directly.
    private void ApplyEnemyDrop(EnemyPlan piece,List<EnemyPlan> next)
    {
        if(!editing || reloading || !formationReady || board==null) return;
        int index=formation.IndexOf(piece);
        bool adding=index<0, removing=next.Count<formation.Count;
        var destination=removing?null:next[adding?next.Count-1:index];
        var data=board.Data;
        var sourceTile=adding?null:data.GetTileInfo(new Vector2Int(piece.X,piece.Y));
        var targetTile=removing?null:data.GetTileInfo(new Vector2Int(destination.X,destination.Y));
        if((sourceTile!=null && sourceTile.IsFreeForPlacement) || (targetTile!=null && targetTile.IsOccupied))
        {
            Notice("The board has changed. Try again.");
            return;
        }

        var updater=field._charViewPreSpawner.Cast<EntityUpdater>();
        var hud=Object.FindObjectOfType<BattleUIController>();
        var placements=Placements(next);
        var original=sandboxStage.EnemyPlacements;
        var saved=setup.Enemies;
        var id=adding?new EnemyId(board._guidFactory.NewGuid()):
            enemyBindings.Single(pair=>pair.Value==piece).Key;
        var entity=id.ToEntityId();
        var enemy=adding?null:registry.Data.Enemies[id];
        var view=adding?null:field._enemyViewControllers[id];
        if(!adding && (!view || !updater._preSpawnedEntityViews.ContainsKey(entity)))
            throw new InvalidOperationException("This enemy is no longer in placement.");
        if(adding && registry.Data.Enemies.ContainsKey(id))
            throw new InvalidOperationException("Could not assign a new enemy ID.");

        try
        {
            if(adding)
            {
                var entry=(EnemyEntry)catalog.Enemies[destination.Id].Entry;
                registry.CreateEnemy(id,new BalancingRef<IEnemyEntry>(entry.Id));
                enemy=registry.Data.Enemies[id];
                ApplyEnemyBonuses(enemy,destination);
            }

            if(sourceTile!=null) sourceTile.EnemyId=new Il2CppSystem.Nullable<EnemyId>();
            if(targetTile!=null) targetTile.EnemyId=new Il2CppSystem.Nullable<EnemyId>(id);
            if((sourceTile!=null && sourceTile.IsOccupied) || (targetTile!=null && !targetTile.IsOccupied))
                throw new InvalidOperationException("Enemy tile update failed.");
            SetEnemyNeighbors(formation,next);
            sandboxStage._EnemyPlacements_k__BackingField=placements;

            if(adding)
            {
                board._effectsService.AddEnemyPassives(id);
                // The prespawn notification creates the native HUD bar, just
                // like BoardController.InitializeCharacters on entry.
                var spawned=updater.PreSpawnEntityView(entity,1,enemy.CharacterEntry,
                    CellWorld(destination.X,destination.Y),Quaternion.Euler(0,180,0));
                view=spawned.Cast<CharacterViewController>();
                view.EnemyId=new Il2CppSystem.Nullable<EnemyId>(id);
                field._enemyViewControllers.Add(id,view);
                if(hud && !hud._healthBars.ContainsKey(entity)) hud.CreatePreSpawnedCharacterHealthBar(view);
            }
            if(removing)
            {
                registry.Data.Enemies.Remove(id);
                field._enemyViewControllers.Remove(id);
                updater._preSpawnedEntityViews.Remove(entity);
                enemyBindings.Remove(id);
            }
            else
            {
                PlaceEnemyModel(id,view,destination);
                enemyBindings[id]=destination;
            }

            setup.Enemies=next;
            SaveLayout();
        }
        catch
        {
            // Keep the old model alive until the save succeeds. Restore the
            // exact instance and its stats if a write or native update fails.
            setup.Enemies=saved;
            sandboxStage._EnemyPlacements_k__BackingField=original;
            if(targetTile!=null) targetTile.EnemyId=new Il2CppSystem.Nullable<EnemyId>();
            if(sourceTile!=null) sourceTile.EnemyId=new Il2CppSystem.Nullable<EnemyId>(id);
            SetEnemyNeighbors(next,formation);
            if(adding)
            {
                RemoveEnemyPassives(id);
                enemyBindings.Remove(id);
                registry.Data.Enemies.Remove(id);
                field._enemyViewControllers.Remove(id);
                if(updater._preSpawnedEntityViews.TryGetValue(entity,out var spawned))
                {
                    updater._preSpawnedEntityViews.Remove(entity);
                    ReleaseEnemy(id,spawned,hud);
                }
            }
            else
            {
                if(removing)
                {
                    registry.Data.Enemies[id]=enemy;
                    field._enemyViewControllers[id]=view;
                    updater._preSpawnedEntityViews[entity]=view;
                }
                enemyBindings[id]=piece;
                PlaceEnemyModel(id,view,piece);
            }
            throw;
        }

        formation=next;
        if(removing)
        {
            RemoveEnemyPassives(id);
            ReleaseEnemy(id,view,hud);
        }
        flow._effectsService.RefreshConstantEffects();
    }

    private void RemoveEnemyPassives(EnemyId id)
    {
        var effects=board._effectsService;
        if(!effects.Data.EffectsByEnemy.ContainsKey(id)) return;
        effects.RemoveEnemyEffects(id);
        effects.Data.EffectsByEnemy.Remove(id);
    }

    private void PlaceEnemyModel(EnemyId id,CharacterViewController view,EnemyPlan plan)
    {
        var pos=CellWorld(plan.X,plan.Y);
        view.transform.position=pos;
        view._cellPosition=new Vector2Int(plan.X,plan.Y);
        registry.UpdateEnemyWorldPreviewPosition(id,new FPVector3(
            FP.FromFloat_UNSAFE(pos.x),FP.FromFloat_UNSAFE(pos.y),FP.FromFloat_UNSAFE(pos.z)));
    }

    private void SetEnemyNeighbors(List<EnemyPlan> before,List<EnemyPlan> after)
    {
        // BoardService marks six neighbors per enemy. A shared neighbor
        // stays marked when only one of its adjacent enemies moves away.
        static HashSet<Vector2Int> Neighbors(List<EnemyPlan> plans)
        {
            var cells=new HashSet<Vector2Int>();
            foreach(var plan in plans)
                for(int i=0;i<6;i++) cells.Add(HexUtils.GetCellNeighbor(new Vector2Int(plan.X,plan.Y),i));
            return cells;
        }
        var old=Neighbors(before);
        var current=Neighbors(after);
        var data=board.Data;
        foreach(var pos in old)
            if(!current.Contains(pos)) data.GetTileInfo(pos).IsEnemyAdjacent=false;
        foreach(var pos in current)
            if(!old.Contains(pos)) data.GetTileInfo(pos).IsEnemyAdjacent=true;
    }

    private void ReleaseEnemy(EnemyId id,EntityViewController view,BattleUIController hud)
    {
        var entity=id.ToEntityId();
        if(shownEnemy is {} shown && id.Equals(shown))
        {
            if(EnemyCardVisible() && sidebar) sidebar.HideInspectionCards();
            shownEnemy=pressedEnemy=null;
            shownEnemyCard=null;
        }
        if(hud && hud._healthBars.TryGetValue(entity,out var bar))
        {
            hud._healthBars.Remove(entity);
            if(bar){ bar.gameObject.SetActive(false); Object.Destroy(bar.gameObject); }
        }
        if(view)
        {
            var character=view.TryCast<CharacterViewController>();
            if(character) character.EnemyId=new Il2CppSystem.Nullable<EnemyId>();
            view.Release();
        }
    }
}
