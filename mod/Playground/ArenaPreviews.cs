using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private sealed class ArenaCard
    {
        internal readonly string Key;
        internal readonly RawImage Image,Tiles;
        internal ArenaCard(string key,RawImage image,RawImage tiles) { Key=key; Image=image; Tiles=tiles; }
    }
    private readonly List<ArenaCard> arenaCards=new();
    private readonly HashSet<string> unavailable=new();
    private AsyncOperation arenaOperation;
    private string loadingArena, unloadingArena;
    private bool ArenaBusy=>loadingArena!=null || (arenaOperation!=null && !arenaOperation.isDone);

    private void PaintArena(ArenaCard card)
    {
        if(!card.Image || !card.Tiles) return;
        if(!arenas.TryGetValue(card.Key,out var image) || !image)
        {
            // Default and elite environments share the same time of day.
            string lighting=card.Key.Substring(card.Key.LastIndexOf('_')+1);
            foreach(var candidate in arenas)
                if(candidate.Value && candidate.Key.EndsWith("_"+lighting)) { image=candidate.Value; break; }
        }
        card.Image.enabled=image;
        if(image) card.Image.texture=image;
        card.Tiles.color=new Color(1,1,1,image ? .25f : 1);
    }

    private void RequestArenaPreview()
    {
        if(ArenaBusy) return;
        foreach(var card in arenaCards)
        {
            string key=card.Key;
            if(unavailable.Contains(key) || (arenas.TryGetValue(key,out var known) && known)) continue;
            // Only load native environment scenes referenced by playable stages.
            int index=-1;
            for(int i=0;i<SceneManager.sceneCountInBuildSettings;i++)
            {
                var path=SceneUtility.GetScenePathByBuildIndex(i);
                if(path.StartsWith("Assets/Scenes/Stage_Environment/",StringComparison.Ordinal) &&
                   path.EndsWith("/"+key+".unity",StringComparison.Ordinal))
                {
                    index=i;
                    break;
                }
            }
            if(index<0 || SceneManager.GetSceneByName(key).IsValid())
            {
                unavailable.Add(key);
                continue;
            }
            try
            {
                loadingArena=key;
                arenaOperation=SceneManager.LoadSceneAsync(index,LoadSceneMode.Additive);
                if(arenaOperation==null) throw new InvalidOperationException("Could not queue arena.");
            }
            catch(Exception ex)
            {
                unavailable.Add(key);
                loadingArena=null;
                log($"Preview load failed for {key}. {ex.Message}");
            }
            break;
        }
    }

    // Called at scene activation, before a second arena can render over the board.
    // Only unload our own temporary scene, never the live encounter.
    internal static void SceneLoaded(string name) => live?.PreviewSceneLoaded(name);

    internal static bool PreviewUnloaded(string name)
    {
        if(live?.unloadingArena==null || live.unloadingArena!=name) return false;
        live.unloadingArena=null;
        return true;
    }

    private bool PreviewSceneLoaded(string name)
    {
        if(loadingArena==null || loadingArena!=name) return false;
        var scene=SceneManager.GetSceneByName(name);
        if(!scene.IsValid() || !scene.isLoaded) return false;
        loadingArena=null;
        try
        {
            if(field) CaptureArena(name);
            if(!arenas.TryGetValue(name,out var image) || !image) unavailable.Add(name);
            foreach(var card in arenaCards) PaintArena(card);
        }
        catch(Exception ex)
        {
            unavailable.Add(name);
            log($"Preview render failed for {name}. {ex.Message}");
        }
        finally
        {
            foreach(var rootObject in scene.GetRootGameObjects()) rootObject.SetActive(false);
            unloadingArena=name;
            arenaOperation=SceneManager.UnloadSceneAsync(scene);
        }
        return true;
    }

    private void FinishArenaPreview()
    {
        if(loadingArena==null || (arenaOperation!=null && !arenaOperation.isDone)) return;
        if(PreviewSceneLoaded(loadingArena)) return;
        unavailable.Add(loadingArena);
        loadingArena=null;
    }
}
