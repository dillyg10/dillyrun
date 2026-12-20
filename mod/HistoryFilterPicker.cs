using System;
using System.Collections.Generic;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Entry=Dillyrun.HistorySearch.Entry;
using Kind=Dillyrun.HistorySearch.Kind;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private static readonly Kind[] filterKinds={Kind.Result,Kind.Difficulty,Kind.Hero,Kind.Item,Kind.Relic,Kind.Specialization,Kind.Upgrade};
        private static string TypeLabel(Kind type)=>type==Kind.Upgrade ? "Class upgrade" : type.ToString();
        private sealed class OptionRow
        {
            internal RectTransform Rect;
            internal TextMeshProUGUI Name,Detail,Tier;
            internal Image Icon,Frame,CheckShort,CheckLong;
            internal HistoryHit Hit;
            internal Entry Entry;
        }

        private const int OptionCount=9;
        private Kind filterKind;
        private TMP_InputField pickerSearch;
        private RectTransform picker;
        private TextMeshProUGUI pickerTitle,range;
        private Button earlier,later;
        private readonly OptionRow[] optionRows=new OptionRow[OptionCount];
        private readonly List<Entry> options=new(),visibleOptions=new();
        private readonly List<Button> typeButtons=new();
        private int optionStart,described;
        private string pickerQuery;
        private bool needsOptions;

        private void BuildPicker()
        {
            filterOverlay=Box(panel,"Choose filter",0,0,1760,970);
            Paint(filterOverlay,new Color(.01f,.02f,.02f,.45f));
            var blocker=filterOverlay.gameObject.AddComponent<Button>();
            blocker.transition=Selectable.Transition.None;
            blocker.onClick.AddListener((UnityAction)(Action)(()=>DismissFilter()));
            var types=Box(filterOverlay,"Filter types",36,144,249,462);
            Paint(types,new Color(.07f,.108f,.107f));
            Border(types,Rule,1);
            Text(types,"ADD A FILTER",17,6,216,43,18,Gold);
            for (int i=0;i<filterKinds.Length;i++)
            {
                var kind=filterKinds[i];
                typeButtons.Add(Control(types,kind.ToString(),TypeLabel(kind),12,51+56*i,225,49,()=>PickType(kind),20));
            }
            picker=Box(filterOverlay,"Choices",291,144,520,710);
            Paint(picker,new Color(.067f,.097f,.098f));
            Border(picker,Rule,1);
            pickerTitle=Text(picker,"",18,6,410,43,19,Gold);
            Control(picker,"Cancel filter","×",465,8,41,36,()=>DismissFilter(),23);
            pickerSearch=InputBox(picker,"Search by name or tooltip text",14,53,492,44);
            for (int i=0;i<OptionCount;i++)
            {
                var row=optionRows[i]=new OptionRow();
                var btn=Control(picker,"Choice","",14,109+60*i,492,56,()=>SelectOption(row));
                row.Rect=btn.GetComponent<RectTransform>();
                btn.GetComponent<Image>().color=new Color(.111f,.173f,.158f);
                row.Name=btn.GetComponentInChildren<TextMeshProUGUI>(true);
                row.Name.alignment=TextAlignmentOptions.MidlineLeft;
                row.Name.margin=new Vector4(68,0,116,0);
                row.Detail=Text(row.Rect,"",375,3,104,50,15,Muted,TextAlignmentOptions.MidlineRight);
                row.Detail.enableAutoSizing=true;
                row.Detail.fontSizeMin=11; row.Detail.fontSizeMax=15;
                row.Frame=Fill(row.Rect,9,4,48,48,Color.white);
                row.Tier=Text(row.Rect,"",9,4,48,48,20,Gold,TextAlignmentOptions.Center);
                row.Icon=Fill(row.Rect,13,8,40,40,Color.white);
                row.Icon.preserveAspect=row.Frame.preserveAspect=true;
                var green=new Color(.51f,.94f,.70f);
                row.CheckShort=Fill(row.Rect,14,26,15,5,green);
                row.CheckShort.rectTransform.localRotation=Quaternion.Euler(0,0,-45);
                row.CheckLong=Fill(row.Rect,22,36,31,5,green);
                row.CheckLong.rectTransform.localRotation=Quaternion.Euler(0,0,45);
                row.Rect.gameObject.SetActive(false);
            }
            earlier=Control(picker,"Scroll up","‹",14,656,64,40,()=>MoveOptions(-OptionCount),24);
            later=Control(picker,"Scroll down","›",442,656,64,40,()=>MoveOptions(OptionCount),24);
            range=Text(picker,"",80,651,360,50,17,Muted,TextAlignmentOptions.Center);
            filterOverlay.gameObject.SetActive(false);
        }

        private void OpenTypes()
        {
            scroll.StopMovement();
            filterOverlay.gameObject.SetActive(true);
            picker.gameObject.SetActive(false);
            foreach (var button in typeButtons) button.GetComponent<Image>().color=new Color(.10f,.30f,.26f);
        }

        internal bool DismissFilter()
        {
            if (!filterOverlay || !filterOverlay.gameObject.activeSelf) return false;
            filterOverlay.gameObject.SetActive(false);
            ShowHistoryTip(null,Vector2.zero);
            return true;
        }

        private void PickType(Kind kind)
        {
            filterKind=kind;
            for (int i=0;i<typeButtons.Count;i++)
                typeButtons[i].GetComponent<Image>().color=kind==filterKinds[i] ? new Color(.16f,.48f,.37f) : new Color(.10f,.30f,.26f);
            picker.gameObject.SetActive(true);
            pickerTitle.text=TypeLabel(kind).ToUpperInvariant();
            pickerSearch.text="";
            pickerQuery=null;
            optionStart=described=0;
            needsOptions=true;
            options.Clear();
            visibleOptions.Clear();
            DrawOptions();
            pickerSearch.ActivateInputField();
        }

        private void SelectOption(OptionRow row)
        {
            var key=row.Entry.Key;
            // Result and difficulty are single-valued. A second selection
            // replaces the first. Multiple heroes/items/etc. must all be present.
            if (!filters.Remove(key))
            {
                if (key.Kind is Kind.Result or Kind.Difficulty) filters.RemoveAll(f=>f.Kind==key.Kind);
                filters.Add(key);
                firstChip=Math.Max(0,filters.Count-chips.Count);
            }
            DismissFilter();
            FilterChanged();
        }

        private void UpdatePicker()
        {
            if (!picker.gameObject.activeSelf) return;
            if (!SearchReady)
            {
                range.text=page.Total==0 ? "No recorded runs" :
                    indexing==null && namesPending==null ? "Search unavailable" : "Preparing search…";
                return;
            }
            if (needsOptions)
            {
                foreach (var entry in search.Catalog.Values)
                    if (entry.Key.Kind==filterKind && (includeFights || entry.InSummary)) options.Add(entry);
                options.Sort((a,b)=>filterKind==Kind.Difficulty ? a.Key.Id.CompareTo(b.Key.Id) :
                    string.Compare(a.Name,b.Name,StringComparison.OrdinalIgnoreCase));
                needsOptions=false;
            }
            string term=(pickerSearch.text??"").Trim();
            bool changed=term!=pickerQuery;
            if (changed) optionStart=0;
            int before=described;
            // Show names immediately. Spread tooltip parsing across frames so
            // opening a list of many items never creates hundreds of views.
            for (int n=0;n<9 && described<options.Count;n++)
            {
                var entry=options[described++];
                entry.Description??=SearchDescription(catalogArt[entry.Key]);
            }
            if (changed || (term.Length>0 && before!=described))
            {
                pickerQuery=term;
                visibleOptions.Clear();
                foreach (var e in options)
                    if ((filterKind==Kind.Difficulty && term.ToUpperInvariant() is "C" or "B" or "A" or "S" or "SS" or "SSS") ?
                        e.Name.Equals(term,StringComparison.OrdinalIgnoreCase) :
                        e.Contains(term) || e.Description?.Contains(term,StringComparison.OrdinalIgnoreCase)==true ||
                        (filterKind==Kind.Specialization && Picture("Hero",e.Owner).Name?.Contains(term,StringComparison.OrdinalIgnoreCase)==true))
                        visibleOptions.Add(e);
                DrawOptions();
            }
            var mouse=Mouse.current;
            if (mouse!=null && RectTransformUtility.RectangleContainsScreenPoint(picker,mouse.position.ReadValue(),null))
            {
                float dy=mouse.scroll.ReadValue().y;
                if (Math.Abs(dy)>.01f) MoveOptions(dy>0?-3:3);
            }
        }

        private void MoveOptions(int delta)
        {
            int next=Math.Clamp(optionStart+delta,0,Math.Max(0,visibleOptions.Count-OptionCount));
            if (next==optionStart) return;
            optionStart=next;
            DrawOptions();
        }

        private void DrawOptions()
        {
            int total=visibleOptions.Count;
            earlier.interactable=optionStart>0;
            later.interactable=optionStart+OptionCount<total;
            range.text=needsOptions || (described<options.Count && !string.IsNullOrEmpty(pickerQuery)) ? "Searching…" :
                total==0 ? "No matching options" : $"{optionStart+1} – {Math.Min(optionStart+OptionCount,total)} of {total}";
            for (int n=0;n<OptionCount;n++)
            {
                var row=optionRows[n];
                int index=n+optionStart;
                row.Rect.gameObject.SetActive(index<total);
                if (index>=total) { row.Hit=null; row.Entry=null; continue; }
                var entry=row.Entry=visibleOptions[index];
                row.Hit=CatalogHit(entry);
                var art=row.Hit.Art;
                row.Name.text=entry.Name;
                row.Detail.text=filters.Contains(entry.Key) ? "Remove" :
                    filterKind==Kind.Specialization ? Picture("Hero",entry.Owner).Name : "";
                bool hero=filterKind==Kind.Hero;
                bool tier=filterKind==Kind.Difficulty && entry.Key.Id!=MatchArchive.RedRift;
                row.Tier.text=tier ? entry.Key.Id==MatchArchive.Base ? "–" : entry.Name : "";
                bool win=filterKind==Kind.Result && entry.Key.Id==(int)MatchArchive.Outcome.Victory;
                bool diamond=filterKind is Kind.Relic or Kind.Specialization or Kind.Upgrade or Kind.Difficulty;
                row.Frame.sprite=hero ? FrameAt(heroFrames,heroFrames?.Length==4 ? 0 : 1) : art.Frame;
                row.Frame.enabled=tier || row.Frame.sprite;
                row.Frame.color=tier ? new Color(.05f,.09f,.085f) : Color.white;
                if (tier) row.Tier.transform.SetAsLastSibling();
                row.Icon.sprite=art.Icon;
                row.Icon.enabled=art.Icon;
                float side=diamond ? 32 : hero ? 45 : 40;
                row.Icon.rectTransform.sizeDelta=new Vector2(side,side);
                row.Icon.rectTransform.anchoredPosition=new Vector2(33-side*.5f,-28+side*.5f);
                row.Icon.color=filterKind==Kind.Result ? new Color(1,.55f,.51f) : Color.white;
                row.CheckLong.enabled=row.CheckShort.enabled=win;
                if (hero) row.Frame.transform.SetAsLastSibling();
                else row.Icon.transform.SetAsLastSibling();
            }
        }

        private HistoryHit PickerHit(Vector2 point)
        {
            if (!picker.gameObject.activeSelf) return null;
            foreach (var row in optionRows)
                if (row.Hit!=null && RectTransformUtility.RectangleContainsScreenPoint(row.Rect,point,null)) return row.Hit;
            return null;
        }
    }
}
