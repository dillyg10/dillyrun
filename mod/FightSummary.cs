using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using Il2CppEmber.Balancing.SimulationBridge;
using Il2CppEmber.Simulation.Core.Bridge;
using Il2CppEmber.Simulation.Core.State;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private static readonly Sprite[] summaryIcons=new Sprite[9];
    private readonly SortedDictionary<string,int> generatedShards=new(StringComparer.Ordinal);
    private readonly List<GameObject> summaryObjects=new();
    private readonly List<(RectTransform Rect,string Breakdown,bool Rush)> keywordSquares=new();
    private RectTransform keywordTooltip;
    private TextMeshProUGUI keywordTooltipText;
    private string shardSource;

    private static unsafe Sprite SummaryIcon(int index)
    {
        if(!summaryIcons[index])
        {
            const int side=384;
            using var source=typeof(UtilityMod).Assembly.GetManifestResourceStream("Dillyrun.SummaryIcons.rgba.gz");
            using var pixels=new System.IO.Compression.GZipStream(source,System.IO.Compression.CompressionMode.Decompress);
            var rgba=new byte[side*side*4];
            for(int offset=0;offset<rgba.Length;)
            {
                int count=pixels.Read(rgba,offset,rgba.Length-offset);
                if(count==0) throw new InvalidDataException("Incomplete summary icon atlas");
                offset+=count;
            }
            var texture=new Texture2D(side,side,TextureFormat.RGBA32,false);
            fixed(byte* buffer=rgba) texture.LoadRawTextureData((IntPtr)buffer,rgba.Length);
            texture.Apply(false,true);
            texture.wrapMode=TextureWrapMode.Clamp;
            float w=texture.width/3f,h=texture.height/3f;
            for(int i=0;i<9;i++) summaryIcons[i]=Sprite.Create(texture,new Rect(i%3*w,(2-i/3)*h,w,h),new Vector2(.5f,.5f));
        }
        return summaryIcons[index];
    }

    private static void PlaceSummaryIcon(RectTransform parent,int index)
    {
        var icon=Area(parent,"Icon",.06f,.06f,.88f,.88f).gameObject.AddComponent<Image>();
        icon.sprite=SummaryIcon(index); icon.preserveAspect=true; icon.raycastTarget=false;
    }

    private void InstallShardSummaryHooks()
    {
        HarmonyInstance.Patch(AccessTools.DeclaredMethod(typeof(Il2CppEmber.Scopes.Battle.UI.BattleResult.BattleResultPanelView),"SetTotalShards"),
            prefix:Hook(nameof(IncludeGeneratedShards)));
        InstallSourceTooltips();
        HarmonyInstance.Patch(AccessTools.DeclaredMethod(typeof(SimulationBattleContext),"GiveShards"),
            prefix:Hook(nameof(EnterShardSource)),finalizer:Hook(nameof(LeaveShardSource)));
        HarmonyInstance.Patch(AccessTools.DeclaredMethod(typeof(Frame),"GiveShardsToPlayer"),
            prefix:Hook(nameof(BeforeShardGrant)),postfix:Hook(nameof(AfterShardGrant)));
    }

    private static void EnterShardSource(SimulationBattleContext __instance,EffectId __0,out string __state)
    {
        var m=instance;
        __state=m?.shardSource;
        if(m==null || m.playing || __instance._frame.Pointer!=m.liveFrame) return;
        m.shardSource=null;
        if(__instance._frame.TryGetEffect(__0,out var effect) && effect is not null)
            m.shardSource=ReadKeywordSource(()=>OriginSource(effect.OriginData)).Name;
    }

    private static void LeaveShardSource(string __state)
    {
        if(instance!=null) instance.shardSource=__state;
    }

    private static void BeforeShardGrant(Frame __instance,out int __state)
    {
        __state=__instance.CurrentPlayerShards;
    }

    private static void AfterShardGrant(Frame __instance,Il2CppSystem.Nullable<EntityId> __1,int __state)
    {
        var m=instance;
        if(m==null || m.playing || __instance.Pointer!=m.liveFrame) return;
        int amount=__instance.CurrentPlayerShards-__state;
        if(amount<=0) return;
        string name=m.shardSource;
        if(string.IsNullOrWhiteSpace(name) && __1 is not null && __1.HasValue &&
            __instance.TryGetEntity(__1.Value,out var entity)) name=entity.GetName();
        if(string.IsNullOrWhiteSpace(name)) name="Other combat sources";
        m.generatedShards.TryGetValue(name,out var previous);
        m.generatedShards[name]=previous+amount;
    }

    private static void IncludeGeneratedShards(ref int __0)
    {
        if(instance is null) return;
        foreach(int amount in instance.generatedShards.Values) __0+=amount;
    }

    private void AddFightSummary(RectTransform tracker)
    {
        var parent=panel._rewardParent;
        int insertAt=parent.childCount;
        for(int i=0;i<parent.childCount;i++)
        {
            var child=parent.GetChild(i);
            if(child.GetComponent<Il2CppEmber.Scopes.Battle.UI.BattleResult.ResultItemRewardView>() ||
               child.GetComponent<Il2CppEmber.Scopes.Battle.UI.BattleResult.ResultRelicRewardView>())
            {
                insertAt=i;
                break;
            }
        }
        foreach(var reward in generatedShards)
        {
            var row=UnityEngine.Object.Instantiate(panel._textRewardViewPrefab,panel._rewardParent);
            row.transform.SetSiblingIndex(insertAt++);
            row.SetShardReward(reward.Key,reward.Value);
            row.gameObject.SetActive(true);
            summaryObjects.Add(row.gameObject);
        }
        foreach(bool rush in new[]{true,false})
        {
            var sources=new SortedDictionary<string,int>(StringComparer.Ordinal);
            int total=0;
            foreach(var e in keywordEvents)
            {
                if(e.Track.Rush!=rush) continue;
                string name=string.IsNullOrWhiteSpace(e.Track.Name) ? "Unknown source" : e.Track.Name;
                sources.TryGetValue(name,out var count);
                sources[name]=count+1; total++;
            }
            if(total==0) continue;
            string title=rush ? "Total Rushes" : "Total Stalls";
            var rect=Area(tracker,title,.93f,1f,0,0);
            rect.gameObject.AddComponent<LayoutElement>().ignoreLayout=true;
            rect.sizeDelta=Vector2.one*64;
            rect.anchoredPosition=new Vector2(0,-22f-keywordSquares.Count*72f);
            summaryObjects.Add(rect.gameObject);
            Paint(rect,Paper); Border(rect,Inks[rush?2:3],1);
            PlaceSummaryIcon(Area(rect,"Symbol",.12f,.31f,.76f,.66f),rush?7:8);
            StatsText(Area(rect,"Count",0,0,1,.37f),total.ToString(),16);
            string detail=title+"   "+total;
            foreach(var pair in sources) detail+="\n"+pair.Key+"   ×"+pair.Value;
            keywordSquares.Add((rect,detail,rush));
        }
        if(keywordSquares.Count==0) return;
        keywordTooltip=Area(tracker,"Source counts",.88f,.83f,0,0);
        keywordTooltip.gameObject.AddComponent<LayoutElement>().ignoreLayout=true;
        keywordTooltip.pivot=new Vector2(1,1);
        Paint(keywordTooltip,Paper); Border(keywordTooltip,Inks[0],1);
        keywordTooltipText=StatsText(Area(keywordTooltip,"Sources",.04f,.03f,.92f,.94f),"",16);
        summaryObjects.Add(keywordTooltip.gameObject);
        keywordTooltip.gameObject.SetActive(false);
    }

    private void UpdateKeywordTooltip()
    {
        if(!keywordTooltip || Mouse.current==null) return;
        var canvas=keywordTooltip.GetComponentInParent<Canvas>();
        if(!canvas) return;
        var camera=canvas.renderMode==RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        foreach(var square in keywordSquares)
        {
            if(!square.Rect.gameObject.activeInHierarchy ||
                !RectTransformUtility.RectangleContainsScreenPoint(square.Rect,Mouse.current.position.ReadValue(),camera)) continue;
            if(arrowOrigin!=square.Rect) ShowSummaryArrows(square.Rect,square.Rush);
            keywordTooltipText.text=square.Breakdown;
            var size=keywordTooltipText.GetPreferredValues(square.Breakdown);
            keywordTooltip.sizeDelta=new Vector2(size.x+32,size.y+20);
            keywordTooltip.gameObject.SetActive(true);
            return;
        }
        HideSummaryArrows();
        keywordTooltip.gameObject.SetActive(false);
    }

    private void ClearFightSummary()
    {
        HideSummaryArrows();
        foreach(var obj in summaryObjects) if(obj) UnityEngine.Object.Destroy(obj);
        summaryObjects.Clear(); keywordSquares.Clear(); keywordTooltip=null;
    }
}
