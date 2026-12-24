using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Entry=Dillyrun.HistorySearch.Entry;
using Key=Dillyrun.HistorySearch.Key;
using Kind=Dillyrun.HistorySearch.Kind;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private RectTransform header,rail,filterBar,filterOverlay;
        private TMP_InputField searchBox;
        private TextMeshProUGUI advancedLabel,possibleLabel,fightsLabel;
        private bool advancedOpen, includePossible=true, includeFights;
        private readonly List<Key> filters=new();
        private readonly List<TextMeshProUGUI> chips=new();
        private int firstChip;
        private Button prevChip,nextChip;
        private string appliedQuery;
        private float applyAfter;
        private Task<HistorySearch> indexing;
        private HistorySearch search;
        private Queue<Entry> namesPending;
        private HistorySearch.Match[] matches;
        private int VisibleTotal=>matches?.Length ?? page.Total;
        private bool SearchReady=>search!=null && (namesPending.Count==0 || (!includeFights && !namesPending.Peek().InSummary));

        // Leave fight-only names (including enemy lookups) queued until requested.
        private void QueueNames()=>namesPending=new(search.Catalog.Values.OrderByDescending(e=>e.InSummary));

        private Button Control(Transform parent,string name,string caption,float x,float y,float w,float h,Action click,int size=18)
        {
            var control=HistoryButton(Box(parent,name,x,y,w,h),font,caption);
            var label=control.GetComponentInChildren<TextMeshProUGUI>(true);
            label.fontSize=size;
            label.enableAutoSizing=true;
            label.fontSizeMin=13;
            label.fontSizeMax=size;
            label.overflowMode=TextOverflowModes.Ellipsis;
            label.margin=new Vector4(6,0,6,0);
            control.onClick.AddListener((UnityAction)click);
            return control;
        }

        private TMP_InputField InputBox(Transform parent,string hint,float x,float y,float w,float h)
        {
            var box=Box(parent,"Search",x,y,w,h);
            box.gameObject.SetActive(false);
            Paint(box,new Color(.035f,.055f,.057f));
            Border(box,Rule,1);
            var area=Box(box,"Text area",13,3,w-26,h-6);
            area.gameObject.AddComponent<RectMask2D>();
            TextMeshProUGUI Label(string value,Color color)
            {
                var label=Text(area,value,0,0,w-26,h-6,19,color,TextAlignmentOptions.Left);
                Stretch(label.rectTransform);
                label.overflowMode=TextOverflowModes.Overflow;
                return label;
            }
            var placeholder=Label(hint,Muted);
            var typed=Label("",Ivory);
            var field=box.gameObject.AddComponent<TMP_InputField>();
            field.textViewport=area;
            field.textComponent=typed;
            field.placeholder=placeholder;
            field.targetGraphic=box.GetComponent<Image>();
            field.richText=false;
            field.lineType=TMP_InputField.LineType.SingleLine;
            field.characterLimit=180;
            field.customCaretColor=true;
            field.caretColor=Ivory;
            field.selectionColor=new Color(.35f,.78f,.65f,.45f);
            field.restoreOriginalTextOnEscape=false;
            field.text="";
            box.gameObject.SetActive(true);
            return field;
        }

        private void BuildSearch()
        {
            searchBox=InputBox(historyToolbar,"Search runs   •   use , to separate terms",402,22,430,48);
            Control(historyToolbar,"Clear search","×",837,22,44,48,()=>searchBox.text="",24);
            advancedLabel=Control(historyToolbar,"Advanced search","ADVANCED SEARCH  +",896,22,253,48,
                ToggleAdvanced,20).GetComponentInChildren<TextMeshProUGUI>(true);
            filterBar=Box(panel,"Advanced filters",36,91,1688,50);
            Control(filterBar,"Add filter","+  ADD FILTER",0,2,177,44,OpenTypes);
            prevChip=Control(filterBar,"Previous filters","‹",187,2,38,44,()=>{firstChip--;RefreshChips();},23);
            for (int i=0;i<5;i++)
            {
                int n=i;
                var chip=Control(filterBar,"Remove filter","",231+179*i,2,173,44,()=>
                {
                    if (n+firstChip>=filters.Count) return;
                    filters.RemoveAt(n+firstChip);
                    FilterChanged();
                });
                chips.Add(chip.GetComponentInChildren<TextMeshProUGUI>(true));
            }
            nextChip=Control(filterBar,"Next filters","›",1127,2,38,44,()=>{firstChip++;RefreshChips();},23);
            possibleLabel=Control(filterBar,"Uncertain specializations","",1175,2,188,44,()=>
            {
                includePossible=!includePossible;
                FilterChanged();
            },17).GetComponentInChildren<TextMeshProUGUI>(true);
            fightsLabel=Control(filterBar,"Search fights","",1372,2,177,44,()=>
            {
                includeFights=!includeFights;
                FilterChanged();
            },17).GetComponentInChildren<TextMeshProUGUI>(true);
            Control(filterBar,"Reset filters","Clear all",1558,2,130,44,()=>
            {
                filters.Clear();
                searchBox.text="";
                FilterChanged();
            });
            RefreshChips();
            filterBar.gameObject.SetActive(false);
            BuildPicker();
        }

        private void ToggleAdvanced()
        {
            advancedOpen=!advancedOpen;
            filterBar.gameObject.SetActive(advancedOpen);
            header.anchoredPosition=new Vector2(0,ViewHeight-800);
            viewport.anchoredPosition=new Vector2(36,ViewHeight-938);
            rail.anchoredPosition=new Vector2(1717,ViewHeight-938);
            rail.sizeDelta=new Vector2(10,ViewHeight);
            viewport.sizeDelta=new Vector2(Width,ViewHeight);
            RefreshChips();
        }

        private void RefreshChips()
        {
            string number=filters.Count>0 ? $" ({filters.Count})" : "";
            advancedLabel.text="ADVANCED SEARCH"+number+(advancedOpen?"  −":"  +");
            possibleLabel.text=includePossible ? "Possible matches   ON" : "Possible matches   OFF";
            fightsLabel.text=includeFights ? "Search fights   ON" : "Search fights   OFF";
            firstChip=Math.Clamp(firstChip,0,Math.Max(0,filters.Count-chips.Count));
            prevChip.gameObject.SetActive(firstChip>0);
            nextChip.gameObject.SetActive(firstChip+chips.Count<filters.Count);
            for (int i=0;i<chips.Count;i++)
            {
                bool show=firstChip+i<filters.Count;
                chips[i].transform.parent.gameObject.SetActive(show);
                if (!show) continue;
                Key key=filters[firstChip+i];
                string value=search!=null && search.Catalog.TryGetValue(key,out var entry) ? entry.Name : null;
                chips[i].text=(value??TypeLabel(key.Kind))+"   ×";
            }
        }

        private void StartSearchIndex()
        {
            DismissFilter();
            search=null;
            namesPending=null;
            appliedQuery=null;
            indexing=null;
            searchRequested=false;
        }

        private bool searchRequested;
        private void EnsureSearchIndex()
        {
            if (searchRequested || search!=null || page==null) return;
            searchRequested=true;
            var first=page;
            var snapshot=new Dictionary<int,HistoryChoices.Option[]>();
            foreach (int id in first.HeroIds??Array.Empty<int>()) snapshot[id]=OptionsFor(id);
            var archive=mod.historyArchive;
            var cancel=mod.historyCancel.Token;
            indexing=Task.Run(()=>HistorySearch.Build(archive,first,snapshot,cancel),cancel);
        }

        private void UpdateCount()
        {
            if (matches==null) { count.text=$"{page.Total:N0} runs    •    Newest first"; return; }
            int uncertain=0;
            foreach (var match in matches) if (match.Possible) uncertain++;
            count.text=$"{matches.Length:N0} of {page.Total:N0} runs"+(uncertain==0?"":$"   •   {uncertain:N0} possible");
        }

        private void FilterChanged()
        {
            RefreshChips();
            appliedQuery=null;
            applyAfter=0;
        }

        private string pendingQuery="";
        private void UpdateSearch()
        {
            if (advancedOpen || filters.Count>0 || !string.IsNullOrWhiteSpace(searchBox.text)) EnsureSearchIndex();
            if (indexing!=null && indexing.IsCompleted)
            {
                var task=indexing;
                indexing=null;
                if (task.IsCompletedSuccessfully)
                {
                    search=task.Result;
                    QueueNames();
                }
                else if (mod.historyArchive.Cached!=page) { ResetFeed(mod.historyArchive.Cached); return; }
                else
                {
                    count.text="Search unavailable. Reopen to retry.";
                    mod.LoggerInstance.Warning($"History search: {task.Exception}");
                }
            }
            if (namesPending?.Count>0 && !SearchReady)
            {
                for (int budget=16;budget>0 && !SearchReady;)
                {
                    var entry=namesPending.Dequeue();
                    NameEntry(entry);
                    budget-=entry.Key.Kind==Kind.Encounter ? 8 : 1;
                }
                if (SearchReady) RefreshChips();
            }
            string query=searchBox.text??"";
            if (query!=pendingQuery)
            {
                pendingQuery=query;
                applyAfter=Time.unscaledTime+.14f;
            }
            if (appliedQuery!=query && Time.unscaledTime>=applyAfter)
            {
                if (filters.Count==0 && string.IsNullOrWhiteSpace(query.Trim(',', ' ')))
                {
                    if (matches!=null) ResetRows(null);
                    else UpdateCount();
                    appliedQuery=query;
                }
                else if (SearchReady)
                {
                    ResetRows(search.Filter(query,filters,includePossible,includeFights));
                    appliedQuery=query;
                }
                else if (indexing!=null || namesPending!=null) count.text="Preparing search…";
            }
            if (filterOverlay.gameObject.activeSelf) UpdatePicker();
        }
    }
}
