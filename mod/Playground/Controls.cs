using System;
using Il2CppEmber.Scopes.Battle.UI;
using Il2CppEmber.Scopes.GameRun.UI;
using Il2CppEmber.Scopes.GameRun.UI.ChunkUI;
using Il2CppEmber.Scopes.GameRun.UI.Navigation;
using Il2CppEmber.Scopes.GameRun.Player.Services;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace Dillyrun.Playground;

internal sealed class ClearHold
{
    private const float Duration=2f;
    private float? started;
    internal float Progress {get;private set;}

    internal void Reset()
    {
        started=null;
        Progress=0;
    }

    internal bool Update(float now,bool pressed,bool held,bool allowed)
    {
        // Re-entering with the mouse down must never resume a cancelled hold.
        if(!allowed || !held){ Reset(); return false; }
        if(pressed) started=now;
        if(!started.HasValue) return false;
        Progress=Math.Clamp((now-started.Value)/Duration,0f,1f);
        if(Progress<1) return false;
        started=null;
        return true;
    }
}

internal sealed partial class Editor
{
    private RectTransform root, popup, delete, screen, fightControls;
    private RectTransform challengePanel;
    private Vector2 bannerOffset, bannerPosition;
    private TMP_FontAsset font;
    private readonly System.Collections.Generic.List<(TMP_InputField Field,RectTransform Caret)> carets=new();
    private TextMeshProUGUI notice;
    private float noticeUntil;
    private readonly Color Ink=new(.055f,.075f,.078f,.985f), Jade=new(.085f,.30f,.24f,.98f),
        Well=new(.105f,.14f,.14f,.99f), Gold=new(.88f,.76f,.46f), Rule=new(.47f,.45f,.34f),
        Ivory=new(.97f,.94f,.83f), Mint=new(.49f,.91f,.71f);
    private Vector2 MousePoint=>Mouse.current==null ? Vector2.zero : Mouse.current.position.ReadValue();
    private Vector2 Point(Vector2 pixels)=>new(pixels.x*root.rect.width/Screen.width,(Screen.height-pixels.y)*root.rect.height/Screen.height);
    private Vector2 Cursor=>Point(MousePoint);
    private bool Over(RectTransform r)=>r && r.gameObject.activeInHierarchy &&
        RectTransformUtility.RectangleContainsScreenPoint(r,MousePoint,null);

    // Our own controls are screen overlays. Guildrun's HUD can instead be
    // projected by a UI camera, including the equipment above units.
    private static Camera NativeCamera(RectTransform target)
    {
        var canvas=target.GetComponentInParent<Canvas>()?.rootCanvas;
        return canvas && canvas.renderMode!=RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
    }

    private bool OverNative(RectTransform r,Camera camera)=>r && r.gameObject.activeInHierarchy &&
        RectTransformUtility.RectangleContainsScreenPoint(r,MousePoint,camera);

    private static void Remove(RectTransform rect)
    {
        if(!rect) return;
        rect.gameObject.SetActive(false);
        Object.Destroy(rect.gameObject);
    }

    private static RectTransform Box(Transform parent,string name,float x,float y,float w,float h)
    {
        var go=new GameObject(name,new Il2CppReferenceArray<Il2CppSystem.Type>(
            new[]{Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>()}));
        var rect=go.GetComponent<RectTransform>();
        if(parent) rect.SetParent(parent,false);
        rect.anchorMin=rect.anchorMax=rect.pivot=new Vector2(0,1);
        rect.sizeDelta=new Vector2(w,h);
        rect.anchoredPosition=new Vector2(x,-y);
        return rect;
    }

    private static Image Fill(RectTransform r,Color color,bool raycast=false)
    {
        var image=r.gameObject.AddComponent<Image>();
        image.color=color;
        image.raycastTarget=raycast;
        return image;
    }

