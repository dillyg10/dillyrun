using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using UnityEngine;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private readonly Dictionary<int,Sprite> enemyPictures=new();
        private readonly Dictionary<int,Sprite> enemyCards=new();
        private int renderedFrame=-1;
        private bool enemyWarning;

        // In the demo every enemy's SmallPortraitSprite references Enemy_round.
        // Prefer dedicated sprites in builds that provide them. Otherwise render
        // only the enemy's meshes and materials, never spawn a battle actor.
        private Sprite EnemyPicture(GameObject prefab,out bool ready)
        {
            ready=true;
            int id=prefab.GetInstanceID();
            if (enemyPictures.TryGetValue(id,out var icon)) return icon;
            if (renderedFrame==Time.frameCount) { ready=false; return null; }
            renderedFrame=Time.frameCount;
            try { icon=DrawEnemyPortrait(prefab); }
            catch (Exception ex)
            {
                if (!enemyWarning) mod.LoggerInstance.Warning($"History enemy portrait: {ex.Message}");
                enemyWarning=true;
            }
            return enemyPictures[id]=icon;
        }

        private Sprite EnemyCardArt(EnemyEntry enemy)
        {
            var config=enemy.VisualConfig;
            var art=config?.PortraitSprite;
            if (art && !art.name.StartsWith("EnemyCardBG",StringComparison.OrdinalIgnoreCase)) return art;
            var prefab=config?.Prefab;
            if (!prefab) return config?.SmallPortraitSprite;
            int key=prefab.GetInstanceID();
            if (enemyCards.TryGetValue(key,out var portrait) && portrait) return portrait;
            try { portrait=DrawEnemyPortrait(prefab,true); }
            catch (Exception ex)
            {
                if (!enemyWarning) mod.LoggerInstance.Warning($"History enemy card: {ex.Message}");
                enemyWarning=true;
            }
            if (portrait) return enemyCards[key]=portrait;
            return enemyPictures.TryGetValue(key,out var small) && small ? small : config.SmallPortraitSprite;
        }

        internal static Sprite DrawEnemyPortrait(GameObject prefab,bool card=false)
        {
            const int layer=30;
            int size=card ? 384 : 88, height=card ? 256 : size;
            var previous=RenderTexture.active;
            var root=new GameObject("DillyRun enemy portrait");
            root.hideFlags=HideFlags.HideAndDontSave;
            root.transform.position=new Vector3(0,-5000,0);
            RenderTexture target=null;
            Texture2D image=null;
            try
            {
                var bounds=new Bounds();
                bool any=false;
                foreach (var part in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (!part || !part.enabled || !part.sharedMesh || !part.gameObject.activeSelf) continue;
                    var piece=new GameObject("Portrait mesh");
                    piece.layer=layer;
                    piece.transform.SetParent(root.transform,false);
                    var t=part.transform;
                    piece.transform.localPosition=prefab.transform.InverseTransformPoint(t.position);
                    piece.transform.localRotation=Quaternion.Inverse(prefab.transform.rotation)*t.rotation;
                    var a=t.lossyScale;
                    var b=prefab.transform.lossyScale;
                    piece.transform.localScale=new Vector3(a.x/b.x,a.y/b.y,a.z/b.z);
                    piece.AddComponent<MeshFilter>().sharedMesh=part.sharedMesh;
                    var renderer=piece.AddComponent<MeshRenderer>();
                    renderer.sharedMaterials=part.sharedMaterials;
                    renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                    if (any) bounds.Encapsulate(renderer.bounds);
                    else { bounds=renderer.bounds; any=true; }
                }
                if (!any || bounds.size.y<.001f) return null;
                var cameraObj=new GameObject("Portrait camera");
                cameraObj.transform.SetParent(root.transform,false);
                var camera=cameraObj.AddComponent<Camera>();
                camera.enabled=false;
                camera.cullingMask=1<<layer;
                camera.clearFlags=CameraClearFlags.SolidColor;
                camera.backgroundColor=new Color(.075f,.10f,.11f,1);
                camera.orthographic=true;
                camera.aspect=size/(float)height;
                camera.allowHDR=false;
                camera.allowMSAA=false;
                camera.useOcclusionCulling=false;
                float reach=Mathf.Max(.25f,bounds.extents.magnitude);
                // Frame the head and upper body with room for hats and horns.
                var look=bounds.center+Vector3.up*(bounds.extents.y*(card?.12f:.29f));
                camera.transform.position=look+new Vector3(-.36f,.18f,1).normalized*reach*3f;
                camera.transform.LookAt(look);
                camera.orthographicSize=Mathf.Max(bounds.extents.y*(card?1f:.88f),bounds.extents.x*(card?.72f:.62f),.08f);
                camera.nearClipPlane=.01f;
                camera.farClipPlane=reach*6;
                target=RenderTexture.GetTemporary(size,height,24,RenderTextureFormat.ARGB32);
                camera.targetTexture=target;
                camera.Render();
                camera.targetTexture=null;
                RenderTexture.active=target;
                image=new Texture2D(size,height,TextureFormat.RGBA32,false);
                image.ReadPixels(new Rect(0,0,size,height),0,0,false);
                var pixels=image.GetPixels32(0);
                var bg=pixels[0];
                int nonBackground=0;
                int stride=card ? 4 : 1;
                for (int y=0;y<height;y+=stride)
                for (int x=0;x<size;x+=stride)
                {
                    float dx=x+.5f-size/2,dy=y+.5f-size/2;
                    float radius=dx*dx+dy*dy;
                    int pos=y*size+x;
                    if (!card && radius>43.5f*43.5f) pixels[pos]=new Color32(0,0,0,0);
                    else if (!card && radius>41.6f*41.6f) pixels[pos]=new Color32(193,181,153,255);
                    else
                    {
                        var p=pixels[pos];
                        if (Math.Abs(p.r-bg.r)+Math.Abs(p.g-bg.g)+Math.Abs(p.b-bg.b)>24) nonBackground++;
                    }
                }
                if (nonBackground<100) return null;
                if (!card) image.SetPixels32(pixels,0);
                image.wrapMode=TextureWrapMode.Clamp;
                image.Apply(false,true);
                var sprite=Sprite.Create(image,new Rect(0,0,size,height),new Vector2(.5f,.5f));
                if (sprite) image=null; // The sprite owns this texture until the history window is discarded.
                return sprite;
            }
            finally
            {
                RenderTexture.active=previous;
                root.SetActive(false);
                Object.Destroy(root);
                if (target) RenderTexture.ReleaseTemporary(target);
                if (image) Object.Destroy(image);
            }
        }

        internal void ReleasePictures()
        {
            foreach (var image in statsEnemies.Values)
                if (image) { Object.Destroy(image.texture); Object.Destroy(image); }
            statsEnemies.Clear();
            foreach (var icon in enemyPictures.Values)
                if (icon) { Object.Destroy(icon.texture); Object.Destroy(icon); }
            enemyPictures.Clear();
            foreach (var image in enemyCards.Values)
                if (image) { Object.Destroy(image.texture); Object.Destroy(image); }
            enemyCards.Clear();
        }
    }
}
