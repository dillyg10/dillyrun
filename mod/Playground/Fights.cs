using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Balancing.Sheets.Encounters.Stages;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private static readonly string[] Sections={"Act 1","Act 2","Trials","Endless"};
    private const int PerPage=6;
    private const int MenuWidth=1200, MenuHeight=956;
    private bool fightPicker;
    private TMP_InputField endlessInput;
    private RectTransform filters, flyout;
    private int section, floor, tier, page, challenge;
    private List<Option> fights;
    private readonly List<(RectTransform Card,Image Line,bool Selected)> cards=new();

    private void OpenFights()
    {
        ClosePopup();
        var current=catalog.Stages[setup.Stage];
        section=current.Group;
        floor=section==2?0:current.Floor;
        tier=current.Tier;
        challenge=MatchArchive.IsChallenge(setup.Rule) ? setup.Rule : 0;
        CaptureArena();
        fightPicker=true;
        popup=Box(root,"Choose an encounter",0,0,root.rect.width,root.rect.height);
        Fill(popup,new Color(.01f,.02f,.025f,.61f));
        Click(popup,ClosePopup);
        panel=Box(popup,"Fight selection",(root.rect.width-MenuWidth)/2,(root.rect.height-MenuHeight)/2,MenuWidth,MenuHeight);
        Fill(panel,Ink,true);
        Frame(panel,Gold);
        Label(panel,"CHANGE FIGHT",26,12,350,42,25,Ivory);
        Label(panel,"Current   /   "+(section==3?$"Floor {setup.EndlessFloor}   ·   ":"")+current.Name,375,13,730,40,17,Mint);
        ButtonAt(panel,"X",1134,12,44,40,ClosePopup);
        Fill(Box(panel,"Divider",24,64,1152,1),Rule);
        RefreshFights(true);
    }

    private static string FloorLabel(int f,int group)=>
        group==2 && f==0 ? "All floors" : group<2 && (f==6 || f==12) ? $"Floor {f}   ·   Boss" : $"Floor {f}";

    private void RefreshFights(bool locate=false)
    {
        Remove(flyout); flyout=null;
        Remove(filters);
        filters=Box(panel,"Filters",24,79,1152,46);
        var group=catalog.Fights.Where(o=>o.Group==section).ToList();
        var floors=group.Select(o=>o.Floor).Distinct().OrderBy(n=>n).ToArray();
        if(section==2) floors=floors.Prepend(0).ToArray();
        if(!floors.Contains(floor)) floor=floors.First();
        var byFloor=group.Where(o=>floor==0 || o.Floor==floor).ToList();
        var tiers=byFloor.Select(o=>o.Tier).Distinct().OrderBy(n=>n).ToArray();
        if(!tiers.Contains(tier)) tier=tiers.First();
        fights=byFloor.Where(o=>o.Tier==tier).ToList();
        if(section==2 && floor==0)
            fights=fights.OrderBy(o=>o.Floor).ThenBy(o=>o.Id).ToList();
        page=locate ? Math.Max(0,fights.FindIndex(o=>o.Id==setup.Stage))/PerPage : 0;

        void Dropdown(float x,string text,int[] keys,Func<int,string> title,int current,Action<int> set,bool effects=false)
        {
            var button=ButtonAt(filters,text,x,0,260,43,()=>{
                Remove(flyout);
                flyout=Box(panel,"Options",0,0,MenuWidth,MenuHeight);
                Fill(flyout,Color.clear);
                Click(flyout,()=>{Remove(flyout);flyout=null;});
                int width=effects ? 575 : 260, height=effects ? 62 : 43;
                var list=Box(flyout,"Choices",24+x,125,width,keys.Length*height+8);
                Fill(list,Ink,true);
                Frame(list,Gold);
                for(int i=0;i<keys.Length;i++)
                {
                    int k=keys[i];
                    var row=ButtonAt(list,effects && k!=0 ? "" : title(k),4,4+i*height,width-8,height-1,
                        ()=>{set(k);RefreshFights();},k==current);
                    if(effects && k!=0)
                    {
                        Label(row,title(k),14,3,width-36,25,18,Gold);
                        Label(row,MatchArchive.RuleText(k),14,28,width-36,28,16,Ivory);
                    }
                }
            });
            Label(button,"v",222,0,28,43,17,Gold,true);
        }
        Dropdown(0,Sections[section],Enumerable.Range(0,Sections.Length).Where(i=>catalog.Fights.Any(o=>o.Group==i)).ToArray(),
            n=>Sections[n],section,n=>{if(section!=n){floor=-1;challenge=0;} section=n;});
        if(section!=3)
            Dropdown(274,FloorLabel(floor,section),floors,n=>FloorLabel(n,section),floor,n=>floor=n);
        else
        {
            Label(filters,"Endless floor",282,0,132,43,18,Ivory);
            endlessInput=Input(filters,413,0,121,43,setup.EndlessFloor.ToString(),"1",true);
        }
        if(section<2)
        {
            Dropdown(548,challenge==0 ? "No challenge" : "Challenge · "+MatchArchive.ChallengeName(challenge),
                Enumerable.Range(Setup.FirstChallenge(section),6).Prepend(0).ToArray(),
                n=>n==0 ? "No challenge" : MatchArchive.ChallengeName(n),challenge,n=>challenge=n,true);
        }
        else if(section==2)
        {
            Dropdown(548,$"Tier {tier}",tiers,n=>$"Tier {n}",tier,n=>tier=n);
        }
        Label(filters,$"{fights.Count} formation"+(fights.Count==1?"":"s"),906,0,246,43,18,Gold).alignment=TextAlignmentOptions.MidlineRight;
        FightCards();
    }

    private void FightCards()
    {
        StopRendering();
        Remove(grid);
        cards.Clear();
        grid=Box(panel,"Formations",24,138,1152,803);
        int first=page*PerPage;
        for(int i=first;i<Math.Min(fights.Count,first+PerPage);i++)
        {
            int j=i-first;
            var option=fights[i];
            int rule=Setup.FightRule(option.Id,option.Group,option.Tier,challenge);
            bool selected=option.Id==setup.Stage && setup.Rule==rule;
            var card=Box(grid,"Encounter "+option.Id,(j%2)*583,(j/2)*250,569,237);
            Fill(card,selected ? Jade:Well);
            Frame(card,selected ? Gold:Rule);
            var line=Fill(Box(card,"Selection",1,233,567,3),selected?Gold:Color.clear);
            cards.Add((card,line,selected));
            var arena=Box(card,"Enemy half",2,2,565,184);
            DrawFormation(arena,(StageEntry)option.Entry);
            string caption=section==2 && floor==0?$"Floor {option.Floor}   ·   {option.Units}":option.Units;
            var title=Label(card,caption,15,187,selected?422:536,44,18,Ivory);
            title.enableWordWrapping=true;
            title.enableAutoSizing=true;
            title.fontSizeMin=13;
            title.fontSizeMax=18;
            if(selected) Label(card,setup.Enemies==null?"SELECTED":"RESTORE",446,187,115,44,16,Gold,true);
            Click(card,()=>{
                int number=setup.EndlessFloor;
                if(option.Group==3 && (!int.TryParse(endlessInput.text,out number) || number<1))
                {
                    endlessInput.text="1";
                    endlessInput.ActivateInputField();
                    return;
                }
                ClosePopup();
                if(selected && number==setup.EndlessFloor && setup.Enemies==null) return;
                deferred=()=>SelectFight(option,number,rule);
            });
        }
        int pages=(fights.Count+PerPage-1)/PerPage;
        if(page>0) ButtonAt(grid,"<",0,751,72,46,()=>Flip(-1));
        if(page+1<pages) ButtonAt(grid,">",1080,751,72,46,()=>Flip(1));
        if(pages>1) Label(grid,$"Page {page+1}   /   {pages}",92,751,968,46,17,Ivory,true);
    }

    private void SelectFight(Option next,int number,int rule)
    {
        if(Setup.SoloRule(rule) && registry.Data.Heroes.Count>1+registry._dataReader.MaxHeroesInReserve.CurrentValue)
        {
            Notice("This trial allows one active hero. Make room in reserve first.");
            return;
        }
        int previous=setup.Stage,previousFloor=setup.EndlessFloor,previousRule=setup.Rule;
        var enemies=setup.Enemies;
        if(previous!=next.Id || previousRule==rule) setup.Enemies=null;
        setup.Stage=next.Id;
        setup.Rule=rule;
        setup.EndlessFloor=number;
        try { SaveLayout(); }
        catch { setup.Stage=previous; setup.Rule=previousRule; setup.EndlessFloor=previousFloor; setup.Enemies=enemies; throw; }
        log($"Selected fight {previous} -> {next.Id}. Saved {setup.Heroes.Count} heroes.");
        Reload();
    }

    private void Flip(int direction)
    {
        int next=Math.Clamp(page+direction,0,(fights.Count-1)/PerPage);
        if(next==page) return;
        page=next;
        FightCards();
    }

    private void TickFights()
    {
        RenderNextEnemy();
        RequestArenaPreview();
        if(flyout) return;
        float scroll=Mouse.current?.scroll.ReadValue().y??0;
        if(Mathf.Abs(scroll)>.01f && Over(panel)) Flip(scroll<0?1:-1);
        foreach(var c in cards) c.Line.color=c.Selected?Gold:Over(c.Card)?Mint:Color.clear;
    }

    private void DrawFormation(RectTransform area,StageEntry stage)
    {
        DrawTiles(area,stage);
        var enemies=stage.EnemyPlacements;
        foreach(var spawn in enemies.OrderByDescending(s=>s.Position.y))
        {
            var enemy=BalancingExtensions.ToEntry(spawn.EnemyRef)?.TryCast<EnemyEntry>();
            if(enemy is null || !enemy.VisualConfig) continue;
            var pos=spawn.Position;
            var feet=TileCenter(pos.x,pos.y);
            int size=enemies.Length==1 ? 92 : enemies.Length<=3 ? 58 : 48;
            size=Math.Min(size,(int)feet.y-2);
            var visual=enemy.VisualConfig;
            var portrait=visual.SmallPortraitSprite;
            if(!portrait) portrait=visual.SquarePortraitSprite;
            if(!portrait) portrait=visual.PortraitSprite;
            var shadow=Box(area,"Footing",feet.x-23,feet.y-6,46,11);
            Surface(shadow,footprint);
            var tile=Box(area,"Enemy",feet.x-size*.5f,feet.y-size+1,size,size);
            if(portrait)
            {
                var image=Fill(tile,Color.white);
                image.sprite=portrait;
                image.preserveAspect=true;
            }
            else Label(tile,enemy.NameLocaKey?.EnglishText??enemy.Title,0,0,size,size,12,Ivory,true);
            var prefab=visual.Prefab;
            if(!prefab && visual.PrefabsPerRank is { } prefabs)
                foreach(var rank in prefabs) if(rank){prefab=rank;break;}
            if(prefab) QueueEnemy(prefab,tile);
        }
    }

    private void CloseFights()
    {
        StopRendering();
        cards.Clear();
        filters=null; flyout=null; endlessInput=null;
        fights=null;
        fightPicker=false;
    }
}