    private static void Frame(RectTransform r,Color color)
    {
        float w=r.sizeDelta.x,h=r.sizeDelta.y;
        Fill(Box(r,"Top",0,0,w,1),color);
        Fill(Box(r,"Base",0,h-1,w,1),color);
        Fill(Box(r,"Left",0,0,1,h),color);
        Fill(Box(r,"Right",w-1,0,1,h),color);
    }

    private TextMeshProUGUI Label(Transform parent,string text,float x,float y,float w,float h,
        float size,Color color,bool center=false)
    {
        var label=Box(parent,"Label",x,y,w,h).gameObject.AddComponent<TextMeshProUGUI>();
        label.font=font;
        label.fontSize=size;
        label.alignment=center ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineLeft;
        label.raycastTarget=false;
        label.enableWordWrapping=false;
        label.overflowMode=TextOverflowModes.Ellipsis;
        label.richText=false;
        label.color=color;
        label.text=text;
        return label;
    }

    private Button Click(RectTransform r,Action action)
    {
        var graphic=r.GetComponent<Image>();
        graphic.raycastTarget=true;
        var b=r.gameObject.AddComponent<Button>();
        b.targetGraphic=graphic;
        var colors=b.colors;
        colors.normalColor=Color.white;
        colors.highlightedColor=new Color(1.6f,1.9f,1.65f);
        colors.selectedColor=Color.white;
        colors.fadeDuration=.06f;
        b.colors=colors;
        b.onClick.AddListener((UnityAction)(Action)(()=>{
            if(live!=this || reloading) return;
            try { action(); }
            catch(Exception ex){ Report(ex); }
        }));
        return b;
    }

    private RectTransform ButtonAt(Transform p,string text,float x,float y,float w,float h,Action click,bool strong=false)
    {
        var r=Box(p,text,x,y,w,h);
        Fill(r,strong?Jade:Well);
        Frame(r,strong?Gold:Rule);
        Label(r,text,3,0,w-6,h,18,Ivory,true);
        Click(r,click);
        return r;
    }

    private TMP_InputField Input(Transform p,float x,float y,float w,float h,string value,string hint,bool numeric)
    {
        var r=Box(p,"Input",x,y,w,h);
        var bg=Fill(r,new Color(.025f,.045f,.044f),true);
        Frame(r,Rule);
        var viewport=Box(r,"Viewport",8,0,w-16,h);
        viewport.gameObject.AddComponent<RectMask2D>();
        var label=Label(viewport,"",0,0,w-16,h,17,Ivory);
        label.overflowMode=TextOverflowModes.Overflow;
        var placeholder=Label(viewport,hint,0,0,w-16,h,16,new Color(.65f,.7f,.66f));
        var input=r.gameObject.AddComponent<TMP_InputField>();
        input.targetGraphic=bg;
        input.textViewport=viewport;
        input.textComponent=label;
        input.placeholder=placeholder;
        input.fontAsset=font;
        input.pointSize=17;
        input.lineType=TMP_InputField.LineType.SingleLine;
        input.characterLimit=numeric ? 7 : 100;
        if(numeric)
        {
            input.characterValidation=TMP_InputField.CharacterValidation.Digit;
            // The caret generated by TMP can end up behind this canvas's
            // viewport. Keep text editing native and draw only the indicator.
            var caret=Box(viewport,"Caret",0,(h-20)/2,2,20);
            Fill(caret,Gold);
            caret.gameObject.SetActive(false);
            carets.Add((input,caret));
        }
        input.customCaretColor=true;
        input.caretColor=numeric?Color.clear:Gold;
        input.caretWidth=2;
        input.caretBlinkRate=.8f;
        input.selectionColor=new Color(.34f,.79f,.65f,.34f);
        input.onFocusSelectAll=false;
        input.onSelect.AddListener((UnityAction<string>)(Action<string>)(_=>activeInput=input));
        input.onDeselect.AddListener((UnityAction<string>)(Action<string>)(_=>{
            if(activeInput==input) activeInput=null;
            lastEditFrame=Time.frameCount;
        }));
        input.text=value;
        return input;
    }

