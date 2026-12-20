using System;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using Il2CppEmber.Scopes.Battle.UI.Sidebar;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard;
using Il2CppTMPro;
using UnityEngine;
using Object=UnityEngine.Object;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private InformationSidebarController sidebar;
    private HeroCardView editingCard;
    private float findSidebarAt;
    private RectTransform editHint;
    private TextMeshProUGUI hintLabel,numberStatus;
    private TMP_InputField numberField;
    private Action<int> commitNumber;
    private int numberMinimum;

    private void ClearInspection()
    {
        shownEnemy=pressedEnemy=null;
        shownEnemyCard=null;
        pressedHero=null;
        sidebar=null;
        editingCard=null;
        findSidebarAt=0;
        editHint=null;
        hintLabel=null;
        itemViews.Clear();
        itemBindings.Clear();
    }

    private void ClearEditHint()
    {
        if(editHint && editHint.gameObject.activeSelf) editHint.gameObject.SetActive(false);
    }

    private void EditHint(string message,float width)
    {
        const float height=33;
        if(!editHint)
        {
            editHint=Box(screen,"Edit hint",0,0,width,height);
            Fill(editHint,Ink);
            hintLabel=Label(editHint,message,0,0,width,height,16,Gold,true);
        }
        if(hintLabel.text!=message)
        {
            editHint.sizeDelta=hintLabel.rectTransform.sizeDelta=new Vector2(width,height);
            hintLabel.text=message;
        }
        if(!editHint.gameObject.activeSelf) editHint.gameObject.SetActive(true);
        // Keep the hint separate so H can hide it while the native tooltip
        // stays open, including when the user is holding Shift.
        if(!tooltipOwner) tooltipOwner=Object.FindObjectOfType<AppTooltipController>();
        var p=Cursor;
        float x=p.x-width/2,y=p.y+26;
        var tip=tooltipOwner ? tooltipOwner._tooltipViewRect : null;
        if(tip && tip.gameObject.activeInHierarchy && tooltipOwner._activeRaycastTarget)
        {
            var c=Center(tip);
            float half=tip.rect.height*tip.GetComponentInParent<Canvas>().rootCanvas.scaleFactor*root.rect.height/Screen.height*.5f;
            x=c.x-width/2;
            y=c.y+half+3;
            if(y+height>root.rect.height-6) y=c.y-half-height-3;
        }
        editHint.anchoredPosition=new Vector2(Mathf.Clamp(x,6,root.rect.width-width-6),
            -Mathf.Clamp(y,6,root.rect.height-height-6));
    }

    private static bool VisibleCard(HeroCardView card)=>card && card.gameObject.activeInHierarchy &&
        card._nameText && card._nameText.canvasRenderer.GetInheritedAlpha()>.01f;

    // A stat click belongs to the number picker. Don't let the same release
    // toggle the native card before the editor has finished processing it.
    private static bool AllowCardClick()=>live==null || !live.editing || live.hidden ||
        (live.pressedHero==null && live.commitNumber==null);

    private bool OverCard(HeroCardView card)
    {
        if(!VisibleCard(card)) return false;
        var camera=NativeCamera(card._nameText.rectTransform);
        return OverNative(card.GetComponent<RectTransform>(),camera) || OverNative(card._dynamicBodyTransform,camera) ||
            (card._frontFrame && OverNative(card._frontFrame.rectTransform,camera));
    }

    private bool OverInspectedCard()=>(sidebar && OverCard(sidebar._heroCardView)) || OverEnemyCard();

    private HeroCardView HoveredCard()
    {
        var target=tooltipOwner ? tooltipOwner._activeRaycastTarget : null;
        var card=target ? target.GetComponentInParent<HeroCardView>() : null;
        if(VisibleCard(card)) return card;
        // The party overview also uses HeroCardView, but has no sidebar
        // controller. Its card can still be clicked before a tooltip appears.
        var panel=navigation ? navigation._heroPanelView : null;
        if(panel && panel.isActiveAndEnabled && !panel._isSummary)
        {
            var cards=panel._isReserveShown ? panel._heroesInReserveViews : panel._heroesOnBoardViews;
            if(cards is not null)
                foreach(var candidate in cards)
                    if(OverCard(candidate)) return candidate;
        }
        return sidebar ? sidebar._heroCardView : null;
    }

    private HeroData InspectedHero()=>sidebar ? CardHero(sidebar._heroCardView) : null;

    private HeroData CardHero(HeroCardView card)
    {
        if(!VisibleCard(card)) return null;
        if(card._heroData is {} data)
            return registry.Data.Heroes.TryGetValue(data.HeroId,out var hero)?hero:null;
        // Some placement cards retain just the hero reference. The editor
        // allows a hero only once, so the sheet entry identifies that member.
        if(card._heroRef is {} reference && registry.Data.TryGetHeroData(reference,out var member) &&
            members.ContainsKey(member.HeroId)) return member;
        return null;
    }

    private bool TickInspection()
    {
        if((!sidebar || !tooltipOwner) && Time.unscaledTime>=findSidebarAt)
        {
            findSidebarAt=Time.unscaledTime+1;
            if(!sidebar) sidebar=Object.FindObjectOfType<InformationSidebarController>();
            if(!tooltipOwner) tooltipOwner=Object.FindObjectOfType<AppTooltipController>();
        }
        if(UnityEngine.InputSystem.Mouse.current?.leftButton.wasPressedThisFrame==true)
        {
            pressedHero=null;
            pressedEnemy=null;
        }
        if(InspectEnemyStats()) return popup;
        var card=HoveredCard();
        // Child icons can extend outside the card's layout rect. Test the
        // actual visible controls before using the card to occlude the board.
        if(CardHero(card) is {} hero)
        {
            var camera=NativeCamera(card._nameText.rectTransform);
            if(InspectCardItems(card,hero,camera) || InspectStats(card,hero,camera))
            {
                if(popup) editingCard=card;
                return popup;
            }
        }
        if(!OverCard(card) && InspectItem()) return popup;
        ClearEditHint();
        return false;
    }

    private void EditNumber(string title,string caption,int value,int minimum,Action<int> apply,Action reset=null)
    {
        ClearEditHint();
        ClosePopup();
        editingCard=null;
        numberMinimum=minimum;
        commitNumber=apply;
        var p=Cursor;
        const float w=307,h=146;
        float x=p.x+w+25<root.rect.width?p.x+16:p.x-w-16;
        popup=Box(root,"Edit value",0,0,root.rect.width,root.rect.height);
        Fill(popup,Color.clear);
        Click(popup,ClosePopup);
        panel=Box(popup,title,Mathf.Clamp(x,8,root.rect.width-w-8),
            Mathf.Clamp(p.y-h*.5f,8,root.rect.height-h-8),w,h);
        Fill(panel,Ink,true);
        Frame(panel,Gold);
        var label=Label(panel,title,15,6,w-66,34,19,Ivory);
        label.enableAutoSizing=true;
        label.fontSizeMin=14;
        label.fontSizeMax=19;
        ButtonAt(panel,"X",w-43,7,32,29,ClosePopup);
        numberStatus=Label(panel,caption,15,42,w-30,32,17,Gold);
        numberField=Input(panel,15,83,reset==null?184:109,44,value.ToString(),"0",true);
        if(reset!=null) ButtonAt(panel,"Reset",132,83,70,44,()=>ApplyNumber(reset));
        ButtonAt(panel,"Set",210,83,82,44,CommitNumber,true);
        numberField.onFocusSelectAll=true;
        numberField.Select();
        numberField.ActivateInputField();
    }

    private void CommitNumber()
    {
        if(commitNumber==null || !numberField) return;
        if(!int.TryParse(numberField.text,out int value) || value<numberMinimum)
        {
            numberStatus.text=$"Enter a number of at least {numberMinimum}.";
            return;
        }
        var apply=commitNumber;
        ApplyNumber(()=>apply(value));
    }

    private void ApplyNumber(Action apply)
    {
        var card=editingCard;
        editingCard=null;
        ClosePopup();
        deferred=()=>{
            apply();
            Changed();
            if(!card && sidebar) card=sidebar._heroCardView;
            if(CardHero(card) is {} hero)
                card.SetStatsFromCharacter(hero.Cast<Il2CppEmber.Balancing.SimulationBridge.IReadOnlyCharacter>());
        };
    }
}
