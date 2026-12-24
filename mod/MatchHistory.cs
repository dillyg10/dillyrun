using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Il2CppEmber.Scopes.MainMenu.UI;
using Il2CppEmber.Scopes.GameRun.UI.Navigation;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private HistoryWindow history, parkedHistory;
    private HistoryPosition? historyReturn;
    private Button mainHistoryButton;
    private MatchArchive historyArchive;
    private CancellationTokenSource historyCancel;
    private Task<MatchArchive.Page> historyLoad;
    private int historyCloseFrame = -1;

    private void SetupHistory()
    {
        try
        {
            historyArchive = new MatchArchive(Path.Combine(Application.dataPath,"Logs"),
                Path.Combine(Path.GetDirectoryName(Application.dataPath),"UserData","DillyRun"),record:true);
            historyCancel = new CancellationTokenSource();
            RefreshHistory();
            InstallHistoryRecorder();
            Patch(typeof(MainMenuUIController),"OnStart",nameof(HistoryMainMenu));
            Patch(typeof(NavigationUIController),"SetSettingsPanelActive",nameof(HistoryPauseMenu));
            foreach (var type in new[] { typeof(MainMenuUIController), typeof(NavigationUIController) })
                HarmonyInstance.Patch(AccessTools.DeclaredMethod(type,"UpdateInput"),prefix:Hook(nameof(HistoryMenuInput)));
        }
        catch (Exception ex) { LoggerInstance.Warning($"Match history menu setup failed: {ex}"); }
    }

    private static bool HistoryMenuInput() => instance == null ||
        (instance.history == null && instance.historyCloseFrame != Time.frameCount);

    private static void HistoryMainMenu(MainMenuUIController __instance)
    {
        try { instance?.AddHistoryButton(__instance._settingsButton,__instance._quitButton); }
        catch (Exception ex) { instance?.LoggerInstance.Warning($"Main menu history: {ex}"); }
    }

    private static void HistoryPauseMenu(NavigationUIController __instance, bool __0)
    {
        if (!__0) return;
        try
        {
            var menu = __instance._settingsPanelView;
            if (menu) instance?.AddHistoryButton(menu.SettingsButton,menu.QuitToMenuButton,fromRun:true);
        }
        catch (Exception ex) { instance?.LoggerInstance.Warning($"Pause menu history: {ex}"); }
    }

    private void AddHistoryButton(Button skin,Button neighbor,bool fromRun=false)
    {
        if (!skin || skin.transform.parent.Find("DillyRun.HistoryLink") ||
            (neighbor && neighbor.transform.Find("DillyRun.HistoryLink")) || skin.transform.Find("DillyRun.HistoryLink")) return;
        var source = skin.GetComponent<RectTransform>();
        var group = source.parent.GetComponent<VerticalLayoutGroup>();
        bool insert = group && group.enabled;
        var parent = insert ? source.parent.GetComponent<RectTransform>() : neighbor ? neighbor.GetComponent<RectTransform>() : source;
        var template = skin.GetComponentInChildren<TextMeshProUGUI>(true);
        if (!template && neighbor) template = neighbor.GetComponentInChildren<TextMeshProUGUI>(true);
        if (!template) template = skin.GetComponentInParent<Canvas>().GetComponentInChildren<TextMeshProUGUI>(true);
        if (!template) return;
        var rect = CreateRect("DillyRun.HistoryLink",parent).GetComponent<RectTransform>();
        var layout = rect.gameObject.AddComponent<LayoutElement>();
        float wide = Mathf.Max(244,source.rect.width), high = Mathf.Clamp(source.rect.height,48,76);
        rect.sizeDelta = new Vector2(wide,high);
        if (insert)
        {
            rect.SetSiblingIndex(source.GetSiblingIndex());
            layout.minHeight = high;
            layout.preferredHeight = high;
            layout.preferredWidth = wide;
        }
        else
        {
            layout.ignoreLayout = true;
            // Fixed-position menus have no layout pass. Follow the final native
            // button so the link stays in its column at any canvas scale.
            rect.anchorMin = rect.anchorMax = new Vector2(.5f,0);
            rect.pivot = new Vector2(.5f,1);
            rect.anchoredPosition = new Vector2(0,-12);
        }
        var btn = HistoryButton(rect,template,"MATCH HISTORY");
        var label=btn.GetComponentInChildren<TextMeshProUGUI>();
        label.fontSize=template.fontSize;
        label.fontStyle=template.fontStyle;
        if (!fromRun) mainHistoryButton=btn;
        btn.onClick.AddListener((UnityAction)(Action)(() => OpenHistory(btn,template,fromRun)));
    }

    private static Button HistoryButton(RectTransform rect,TextMeshProUGUI template,string text)
    {
        Paint(rect,new Color(.10f,.30f,.26f,.99f));
        Border(rect,new Color(.79f,.74f,.54f,.82f),1);
        var control = rect.gameObject.AddComponent<Button>();
        control.targetGraphic = rect.GetComponent<Image>();
        var tint = control.colors;
        tint.highlightedColor = new Color(1.35f,1.65f,1.5f);
        tint.selectedColor = Color.white;
        tint.pressedColor = new Color(.76f,1.25f,1);
        tint.fadeDuration = .08f;
        control.colors=tint;
        var label = CreateLabel(rect,template,21);
        Stretch(label.rectTransform);
        label.alignment=TextAlignmentOptions.Center;
        label.color=new Color(.98f,.95f,.83f);
        label.enableWordWrapping=false;
        label.text=text;
        return control;
    }

    private void RefreshHistory()
    {
        if (historyLoad!=null && !historyLoad.IsCompleted) return;
        var archive=historyArchive;
        var cancel=historyCancel.Token;
        historyLoad=Task.Run(()=> { lock(archive) return archive.Refresh(cancel); },cancel);
    }

    private void OpenHistory(Button trigger,TextMeshProUGUI template,bool fromRun)
    {
        if (history != null) return;
        var position=fromRun ? null : historyReturn;
        if (!fromRun) historyReturn=null;
        try
        {
            if (parkedHistory!=null && parkedHistory.Root && parkedHistory.Owner==trigger)
            {
                history=parkedHistory;
                parkedHistory=null;
                history.Root.SetActive(true);
            }
            else
            {
                DiscardParkedHistory();
                history = new HistoryWindow(this,trigger,template);
                history.Build();
            }
            history.SetLaunchContext(fromRun);
            if (position is {} saved) history.RestorePosition(saved);
            RefreshHistory();
        }
        catch (Exception ex)
        {
            LoggerInstance.Warning($"Could not open match history: {ex}");
            CloseHistory();
            DiscardParkedHistory();
        }
    }

    private void CloseHistory()
    {
        if (history==null) return;
        history.CancelLaunch();
        historyCloseFrame = Time.frameCount;
        if (history.Root)
        {
            history.Root.SetActive(false);
            parkedHistory=history;
        }
        history = null;
    }

    private void DiscardParkedHistory()
    {
        parkedHistory?.ReleasePictures();
        if (parkedHistory!=null && parkedHistory.Root) Object.Destroy(parkedHistory.Root);
        parkedHistory=null;
    }

    private bool UpdateHistory()
    {
        // The old menu and its canvas are destroyed when the battle opens.
        // Wait for the new menu's own button and the end of the scope switch.
        if (history==null && historyReturn!=null && Playground.Host.AtMainMenu &&
            mainHistoryButton && mainHistoryButton.isActiveAndEnabled)
        {
            OpenHistory(mainHistoryButton,mainHistoryButton.GetComponentInChildren<TextMeshProUGUI>(true),false);
            return true;
        }
        if (history == null) return false;
        try
        {
            if (!history.Root || !history.Owner || !history.Owner.isActiveAndEnabled)
                CloseHistory();
            else if (Keyboard.current?.escapeKey.wasPressedThisFrame==true || Gamepad.current?.buttonEast.wasPressedThisFrame==true)
            {
                if (!history.DismissFilter()) CloseHistory();
            }
            else history.Update();
        }
        catch (Exception ex) { LoggerInstance.Warning($"Match history: {ex}"); CloseHistory(); DiscardParkedHistory(); }
        return true;
    }

    private sealed partial class HistoryWindow
    {
        private const float Width=1672, Height=148;
        private float ViewHeight=>advancedOpen ? 738 : 800;
        private static readonly Color Ivory=new(.97f,.94f,.82f), Gold=new(.94f,.80f,.47f),
            Muted=new(.75f,.79f,.72f), Rule=new(.74f,.72f,.56f,.42f);
        private readonly UtilityMod mod;
        private readonly TextMeshProUGUI font;
        internal readonly Button Owner;
        internal GameObject Root;
        private RectTransform panel,viewport,content,details;
        private ScrollRect scroll;
        private TextMeshProUGUI status, count, tip;
        private List<MatchArchive.Run> runs;
        private readonly List<Row> pool=new();
        private int expanded=-1;
        private float reveal, target;
        private MatchArchive.Page page;
        private Task<MatchArchive.Page> pageLoad;
        private TextMeshProUGUI loadingMore;
        private float retryAfter;
        private RectTransform endOfRun;
        private const float EndHeight=42;

        internal HistoryWindow(UtilityMod mod,Button owner,TextMeshProUGUI font)
        { this.mod=mod; Owner=owner; this.font=font; }

        private static RectTransform Box(Transform parent,string name,float x,float y,float w,float h)
        {
            var r = CreateRect(name,parent).GetComponent<RectTransform>();
            r.anchorMin=r.anchorMax=r.pivot=new Vector2(0,1);
            r.anchoredPosition=new Vector2(x,-y);
            r.sizeDelta=new Vector2(w,h);
            return r;
        }

        private static Image Fill(Transform parent,float x,float y,float w,float h,Color color)
        {
            var img = Box(parent,"Fill",x,y,w,h).gameObject.AddComponent<Image>();
            img.color=color; img.raycastTarget=false;
            return img;
        }

        private TextMeshProUGUI Text(Transform parent,string value,float x,float y,float w,float h,
            int size,Color ink,TextAlignmentOptions align=TextAlignmentOptions.MidlineLeft)
        {
            var label=CreateLabel(parent,font,size);
            var r=label.rectTransform;
            r.anchorMin=r.anchorMax=r.pivot=new Vector2(0,1);
            r.anchoredPosition=new Vector2(x,-y);
            r.sizeDelta=new Vector2(w,h);
            label.alignment=align;
            label.color=ink;
            label.enableWordWrapping=false;
            label.text=value;
            return label;
        }

        internal void Build()
        {
            Root=CreateRect("DillyRun.MatchHistory",null);
            var canvas=Root.AddComponent<Canvas>();
            canvas.renderMode=RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder=31000;
            var scaler=Root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution=new Vector2(1920,1080);
            scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
            Root.AddComponent<GraphicRaycaster>();
            Paint(Area(Root.transform,"Backdrop",0,0,1,1),new Color(.01f,.025f,.026f,.89f));
            panel=Area(Root.transform,"History",.5f,.5f,0,0);
            panel.sizeDelta=new Vector2(1760,970);
            Paint(panel,new Color(.056f,.077f,.077f,.995f));
            Border(panel,Rule,2);
            BuildStatsTabs();
            count=Text(historyToolbar,"",1160,23,348,50,19,Muted,TextAlignmentOptions.MidlineRight);
            var close=HistoryButton(Box(panel,"Close",1534,22,188,48),font,"CLOSE   ×");
            close.onClick.AddListener((UnityAction)(Action)mod.CloseHistory);
            header=Box(panel,"Columns",0,0,1760,138);
            Fill(header,36,88,1688,1,Rule);
            Text(header,"RUN",56,92,150,41,17,Gold);
            Text(header,"PARTY   /   RESERVE",273,92,580,41,17,Gold);
            Text(header,"RELICS",1130,92,270,41,17,Gold);
            Text(header,"COUNTERS",1548,92,155,41,17,Gold);
            viewport=Box(panel,"Viewport",36,138,Width,ViewHeight);
            Paint(viewport,Color.clear);
            viewport.gameObject.AddComponent<RectMask2D>();
            content=Box(viewport,"Runs",0,0,Width,ViewHeight);
            loadingMore=Text(content,"Loading…",0,0,Width,60,20,Muted,TextAlignmentOptions.Center);
            loadingMore.gameObject.SetActive(false);
            details=Box(content,"Fight list",0,0,Width,0);
            details.gameObject.AddComponent<RectMask2D>();
            endOfRun=Box(details,"End of run",0,0,Width,EndHeight);
            Fill(endOfRun,18,16,731,1,Rule);
            Text(endOfRun,"END OF RUN",750,0,172,32,16,Gold,TextAlignmentOptions.Center);
            Fill(endOfRun,923,16,731,1,Rule);
            scroll=viewport.gameObject.AddComponent<ScrollRect>();
            scroll.viewport=viewport;
            scroll.content=content;
            scroll.horizontal=false;
            scroll.movementType=ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity=60;
            rail=Box(panel,"Scroll rail",1717,138,10,ViewHeight);
            Paint(rail,new Color(.15f,.19f,.18f));
            var handle=Area(rail,"Thumb",0,0,1,1);
            Paint(handle,new Color(.82f,.75f,.50f));
            var bar=rail.gameObject.AddComponent<Scrollbar>();
            bar.direction=Scrollbar.Direction.BottomToTop;
            bar.handleRect=handle;
            bar.targetGraphic=handle.GetComponent<Image>();
            scroll.verticalScrollbar=bar;
            status=Text(panel,"Loading match history…",45,400,1670,100,26,Ivory,TextAlignmentOptions.Center);
            BuildSearch();
            var bubble=Box(panel,"Icon details",0,0,280,42);
            Paint(bubble,new Color(.065f,.070f,.070f,.99f));
            bubble.GetComponent<Image>().raycastTarget=false;
            Border(bubble,Rule,1);
            tip=Text(bubble,"",10,0,260,42,18,Ivory,TextAlignmentOptions.Center);
            tip.enableWordWrapping=true;
            bubble.gameObject.SetActive(false);
        }

        private void Expand(int index)
        {
            if (expanded==index && target>0) { target=0; return; }
            float offset=content.anchoredPosition.y;
            if (expanded>=0 && expanded<index) offset-=reveal;
            expanded=index;
            target=runs[index].Fights.Count*Height+EndHeight;
            endOfRun.anchoredPosition=new Vector2(0,EndHeight-target);
            reveal=0;
            scroll.StopMovement();
            content.anchoredPosition=new Vector2(0,Mathf.Max(0,offset));
            details.anchoredPosition=new Vector2(0,-(index+1)*Height);
        }

        private void LoadMore()
        {
            if (pageLoad!=null || Time.unscaledTime<retryAfter) return;
            int index=runs.Count/MatchArchive.PageSize;
            var archive=mod.historyArchive;
            var cancel=mod.historyCancel.Token;
            loadingMore.text="Loading…";
            var selection=matches;
            pageLoad=Task.Run(()=>HistorySearch.ReadPage(archive,selection,index,cancel),cancel);
        }

        private void ResetFeed(MatchArchive.Page value)
        {
            if ((page==null || page.Total==0) && value.Total>0) LoadArt();
            page=value;
            StartSearchIndex();
            ResetRows(null);
        }

        private void ResetRows(HistorySearch.Match[] selection,List<MatchArchive.Run> loaded=null)
        {
            matches=selection;
            pageLoad=null;
            runs=loaded ?? (matches==null ? new List<MatchArchive.Run>(page.Runs) : new());
            ClearSpecializations();
            retryAfter=0;
            expanded=-1;
            reveal=target=0;
            details.sizeDelta=new Vector2(Width,0);
            scroll.StopMovement();
            content.anchoredPosition=Vector2.zero;
            content.sizeDelta=new Vector2(Width,ViewHeight);
            foreach (var row in pool) { row.Index=-1; row.Used=false; row.Rect.gameObject.SetActive(false); }
            UpdateCount();
            status.text=page.Total==0 ? "No completed runs with a recorded difficulty found." :
                VisibleTotal==0 ? "No runs match these filters." : runs.Count==0 ? "Loading…" : "";
            loadingMore.gameObject.SetActive(false);
        }

        internal void Update()
        {
            if (UpdateLaunch()) return;
            if (statsOpen) { UpdateStatsTab(); Hover(); return; }
            var cached=mod.historyArchive.Cached;
            if (pageLoad!=null && pageLoad.IsCompleted)
            {
                if (pageLoad.IsCompletedSuccessfully)
                {
                    var batch=pageLoad.Result;
                    if (batch.Index*MatchArchive.PageSize==runs.Count && batch.Total==VisibleTotal && cached==page)
                    {
                        runs.AddRange(batch.Runs);
                        if (runs.Count>0) status.text="";
                    }
                    else if (cached!=null) ResetFeed(cached);
                }
                else
                {
                    mod.LoggerInstance.Warning($"History page unavailable: {pageLoad.Exception}");
                    retryAfter=Time.unscaledTime+4;
                    loadingMore.text="Couldn’t load older runs. Retrying…";
                    if (runs.Count==0) status.text=loadingMore.text;
                }
                pageLoad=null;
            }
            if (pageLoad==null && cached!=null && (page==null ||
                (cached!=page && expanded<0 && content.anchoredPosition.y<=1)))
                ResetFeed(cached);
            if (page==null)
            {
                var task=mod.historyLoad;
                if (!task.IsCompleted)
                {
                    status.text="Loading match history…";
                    return;
                }
                if (!task.IsCompletedSuccessfully)
                {
                    if (status.text.StartsWith("Could not")) return;
                    status.text="Could not read the archive. Close and reopen to retry.";
                    mod.LoggerInstance.Warning($"History import failed: {task.Exception}");
                    return;
                }
                ResetFeed(task.Result);
            }
            UpdateSearch();
            if (runs.Count==0)
            {
                if (VisibleTotal>0) LoadMore();
                Hover();
                return;
            }
            if (reveal!=target)
            {
                float speed=Mathf.Max(1,runs[expanded].Fights.Count)*Height/.23f;
                reveal=Mathf.MoveTowards(reveal,target,speed*Time.unscaledDeltaTime);
                if (target==0 && reveal==0) expanded=-1;
                details.sizeDelta=new Vector2(Width,reveal);
            }
            float end=runs.Count*Height+reveal;
            bool more=runs.Count<VisibleTotal;
            if (more && end-content.anchoredPosition.y<ViewHeight+Height*5) LoadMore();
            if (loadingMore.gameObject.activeSelf!=more) loadingMore.gameObject.SetActive(more);
            if (more) loadingMore.rectTransform.anchoredPosition=new Vector2(0,-end);
            float total=Mathf.Max(ViewHeight,end+(more?60:0));
            if (content.sizeDelta.y!=total) content.sizeDelta=new Vector2(Width,total);
            float top=Mathf.Clamp(content.anchoredPosition.y,0,total-ViewHeight);
            if (top!=content.anchoredPosition.y) content.anchoredPosition=new Vector2(0,top);
            // Pool only the visible native controls. An archive can span thousands of runs.
            foreach (var row in pool) row.Used=false;
            int first=Mathf.Max(0,(int)((expanded>=0 && top>(expanded+1)*Height ?
                Mathf.Max((expanded+1)*Height,top-reveal) : top)/Height)-1);
            float bottom=top+ViewHeight;
            for (int i=first;i<runs.Count;i++)
            {
                float y=Height*i+(expanded>=0 && i>expanded ? reveal : 0);
                if (y>=bottom) break;
                if (y+Height>top) ShowRow(i,-1,y);
            }
            if (expanded>=0 && reveal>0)
            {
                float before=(expanded+1)*Height;
                int start=Mathf.Max(0,(int)((top-before)/Height));
                for (int n=start;n<runs[expanded].Fights.Count && n*Height<reveal && before+n*Height<bottom;n++)
                    ShowRow(expanded,n,n*Height);
            }
            foreach (var row in pool) if (!row.Used && row.Rect.gameObject.activeSelf) row.Rect.gameObject.SetActive(false);
            foreach (var row in pool) if (row.Used) row.UpdateEnemies();
            Hover();
        }

        private void ShowRow(int index,int fight,float y)
        {
            Row row=null;
            foreach (var r in pool) if (!r.Used && r.Index==index && r.FightIndex==fight) { row=r; break; }
            if (row==null)
            {
                foreach (var r in pool) if (!r.Used && !r.Rect.gameObject.activeSelf) { row=r; break; }
                if (row==null) { row=new Row(this); pool.Add(row); }
                row.Bind(index,fight);
            }
            row.Used=true;
            row.Rect.anchoredPosition=new Vector2(0,-y);
            if (!row.Rect.gameObject.activeSelf) row.Rect.gameObject.SetActive(true);
            if (fight<0) row.Toggle.text=index==expanded && target>0 ? "−" : "+";
        }

        private Row highlighted;

        private void Hover()
        {
            var bubble=tip.transform.parent.GetComponent<RectTransform>();
            var mouse=Mouse.current;
            HistoryHit hit=null;
            Row hovered=null;
            Vector2 screen=mouse?.position.ReadValue() ?? Vector2.zero;
            if (statsOpen) hit=StatsHit(screen);
            else if (filterOverlay.gameObject.activeSelf) hit=PickerHit(screen);
            else if (mouse!=null && RectTransformUtility.RectangleContainsScreenPoint(viewport,screen,null))
            {
                foreach (var row in pool)
                {
                    if (!row.Used || !RectTransformUtility.ScreenPointToLocalPointInRectangle(row.Rect,screen,null,out var point)
                        || !row.Rect.rect.Contains(point)) continue;
                    if (row.FightIndex>=0 && !RectTransformUtility.RectangleContainsScreenPoint(details,screen,null)) continue;
                    hovered=row;
                    hit=row.Hint(point.x,-point.y);
                    break;
                }
            }
            if (highlighted!=hovered) highlighted?.Highlight(false);
            highlighted=hovered;
            if (hovered!=null && hovered.FightIndex<0) hovered.Highlight(true);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(panel,screen,null,out var local);
            if (ShowHistoryTip(hit,local) || hit==null)
            {
                if (bubble.gameObject.activeSelf) bubble.gameObject.SetActive(false);
                return;
            }
            string hint=hit.Caption;
            tip.text=hint;
            float w=Mathf.Clamp(tip.preferredWidth+32,140,700);
            tip.rectTransform.sizeDelta=new Vector2(w-20,42);
            float h=Mathf.Max(42,tip.preferredHeight+16);
            tip.rectTransform.sizeDelta=new Vector2(w-20,h);
            bubble.sizeDelta=new Vector2(w,h);
            bubble.anchoredPosition=new Vector2(Mathf.Clamp(local.x+897,8,1752-w),Mathf.Clamp(local.y-427,h-958,-5));
            bubble.gameObject.SetActive(true);
        }
    }
}