    private void TickCarets()
    {
        for(int i=carets.Count-1;i>=0;i--)
        {
            var (input,caret)=carets[i];
            if(!input || !caret) { carets.RemoveAt(i); continue; }
            bool show=input.isFocused && (Time.unscaledTime%1f<.64f ||
                Mouse.current?.leftButton.isPressed==true || Keyboard.current?.anyKey.isPressed==true);
            if(caret.gameObject.activeSelf!=show) caret.gameObject.SetActive(show);
            if(!show) continue;
            var text=input.textComponent;
            int at=Math.Min(input.caretPosition,text.textInfo.characterCount);
            float advance=at>0?text.textInfo.characterInfo[at-1].xAdvance:0;
            float x=text.rectTransform.anchoredPosition.x+advance;
            caret.anchoredPosition=new Vector2(Math.Clamp(x,0,Math.Max(0,input.textViewport.rect.width-2)),caret.anchoredPosition.y);
        }
    }

    private void NewRoot()
    {
        var template=field._startBattleButton.GetComponentInChildren<TextMeshProUGUI>(true);
        if(!template) template=Object.FindObjectOfType<TextMeshProUGUI>();
        font=template.font;
        root=Box(null,"DillyRun.Playground",0,0,1920,1080);
        var canvas=root.gameObject.AddComponent<Canvas>();
        canvas.renderMode=RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder=30100;
        var scaler=root.gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution=new Vector2(1920,1080);
        scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
        root.gameObject.AddComponent<GraphicRaycaster>();
        screen=Box(root,"Editor",0,0,0,0);
        screen.anchorMax=Vector2.one;
        screen.anchorMin=Vector2.zero;
        screen.offsetMin=screen.offsetMax=Vector2.zero;
    }

    private RectTransform leaveButton,clearButton,clearFill,hideButton,shardButton;
    private TextMeshProUGUI clearLabel;
    private readonly ClearHold clearHold=new();
    private TMP_InputField activeInput,shardInput;
    private BasicInfoUIPanelController basicInfo;
    private NavigationUIController navigation;
    private BattleTimerController timer;
    private int lastEditFrame=-10;
    private bool hidden;
    private bool Typing=>(activeInput && activeInput.isFocused) || Time.frameCount-lastEditFrame<=1;

    private static bool AllowFeedback()=>live==null || !live.editing || (!live.Typing && !live.popup);

    private static bool AllowNavigation()
    {
        if(live==null || !live.editing) return true;
        return !live.Typing && !live.popup && live.enemyDrag==null && Keyboard.current?.hKey.isPressed!=true;
    }

    private void ToggleControls()
    {
        if(popup || (!hidden && deletion!=null) || enemyDrag!=null) return;
        pressedUpgrade=pressedRemove=null;
        pressedHero=null;
        pressedEnemy=pendingEnemy=null;
        ClearEditHint();
        hidden=!hidden;
        screen.gameObject.SetActive(!hidden);
        if(hidden) RestoreBanner();
        refreshAt=0;
    }

