using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private readonly List<HistoryHit> statsHints=new();
        private readonly HistoryHit gamesHit=new() { Caption="Games played" }, winsHit=new() { Caption="Wins" };
        private RectTransform breakdownCard;
        private TextMeshProUGUI breakdownTitle,riftCount,sssCount,otherCount;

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
    }
}
