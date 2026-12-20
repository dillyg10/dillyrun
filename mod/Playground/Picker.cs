using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard.Elements;
using Il2CppEmber.Balancing.Sheets.Characters;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppEmber.Balancing.Sheets.Characters.Specializations;
using Il2CppEmber.Balancing.Sheets.Abilities.ActiveAbilities;
using Il2CppEmber.Balancing.Sheets.Abilities.PassiveAbilities;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.RankModifiers;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Scopes.Application.UI.Common;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using Il2CppEmber.Scopes.Application.UI.Tooltips.Sources;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard;
using Il2CppEmber.Scopes.GameRun.UI.Navigation;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private RectTransform panel,grid;
    private TMP_InputField search;
    private TextMeshProUGUI pageLabel;
    private int columns,rows,offset,heroContext;
    private float cellWidth;
    private string query;
    private List<Option> source,filtered;
    private readonly List<(RectTransform Rect,Option Option)> hits=new();
    private Action<Option> choose;
    private Option hovering;
    private bool details;
    private AppTooltipController tooltipOwner;
    private TooltipView tooltip;
    private HeroCardView preview;
    private IKeywordParser parser;
    private int pickerRank;
    private int RowHeight=>pickerRank>0 ? 136 : 62;
    private HeroCardAbilityView abilityArt;

    private ItemVisuals itemArt;
    private RelicVisuals relicArt;

    private Sprite RarityBorder(Option option)
    {
        if(option.Entry is ItemEntry item)
        {
            if(!itemArt) itemArt=Resources.FindObjectsOfTypeAll<ItemVisuals>().FirstOrDefault(v=>v && v._rarityFrameSprites?.Length>0);
            if(!itemArt) return null;
            int index=Math.Clamp((int)item.Rarity-1,0,itemArt._rarityFrameSprites.Length-1);
            return itemArt._rarityFrameSprites[index];
        }
        if(option.Entry is RelicEntry relic)
        {
            if(!relicArt && relics && relics._relicViewPrefab) relicArt=relics._relicViewPrefab._visuals;
            if(!relicArt) relicArt=Resources.FindObjectsOfTypeAll<RelicVisuals>().FirstOrDefault(v=>v && v._rarityFrames?.Length>0);
            if(!relicArt) return null;
            foreach(var pair in relicArt._rarityFrames)
                if(pair is not null && pair.Rarity==relic.Rarity && pair.BackgroundSprite) return pair.BackgroundSprite;
            return relicArt._fallbackFrameSprite;
        }
        return null;
    }

    private void Open(string title,IEnumerable<Option> entries,int cols,Action<Option> picked,int hero=0,int rank=0)
    {
        ClosePopup();
        columns=cols;
        pickerRank=rank;
        rows=rank==1?1:rank>0?4:6;
        cellWidth=cols==3 ? 218 : cols==2 ? 204 : 615;
        float w=cellWidth*cols+28,h=rows*RowHeight+154;
        heroContext=hero;
        source=entries.OrderBy(e=>e.Kind!=Kind.None).ThenBy(e=>e.Name,StringComparer.OrdinalIgnoreCase).ToList();
        pendingCounts.Clear();
        if(rank>0)
        {
            PrepareCounts();
            PrepareDescriptions();
        }
        choose=picked;
        var at=Cursor;
        float x=Mathf.Clamp(at.x-w*.5f,14,root.rect.width-w-14);
        float y=Mathf.Clamp(at.y>root.rect.height*.5f?at.y-h-27:at.y+30,12,root.rect.height-h-12);
        popup=Box(root,"Picker",0,0,root.rect.width,root.rect.height);
        Fill(popup,new Color(0,0,0,.07f));
        Click(popup,ClosePopup);
        panel=Box(popup,title,x,y,w,h);
        Fill(panel,Ink,true);
        Frame(panel,Gold);
        Label(panel,title,18,10,w-82,35,19,Ivory);
        ButtonAt(panel,"X",w-49,9,36,35,ClosePopup);
        bool enemies=source is { Count:>0 } && source[0].Kind==Kind.Enemy;
        string prompt=enemies ? "Search enemies" : source.Count>0 && source[0].Kind==Kind.Item
            ? "Search name, stats or description" : "Search name or description";
        search=Input(panel,15,54,w-30,39,"",prompt,false);
        pageLabel=Label(panel,"",65,h-46,w-130,34,16,Gold,true);
        ButtonAt(panel,"<",15,h-46,44,33,()=>Page(-1));
        ButtonAt(panel,">",w-59,h-46,44,33,()=>Page(1));
        query=null;
        Filter();
        search.ActivateInputField();
    }

    private void Filter()
    {
        query=search.text??"";
        var words=query.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
        filtered=source.Where(o=>o.Matches(words,descriptions.TryGetValue(o,out var copy) ? copy.Body : null)).ToList();
        offset=0;
        RenderPage();
    }

    private void Page(int step)
    {
        int size=columns*rows;
        int next=Math.Clamp(offset+step*size,0,Math.Max(0,(filtered.Count-1)/size)*size);
        if(next==offset) return;
        offset=next;
        RenderPage();
    }

    private void RenderPage()
    {
        HidePreview();
        Remove(grid);
        hits.Clear();
        grid=Box(panel,"Results",14,104,cellWidth*columns,rows*RowHeight);
        int end=Math.Min(filtered.Count,offset+columns*rows);
        pageLabel.text=filtered.Count==0 ? "No matches" : $"{offset+1} – {end}   /   {filtered.Count}";
        for(int i=offset;i<end;i++)
        {
            int k=i-offset;
            var option=filtered[i];
            var r=Box(grid,"Option",cellWidth*(k%columns),RowHeight*(k/columns),cellWidth-4,RowHeight-4);
            Fill(r,Well);
            if(pickerRank>0)
            {
                DrawUpgradeRow(r,option);
            }
            else if(option.Kind==Kind.Enemy)
            {
                EnemyPicture(Box(r,"Enemy",4,3,51,51),option);
            }
            else if(option.Icon)
            {
                var border=RarityBorder(option);
                bool relic=option.Kind==Kind.Relic;
                float side=border ? (relic?34:39) : 42;
                if(border)
                {
                    var rim=Fill(Box(r,"Rarity",relic?2:6,relic?2:6,relic?54:46,relic?54:46),Color.white);
                    rim.sprite=border;
                    rim.preserveAspect=true;
                }
                else if(option.Kind==Kind.Item) Frame(Box(r,"Item frame",6,6,46,46),Gold);
                var icon=Fill(Box(r,"Icon",29-side*.5f,29-side*.5f,side,side),Color.white);
                icon.sprite=option.Icon;
                icon.preserveAspect=true;
                if(option.Kind==Kind.Hero && party && party._activeHeroPanel.HeroViews.Length>0)
                {
                    var frames=party._activeHeroPanel.HeroViews[0]._frameSpritesPerRank;
                    if(frames is { Length:>0 })
                    {
                        var rim=Fill(Box(r,"Portrait rim",6,6,46,46),Color.white);
                        rim.sprite=frames[frames.Length>4?1:0];
                        rim.preserveAspect=true;
                    }
                }
            }
            if(pickerRank==0)
            {
                var label=Label(r,option.Name,59,2,cellWidth-70,54,17,Ivory);
                label.enableWordWrapping=true;
                label.enableAutoSizing=true;
                label.fontSizeMin=13;
                label.fontSizeMax=17;
            }
            Click(r,()=>Pick(option));
            hits.Add((r,option));
        }
    }

    private void Pick(Option option)
    {
        if(!popup || choose==null) return;
        var apply=choose;
        ClosePopup();
        deferred=()=>{
            apply(option);
            if(deferred==null && option.Kind!=Kind.Enemy) Changed();
        };
    }

    private void TickPicker()
    {
        if(metaFields!=null)
        {
            if(Keyboard.current is {} keys && (keys.enterKey.wasPressedThisFrame || keys.numpadEnterKey.wasPressedThisFrame)) CommitMeta();
            return;
        }
        if(fightPicker){ TickFights(); return; }
        if(commitNumber!=null)
        {
            if(Keyboard.current is {} k && (k.enterKey.wasPressedThisFrame || k.numpadEnterKey.wasPressedThisFrame))
                CommitNumber();
            return;
        }
        if(shardInput)
        {
            var keyboard=Keyboard.current;
            if(keyboard!=null && (keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame)) CommitShards();
            return;
        }
        if(search.text!=query) Filter();
        if(source is { Count:>0 } && source[0].Kind==Kind.Enemy) RenderNextEnemy();
        float scroll=Mouse.current?.scroll.ReadValue().y??0;
        if(Mathf.Abs(scroll)>.01f && Over(panel)) Page(scroll<0?1:-1);
        Option hit=null;
        foreach(var entry in hits)
            if(Over(entry.Rect)){ hit=entry.Option; break; }
        bool shift=Keyboard.current?.shiftKey.isPressed==true;
        if(hit!=hovering || shift!=details)
        {
            HidePreview();
            hovering=hit;
            details=shift;
            if(hit==null || hit.Kind is Kind.Fight or Kind.None or Kind.Enemy) return;
            try
            {
                if(hit.Kind==Kind.Hero) ShowHero(hit);
                else ShowTooltip(hit);
            }
            catch(Exception ex){ Report(ex); }
        }
        if(preview && preview.gameObject.activeSelf) Float(preview.GetComponent<RectTransform>(),true);
        if(tooltip && tooltip.gameObject.activeSelf) Float(tooltip.GetComponent<RectTransform>(),false);
    }

    private void Float(RectTransform rect,bool card)
    {
        var p=Cursor;
        float w=Math.Max(1,rect.rect.width),h=Math.Max(1,rect.rect.height);
        float scale=Mathf.Min(card?Mathf.Min(1,300/w):1,(root.rect.height-32)/h);
        w*=scale; h*=scale;
        rect.localScale=Vector3.one*scale;
        rect.anchorMin=rect.anchorMax=new Vector2(0,1);
        rect.pivot=new Vector2(0,1);
        float edge=panel.anchoredPosition.x,right=edge+panel.rect.width;
        float x=right+w+16<root.rect.width?right+10:edge>w+18?edge-w-10:p.x>root.rect.width/2?p.x-w-26:p.x+26;
        rect.anchoredPosition=new Vector2(Mathf.Clamp(x,10,root.rect.width-w-10),
            -Mathf.Clamp(p.y-h*.5f,10,root.rect.height-h-10));
    }

    private static void Passive(RectTransform rect)
    {
        var group=rect.GetComponent<CanvasGroup>();
        if(!group) group=rect.gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts=false;
        group.interactable=false;
        group.alpha=1;
    }

    private void ShowHero(Option o)
    {
        if(!preview)
        {
            var nav=Object.FindObjectOfType<HeroPanelView>(true);
            if(!nav || !nav._heroCardPrefab || nav._viewFactory is null)
                throw new InvalidOperationException("The native hero preview is unavailable.");
            preview=nav._viewFactory.Create<HeroCardView>(nav._heroCardPrefab,popup);
        }
        preview.gameObject.SetActive(true);
        preview.SetHero(BaseHero(o.Id));
        preview.Show(true,false);
        preview.SetExpanded(true);
        preview.transform.SetAsLastSibling();
        Passive(preview.GetComponent<RectTransform>());
    }

    private void ShowTooltip(Option o)
    {
        if(!tooltip)
        {
            foreach(var owner in Resources.FindObjectsOfTypeAll<AppTooltipController>())
            {
                if(!owner || !owner._tooltipView || !owner._tooltipConfig) continue;
                tooltipOwner=owner;
                if(owner.gameObject.activeInHierarchy) break;
            }
            if(!tooltipOwner) return;
            var template=tooltipOwner._tooltipView;
            tooltip=Object.Instantiate(template,popup);
            // Unity also clones any sections that were visible at this instant.
            if(template._sections is { } sections && tooltip._sectionsContainer)
                for(int i=0;i<sections.Count;i++)
                {
                    var row=sections[i].Item1;
                    if(!row || row.transform.parent!=template._sectionsContainer) continue;
                    int n=row.transform.GetSiblingIndex();
                    if(n>=tooltip._sectionsContainer.childCount) continue;
                    var copy=tooltip._sectionsContainer.GetChild(n).gameObject;
                    copy.SetActive(false);
                    Object.Destroy(copy);
                }
            parser=(ApplicationKeywordParser.Instance??new ApplicationKeywordParser()).Cast<IKeywordParser>();
        }
        tooltip.gameObject.SetActive(true);
        tooltip.Clear();
        tooltip.ClearTitle();
        tooltip.ClearActiveAbility();
        tooltip.SetDetailsMode(details);
        var config=tooltipOwner._tooltipConfig;
        if(o.Entry is ItemEntry item)
        {
            var tip=new ItemEntryTooltipSource();
            tip.Set(item.Cast<IItemEntry>(),false,false);
            tip.PopulateView(tooltip,config,parser);
        }
        else if(o.Entry is RelicEntry relic)
        {
            var tip=new RelicEntryTooltipSource();
            tip.Set(relic.Cast<IRelicEntry>(),false);
            tip.PopulateView(tooltip,config,parser);
        }
        else
        {
            ShowUpgradeDescription(o);
        }
        tooltip.Show(details);
        tooltip.transform.SetAsLastSibling();
        var rect=tooltip.GetComponent<RectTransform>();
        Passive(rect);
        LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
    }

    private void HidePreview()
    {
        hovering=null;
        if(tooltip) tooltip.gameObject.SetActive(false);
        if(preview) preview.gameObject.SetActive(false);
    }

    private void ClosePopup()
    {
        metaFields=null;
        if(source is { Count:>0 } && source[0].Kind==Kind.Enemy) pending.Clear();
        if(fightPicker) CloseFights();
        commitNumber=null;
        numberField=null;
        Remove(popup);
        if(popup) lastEditFrame=Time.frameCount;
        popup=null; panel=null; grid=null; shardInput=null;
        preview=null; tooltip=null; hovering=null;
        hits.Clear();
        descriptions.Clear();
        source=null; filtered=null; choose=null;
    }
}
