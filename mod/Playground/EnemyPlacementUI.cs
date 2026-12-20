using System;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Scopes.Battle.InputHandling;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.InputHandling;
using Il2CppEmber.Simulation.UnityRuntime.Entities;
using Il2CppEmber.Simulation.UnityRuntime.Entities.View;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private EnemyPlan enemyDrag;
    private EnemyId? pendingEnemy;
    private Vector2 enemyPress;
    private RectTransform dragLayer;
    private EntityViewController dragModel;
    private ICharacterViewController dragCharacter;
    private Vector3 dragStartPosition;
    private bool borrowedModel;
    private float liftStart, liftHeight;
    private HeroPickupAnimationConfig pickupConfig;
    private RawImage landing;
    private Texture2D enemyHex;

    private void OpenEnemies()
    {
        if(!formationReady){ Notice("Restore this formation under Change Fight first."); return; }
        var target=catalog.Stages[setup.Stage];
        Open("ADD ENEMY",catalog.EnemyOptions(target),3,
            choice=>StartEnemyDrag(MakeEnemy(choice,target)));
    }

    private void EnemyPicture(RectTransform tile,Option option)
    {
        var visual=((EnemyEntry)option.Entry).VisualConfig;
        if(option.Icon)
        {
            var image=Fill(tile,Color.white);
            image.sprite=option.Icon;
            image.preserveAspect=true;
        }
        else Surface(Box(tile,"Enemy symbol",7,10,tile.rect.width-14,(tile.rect.width-14)*13/17),enemyGlyph);
        var prefab=visual.Prefab;
        if(!prefab && visual.PrefabsPerRank is {} prefabs)
            foreach(var rank in prefabs) if(rank){ prefab=rank; break; }
        if(prefab) QueueEnemy(prefab,tile);
    }

    private Ray BoardRay()
    {
        // The game camera can be rendering into a texture. Use normalized
        // coordinates rather than assuming that texture matches Screen.width.
        var point=MousePoint;
        return field._gameRenderCamera.ViewportPointToRay(new Vector3(point.x/Screen.width,point.y/Screen.height,0));
    }

    private Vector3 CellWorld(int x,int y)=>field.PlacementGrid.GetCellCenterWorld(new Vector3Int(x,y,0));
    private Vector2 Project(Vector3 world)
    {
        var p=field._gameRenderCamera.WorldToViewportPoint(world);
        return new Vector2(root.rect.width*p.x,root.rect.height*(1-p.y));
    }

    private bool TryPressEnemy()
    {
        var mouse=Mouse.current;
        if(!formationReady || mouse==null || !field._gameRenderCamera || !field.PlacementGrid) return false;
        if(pendingEnemy is {} id)
        {
            if(!mouse.leftButton.isPressed || !Application.isFocused){ pendingEnemy=null; return false; }
            if((Cursor-enemyPress).sqrMagnitude>=64 && enemyBindings.TryGetValue(id,out var plan))
                StartEnemyDrag(plan,id);
            return true;
        }
        if(!mouse.leftButton.wasPressedThisFrame && !mouse.rightButton.wasPressedThisFrame) return false;
        if(!AllowBattleInput()) return false;
        var ray=BoardRay();
        float nearest=float.MaxValue, distance=float.MaxValue;
        EnemyId? picked=null,approximate=null;
        foreach(var (key,unit) in enemyBindings)
        {
            if(!field._enemyViewControllers.TryGetValue(key,out var view) || !view) continue;
            foreach(var collider in view.GetComponentsInChildren<Collider>())
                if(collider.enabled && collider.Raycast(ray,out var hit,10000f) && hit.distance<nearest)
                {
                    nearest=hit.distance;
                    picked=key;
                }
            // A few characters have no active hit collider in placement.
            var p=Project(CellWorld(unit.X,unit.Y));
            var d=Cursor-p;
            float score=d.x*d.x+(d.y+32)*(d.y+32)*.55f;
            if(score<42*42 && score<distance){ distance=score; approximate=key; }
        }
        if((picked??approximate) is not {} selected) return false;
        if(mouse.rightButton.wasPressedThisFrame)
        {
            if(sidebar) sidebar.ShowEnemyCard(selected);
            return true;
        }
        // Let a normal click inspect the enemy. Only take over after the
        // pointer moves far enough to distinguish a drag from a click.
        pendingEnemy=selected;
        enemyPress=Cursor;
        return true;
    }

    private void StartEnemyDrag(EnemyPlan piece,EnemyId? existing=null)
    {
        if(!formationReady || !field.PlacementGrid || !field._gameRenderCamera) return;
        if(!formation.Contains(piece) && formation.Count>=Stage.Width*(Stage.Height-Stage.Height/2))
        {
            Notice("Drag an enemy to Delete to make room.");
            return;
        }
        pendingEnemy=null;
        ClearEditHint();
        enemyDrag=piece;
        borrowedModel=!existing.HasValue;
        if(existing is {} id)
        {
            dragModel=field._enemyViewControllers[id];
            dragStartPosition=dragModel.transform.position;
        }
        else
        {
            // Borrow an unregistered, animated model from the same pool used
            // by PreSpawnEntityView. Cancelling must not allocate a combat ID.
            var visual=((EnemyEntry)catalog.Enemies[piece.Id].Entry).VisualConfig;
            var prefab=visual.GetPrefabForRank(1);
            if(!prefab) throw new InvalidOperationException("This enemy has no battle model.");
            dragModel=field._charViewPreSpawner.Cast<EntityUpdater>().GetView(
                prefab,CellWorld(0,Stage.Height/2),Quaternion.Euler(0,180,0),true);
        }
        if(!dragModel) throw new InvalidOperationException("The enemy model is unavailable.");
        dragCharacter=dragModel.Cast<ICharacterViewController>();
        if(!pickupConfig)
            foreach(var config in Resources.FindObjectsOfTypeAll<HeroPickupAnimationConfig>())
                if(config){ pickupConfig=config; break; }
        liftHeight=pickupConfig?pickupConfig.VerticalOffset:.35f;
        liftStart=Time.unscaledTime;
        dragLayer=Box(screen,"Enemy placement",0,0,root.rect.width,root.rect.height);
        Fill(dragLayer,Color.clear,true);
        if(!enemyHex)
        {
            var pixels=new Color32[128*96];
            for(int y=0;y<96;y++)
            for(int x=0;x<128;x++)
            {
                float dx=Math.Abs(x-63.5f)/64,dy=Math.Abs(y-47.5f)/48;
                float edge=Math.Max(dx,dy+dx*.5f);
                pixels[y*128+x]=new Color32(255,255,255,(byte)(edge>1?0:edge>.92f?255:65));
            }
            enemyHex=TextureOf(128,96,pixels);
        }
        var tile=Box(dragLayer,"Landing tile",0,0,120,75);
        tile.pivot=new Vector2(.5f,.5f);
        Surface(tile,enemyHex);
        landing=tile.GetComponent<RawImage>();
        delete.gameObject.SetActive(true);
        delete.SetAsLastSibling();
        if(field._placementTilemapRenderer) field.SetPlacementGrid(true);
        PositionDraggedEnemy(out _,out _);
    }

    private bool PositionDraggedEnemy(out int x,out int y)
    {
        x=y=-1;
        var ray=BoardRay();
        var origin=CellWorld(0,0);
        var plane=new Plane(origin,CellWorld(1,0),CellWorld(0,1));
        if(plane.Raycast(ray,out var distance))
        {
            var ground=ray.GetPoint(distance);
            float lift=Mathf.SmoothStep(0,liftHeight,(Time.unscaledTime-liftStart)/.12f);
            field.SetCharacterPosition(dragCharacter,ground,Vector3.up*lift);
            var cell=field.PlacementGrid.WorldToCell(ground);
            x=cell.x; y=cell.y;
        }
        bool discard=Over(delete);
        bool inside=!discard && EnemyPlan.InBounds(x,y,Stage.Width,Stage.Height);
        int col=x,row=y;
        bool valid=inside && !formation.Exists(e=>e!=enemyDrag && e.X==col && e.Y==row);
        landing.gameObject.SetActive(inside);
        if(inside)
        {
            var center=Project(CellWorld(x,y));
            var right=Project(CellWorld(x+1,y));
            var back=Project(CellWorld(x,y+2));
            landing.rectTransform.anchoredPosition=new Vector2(center.x,-center.y);
            landing.rectTransform.sizeDelta=new Vector2((right-center).magnitude,Math.Abs(back.y-center.y)*.67f);
            landing.color=valid?Mint:new Color(1,.22f,.14f);
        }
        delete.GetComponent<Image>().color=discard ? new Color(.78f,.14f,.10f) : new Color(.40f,.085f,.08f);
        return valid;
    }

    private void TickEnemyDrag()
    {
        var mouse=Mouse.current;
        if(mouse==null || !Application.isFocused || mouse.rightButton.wasPressedThisFrame ||
           Keyboard.current?.escapeKey.wasPressedThisFrame==true){ CancelEnemyDrag(); return; }
        bool valid=PositionDraggedEnemy(out int x,out int y);
        if(!mouse.leftButton.wasReleasedThisFrame) return;
        bool discard=Over(delete);
        if(!valid && !discard && !formation.Contains(enemyDrag)) return;
        var piece=enemyDrag;
        var next=EnemyPlan.Drop(formation,piece,x,y,Stage.Width,Stage.Height,discard);
        CancelEnemyDrag();
        // Commit before the next render, so a moved model never flashes
        // back to its starting tile and a new model appears in the same frame.
        if(next!=null) ApplyEnemyDrop(piece,next);
    }

    private void CancelEnemyDrag()
    {
        pendingEnemy=null;
        if(enemyDrag==null) return;
        enemyDrag=null;
        Remove(dragLayer);
        dragLayer=null;
        landing=null;
        if(delete) delete.gameObject.SetActive(false);
        if(field && field._placementTilemapRenderer) field.SetPlacementGrid(false);
        var model=dragModel;
        dragModel=null;
        dragCharacter=null;
        if(!model) return;
        if(borrowedModel) model.Release();
        else model.transform.position=dragStartPosition;
    }
}
