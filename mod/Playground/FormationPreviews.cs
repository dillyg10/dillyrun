using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing.Sheets.Encounters.Stages;
using Il2CppEmber.Simulation.UnityRuntime.Entities.View;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    // Full-body images are shared between formations and difficulty variants.
    // Only visible formations enqueue work. No preview ever joins the registry.
    private readonly Dictionary<int,Texture2D> pictures=new();
    private readonly Queue<(GameObject Model,RectTransform Target)> pending=new();
    private Texture2D terrain, footprint;
    private readonly Dictionary<string,Texture2D> arenas=new();
    private bool warnedRender;

    private static void Surface(RectTransform rect,Texture texture)
    {
        var image=rect.gameObject.AddComponent<RawImage>();
        image.raycastTarget=false;
        image.texture=texture;
    }

    private static Vector2 TileCenter(int x,int y)
    {
        int row=y-4;
        float step=71f-1.7f*row;
        return new Vector2(282.5f+(x-3+((row&1)==0?-.25f:.25f))*step,160-32*row);
    }

    private static Texture2D TextureOf(int width,int height,Color32[] pixels)
    {
        var tex=new Texture2D(width,height,TextureFormat.RGBA32,false);
        tex.hideFlags=HideFlags.HideAndDontSave;
        tex.SetPixels32(pixels,0);
        tex.wrapMode=TextureWrapMode.Clamp;
        tex.Apply(false,true);
        return tex;
    }

    private void CaptureArena(string preview=null)
    {
        var stage=(StageEntry)catalog.Stages[setup.Stage].Entry;
        string key=preview??stage.EnvironmentSceneName??"";
        if(arenas.TryGetValue(key,out var cached) && cached) return;
        var source=field._gameRenderCamera ? field._gameRenderCamera : Camera.main;
        if(!source) return;
        var hidden=new List<Renderer>();
        var previous=RenderTexture.active;
        var lights=new List<Light>();
        var activeScene=SceneManager.GetActiveScene();
        RenderTexture target=null;
        Texture2D image=null;
        var go=new GameObject("Sandbox arena thumbnail");
        go.hideFlags=HideFlags.HideAndDontSave;
        try
        {
            var camera=go.AddComponent<Camera>();
            camera.CopyFrom(source);
            camera.enabled=false;
            camera.transform.SetPositionAndRotation(source.transform.position,source.transform.rotation);
            camera.cullingMask&=~(1<<5); // UI
            camera.rect=new Rect(0,0,1,1);
            camera.allowHDR=false;
            camera.allowMSAA=false;
            if(preview!=null)
            {
                // Only the requested environment should contribute to this render.
                SceneManager.SetActiveScene(SceneManager.GetSceneByName(preview));
                foreach(var light in Object.FindObjectsOfType<Light>())
                    if(light && light.enabled && light.gameObject.scene.name!=preview &&
                        light.gameObject.scene.name.StartsWith("Environment_"))
                    {
                        lights.Add(light);
                        light.enabled=false;
                    }
                foreach(var r in Object.FindObjectsOfType<Renderer>())
                    if(r && r.gameObject.scene.name!=preview && !r.forceRenderingOff)
                    {
                        hidden.Add(r);
                        r.forceRenderingOff=true;
                    }
            }
            else
                foreach(var actor in Object.FindObjectsOfType<EntityView>())
                    foreach(var renderer in actor.GetComponentsInChildren<Renderer>())
                    {
                        if(!renderer || renderer.forceRenderingOff) continue;
                        hidden.Add(renderer);
                        renderer.forceRenderingOff=true;
                    }
            target=RenderTexture.GetTemporary(960,540,24,RenderTextureFormat.ARGB32);
            camera.targetTexture=target;
            camera.aspect=960f/540;
            camera.Render();
            camera.targetTexture=null;
            RenderTexture.active=target;
            image=new Texture2D(565,184,TextureFormat.RGB24,false);
            image.ReadPixels(new Rect(198,219,565,184),0,0,false);
            image.hideFlags=HideFlags.HideAndDontSave;
            image.wrapMode=TextureWrapMode.Clamp;
            image.Apply(false,true);
            arenas[key]=image;
            image=null;
        }
        catch(Exception ex) { log("Sandbox arena preview unavailable. "+ex.Message); }
        finally
        {
            if(preview!=null && activeScene.IsValid() && activeScene.isLoaded) SceneManager.SetActiveScene(activeScene);
            foreach(var light in lights) if(light) light.enabled=true;
            foreach(var r in hidden) if(r) r.forceRenderingOff=false;
            RenderTexture.active=previous;
            if(target) RenderTexture.ReleaseTemporary(target);
            if(image) Object.Destroy(image);
            Object.Destroy(go);
        }
    }

    private void DrawTiles(RectTransform area,StageEntry stage)
    {
        if(!terrain)
        {
            const int w=565,h=184;
            var pixels=new Color32[w*h];
            for(int y=0;y<h;y++)
            for(int x=0;x<w;x++)
            {
                float dx=(x-282f)/283,dy=(y-95f)/130;
                float fade=Math.Max(0,1-dx*dx-dy*dy);
                pixels[y*w+x]=new Color32((byte)(17+14*fade),(byte)(27+32*fade),(byte)(29+24*fade),255);
            }
            for(int row=7;row>=4;row--)
            for(int col=0;col<7;col++)
            {
                var c=TileCenter(col,row);
                float half=(71-1.7f*(row-4))*.49f;
                for(int y=(int)c.y-22;y<=(int)c.y+22;y++)
                for(int x=(int)c.x-36;x<=(int)c.x+36;x++)
                {
                    if(x<0 || y<0 || x>=w || y>=h) continue;
                    float dx=Math.Abs(x-c.x)/half,dy=Math.Abs(y-c.y)/21;
                    float edge=Math.Max(dx,dy+.5f*dx);
                    if(edge>1) continue;
                    int idx=x+(h-1-y)*w;
                    var p=pixels[idx];
                    float rim=Math.Clamp((edge-.945f)*18,0,1);
                    pixels[idx]=new Color32((byte)(p.r+6+33*rim),(byte)(p.g+6+28*rim),(byte)(p.b+4+19*rim),255);
                }
            }
            terrain=TextureOf(w,h,pixels);
            var shadow=new Color32[64*16];
            for(int i=0;i<shadow.Length;i++)
            {
                float x=(i%64-31.5f)/32,y=(i/64-7.5f)/8;
                shadow[i]=new Color32(0,0,0,(byte)(Math.Max(0,1-x*x-y*y)*155));
            }
            footprint=TextureOf(64,16,shadow);
        }
        var key=stage.EnvironmentSceneName??"";
        var arena=Box(area,"Arena",0,0,565,184);
        Surface(arena,null);
        var overlay=Box(area,"Tiles",0,0,565,184);
        Surface(overlay,terrain);
        var view=new ArenaCard(key,arena.GetComponent<RawImage>(),overlay.GetComponent<RawImage>());
        arenaCards.Add(view);
        PaintArena(view);
    }

    private void QueueEnemy(GameObject model,RectTransform tile)
    {
        int key=model.GetInstanceID();
        if(pictures.TryGetValue(key,out var art) && art) SetPreview(tile,art);
        else
        {
            pictures.Remove(key);
            pending.Enqueue((model,tile));
        }
    }

    private static void SetPreview(RectTransform tile,Texture2D art)
    {
        if(!tile || !art) return;
        var fallback=tile.GetComponent<Image>();
        if(fallback) fallback.enabled=false;
        for(int i=0;i<tile.childCount;i++) tile.GetChild(i).gameObject.SetActive(false);
        float scale=Math.Min(tile.rect.width/art.width,tile.rect.height/art.height);
        float width=art.width*scale,height=art.height*scale;
        Surface(Box(tile,"Model",(tile.rect.width-width)/2,tile.rect.height-height,width,height),art);
    }

    private void RenderNextEnemy()
    {
        bool rendered=false;
        while(pending.Count>0)
        {
            var (model,target)=pending.Peek();
            if(!target || !model){pending.Dequeue();continue;}
            int key=model.GetInstanceID();
            if(!pictures.TryGetValue(key,out var art))
            {
                if(rendered) return;
                rendered=true;
                try { art=RenderModel(model); }
                catch(Exception ex)
                {
                    if(!warnedRender) log("Enemy preview unavailable. "+ex);
                    warnedRender=true;
                }
                pictures[key]=art;
            }
            pending.Dequeue();
            SetPreview(target,art);
        }
    }

    internal static Texture2D RenderModel(GameObject prefab,int size=160)
    {
        const int layer=30;
        var previous=RenderTexture.active;
        var studio=new GameObject("Sandbox formation preview");
        studio.hideFlags=HideFlags.HideAndDontSave;
        studio.SetActive(false);
        studio.transform.position=new Vector3(0,-5000,0);
        RenderTexture rt=null;
        Texture2D result=null;
        try
        {
            var model=Object.Instantiate(prefab,studio.transform,false);
            model.transform.localPosition=Vector3.zero;
            model.transform.localRotation=Quaternion.Euler(0,166,0);
            foreach(var child in model.GetComponentsInChildren<Transform>(true)) child.gameObject.layer=layer;
            foreach(var script in model.GetComponentsInChildren<MonoBehaviour>(true)) if(script) script.enabled=false;
            foreach(var src in model.GetComponentsInChildren<AudioSource>(true)) src.enabled=false;
            foreach(var cam in model.GetComponentsInChildren<Camera>(true)) cam.enabled=false;
            foreach(var col in model.GetComponentsInChildren<Collider>(true)) col.enabled=false;
            foreach(var body in model.GetComponentsInChildren<Rigidbody>(true)) body.isKinematic=true;
            foreach(var light in model.GetComponentsInChildren<Light>(true)) light.enabled=false;
            foreach(var animator in model.GetComponentsInChildren<Animator>(true))
            {
                animator.fireEvents=false;
                animator.applyRootMotion=false;
                animator.cullingMode=AnimatorCullingMode.AlwaysAnimate;
                animator.enabled=animator.runtimeAnimatorController;
            }
            model.SetActive(true);
            studio.SetActive(true);
            foreach(var animator in model.GetComponentsInChildren<Animator>())
                if(animator.enabled){animator.Rebind();animator.Update(0);}
            var bounds=new Bounds();
            bool found=false;
            foreach(var r in model.GetComponentsInChildren<Renderer>())
            {
                if(!r.enabled) continue;
                if(!r.TryCast<SkinnedMeshRenderer>() && !r.TryCast<MeshRenderer>()){r.enabled=false;continue;}
                r.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                if(!found) bounds=r.bounds;
                else bounds.Encapsulate(r.bounds);
                found=true;
            }
            if(!found || bounds.size.y<.001f) return null;
            var cameraObject=new GameObject("Preview camera");
            cameraObject.transform.SetParent(studio.transform,false);
            var camera=cameraObject.AddComponent<Camera>();
            camera.enabled=false;
            camera.clearFlags=CameraClearFlags.SolidColor;
            camera.backgroundColor=new Color(.05f,.07f,.075f,0);
            camera.orthographic=true;
            camera.aspect=1;
            camera.allowHDR=false;
            camera.allowMSAA=false;
            camera.useOcclusionCulling=false;
            camera.cullingMask=1<<layer;
            float reach=Math.Max(.1f,bounds.extents.magnitude);
            camera.transform.position=bounds.center+new Vector3(0,.55f,-1)*reach*3;
            camera.transform.LookAt(bounds.center);
            camera.nearClipPlane=.01f;
            camera.farClipPlane=reach*6;
            camera.orthographicSize=1.05f*Math.Max(bounds.extents.x,bounds.extents.y*.88f+bounds.extents.z*.49f);
            var lamp=new GameObject("Preview light").AddComponent<Light>();
            lamp.transform.SetParent(studio.transform,false);
            lamp.type=LightType.Point;
            lamp.cullingMask=1<<layer;
            lamp.transform.position=bounds.center+new Vector3(-1,2,-2)*reach;
            lamp.range=reach*7;
            lamp.intensity=4;
            rt=RenderTexture.GetTemporary(size,size,24,RenderTextureFormat.ARGB32);
            camera.targetTexture=rt;
            camera.Render();
            camera.targetTexture=null;
            RenderTexture.active=rt;
            result=new Texture2D(size,size,TextureFormat.RGBA32,false);
            result.ReadPixels(new Rect(0,0,size,size),0,0,false);
            var raw=result.GetPixels32(0);
            var bg=raw[0];
            int visible=0,left=size,right=0,bottom=size,top=0;
            for(int i=0;i<raw.Length;i++)
            {
                var p=raw[i];
                if(Math.Abs(p.r-bg.r)+Math.Abs(p.g-bg.g)+Math.Abs(p.b-bg.b)<6 && p.a==bg.a)
                    raw[i]=new Color32(0,0,0,0);
                else if(p.a>=16)
                {
                    visible++;
                    int x=i%size,y=i/size;
                    left=Math.Min(left,x); right=Math.Max(right,x);
                    bottom=Math.Min(bottom,y); top=Math.Max(top,y);
                }
            }
            if(visible<32) return null;
            int width=right-left+1,height=top-bottom+1;
            var crop=new Color32[width*height];
            for(int y=0;y<height;y++)
                for(int x=0;x<width;x++) crop[y*width+x]=raw[(bottom+y)*size+left+x];
            return TextureOf(width,height,crop);
        }
        finally
        {
            RenderTexture.active=previous;
            studio.SetActive(false);
            Object.Destroy(studio);
            if(rt) RenderTexture.ReleaseTemporary(rt);
            if(result) Object.Destroy(result);
        }
    }

    private void StopRendering()
    {
        pending.Clear();
        arenaCards.Clear();
    }

    private void ClearFormationPreviews()
    {
        StopRendering();
        foreach(var picture in pictures.Values) if(picture) Object.Destroy(picture);
        pictures.Clear();
        foreach(var arena in arenas.Values) if(arena) Object.Destroy(arena);
        arenas.Clear();
        if(terrain) Object.Destroy(terrain);
        if(footprint) Object.Destroy(footprint);
        terrain=footprint=null;
    }
}