    private void PositionButtons()
    {
        float w=root.rect.width,h=root.rect.height;
        if(!basicInfo) basicInfo=Object.FindObjectOfType<BasicInfoUIPanelController>();
        if(!navigation) navigation=Object.FindObjectOfType<NavigationUIController>();
        if(!timer) timer=Object.FindObjectOfType<BattleTimerController>();
        var clock=timer && timer._timerText ? Center(timer._timerText.rectTransform) : new Vector2(w/2,65);
        var rewind=basicInfo && basicInfo._stabilizerImage ? Center(basicInfo._stabilizerImage.rectTransform) : new Vector2(w/2+340,30);
        var coin=basicInfo && basicInfo._currentGoldText ? Center(basicInfo._currentGoldText.rectTransform) : new Vector2(w/2-305,30);
        fightControls.anchoredPosition=new Vector2(clock.x-98,-clock.y-28);
        PositionBanner();
        leaveButton.anchoredPosition=new Vector2(rewind.x+105,-Math.Max(5,rewind.y-19));
        clearButton.anchoredPosition=leaveButton.anchoredPosition+new Vector2(leaveButton.sizeDelta.x+10,0);
        shardButton.anchoredPosition=new Vector2(coin.x-62,-Math.Max(4,coin.y-22));
        if(navigation && navigation._showFeedbackPanelButton)
        {
            var feedback=navigation._showFeedbackPanelButton.GetComponent<RectTransform>();
            var p=Center(feedback);
            float width=feedback.rect.width*feedback.GetComponentInParent<Canvas>().rootCanvas.scaleFactor*w/Screen.width;
            hideButton.anchoredPosition=new Vector2(p.x-width/2-122,-p.y+20);
        }
        else hideButton.anchoredPosition=new Vector2(w-387,-h+60);
        PositionToolbar();
    }

    private void RestoreBanner()
    {
        if(challengePanel && challengePanel.anchoredPosition==bannerPosition)
            challengePanel.anchoredPosition-=bannerOffset;
        bannerOffset=Vector2.zero;
        challengePanel=null;
    }

    private void PositionBanner()
    {
        if(hidden || setup.Rule==0) return;
        if(!challengePanel)
        {
            var view=Object.FindObjectOfType<ChallengePanelView>();
            if(!view) return;
            challengePanel=view.GetComponent<RectTransform>();
            bannerOffset=Vector2.zero;
        }
        if(!challengePanel || !challengePanel.gameObject.activeInHierarchy ||
            challengePanel.parent.TryCast<RectTransform>() is not { } parent) return;
        // Compare in screen pixels so different HUD and editor canvas scales
        // still leave a gap. Never accumulate the offset across refreshes.
        var camera=NativeCamera(challengePanel);
        var top=RectTransformUtility.WorldToScreenPoint(camera,challengePanel.TransformPoint(
            new Vector2(challengePanel.rect.center.x,challengePanel.rect.yMax)));
        var bottom=RectTransformUtility.WorldToScreenPoint(null,fightControls.TransformPoint(
            new Vector2(fightControls.rect.center.x,fightControls.rect.yMin-10)));
        if(top.y<=bottom.y+.5f) return;
        if(!RectTransformUtility.ScreenPointToLocalPointInRectangle(parent,top,camera,out var from) ||
            !RectTransformUtility.ScreenPointToLocalPointInRectangle(parent,new Vector2(top.x,bottom.y),camera,out var to)) return;
        if(challengePanel.anchoredPosition!=bannerPosition) bannerOffset=Vector2.zero;
        bannerOffset+=to-from;
        challengePanel.anchoredPosition+=to-from;
        bannerPosition=challengePanel.anchoredPosition;
    }

    private void EditShards()
    {
        ClosePopup();
        popup=Box(root,"Edit shards",0,0,root.rect.width,root.rect.height);
        Fill(popup,Color.clear);
        Click(popup,ClosePopup);
        panel=Box(popup,"Shard balance",shardButton.anchoredPosition.x-40,63,226,98);
        Fill(panel,Ink,true);
        Frame(panel,Gold);
        Label(panel,"SHARDS",14,5,130,34,18,Ivory);
        ButtonAt(panel,"X",184,7,32,29,ClosePopup);
        shardInput=Input(panel,14,44,128,40,setup.Shards.ToString(),"0",true);
        ButtonAt(panel,"Set",149,44,63,40,CommitShards,true);
        shardInput.Select();
        shardInput.ActivateInputField();
    }

