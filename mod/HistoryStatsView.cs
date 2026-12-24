using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Il2CppEmber.Balancing.Common;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using Object=UnityEngine.Object;
using Totals=Dillyrun.MatchArchive.StatsTotals;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private RectTransform historyToolbar,statsView,overview;
        private TextMeshProUGUI statsMessage,shareLabel;
        private Button historyTab,statsTab,shareButton;
        private bool statsOpen,copying;
        private float shareUntil;
        private Task<Totals> statsRead;
        private MatchArchive.Page statsSource;
        private Totals renderedStats;
        private static readonly Color Jade=new(.49f,.96f,.76f),Sky=new(.56f,.83f,1f),
            Orchid=new(.84f,.68f,.99f),Amber=new(1,.77f,.39f);

        private void BuildStatsTabs()
        {
            historyTab=Control(panel,"History tab","MATCH HISTORY",36,22,209,48,()=>SelectStats(false),20);
            statsTab=Control(panel,"Stats tab","STATS",252,22,129,48,()=>SelectStats(true),20);
            historyToolbar=Box(panel,"History controls",0,0,1520,88);
            statsView=Box(panel,"Stats",0,0,1760,970);
            statsMessage=Text(statsView,"",36,390,1688,100,26,Ivory,TextAlignmentOptions.Center);
            shareButton=Control(statsView,"Share overview","SHARE",1312,22,202,48,ShareOverview,20);
            shareLabel=shareButton.GetComponentInChildren<TextMeshProUGUI>(true);
            statsView.gameObject.SetActive(false);
            StyleTabs();
        }

        private void StyleTabs()
        {
            var idle=new Color(.07f,.125f,.123f);
            var active=new Color(.12f,.42f,.32f);
            historyTab.GetComponent<Image>().color=statsOpen?idle:active;
            statsTab.GetComponent<Image>().color=statsOpen?active:idle;
        }

        private void SelectStats(bool value)
        {
            if (statsOpen==value || copying || launch!=null) return;
            DismissFilter();
            ClearHistoryTip();
            scroll.StopMovement();
            statsOpen=value;
            StyleTabs();
            foreach (var part in new[]{historyToolbar,header,rail,viewport})
                part.gameObject.SetActive(!value);
            status.gameObject.SetActive(!value);
            filterBar.gameObject.SetActive(!value && advancedOpen);
            statsView.gameObject.SetActive(value);
            if (value)
            {
                shareButton.interactable=false;
                statsRead=null;
                statsSource=null;
                statsMessage.text="Preparing your overview…";
                if (overview) overview.gameObject.SetActive(false);
            }
        }

        private void UpdateStatsTab()
        {
            if (!copying && Time.unscaledTime>=shareUntil && shareLabel.text!="SHARE") shareLabel.text="SHARE";
            var source=mod.historyArchive.Cached;
            if (source==null)
            {
                if (mod.historyLoad?.IsCompleted==true) statsMessage.text="Could not load history. Reopen to retry.";
                return;
            }
            if (statsSource!=source)
            {
                statsSource=source;
                var options=new Dictionary<int,HistoryChoices.Option[]>();
                foreach (int id in source.HeroIds??Array.Empty<int>()) options[id]=OptionsFor(id);
                statsRead=mod.historyArchive.StatsFor(source,mod.historyCancel.Token,options,StartingRelicPool());
                if (overview) overview.gameObject.SetActive(false);
                shareButton.interactable=false;
                statsMessage.text="Counting your adventures…";
            }
            if (statsRead==null || !statsRead.IsCompleted) return;
            var task=statsRead;
            statsRead=null;
            if (!task.IsCompletedSuccessfully)
            {
                statsMessage.text="Stats unavailable. Switch tabs to retry.";
                mod.LoggerInstance.Warning($"History stats: {task.Exception}");
                return;
            }
            if (task.Result.Games==0)
            {
                statsMessage.text="Complete a run to see your first highlights.";
                return;
            }
            try
            {
                if (renderedStats!=task.Result || !overview)
                {
                    if (page==null || page.Total==0) LoadArt();
                    if (overview) { overview.gameObject.SetActive(false); Object.Destroy(overview.gameObject); }
                    overview=Box(statsView,"Guildrun wrapped",20,87,1720,862);
                    RenderOverview(task.Result);
                    renderedStats=task.Result;
                }
                overview.gameObject.SetActive(true);
                statsMessage.text="";
                shareButton.interactable=!copying;
            }
            catch (Exception ex)
            {
                if (overview) overview.gameObject.SetActive(false);
                renderedStats=null;
                statsMessage.text="Could not draw your overview. Switch tabs to retry.";
                mod.LoggerInstance.Warning($"Drawing stats: {ex}");
            }
        }

        private TextMeshProUGUI StatText(Transform group,string caption,float x,float y,float w,float h,
            int size,Color ink,TextAlignmentOptions align=TextAlignmentOptions.MidlineLeft)
        {
            var t=Text(group,caption,x,y,w,h,size,ink,align);
            t.enableAutoSizing=true;
            t.fontSizeMin=13;
            t.fontSizeMax=size;
            t.overflowMode=TextOverflowModes.Ellipsis;
            return t;
        }

        private static void StatPicture(Transform parent,Sprite art,float x,float y,float w,float h)
        {
            if (!art) return;
            var img=Fill(parent,x,y,w,h,Color.white);
            img.sprite=art;
            img.preserveAspect=true;
        }

        private RectTransform Tile(string name,float x,float y,float w,float h,Color accent)
        {
            var card=Box(overview,name,x,y,w,h);
            Paint(card,Color.Lerp(new Color(.034f,.058f,.064f),accent,.115f));
            card.gameObject.AddComponent<RectMask2D>();
            Border(card,new Color(accent.r,accent.g,accent.b,.56f),1);
            Fill(card,0,0,w,4,accent);
            return card;
        }

        private static void Facets(Transform parent,float cx,float cy,float size,Color accent)
        {
            for (int i=0;i<3;i++)
            {
                float side=size*(1f-.26f*i);
                var diamond=Fill(parent,cx,cy,side,side,new Color(accent.r,accent.g,accent.b,.085f)).rectTransform;
                diamond.pivot=new Vector2(.5f,.5f);
                diamond.localRotation=Quaternion.Euler(0,0,45);
            }
        }

        private void FramedIcon(Transform parent,Art art,float cx,float cy,float size,bool diamond)
        {
            if (!art.Icon) return;
            var rarity=diamond ? art.Entry?.TryCast<RelicEntry>()?.Rarity : art.Entry?.TryCast<ItemEntry>()?.Rarity;
            // The game's four frame variants are C, A, S and Z. B is unused.
            var grade=rarity switch
            {
                RarityType.Common=>"C", RarityType.Rare=>"A", RarityType.Epic=>"S",
                RarityType.Legendary=>"Z", _=>"Z"
            };
            var frame=art.Frame;
            if (!frame && rarity.HasValue) frame=Symbol((diamond?"RelicFrame_":"ItemFrame_")+grade);
            // The main menu doesn't always load RelicVisuals. Keep the same
            // dark diamond and rarity trim when its prefab is unavailable.
            float side=size*(diamond?.68f:.96f);
            var ink=grade switch
            {
                "C"=>new Color(.61f,.62f,.60f), "A"=>Amber, "S"=>new Color(.97f,.44f,.35f), _=>Orchid
            };
            if (!rarity.HasValue) ink=Rule;
            var edge=Fill(parent,cx,cy,side,side,frame?Color.black:ink).rectTransform;
            edge.pivot=new Vector2(.5f,.5f);
            if (diamond) edge.localRotation=Quaternion.Euler(0,0,45);
            float trim=Mathf.Max(1.5f,size*.025f);
            Fill(edge,trim,trim,side-trim*2,side-trim*2,new Color(.035f,.039f,.04f));
            StatPicture(parent,frame,cx-size/2,cy-size/2,size,size);
            float inner=size*(diamond?.67f:.82f);
            StatPicture(parent,art.Icon,cx-inner/2,cy-inner/2,inner,inner);
        }

        private void DrawHeroes(Totals s)
        {
            var heroes=Favorites("Hero",s.Heroes);
            var first=heroes[0];
            var card=Tile("Most played hero",16,52,914,348,Jade);
            StatsHint(card,first.Art,0,4,598,344);
            var portrait=Box(card,"Portrait",251,4,347,344);
            portrait.gameObject.AddComponent<RectMask2D>();
            Facets(portrait,177,153,278,Jade);
            var visual=first.Id>0 ? ResolveHero(first.Id)?.VisualConfig : null;
            var face=visual?.GetMediumPortraitForRank(2);
            if (!face) face=visual?.GetPortraitForRank(2);
            if (face) StatPicture(portrait,face,-57,-10,464,605);
            else StatPicture(portrait,first.Art.Icon,34,40,278,278);
            StatText(card,"MOST PLAYED HERO",25,21,268,37,21,Jade);
            StatText(card,first.Art.Name?.ToUpperInvariant()??"—",22,64,269,82,61,Ivory);
            StatText(card,$"{first.Count:N0} runs",25,150,215,49,35,Ivory);
            StatText(card,$"{(double)first.Count/s.Games:P0} of your runs",25,198,222,31,19,Muted);
            Fill(card,26,239,204,6,new Color(.03f,.09f,.09f));
            Fill(card,26,239,204f*first.Count/s.Games,6,Jade);
            StatText(card,"TOP SPECIALIZATION",25,260,226,26,15,Jade);
            DrawChoice(card,FavoriteUpgrade(s,first.Id),first.Id,25,286,42,225);
            Fill(card,598,4,316,344,new Color(.02f,.07f,.065f,.38f));
            Fill(card,598,15,1,317,Rule);
            for (int i=1;i<4;i++)
            {
                var row=heroes[i];
                float y=9+(i-1)*111;
                if (i>1) Fill(card,615,y,280,1,Rule);
                if (row.Id==0) continue;
                StatsHint(card,row.Art,599,y,315,111);
                StatPicture(card,row.Art.Icon,617,y+21,68,68);
                StatPicture(card,FrameAt(heroFrames,heroFrames?.Length==4?1:2),615,y+19,72,72);
                StatText(card,row.Art.Name,701,y+13,132,39,24,Ivory);
                StatText(card,$"{row.Count:N0}",830,y+13,64,39,23,Jade,TextAlignmentOptions.MidlineRight);
                DrawChoice(card,FavoriteUpgrade(s,row.Id),row.Id,700,y+56,34,195);
            }
        }

        private void DrawChoice(RectTransform card,Art choice,int owner,float x,float y,float size,float width)
        {
            StatsHint(card,choice,x-5,y-5,width+10,size+10,owner);
            bool icon=choice.Icon;
            if (icon)
            {
                FramedIcon(card,choice,x+size/2,y+size/2,size,true);
                x+=size+7;
                width-=size+7;
            }
            StatText(card,choice.Name??"—",x,y,width,size,19,icon?Ivory:Muted);
        }

        private void DrawRecords(Totals s)
        {
            var card=Tile("Records",946,52,758,348,Amber);
            void Record(string name,int value,float y,Color color,Sprite icon)
            {
                StatPicture(card,icon,27,y+19,44,44);
                StatText(card,name,90,y,308,82,24,Ivory);
                StatText(card,value.ToString("N0"),397,y,330,82,52,color,TextAlignmentOptions.MidlineRight);
            }
            var battle=Symbol("FightRoom","Warrior_NoFrame");
            Record("GAMES PLAYED",s.Games,8,Ivory,battle?battle:Symbol("Damage"));
            Record("WINS",s.Wins,96,Jade,Symbol("Crown","Star_Golden"));
            StatsHint(card,gamesHit,0,4,758,89);
            StatsHint(card,winsHit,0,94,758,91);
            Fill(card,26,93,705,1,Rule);
            Fill(card,26,185,705,1,Rule);
            Fill(card,252,204,1,121,Rule);
            Fill(card,505,204,1,121,Rule);
            void RecordBest(float x,string title,int? value,Sprite icon,string fallback=null)
            {
                StatText(card,title,x+7,198,238,54,18,Gold,TextAlignmentOptions.Center);
                if (icon) StatPicture(card,icon,x+34,265,54,54);
                else if (fallback!=null) StatText(card,fallback,x+25,260,72,64,23,Amber,TextAlignmentOptions.Center);
                StatText(card,value?.ToString("N0")??"—",x+94,250,131,80,48,Ivory,TextAlignmentOptions.Center);
            }
            var rift=Picture("Relic",MatchArchive.RedRift);
            RecordBest(0,"LONGEST RED RIFT\nWEEKLY STREAK",ReadRedRiftRecord(),rift.Icon?rift.Icon:Symbol("RedRiftLogo_2"));
            StatsHint(card,rift,34,265,54,54);
            RecordBest(253,"LONGEST TOTAL\nWIN STREAK",s.BestStreak,Symbol("Fire"));
            int floor=Math.Max(s.HighestEndlessFloor,mod.historyArchive.HighestLiveFloor);
            RecordBest(506,"HIGHEST ENDLESS\nFLOOR REACHED",floor,Symbol("Difficulty_SSS","Rank_SSS"),"SSS");
        }

        private void StatPortrait(RectTransform card,Art art,float x,float y,float size)
        {
            if (!art.Icon) return;
            StatPicture(card,art.Icon,x+1,y+1,size-2,size-2);
            StatPicture(card,FrameAt(heroFrames,heroFrames?.Length==4?0:1),x,y,size,size);
        }

        private void DrawRanking(float x,string label,Highlight[] results,Color color,bool diamond=false,bool hero=false)
        {
            var card=Tile(label,x,416,410,255,color);
            const TextAlignmentOptions center=TextAlignmentOptions.Center;
            StatText(card,label,9,7,392,39,20,color,center);
            Fill(card,14,46,382,1,Rule);
            var top=results[0];
            StatsHint(card,top.Art,0,47,190,208);
            if (hero) StatPortrait(card,top.Art,47,57,96);
            else FramedIcon(card,top.Art,95,105,96,diamond);
            var name=StatText(card,top.Art.Name??"—",8,158,174,52,24,Ivory,center);
            name.enableWordWrapping=true;
            StatText(card,top.Count==0?"":top.Count==1?"1 run":$"{top.Count:N0} runs",8,211,174,33,20,color,center);
            Fill(card,190,47,219,207,new Color(.025f,.035f,.04f,.38f));
            Fill(card,190,57,1,187,Rule);
            for (int i=1;i<4;i++)
            {
                var row=results[i];
                if (row.Count==0) continue;
                float y=49+(i-1)*68;
                if (i>1) Fill(card,201,y,196,1,Rule);
                StatsHint(card,row.Art,191,y,218,68);
                if (hero) StatPortrait(card,row.Art,201,y+10,48);
                else FramedIcon(card,row.Art,225,y+34,48,diamond);
                var text=StatText(card,row.Art.Name,258,y+3,142,38,17,Ivory);
                text.enableWordWrapping=true;
                StatText(card,row.Count.ToString("N0"),258,y+40,142,24,19,color);
            }
        }

        private void DrawGuild(Totals s)
        {
            var guild=FavoriteGuild(s,out var members);
            var tile=Tile("Most played guild",1294,687,410,159,Orchid);
            StatsHint(tile,guild.Art,0,0,410,159);
            StatText(tile,"MOST PLAYED GUILD",16,9,378,38,21,Orchid,TextAlignmentOptions.Center);
            StatPicture(tile,guild.Art.Icon,10,52,68,85);
            StatText(tile,guild.Art.Name??"—",82,55,162,45,29,Ivory,TextAlignmentOptions.Center);
            StatText(tile,guild.Count>0?$"{guild.Count:N0} hero appearances":"",80,99,166,32,16,Muted,TextAlignmentOptions.Center);
            Fill(tile,253,52,1,84,Rule);
            // Keep both rows above the clipboard credit. Center the last row
            // for guilds with fewer than six playable members.
            const int columns=3, pitch=46;
            int count=Math.Min(members.Count,columns*2);
            for (int i=0;i<count;i++)
            {
                int row=i/columns, rowSize=Math.Min(columns,count-row*columns);
                int x=333-rowSize*pitch/2+i%columns*pitch+2;
                int y=(count<=columns?73:50)+row*pitch;
                StatPortrait(tile,members[i],x,y,42);
                StatsHint(tile,members[i],x,y,42,42);
            }
        }

        private void RenderOverview(Totals s)
        {
            statsHints.Clear();
            LoadStatsSymbols();
            Paint(overview,new Color(.034f,.061f,.065f,1));
            StatText(overview,"GUILDRUN WRAPPED",18,2,1080,46,27,Gold);
            StatText(overview,"DILLYRUN     /     "+s.Battles.ToString("N0")+" BATTLES",1100,2,600,46,18,Muted,
                TextAlignmentOptions.MidlineRight);
            DrawHeroes(s);
            DrawRecords(s);
            DrawRanking(16,"MOST PLAYED ITEM",Favorites("Item",s.Items),Sky);
            DrawRanking(442,"MOST PLAYED RELIC",Favorites("Relic",s.Relics),Amber,diamond:true);
            DrawRanking(868,"MOST CHOSEN STARTING RELIC",Favorites("Relic",s.StartingRelics,starting:true),Orchid,diamond:true);
            DrawRanking(1294,"MOST CHOSEN STARTING HERO",Favorites("Hero",s.StartingHeroes),Jade,hero:true);

            void Counter(float x,string label,long value,Color color,Sprite icon,int best)
            {
                var card=Tile(label,x,687,410,159,color);
                StatText(card,label,16,9,378,38,21,color,TextAlignmentOptions.Center);
                StatPicture(card,icon,30,56,56,56);
                StatText(card,value.ToString("N0"),92,43,295,76,54,Ivory,TextAlignmentOptions.Center);
                StatText(card,$"Most in a run ({best:N0})",16,117,378,31,18,Muted,TextAlignmentOptions.Center);
            }
            var rush=Symbol("Rush");
            var stall=Symbol("Stall");
            Counter(16,"TOTAL RUSHES",s.Rushes,Amber,rush?rush:SummaryIcon(7),s.MostRushes);
            Counter(442,"TOTAL SHARDS GENERATED",s.Shards,Jade,Symbol("Shard","Shard_S"),s.MostShards);
            Counter(868,"TOTAL STALLS",s.Stalls,Sky,stall?stall:SummaryIcon(8),s.MostStalls);
            DrawGuild(s);
        }
    }
}
