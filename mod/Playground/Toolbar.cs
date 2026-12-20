using System;
using Il2CppEmber.Scopes.Battle.UI.Sidebar;
using Il2CppEmber.Scopes.GameRun.Player.Services;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private RectTransform metaButton,enemyButton;
    private TMP_InputField[] metaFields;
    private Texture2D enemyGlyph;

    private void BuildToolbar()
    {
        RectTransform Tool(string name,Color color,Action open)
        {
            var button=Box(screen,name,0,0,56,56);
            Fill(button,color);
            Frame(button,Gold);
            Fill(Box(button,"Inset",3,3,50,1),new Color(1,1,1,.28f));
            Fill(Box(button,"Shadow",3,52,50,2),new Color(0,0,0,.25f));
            Click(button,open);
            return button;
        }
        metaButton=Tool("Edit run meta",new Color(.93f,.72f,.19f),OpenMeta);
        int[] offsets={17,31,22};
        for(int i=0;i<3;i++)
        {
            int y=17+i*11;
            Fill(Box(metaButton,"Track",12,y-1,32,3),Ink);
            var handle=Box(metaButton,"Slider",offsets[i],y-5,6,11);
            Fill(handle,Ink);
        }
        enemyButton=Tool("Add enemy",new Color(.67f,.13f,.12f),OpenEnemies);
        if(!enemyGlyph)
        {
            string[] mask={
                "#...............#",
                "##.............##",
                "###...........###",
                ".###..#####..###.",
                ".###############.",
                "..#############..",
                "...###########...",
                "...#...###...#...",
                "...##...#...##...",
                "...###########...",
                "....#########....",
                ".....##.#.##.....",
                ".....#.....#....."
            };
            var pixels=new Color32[17*mask.Length];
            for(int y=0;y<mask.Length;y++)
                for(int x=0;x<17;x++)
                    if(mask[y][x]=='#') pixels[(mask.Length-1-y)*17+x]=new Color32(255,242,207,255);
            enemyGlyph=TextureOf(17,mask.Length,pixels);
            enemyGlyph.filterMode=FilterMode.Point;
        }
        Surface(Box(enemyButton,"Enemy",11,15,34,26),enemyGlyph);
    }

    private void PositionToolbar()
    {
        if(!sidebar) sidebar=Object.FindObjectOfType<InformationSidebarController>();
        float x=root.rect.width-56, bottom=float.MaxValue;
        void Above(Toggle toggle)
        {
            if(!toggle || !toggle.gameObject.activeInHierarchy) return;
            var rect=toggle.GetComponent<RectTransform>();
            var p=Center(rect);
            float top=Point(RectTransformUtility.WorldToScreenPoint(NativeCamera(rect),
                rect.TransformPoint(new Vector2(rect.rect.center.x,rect.rect.yMax)))).y;
            if(p.x<root.rect.width-160 || top<196 || top>root.rect.height-60) return;
            x=Mathf.Clamp(p.x-28,0,root.rect.width-56);
            bottom=Math.Min(bottom,top);
        }
        if(sidebar){ Above(sidebar._damageTrackerToggle); Above(sidebar._challengeModeToggle); }
        if(bottom==float.MaxValue) bottom=272;
        metaButton.anchoredPosition=new Vector2(x,58-bottom);
        enemyButton.anchoredPosition=new Vector2(x,116-bottom);
    }

    private void OpenMeta()
    {
        ClosePopup();
        const float w=308,h=326;
        popup=Box(root,"Edit run meta",0,0,root.rect.width,root.rect.height);
        Fill(popup,Color.clear);
        Click(popup,ClosePopup);
        panel=Box(popup,"Run meta",metaButton.anchoredPosition.x-w-10,
            Math.Min(-metaButton.anchoredPosition.y,root.rect.height-h-10),w,h);
        Fill(panel,Ink,true);
        Frame(panel,Gold);
        Label(panel,"EDIT RUN META",16,7,w-65,34,20,Ivory);
        ButtonAt(panel,"X",w-44,8,32,30,ClosePopup);
        Fill(Box(panel,"Rule",15,47,w-30,1),Rule);
        string[] names={"Rushes","Stalls","Shards Generated","Rerolls","Current Shards"};
        metaFields=new TMP_InputField[names.Length];
        int balance=flow._playerService.Cast<PlayerService>().Data.CurrentShards.Value;
        for(int i=0;i<names.Length;i++)
        {
            Label(panel,names[i],16,55+i*42,164,38,17,Ivory);
            int value=i<keys.Length?setup.Counters[i]:balance;
            metaFields[i]=Input(panel,183,57+i*42,109,34,value.ToString(),"0",true);
            metaFields[i].onFocusSelectAll=true;
        }
        ButtonAt(panel,"Cancel",70,274,100,38,ClosePopup);
        ButtonAt(panel,"Apply",178,274,114,38,CommitMeta,true);
    }

    private void CommitMeta()
    {
        if(metaFields==null) return;
        int[] values=new int[metaFields.Length];
        for(int i=0;i<values.Length;i++)
            if(!int.TryParse(metaFields[i].text,out values[i]) || values[i]<0)
            {
                metaFields[i].ActivateInputField();
                return;
            }
        Array.Copy(values,setup.Counters,keys.Length);
        setup.Shards=values[keys.Length];
        flow._playerService.Cast<PlayerService>().Data.CurrentShards.Value=setup.Shards;
        ApplyCounters();
        flow._effectsService.RefreshConstantEffects();
        ClosePopup();
        SaveLayout();
    }
}