    private void CommitShards()
    {
        if(!shardInput || !int.TryParse(shardInput.text,out int value) || value<0) return;
        flow._playerService.Cast<PlayerService>().Data.CurrentShards.Value=value;
        setup.Shards=value;
        ClosePopup();
        flow._effectsService.RefreshConstantEffects();
        SaveLayout();
    }

    private bool TickClear()
    {
        var left=Mouse.current?.leftButton;
        bool hover=!hidden && !popup && deletion==null && enemyDrag==null && !ArenaBusy && Application.isFocused && Over(clearButton);
        float previous=clearHold.Progress;
        bool done=clearHold.Update(Time.unscaledTime,left?.wasPressedThisFrame==true,left?.isPressed==true,hover);
        if(previous!=clearHold.Progress)
            clearFill.sizeDelta=new Vector2((clearButton.sizeDelta.x-2)*clearHold.Progress,clearButton.sizeDelta.y-2);
        string caption=hover ? "Hold 2s" : "Clear";
        if(clearLabel.text!=caption) clearLabel.text=caption;
        if(done) deferred=ClearTeam;
        return done;
    }

    private void BuildUI()
    {
        NewRoot();
        fightControls=ButtonAt(screen,"CHANGE FIGHT",0,0,196,39,OpenFights,true);
        leaveButton=ButtonAt(screen,"Leave",0,0,106,38,()=>deferred=Exit);
        leaveButton.GetComponent<Image>().color=new Color(.54f,.105f,.085f);
        // No onClick handler. Only a continuous press can clear the roster.
        clearButton=Box(screen,"Clear",0,0,106,38);
        Fill(clearButton,new Color(.19f,.20f,.21f,.98f),true);
        clearFill=Box(clearButton,"Hold progress",1,1,0,36);
        Fill(clearFill,new Color(.43f,.45f,.46f));
        Frame(clearButton,new Color(.62f,.63f,.63f));
        clearLabel=Label(clearButton,"Clear",3,0,100,38,18,Ivory,true);
        hideButton=ButtonAt(screen,"Hide (H)",0,0,112,40,ToggleControls);
        hideButton.GetComponent<Image>().color=new Color(.09f,.125f,.12f,.93f);
        shardButton=Box(screen,"Edit current shards",0,0,105,44);
        Fill(shardButton,Color.clear);
        Click(shardButton,EditShards);
        BuildToolbar();
        PositionButtons();
        delete=Box(screen,"Delete",-142,22,284,82);
        delete.anchorMin=delete.anchorMax=new Vector2(.5f,1);
        Fill(delete,new Color(.4f,.085f,.08f,.97f),true);
        Frame(delete,new Color(1,.54f,.42f));
        Label(delete,"DELETE",0,0,284,82,25,Ivory,true);
        delete.gameObject.SetActive(false);
        notice=Label(screen,"",-430,setup.Rule==0 ? 145 : 222,860,46,18,Gold,true);
        notice.rectTransform.anchorMin=notice.rectTransform.anchorMax=new Vector2(.5f,1);
    }

    private void Notice(string message)
    {
        if(!notice) return;
        notice.text=message;
        noticeUntil=Time.unscaledTime+5;
    }

    private void ClearUI()
    {
        RestoreBanner();
        CancelEnemyDrag();
        clearHold.Reset();
        ClosePopup();
        pressedRemove=pressedUpgrade=null;
        ClearInspection();
        activeInput=shardInput=null;
        timer=null; basicInfo=null; navigation=null;
        hidden=false;
        equipped.Clear();
        carets.Clear();
        Remove(root);
        root=null; screen=null; deletion=null; dragFrame=-10;
        controls.Clear();
        relicAdd=null; party=null; bag=null; relics=null;
        refreshAt=0;
    }

    private Vector2 Center(RectTransform target)
    {
        return Point(RectTransformUtility.WorldToScreenPoint(NativeCamera(target),target.TransformPoint(target.rect.center)));
    }
}
