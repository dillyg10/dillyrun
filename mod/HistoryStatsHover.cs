using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppTMPro;
using UnityEngine;
using Object=UnityEngine.Object;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private readonly List<HistoryHit> statsHints=new();
        private readonly HistoryHit gamesHit=new() { Caption="Games played" }, winsHit=new() { Caption="Wins" };
        private RectTransform breakdownCard;
        private TextMeshProUGUI breakdownTitle,riftCount,sssCount,otherCount;
        private RectTransform guildCard;
        private int guildOwner;

        // All tiles use the overview's top-left origin. Keep the same hit
        // objects for the life of the overview so moving within a row is cheap.
        private void StatsHint(RectTransform tile,Art art,float x,float y,float w,float h,int owner=0)
        {
            if (art.Entry==null) return;
            StatsHint(tile,CatalogHit(art,art.Name,owner),x,y,w,h);
        }

        private void StatsHint(RectTransform tile,HistoryHit hit,float x,float y,float w,float h)
        {
            var origin=tile.anchoredPosition;
            hit.Area=new Rect(origin.x+x,y-origin.y,w,h);
            statsHints.Add(hit);
        }

        private HistoryHit StatsHit(Vector2 screen)
        {
            if (copying || !overview || !overview.gameObject.activeInHierarchy ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(overview,screen,null,out var point)) return null;
            point.y=-point.y;
            // Specializations are drawn on top of the corresponding hero row.
            for (int i=statsHints.Count-1;i>=0;i--)
                if (statsHints[i].Area.Contains(point)) return statsHints[i];
            return null;
        }

        private void ShowBreakdown(HistoryHit hit)
        {
            if (!breakdownCard)
            {
                breakdownCard=Box(panel,"Run breakdown",0,0,282,181);
                breakdownCard.anchorMin=breakdownCard.anchorMax=breakdownCard.pivot=new Vector2(.5f,.5f);
                breakdownCard.gameObject.AddComponent<CanvasGroup>().blocksRaycasts=false;
                Fill(breakdownCard,0,0,282,181,new Color(.055f,.065f,.066f,.99f));
                Border(breakdownCard,Rule,1);
                breakdownTitle=StatText(breakdownCard,"",16,6,250,34,20,Gold);
                Fill(breakdownCard,14,44,254,1,Rule);

                TextMeshProUGUI RowValue(string name,float y,Sprite icon)
                {
                    StatPicture(breakdownCard,icon,16,y+5,30,30);
                    StatText(breakdownCard,name,56,y,117,40,19,Ivory);
                    return StatText(breakdownCard,"",173,y,92,40,21,Ivory,TextAlignmentOptions.MidlineRight);
                }
                var rift=Picture("Relic",MatchArchive.RedRift).Icon;
                riftCount=RowValue("Red Rift",50,rift?rift:Symbol("RedRiftLogo_2"));
                sssCount=RowValue("SSS",91,Symbol("Difficulty_SSS","Rank_SSS"));
                otherCount=RowValue("Other",132,Symbol("FightRoom","Warrior_NoFrame"));
            }
            bool wins=hit==winsHit;
            var counts=renderedStats.Breakdown(wins);
            breakdownTitle.text=hit.Caption.ToUpperInvariant();
            breakdownTitle.color=wins ? Jade : Gold;
            riftCount.text=counts.Rift.ToString("N0");
            sssCount.text=counts.Sss.ToString("N0");
            otherCount.text=counts.Other.ToString("N0");
            breakdownCard.gameObject.SetActive(true);
            breakdownCard.SetAsLastSibling();
        }

        private void ShowGuild(Art guild,int id)
        {
            if (guildCard && guildOwner==id)
            {
                guildCard.gameObject.SetActive(true);
                guildCard.SetAsLastSibling();
                return;
            }

            // Use the full playable roster, including heroes absent from this archive.
            var heroes=EmberBalancing.Instance.GetAll<IHeroEntry>();
            int count=heroes.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<IHeroEntry>>().Count;
            var members=new List<Art>();
            for (int i=0;i<count;i++)
            {
                var hero=heroes[i]?.TryCast<HeroEntry>();
                if (hero==null || hero.DisabledInGame || hero._guildID<=0 ||
                    hero.GuildRef is not {} reference || reference.Id.SequentialId!=id) continue;
                members.Add(Picture("Hero",hero.Id.SequentialId));
            }
            members.Sort((a,b)=>StringComparer.CurrentCultureIgnoreCase.Compare(a.Name,b.Name));
            if (guildCard) Object.Destroy(guildCard.gameObject);
            guildOwner=0;
            const int columns=4, pitch=96;
            int rows=(members.Count+columns-1)/columns;
            int width=Math.Max(232,24+Math.Min(members.Count,columns)*pitch), height=66+rows*pitch;
            guildCard=Box(panel,"Guild members",0,0,width,height);
            guildCard.anchorMin=guildCard.anchorMax=guildCard.pivot=new Vector2(.5f,.5f);
            guildCard.gameObject.AddComponent<CanvasGroup>().blocksRaycasts=false;
            Fill(guildCard,0,0,width,height,new Color(.055f,.065f,.066f,.99f));
            Border(guildCard,Rule,1);
            StatPicture(guildCard,guild.Icon,13,8,34,34);
            StatText(guildCard,guild.Name,55,7,width-68,36,22,Ivory);
            Fill(guildCard,12,49,width-24,1,Rule);
            var frame=FrameAt(heroFrames,heroFrames?.Length==4?0:1);
            for (int i=0;i<members.Count;i++)
            {
                int row=i/columns, rowSize=Math.Min(columns,members.Count-row*columns);
                int x=(width-rowSize*pitch)/2+i%columns*pitch, y=58+row*pitch;
                var hero=members[i];
                StatPicture(guildCard,hero.Icon,x+16,y+2,64,64);
                StatPicture(guildCard,frame,x+14,y,68,68);
                StatText(guildCard,hero.Name,x+2,y+68,pitch-4,23,17,Ivory,TextAlignmentOptions.Center);
            }
            guildOwner=id;
        }
    }
}
