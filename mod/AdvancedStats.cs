using StatKind = Il2CppEmber.Balancing.Sheets.Items.TargetStatType;
using StatArt = Il2CppEmber.Balancing.VisualFeedback.VisualFeedbackSingleton;
using Il2CppInterop.Runtime;
using Il2CppEmber.Balancing.SimulationBridge.Effects;
using Il2Cppgg.leyline.balancing.Data;
using Il2CppEmber.Balancing;
using Relay = Il2CppEmber.Scopes.GameRun.SimulationRelay;
using FP = Il2CppPhoton.Deterministic.FP;


using Sources = Il2CppEmber.Balancing.Sheets;
using TabView = Il2CppEmber.Utilities.UI.TabView;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing.SimulationBridge;
using Il2CppEmber.Simulation.Core.State;
using Il2CppEmber.Simulation.Core;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using UnityEngine.Events;
using HeroEntry = Il2CppEmber.Balancing.Sheets.Characters.Heroes.HeroEntry;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed class DamageHistory
    {
        public float[] Opening;
        public Color Ink;
        public string Name;
        public Sprite Portrait;
        public readonly List<float[]> Attributes=new();
        public readonly List<int[]> Samples = new();
        public bool IsBackup, IsRelic;
        public bool ContributionsOnly => IsBackup || IsRelic;
        private bool dealtDamage, receivedDamage, supported;

        public void AddSample(int[] sample)
        {
            Samples.Add(sample);
            dealtDamage |= sample[0]>0;
            receivedDamage |= sample[4]>0 || sample[5]>0 || sample[6]>0;
            supported |= sample[7]>0 || sample[8]>0;
        }

        // A contributing backup keeps its place even on tabs where it has no line.
        public bool ShowPortrait(int mode) => IsBackup ? dealtDamage || receivedDamage || supported : VisibleIn(mode);

        public bool VisibleIn(int mode) => !ContributionsOnly || (mode switch {
            0 => dealtDamage, 1 => receivedDamage, 2 => supported, _ => false
        });
    }

    private readonly Dictionary<EntityId, DamageHistory> damageHistory = new();
    private readonly List<float> sampleTimes = new();
    private bool statsCaptureFailed, deltaMode;
    private DamageHistory selectedHistory;
    private GameObject statsPage;
    private readonly RectTransform[] plots = new RectTransform[8];

    private static readonly string[][] StatTitles = {
        new[] {"Total damage","Ability damage","Attack damage","Other damage"},
        new[] {"Damage taken","Damage mitigated","Damage absorbed by shields"},
        new[] {"Healing applied","Shielding applied to allies"},
        new[] {"Attack","Magic","Attack speed","Crit","Defense","Max HP","Mana regen","Omnivamp"}
    };
    private int statMode;
    private void SelectStatMode(int mode)
    {
        statMode=mode;
        if(selectedHistory?.ShowPortrait(mode)==false) selectedHistory=null;
    }
    private string[] Categories => StatTitles[statMode];
    private DamageHistory relicHistory;
    private readonly Dictionary<EntityId,float[]> openingAttributes=new();
    private readonly List<(Image Image,Color Ink,string Tip)> deltaBars=new();
    private Image highlightedBar;
    private Color highlightedInk;
    private StatArt statArt;
    private static readonly StatKind[] statKinds={StatKind.Attack,StatKind.Magic,StatKind.AttackSpeed,StatKind.Crit,StatKind.Defense,StatKind.MaxHealth,StatKind.ManaRegen,StatKind.OmniVamp};
    private IEnumerable<DamageHistory> VisibleHistories(bool portraits=false)
    {
        foreach(var hero in damageHistory.Values)
            if(portraits ? hero.ShowPortrait(statMode) : hero.VisibleIn(statMode)) yield return hero;
        if(relicHistory?.VisibleIn(statMode)==true) yield return relicHistory;
    }
    private static readonly Color[] Inks = { new(.65f,.89f,.78f), new(.95f,.39f,.65f), new(1f,.82f,.35f), new(.57f,.72f,.96f) };
    private static readonly Color Paper = new(.075f,.105f,.105f);
    private static readonly Color Selected = new(.13f,.36f,.32f);

    private readonly List<int> chartIndices=new();
    private RectTransform statViewport;
    private static float[] Attributes(Il2CppEmber.Simulation.Core.State.Entities.Entity e)
    {
        return Attributes(e.Stats);
    }
    private static float[] Attributes(Il2CppEmber.Simulation.Core.State.Components.Stats.CharacterStatsComponent s)
    {
        return new[]{s.Attack.Value.AsFloat,s.Magic.Value.AsFloat,s.AttackSpeed.Value.AsFloat,s.Crit.Value.AsFloat,
            s.Defense.Value.AsFloat,s.MaxHealth.Value.AsFloat,s.ManaRegen.Value.AsFloat,s.OmniVamp.Value.AsFloat};
    }

    private void RegisterChartHero(Il2CppEmber.Simulation.Core.State.Entities.Entity e, bool backup)
    {
        if (e==null || !e.IsHero || damageHistory.ContainsKey(e.Id)) return;
        var config = e.CharacterEntry?.TryCast<HeroEntry>()?.VisualConfig;
        var hero = new DamageHistory {
            Ink = Color.HSVToRGB((.45f+damageHistory.Count*.618034f)%1f,.58f,.94f),
            Name = e.GetName() + (backup ? " (Backup)" : ""),
            Portrait = config?.SmallPortraitSprite, IsBackup = backup
        };
        if (!hero.Portrait) hero.Portrait = config?.SquarePortraitSprite;
        if (!backup)
        {
            var initial=Attributes(e);
            hero.Opening=openingAttributes.TryGetValue(e.Id,out var opening) ? opening : initial;
            while(hero.Attributes.Count<sampleTimes.Count) hero.Attributes.Add(initial);
        }
        while(hero.Samples.Count<sampleTimes.Count) hero.Samples.Add(new int[9]);
        damageHistory.Add(e.Id, hero);
    }

    private void CaptureDamageHistory(ReadOnlyFrame frame)
    {
        if (statsCaptureFailed) return;
        try
        {
            float time = frame.TimeSinceStart.AsFloat;
            bool terminal = frame.Result != SimulationResult.None;
            if (sampleTimes.Count > 0 && damageHistory.Count > 0 && time < sampleTimes.Count && !terminal) return;
            if (sampleTimes.Count == 0) sampleTimes.Add(0);
            if (time < 1 && !terminal && damageHistory.Count > 0) return;
            foreach (var e in frame.Entities) RegisterChartHero(e,false);
            // Backup effects are credited to the reserve entity's own ID in BattleStats.
            var reserves=frame.Frame?.ReserveEntities;
            if(reserves!=null) foreach(var e in reserves) RegisterChartHero(e,true);
            if (time < sampleTimes.Count && !terminal) return;
            if (time <= sampleTimes[sampleTimes.Count - 1]) return;
            sampleTimes.Add(terminal ? time : sampleTimes.Count);
            foreach(var e in frame.Entities)
                if(damageHistory.TryGetValue(e.Id,out var history)) history.Attributes.Add(Attributes(e));
            var stats = frame.Stats;
            foreach (var pair in damageHistory)
            {
                if(!pair.Value.ContributionsOnly && pair.Value.Attributes.Count<sampleTimes.Count)
                    pair.Value.Attributes.Add(pair.Value.Attributes[pair.Value.Attributes.Count-1]);
                int total = stats.GetTotalDamageDealt(pair.Key);
                int ability = stats.GetTotalAbilityDamageDealt(pair.Key);
                int attack = stats.GetTotalAutoAttackDamageDealt(pair.Key);
                if(!stats._shieldAppliedToAlliesPerCharacter.TryGetValue(pair.Key,out int shields) && pair.Value.ContributionsOnly)
                    shields=stats.GetTotalStatusStacksApplied(pair.Key,Sources.Characters.Attacks.StatusType.Shield);
                pair.Value.AddSample(new[] {total, ability, attack, total-ability-attack,
                    stats.GetTotalDamageTaken(pair.Key),stats.GetTotalMitigatedDamage(pair.Key),stats.GetTotalShieldDamageTaken(pair.Key),
                    stats.GetTotalHealingApplied(pair.Key),shields});
            }
            int relicDamage=0, relicHealing=0;
            foreach(var pair in stats._directDamageDealtPerRelic) relicDamage+=pair.Value;
            foreach(var pair in stats._statusStacksDamageDealtPerRelic) relicDamage+=pair.Value;
            foreach(var pair in stats._healedAppliedPerRelic) relicHealing+=pair.Value;
            int relicShield=0;
            foreach(var pair in stats._statusStacksAppliedPerRelic)
                if(pair.Key.StatusType==Sources.Characters.Attacks.StatusType.Shield) relicShield+=pair.Value;
            if(relicHistory==null)
            {
                relicHistory=new DamageHistory { Name="Relics", Ink=new Color(1f,.78f,.27f), IsRelic=true };
                relicHistory.Samples.Add(new int[9]);
            }
            relicHistory.AddSample(new[] {relicDamage,0,0,relicDamage,0,0,0,relicHealing,relicShield});
        }
        catch (Exception error)
        {
            statsCaptureFailed = true;
            LoggerInstance.Warning($"Advanced stats capture unavailable: {error}");
        }
    }

    private static RectTransform Area(Transform parent, string name, float x, float y, float w, float h)
    {
        var r = CreateRect(name,parent).GetComponent<RectTransform>();
        r.anchorMin = new Vector2(x,y);
        r.anchorMax = new Vector2(x+w,y+h);
        r.offsetMin = r.offsetMax = Vector2.zero;
        return r;
    }

    private TextMeshProUGUI recapTitleStyle;
    private Image recapButtonStyle;
    private TextMeshProUGUI ChartTitleStyle => recapTitleStyle ? recapTitleStyle : panel.PanelTitleText;

    private TextMeshProUGUI StatsText(RectTransform parent,string value,int size)
    {
        var label = CreateLabel(parent,ChartTitleStyle,size);
        Stretch(label.rectTransform);
        label.alignment = TextAlignmentOptions.Center;
        label.text = value;
        return label;
    }

    private static void Paint(RectTransform rect, Color color)
    {
        rect.gameObject.AddComponent<Image>().color = color;
    }

    private static void Border(RectTransform rect,Color color,float thickness)
    {
        for (int side=0;side<4;side++)
        {
            bool vertical=side<2;
            float edge=side%2;
            var line=Area(rect,"Border",vertical?edge:0,vertical?0:edge,vertical?0:1,vertical?1:0);
            line.pivot=new Vector2(vertical?edge:.5f,vertical?.5f:edge);
            line.sizeDelta=vertical?new Vector2(thickness,0):new Vector2(0,thickness);
            Paint(line,color);
            line.GetComponent<Image>().raycastTarget=false;
        }
    }

    private void StatsButton(RectTransform rect,string title,Action action,bool selected = false)
    {
        var face=rect.gameObject.AddComponent<Image>();
        var art=recapTitleStyle ? recapButtonStyle : panel.ProceedButton.targetGraphic.TryCast<Image>();
        if (art) { face.sprite=art.sprite; face.type=art.type; face.material=art.material; }
        face.color=selected ? new Color(.34f,.64f,.52f) : new Color(.23f,.28f,.27f);
        Border(rect,selected ? new Color(1f,.84f,.48f) : new Color(.42f,.45f,.40f),selected ? 3 : 1);
        var button = rect.gameObject.AddComponent<Button>();
        button.targetGraphic = rect.GetComponent<Image>();
        button.onClick.AddListener((UnityAction)action.Invoke);
        if (title.Length > 0) StatsText(rect,title,18);
    }

    private RectTransform statsHeader, statsBounds, hoverTip, marker;
    private TextMeshProUGUI tipText;
    private readonly float[] chartMax=new float[8], chartMin=new float[8];
    private readonly RectTransform[] tools = new RectTransform[10];
    private static readonly string[] ToolNames = {"Damage","Net","Delta","Ability uses","Rush expirations","Stall triggers","Damage taken","Shielding / healing","Enemy casts and deaths","Stat changes"};

    private float nextStatsHeaderCheck;
    private void AddStatsTab()
    {
        if (!panel || statsHeader || !panel.isActiveAndEnabled) return;
        foreach (var view in panel.GetComponentInParent<Canvas>().rootCanvas.GetComponentsInChildren<TabView>())
        {
            var tabs=view._toggleTabs;
            if (tabs==null || tabs.Length!=2) continue;
            var template=tabs[1].Toggle;
            var caption=template.GetComponentInChildren<TextMeshProUGUI>(true);
            if (!caption || !string.Equals(caption.text.Trim(),"Hero Stats",StringComparison.OrdinalIgnoreCase)) continue;
            RectTransform body=null;
            foreach (var obj in tabs[0].Content)
            {
                if (!obj) continue;
                var r=obj.GetComponent<RectTransform>();
                if (r && (!body || r.rect.width*r.rect.height>body.rect.width*body.rect.height)) body=r;
            }
            if (!body) continue;
            var toggle=UnityEngine.Object.Instantiate(template,template.transform.parent);
            toggle.onValueChanged=new Toggle.ToggleEvent();
            toggle.SetIsOnWithoutNotify(false);
            statsHeader=toggle.GetComponent<RectTransform>();
            var label=toggle.GetComponentInChildren<TextMeshProUGUI>(true);
            foreach (var loc in toggle.GetComponentsInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>(true)) loc.enabled=false;
            label.text="ADVANCED STATS";
            statsBounds=CreateRect("Advanced stats content",body.parent).GetComponent<RectTransform>();
            statsBounds.anchorMin=body.anchorMin; statsBounds.anchorMax=body.anchorMax;
            statsBounds.pivot=body.pivot; statsBounds.sizeDelta=body.sizeDelta; statsBounds.anchoredPosition=body.anchoredPosition;
            statsBounds.gameObject.AddComponent<LayoutElement>().ignoreLayout=true;
            statsBounds.gameObject.SetActive(false);
            var entry=new TabView.ToggleTab { Toggle=toggle, Content=new GameObject[]{statsBounds.gameObject},
                InteractableVisuals=new TabView.TabInteractableVisuals[0] };
            originalTabs=tabs;
            nativeStatsTabs=view;
            view._toggleTabs=new TabView.ToggleTab[]{tabs[0],tabs[1],entry};
            toggle.onValueChanged.AddListener((UnityAction<bool>)(Action<bool>)(on=>{
                if (!on) { RestoreMatchup(); return; }
                view.SelectTab(2);
                selectedHistory=null;
                deltaMode=false;
                OpenStats();
            }));
            Canvas.ForceUpdateCanvases();
            var first=tabs[0].Toggle.GetComponent<RectTransform>();
            var second=template.GetComponent<RectTransform>();
            var parent=second.parent.GetComponent<RectTransform>();
            var center=parent.rect.center;
            var tabCenter=parent.InverseTransformPoint(second.TransformPoint(second.rect.center));
            float width=Mathf.Abs(parent.InverseTransformPoint(second.TransformPoint(second.rect.max)).x-tabCenter.x)*2;
            float height=Mathf.Abs(parent.InverseTransformPoint(second.TransformPoint(second.rect.max)).y-tabCenter.y)*2;
            tabRow=Area(parent,"Result stats tabs",.5f,.5f,0,0);
            tabRow.gameObject.AddComponent<LayoutElement>().ignoreLayout=true;
            tabRow.anchoredPosition=Vector2.zero;
            tabRow.sizeDelta=new Vector2(Mathf.Max(width*.85f, label.preferredWidth+20)*3,height);
            foreach(var image in first.parent.GetComponentsInChildren<Image>())
            {
                if(image.transform.IsChildOf(first)||image.transform.IsChildOf(second)||image.transform.IsChildOf(statsHeader)) continue;
                var r=image.rectTransform;
                if(r.rect.width<=5 && Mathf.Abs(parent.InverseTransformPoint(r.TransformPoint(r.rect.center)).y-tabCenter.y)<height*.3f && image.enabled)
                { oldDividers.Add(image); image.enabled=false; }
            }
            int index=0;
            foreach(var r in new[]{first,second,statsHeader})
            {
                if(index<2) tabHomes.Add((r,r.parent,r.GetSiblingIndex(),r.anchorMin,r.anchorMax,r.sizeDelta,r.anchoredPosition,r.pivot));
                r.SetParent(tabRow,false);
                if (!r.GetComponent<RectMask2D>()) addedTabMasks.Add(r.gameObject.AddComponent<RectMask2D>());
                r.pivot=new Vector2(.5f,.5f);
                r.anchorMin=new Vector2(index/3f,0); r.anchorMax=new Vector2((index+1)/3f,1);
                r.offsetMin=r.offsetMax=Vector2.zero;
                var nativeToggle=r.GetComponent<Toggle>();
                foreach(var graphic in new[]{nativeToggle.graphic,nativeToggle.targetGraphic})
                    if(graphic && graphic.rectTransform!=r && graphic.rectTransform.parent==r)
                    {
                        var bg=graphic.rectTransform;
                        tabGraphicHomes.Add((bg,bg.anchorMin,bg.anchorMax,bg.offsetMin,bg.offsetMax));
                        Stretch(bg);
                    }
                index++;
            }
            for(int i=1;i<=2;i++)
            {
                var divider=Area(tabRow,"Divider",i/3f,.08f,0,.84f);
                divider.sizeDelta=new Vector2(1.5f,0);
                Paint(divider,new Color(.76f,.74f,.63f));
                divider.GetComponent<Image>().raycastTarget=false;
            }
            AddFightSummary(body);
            float top=statsBounds.InverseTransformPoint(tabRow.TransformPoint(new Vector2(0,tabRow.rect.yMin))).y;
            statsBounds.offsetMax+=new Vector2(0,Mathf.Max(0,top-statsBounds.rect.yMax-12));
            break;
        }
    }

    private TabView nativeStatsTabs;
    private Il2CppReferenceArray<TabView.ToggleTab> originalTabs;
    private readonly List<RectMask2D> addedTabMasks=new();
    private readonly List<(RectTransform R,Vector2 Min,Vector2 Max,Vector2 Lo,Vector2 Hi)> tabGraphicHomes=new();
    private RectTransform tabRow;
    private readonly List<(RectTransform Rect,Transform Parent,int Index,Vector2 Min,Vector2 Max,Vector2 Size,Vector2 Pos,Vector2 Pivot)> tabHomes=new();
    private readonly List<Image> oldDividers=new();
    private readonly List<Graphic> matchupGraphics=new();

    private void HideMatchup()
    {
        if(matchupGraphics.Count>0 || !statsBounds) return;
        foreach(var graphic in panel.GetComponentInParent<Canvas>().rootCanvas.GetComponentsInChildren<Graphic>())
        {
            if(!graphic.enabled || graphic.transform.IsChildOf(statsBounds) || graphic.transform.IsChildOf(tabRow)) continue;
            var rect=graphic.rectTransform;
            var min=statsBounds.InverseTransformPoint(rect.TransformPoint(rect.rect.min));
            var max=statsBounds.InverseTransformPoint(rect.TransformPoint(rect.rect.max));
            if(statsBounds.rect.Contains(min) && statsBounds.rect.Contains(max))
            { graphic.enabled=false; matchupGraphics.Add(graphic); }
        }
    }

    private void RestoreMatchup()
    {
        foreach(var g in matchupGraphics) if(g) g.enabled=true;
        matchupGraphics.Clear();
    }
    private void RemoveStatsTab()
    {
        ClearFightSummary();
        if (nativeStatsTabs && originalTabs!=null)
        {
            if(nativeStatsTabs.CurrentTabIndex==2) nativeStatsTabs.SelectTab(0);
            nativeStatsTabs._toggleTabs=originalTabs;

        }
        RestoreMatchup();
        foreach(var mask in addedTabMasks) if(mask) UnityEngine.Object.Destroy(mask);
        addedTabMasks.Clear();
        foreach(var home in tabHomes) if(home.Rect && home.Parent)
        {
            var r=home.Rect; r.SetParent(home.Parent,false); r.SetSiblingIndex(home.Index);
            r.pivot=home.Pivot; r.anchorMin=home.Min; r.anchorMax=home.Max; r.sizeDelta=home.Size; r.anchoredPosition=home.Pos;
        }
        for(int i=tabGraphicHomes.Count-1;i>=0;i--){var g=tabGraphicHomes[i];if(g.R){g.R.anchorMin=g.Min;g.R.anchorMax=g.Max;g.R.offsetMin=g.Lo;g.R.offsetMax=g.Hi;}}
        tabGraphicHomes.Clear();
        tabHomes.Clear();
        foreach(var image in oldDividers) if(image) image.enabled=true;
        oldDividers.Clear();
        if(tabRow) UnityEngine.Object.Destroy(tabRow.gameObject);
        tabRow=null; nativeStatsTabs=null; originalTabs=null;
        if(statsBounds) UnityEngine.Object.Destroy(statsBounds.gameObject);
        statsBounds=null;
    }
    private void CloseStats()
    {
        if (statsPage) { statsPage.SetActive(false); UnityEngine.Object.Destroy(statsPage); }
        deltaBars.Clear(); highlightedBar=null;
        strokes.Clear();
        eventTips.Clear();
        focusedHero=null;
        statsPage = null;
    }

    private void OpenStats()
    {
        CloseStats();
        if (!recapTitleStyle) HideMatchup();
        var page = Area(statsBounds,"Advanced Stats",.012f,.014f,.976f,.972f);
        page.gameObject.AddComponent<LayoutElement>().ignoreLayout=true;
        statsPage=page.gameObject;
        page.gameObject.AddComponent<RectMask2D>();
        if (statsCaptureFailed || damageHistory.Count == 0)
        {
            StatsText(Area(page,"Empty",.1f,.4f,.8f,.2f),"No damage history was recorded for this fight.",18);
            return;
        }
        int index = 0;
        var selectors=new List<DamageHistory>{null};
        selectors.AddRange(VisibleHistories(portraits: true));
        float width = Mathf.Min(.085f,.74f/selectors.Count);
        foreach (var hero in selectors)
        {
            var tab = Area(page,hero?.Name ?? "All",.5f-width*selectors.Count*.5f+index++*width,.848f,width*.92f,.14f);
            float side=Mathf.Min(tab.rect.width,tab.rect.height);
            var center=(tab.anchorMin+tab.anchorMax)*.5f;
            tab.anchorMin=tab.anchorMax=center;
            tab.sizeDelta=Vector2.one*side;
            StatsButton(tab,hero==null || hero==relicHistory || hero.Portrait ? "" : hero.Name,() => {selectedHistory=hero; OpenStats();},hero == selectedHistory);
            if(hero==null)
            {
                PlaceSummaryIcon(tab,0);
                continue;
            }

            if(hero==relicHistory && !hero.Portrait) hero.Portrait=SummaryIcon(1);
            if (hero.Portrait)
            {
                var img = Area(tab,"Portrait",.055f,.09f,.89f,.82f).gameObject.AddComponent<Image>();
                img.sprite = hero.Portrait; img.preserveAspect = true; img.raycastTarget = false;
                for(int j=0;j<32;j++)
                {
                    float a=j*Mathf.PI/16, b=(j+1)*Mathf.PI/16;
                    Line(img.rectTransform,new Vector2(Mathf.Cos(a),Mathf.Sin(a))*.49f,new Vector2(Mathf.Cos(b),Mathf.Sin(b))*.49f,hero.Ink);
                }
            }
        }
        var tracker=UnityEngine.Object.FindObjectOfType<Il2CppEmber.Scopes.Battle.DamageTracker.Controller.DamageTrackerUIController>(true);
        for(int i=0;i<tools.Length;i++)
        {
            int tool=i;
            bool category=i==0 || i==6 || i==7 || i==9;
            int mode=i==6 ? 1 : i==7 ? 2 : i==9 ? 3 : 0;
            var rect=tools[i]=Area(page,ToolNames[i],category?.03f:.97f,category?.69f-mode*.14f:i==8?.065f:i>=3?.395f-(i-3)*.11f:i==2?.55f:.69f,0,0);
            rect.sizeDelta=Vector2.one*Mathf.Min(page.rect.width*.048f,page.rect.height*.115f);
            rect.pivot=new Vector2(.5f,.5f);
            StatsButton(rect,"",()=>{if(category){SelectStatMode(mode);OpenStats();} else if(tool>=3){if(tool==3) showAbilityEvents=!showAbilityEvents; else if(tool==4) showRush=!showRush; else if(tool==5) showStall=!showStall; else showEnemies=!showEnemies; OpenStats();} else if(tool>0){deltaMode=tool==2;OpenStats();}},category ? statMode==mode : (i==3 ? showAbilityEvents : i==4 ? showRush : i==5 ? showStall : i==8 ? showEnemies : deltaMode?i==2:i==1));
            if(category)
            {
                if(mode==3)
                {
                    PlaceSummaryIcon(rect,3);
                }
                else if(tracker && tracker._modeToggles!=null && tracker._modeToggles.Length>mode)
                {
                    var native=tracker._modeToggles[mode];
                    var visual=UnityEngine.Object.Instantiate(native.gameObject,rect,false);
                    var copied=visual.GetComponent<Toggle>();
                    copied.enabled=false;
                    foreach(var graphic in visual.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget=false;
                    var bounds=visual.GetComponent<RectTransform>();
                    Stretch(bounds);
                    bounds.offsetMin=new Vector2(3,3);
                    bounds.offsetMax=new Vector2(-3,-3);
                }
            }
            else
            {
                if(i==3) Paint(Area(page,"Event divider",.946f,.46f,.048f,.003f),Inks[0]);
                PlaceSummaryIcon(rect,i==8 ? 2 : i+3);
            }
        }
        chartIndices.Clear();
        bool emptyBackup=selectedHistory?.IsBackup==true && !selectedHistory.VisibleIn(statMode);
        if(emptyBackup)
        {
            string message=statMode switch {
                0 => selectedHistory.Name+" dealt no damage this fight.",
                1 => selectedHistory.Name+" took no damage this fight.",
                2 => selectedHistory.Name+" applied no healing or shielding this fight.",
                _ => "Backups have no on-field attribute history."
            };
            StatsText(Area(page,"No contributions",.09f,.38f,.82f,.15f),message,18);
        }
        for(int c=0;!emptyBackup && c<Categories.Length;c++)
        {
            if(statMode==3 && c>=6)
            {
                bool changed=false;
                foreach(var hero in VisibleHistories())
                    if((selectedHistory==null || selectedHistory==hero) && hero.Attributes.Exists(a=>a[c]!=hero.Opening[c])) {changed=true;break;}
                if(!changed) continue;
            }
            chartIndices.Add(c);
        }
        var chartParent=page;
        statViewport=null;
        if(statMode==3 && !emptyBackup)
        {
            statViewport=Area(page,"Stat viewport",.082f,.026f,.823f,.801f);
            Paint(statViewport,Color.clear);
            statViewport.gameObject.AddComponent<RectMask2D>();
            var scroll=statViewport.gameObject.AddComponent<ScrollRect>();
            chartParent=Area(statViewport,"Stats content",0,1,1,0);
            chartParent.pivot=new Vector2(.5f,1);
            chartParent.anchoredPosition=Vector2.zero;
            chartParent.sizeDelta=new Vector2(0,statViewport.rect.height*((chartIndices.Count+1)/2)*.5f);
            var rail=Area(page,"Stat scrollbar",.912f,.032f,.009f,.788f);
            Paint(rail,Paper);
            var handle=Area(rail,"Handle",0,0,1,1);
            Paint(handle,new Color(.72f,.68f,.53f));
            var bar=rail.gameObject.AddComponent<Scrollbar>();
            bar.direction=Scrollbar.Direction.BottomToTop;
            bar.handleRect=handle; bar.targetGraphic=handle.GetComponent<Image>();
            scroll.verticalScrollbar=bar;
            scroll.viewport=statViewport; scroll.content=chartParent; scroll.horizontal=false;
            scroll.movementType=ScrollRect.MovementType.Clamped; scroll.scrollSensitivity=35;
        }
        foreach(int c in chartIndices) DrawChart(chartParent,c);
        marker=Area(page,"Sample",.5f,.5f,0,0);
        marker.sizeDelta=Vector2.one*8;
        Paint(marker,Color.white);
        hoverTip=Area(page,"Tooltip",.5f,.5f,0,0);
        hoverTip.sizeDelta=new Vector2(220,32);
        Paint(hoverTip,new Color(.09f,.12f,.12f));
        tipText=StatsText(hoverTip,"",16);
        marker.gameObject.SetActive(false);
        hoverTip.gameObject.SetActive(false);
    }
    private static Image Line(RectTransform plot,Vector2 a,Vector2 b,Color color)
    {
        var image = CreateRect("Line",plot).AddComponent<Image>();
        image.color=color; image.raycastTarget=false;
        PlaceStroke(image.rectTransform,Vector2.Scale(a,plot.rect.size),Vector2.Scale(b,plot.rect.size),2);
        return image;
    }

    private float Value(DamageHistory hero,int category,int i)
    {
        float total=Total(hero,category,i);
        if(!deltaMode) return total;
        float previous=i>0 ? Total(hero,category,i-1) : statMode==3 ? hero.Opening[category] : 0;
        return total-previous;
    }
    private float Total(DamageHistory hero,int category,int i)
    {
        if(statMode==3) return hero.Attributes[i][category];
        return hero.Samples[i][category+(statMode==1 ? 4 : statMode==2 ? 7 : 0)];
    }
    private void DrawChart(RectTransform page,int c)
    {
        bool singleRow=Categories.Length==2;
        int position=chartIndices.IndexOf(c), rows=(chartIndices.Count+1)/2;
        var card = statMode==3 ? Area(page,Categories[c], .008f+(position%2)*.50f,1-(1+position/2)/(float)rows+.012f,.481f,1f/rows-.022f) : Area(page,Categories[c],.082f+(c%2)*.426f,singleRow?.026f:.442f-(c/2)*.416f,.409f,singleRow?.801f:.385f);

        Border(card,new Color(.43f,.45f,.40f),1);
        var heading=StatsText(Area(card,"Category",.02f,.78f,.96f,.19f),Categories[c],21);
        heading.color=Inks[c%Inks.Length];
        if(statMode==3)
        {
            if(!statArt) foreach(var art in Resources.FindObjectsOfTypeAll<StatArt>()) {statArt=art;break;}
            if(statArt)
            {
                var kind=statKinds[c];
                if(statArt.StatIconTexts.TryGetValue(kind,out var icon))
                {
                    heading.spriteAsset=ChartTitleStyle.spriteAsset;
                    heading.richText=true;
                    heading.text=icon+" "+Categories[c];
                }
                if(statArt.StatColors.TryGetValue(kind,out var ink)) heading.color=ink;
            }
        }

        bool eventsVisible=showAbilityEvents || showRush || showStall || showEnemies || combatantEvents.Count>0;
        float markerSpace=card.rect.height*.20f;
        const float baseline=.26f;
        var plot=plots[c]=Area(card,"Plot",.105f,baseline,.86f,.77f-baseline);
        int last=sampleTimes.Count-1;
        float max=0,min=0;
        int count=0;
        foreach(var hero in VisibleHistories())
            if(selectedHistory==null || selectedHistory==hero)
            {
                count++;
                for(int i=0;i<=last;i++) {float value=Value(hero,c,i); max=Math.Max(max,value); min=Math.Min(min,value);}
            }
        if(max==min) max=min+1;
        chartMax[c]=max; chartMin[c]=min;
        rushBands[c]=Area(plot,"Rush interval",0,0,0,1);
        Paint(rushBands[c],new Color(1,.83f,.16f,.09f));
        rushBands[c].GetComponent<Image>().raycastTarget=false;
        rushBands[c].gameObject.SetActive(false);
        float duration=Math.Max(.001f,sampleTimes[last]);
        for(int i=0;i<=2;i++)
        {
            float y=i*.5f;
            Line(plot,new Vector2(-.5f,y-.5f),new Vector2(.5f,y-.5f),new Color(.23f,.29f,.28f));
        }
        StatsText(Area(card,"Max",0,.67f,.14f,.13f),max.ToString("#,0.##"),14);
        StatsText(Area(card,"Zero",0,baseline-.06f,.14f,.13f),min.ToString("#,0.##"),14);
        StatsText(Area(card,"Start",.09f,.02f,.1f,.14f),"0s",14);
        StatsText(Area(card,"End",.82f,.02f,.16f,.14f),duration.ToString("0.#")+"s",14);
        int series=0;
        foreach(var hero in VisibleHistories())
        {
            if(selectedHistory!=null && selectedHistory!=hero) continue;
            if(deltaMode)
            {
                for(int i=0;i<=last;i++)
                {
                    float change=Value(hero,c,i);
                    if(change==0) continue;
                    float left=i==0 ? 0 : (sampleTimes[i-1]+sampleTimes[i])/(2*duration);
                    float right=i==last ? 1 : (sampleTimes[i]+sampleTimes[i+1])/(2*duration);
                    float width=(right-left)/count;
                    var bar=Area(plot,"Delta",left+(series+.06f)*width,(Math.Min(change,0)-min)/(max-min),width*.88f,Math.Abs(change)/(max-min));
                    var ink=hero.Ink;
                    Paint(bar,ink);
                    deltaBars.Add((bar.GetComponent<Image>(),ink,$"{hero.Name}   {sampleTimes[i]:0.#}s\nChange {change:+#,0.##;-#,0.##;0}   Total {Total(hero,c,i):#,0.##}"));
                }
                series++;
                continue;
            }
            Vector2 prev=new(-.5f,(Value(hero,c,0)-min)/(max-min)-.5f);
            for(int i=1;i<=last;i++)
            {
                Vector2 point=new(sampleTimes[i]/duration-.5f,(Value(hero,c,i)-min)/(max-min)-.5f);
                strokes.Add((hero,Line(plot,prev,point,hero.Ink)));
                prev=point;
            }
        }
        if(eventsVisible) DrawAbilityEvents(plot,duration,markerSpace);
    }

    private bool showRush,showStall,keywordCaptureFailed;
    private readonly RectTransform[] rushBands=new RectTransform[8];
    private sealed class KeywordTrack
    {
        public object HudOwner;
        public bool Rush, Active, HasOwner, Seen;
        public EntityId Owner;
        public Sprite Icon;
        public string Name;
        public long PreviousTime,PreviousTimer;
    }
    private readonly Dictionary<(Il2CppSystem.Guid Effect,bool Rush),KeywordTrack> effectTracks=new();
    private readonly Dictionary<(Il2CppSystem.Guid Hero,string Ability,bool Rush),KeywordTrack> abilityTracks=new();
    private readonly List<(KeywordTrack Track,long Start,long End)> keywordEvents=new();
    private static Sprite badgeSprite;
    private static void CircleBadge(RectTransform rect)
    {
        if(!badgeSprite)
        {
            var texture=new Texture2D(32,32,TextureFormat.RGBA32,false);
            for(int y=0;y<32;y++) for(int x=0;x<32;x++)
            {
                float d=new Vector2(x-15.5f,y-15.5f).magnitude;
                texture.SetPixel(x,y,d>15.5f?Color.clear:d>14?new Color(.85f,.82f,.66f,.83f):new Color(.06f,.08f,.09f,.78f));
            }
            texture.Apply();
            badgeSprite=Sprite.Create(texture,new Rect(0,0,32,32),new Vector2(.5f,.5f));
        }
        var img=rect.gameObject.AddComponent<Image>();img.sprite=badgeSprite;img.raycastTarget=false;
    }

    private static void RecordKeywordStates(Il2CppEmber.Scopes.Battle.SimulationRelay.Services.SimulationRelayService __instance,ReadOnlyFrame __0)
    {
        var m=instance;
        if(m==null || m.keywordCaptureFailed || m.playing || __0?.Frame?.Pointer!=m.liveFrame || m.runner==IntPtr.Zero) return;
        try { m.ReadKeywords(__instance,__0.Frame); }
        catch(Exception ex){m.keywordCaptureFailed=true;m.LoggerInstance.Warning($"Rush/Stall timeline unavailable: {ex}");}
    }

    private void ReadKeywords(Il2CppEmber.Scopes.Battle.SimulationRelay.Services.SimulationRelayService service, Frame frame)
    {
        var data=service.Data;
        long now=frame.TimeSinceStart.RawValue;
        void Observe(KeywordTrack k,Relay.ActivationStateData state)
        {
            long timer=state.CurrentTimer.RawValue;
            bool refreshed=k.Active && Math.Abs(timer-k.PreviousTimer)>Math.Max(1,now-k.PreviousTime)*2;
            if(k.Rush && state.IsActive && (!k.Active || refreshed))
            {
                long start=k.Seen ? now : 0;
                keywordEvents.Add((k,start,start+state.TotalDuration.RawValue));
            }
            if(!k.Rush && !k.Active && state.IsActive) keywordEvents.Add((k,now,now));
            k.Active=state.IsActive;k.PreviousTimer=timer;k.PreviousTime=now;k.Seen=true;
        }
        void Effect(Relay.EffectActivationStateData state,bool rush,object hudOwner,Func<(Sprite Icon,string Name)> resolve)
        {
            var key=(state.EffectId.Guid,rush);
            if(!effectTracks.TryGetValue(key,out var k))
            {
                if(!frame.TryGetEffect(state.EffectId,out var effect) || effect==null || !effect.IsPlayerEffect) return;
                var source=ReadKeywordSource(()=>OriginSource(effect.OriginData));
                if(source.Name is null) source=ReadKeywordSource(resolve);
                if(source.Name is null)
                {
                    LoggerInstance.Warning($"Unresolved timeline source for effect {state.EffectId}, origin {effect.OriginData?.OriginType}.");
                    source.Name="Unknown source";
                }
                k=new KeywordTrack{ HudOwner=hudOwner,Rush=rush,Icon=source.Icon,Name=source.Name };
                var owners=frame.EffectsState.EffectOwners;
                if(owners.ContainsKey(state.EffectId)){k.HasOwner=true;k.Owner=owners[state.EffectId];}
                effectTracks[key]=k;
            }
            Observe(k,state.ActivationState);
        }
        void Active(Relay.BalancingEntryActivationStateData state,bool rush,Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters.HeroId hudOwner)
        {
            var id=state.BalancingEntryId;
            // The relay can return a fresh wrapper for the same balancing entry each update.
            var key=(hudOwner.Guid,id.ToString(),rush);
            if(!abilityTracks.TryGetValue(key,out var k))
            {
                var ability=Il2CppEmber.Balancing.BalancingExtensions.ToEntry(new Il2Cppgg.leyline.balancing.Data.BalancingRef<Sources.Abilities.ActiveAbilities.IActiveAbilityEntry>(id)).TryCast<Sources.Abilities.ActiveAbilities.ActiveAbilityEntry>();
                if(!frame.EffectsState.ActiveAbilityKeywordOwners.TryGetValue(id,out var owner)) return;
                k=new KeywordTrack{HudOwner=hudOwner,Rush=rush,HasOwner=true,Owner=owner,Icon=ability.Icon,Name=SourceName(ability,ability.Title)};
                abilityTracks[key]=k;
            }
            Observe(k,state.ActivationState);
        }
        foreach(bool rush in new[]{true,false})
        {
            foreach(var pair in (rush?data.ItemRushStates:data.ItemStallStates))
                foreach(var v in pair.Value) Effect(v,rush,pair.Key,()=>{
                    if(!service._gameRegistryReader.TryGetItemData(pair.Key,out var item)) return default;
                    var entry=item.TryCast<Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Items.ItemData>()?.ItemEntry?.TryCast<Sources.Items.ItemEntry>();
                    return (entry.Icon,SourceName(entry,entry.Title));
                });
            foreach(var pair in (rush?data.RelicRushStates:data.RelicStallStates))
                foreach(var v in pair.Value) Effect(v,rush,pair.Key,()=>{
                    if(!service._playerReader.TryGetRelicData(pair.Key,out var relic)) return default;
                    var entry=relic.TryCast<Il2CppEmber.Scopes.GameRun.Player.Data.Relics.RelicData>()?.RelicEntry?.TryCast<Sources.Relics.RelicEntry>();
                    return (entry.Icon,SourceName(entry,entry.Title));
                });
            foreach(var pair in (rush?data.PassiveAbilityRushStates:data.PassiveAbilityStallStates))
                foreach(var v in pair.Value) Effect(v,rush,pair.Key.Item1,()=>{
                    var heroId=pair.Key.Item1;
                    if(!service._gameRegistryReader.TryGetHeroData(heroId,out var holder)) return default;
                    var hero=holder.TryCast<Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters.HeroData>();
                    if(hero is null) return default;
                    // Query the relay with the holder's actual reference and match this effect instance.
                    var states=rush?data.PassiveAbilityRushStates:data.PassiveAbilityStallStates;
                    var abilities=hero._passiveAbilities;
                    for(int index=0; index<abilities.Count; index++)
                    {
                        var reference=abilities[index];
                        if(reference is null) continue;
                        var lookup=new Il2CppSystem.ValueTuple<Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters.HeroId,Il2Cppgg.leyline.balancing.Data.BalancingRef<Sources.Abilities.PassiveAbilities.IPassiveAbilityEntry>>(heroId,reference);
                        if(!states.TryGetValue(lookup,out var matches)) continue;
                        foreach(var match in matches)
                        {
                            if(!match.EffectId.Equals(v.EffectId)) continue;
                            var entry=Il2CppEmber.Balancing.BalancingExtensions.ToEntry(reference).TryCast<Sources.Abilities.PassiveAbilities.PassiveAbilityEntry>();
                            return (entry.Icon,SourceName(entry,entry.Title));
                        }
                    }
                    return default;
                });
            foreach(var pair in (rush?data.RankModifierRushStates:data.RankModifierStallStates))
                foreach(var v in pair.Value) Effect(v,rush,pair.Key.Item1,()=>{
                    var heroId=pair.Key.Item1;
                    if(!service._gameRegistryReader.TryGetHeroData(heroId,out var holder)) return default;
                    var hero=holder.TryCast<Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters.HeroData>();
                    if(hero is null) return default;
                    // Query the relay with the holder's actual reference and match this effect instance.
                    var states=rush?data.RankModifierRushStates:data.RankModifierStallStates;
                    var modifiers=hero.AppliedRankModifiers;
                    for(int rank=0; rank<=MaxFormationRankKey; rank++)
                    {
                        if(!modifiers.ContainsKey(rank)) continue;
                        var reference=modifiers[rank];
                        if(reference is null) continue;
                        var lookup=new Il2CppSystem.ValueTuple<Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters.HeroId,Il2Cppgg.leyline.balancing.Data.BalancingRef<Sources.RankModifiers.IRankModifierEntry>>(heroId,reference);
                        if(!states.TryGetValue(lookup,out var matches)) continue;
                        foreach(var match in matches)
                        {
                            if(!match.EffectId.Equals(v.EffectId)) continue;
                            var entry=Il2CppEmber.Balancing.BalancingExtensions.ToEntry(reference).TryCast<Sources.RankModifiers.RankModifierEntry>();
                            return (entry.Icon,SourceName(entry,entry.Title));
                        }
                    }
                    return default;
                });
            foreach(var pair in (rush?data.ActiveAbilityRushStates:data.ActiveAbilityStallStates)) Active(pair.Value,rush,pair.Key.Item1);
        }
    }

    private static (Sprite Icon,string Name) ReadKeywordSource(Func<(Sprite Icon,string Name)> resolve)
    {
        try
        {
            var source=resolve();
            if(!string.IsNullOrWhiteSpace(source.Name)) return source;
        }
        catch(Il2CppInterop.Runtime.Il2CppException) { }
        catch(NullReferenceException) { }
        // Some relay entries carry an empty balancing reference. Their activation timer is still valid.
        return default;
    }

    private static (Sprite Icon,string Name) OriginSource(EffectOriginData origin)
    {
        if(origin is null) return default;
        // IL2CPP boxes a populated nullable field as its underlying entry ID.
        var field=IL2CPP.il2cpp_class_get_field_from_name(IL2CPP.il2cpp_object_get_class(origin.Pointer),"<OriginEntryId>k__BackingField");
        if(field==IntPtr.Zero) return default;
        var boxed=IL2CPP.il2cpp_field_get_value_object(field,origin.Pointer);
        if(boxed==IntPtr.Zero || IL2CPP.il2cpp_object_get_class(boxed)!=Il2CppClassPointerStore<BalancingEntryId>.NativeClassPtr) return default;
        var id=new BalancingEntryId(boxed);
        switch(origin.OriginType)
        {
            case EffectOriginType.Item:
            case EffectOriginType.ItemQuest:
                var item=BalancingExtensions.ToEntry(new BalancingRef<Sources.Items.IItemEntry>(id))?.TryCast<Sources.Items.ItemEntry>();
                return item is null ? default : (item.Icon,SourceName(item,item.Title));
            case EffectOriginType.Relic:
            case EffectOriginType.RelicQuest:
                var relic=BalancingExtensions.ToEntry(new BalancingRef<Sources.Relics.IRelicEntry>(id))?.TryCast<Sources.Relics.RelicEntry>();
                return relic is null ? default : (relic.Icon,SourceName(relic,relic.Title));
            case EffectOriginType.RankModifier:
                var rank=BalancingExtensions.ToEntry(new BalancingRef<Sources.RankModifiers.IRankModifierEntry>(id))?.TryCast<Sources.RankModifiers.RankModifierEntry>();
                return rank is null ? default : (rank.Icon,SourceName(rank,rank.Title));
            case EffectOriginType.PassiveAbility:
                var passive=BalancingExtensions.ToEntry(new BalancingRef<Sources.Abilities.PassiveAbilities.IPassiveAbilityEntry>(id))?.TryCast<Sources.Abilities.PassiveAbilities.PassiveAbilityEntry>();
                return passive is null ? default : (passive.Icon,SourceName(passive,passive.Title));
            case EffectOriginType.ActiveAbility:
                var active=BalancingExtensions.ToEntry(new BalancingRef<Sources.Abilities.ActiveAbilities.IActiveAbilityEntry>(id))?.TryCast<Sources.Abilities.ActiveAbilities.ActiveAbilityEntry>();
                return active is null ? default : (active.Icon,SourceName(active,active.Title));
            default:
                return default;
        }
    }
    private static string SourceName(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase entry,string fallback)
    {
        var named=entry.TryCast<Il2Cppgg.leyline.balancing.Data.INamedBalancingEntry>();
        var name=named is null ? null : Il2CppEmber.Balancing.Extensions.BalancingLocalizationExtensions.GetLocalizedName(named);
        return string.IsNullOrWhiteSpace(name) ? fallback : name;
    }

    private bool showAbilityEvents;
    private readonly SortedDictionary<long,List<(EntityId Hero,Sprite Icon,string Name)>> abilityEvents=new();
    private readonly List<(RectTransform Rect,string Tip,float Start,float End)> eventTips=new();

    private bool showEnemies;

    private readonly List<(long Time,Sprite Icon,string Name,bool Enemy,bool Death)> combatantEvents=new();

    private void RecordCombatantEvent(Il2CppEmber.Simulation.Core.State.Entities.Entity entity,long time,bool death,string ability=null)
    {
        var character=entity.CharacterEntry;
        if(character is null) return;
        var visual=entity.IsHero ? character.TryCast<HeroEntry>()?.VisualConfig :
            character.TryCast<Sources.Characters.Enemies.EnemyEntry>()?.VisualConfig;
        var portrait=visual?.SmallPortraitSprite;
        if(!portrait) portrait=visual?.SquarePortraitSprite;
        if(!portrait) portrait=visual?.PortraitSprite;
        var enemy=character.TryCast<Sources.Characters.Enemies.EnemyEntry>();
        string name=enemy is null ? entity.GetName() : SourceName(enemy,enemy.Title);
        if(string.IsNullOrWhiteSpace(name)) name=enemy?.NameLocaKey?.EnglishText;
        if(string.IsNullOrWhiteSpace(name)) name=entity.GetName();
        if(string.IsNullOrWhiteSpace(name)) name=portrait ? portrait.name : enemy?.NameLocaKey?.Key;
        if(string.IsNullOrWhiteSpace(name)) name=entity.IsHero ? "Hero" : "Enemy";
        combatantEvents.Add((time,portrait,name+(death?" died":" cast "+ability),!entity.IsHero,death));
    }
    private static void RecordAbilityEvent(Il2CppEmber.Simulation.Core.State.Components.ActiveAbilityComponent __instance,
        Frame __0, Il2CppEmber.Simulation.Core.State.Entities.Entity __1)
    {
        var m=instance;
        if(m==null || !m.captureIds || __0.Pointer!=m.liveFrame) return;
        var entry=__instance.AbilityEntry?.TryCast<Il2CppEmber.Balancing.Sheets.Abilities.ActiveAbilities.ActiveAbilityEntry>();
        if(entry is null) return;
        long time=__0.TimeSinceStart.RawValue;
        if(!__1.IsHero) {m.RecordCombatantEvent(__1,time,false,entry.Title); return;}
        if(!m.abilityEvents.TryGetValue(time,out var events)) m.abilityEvents[time]=events=new();
        events.Add((__1.Id,entry.Icon,__1.GetName()+" · "+entry.Title));
    }

    private void DrawAbilityEvents(RectTransform plot,float duration,float markerSpace)
    {
        var groups=new SortedDictionary<long,List<(Sprite Icon,string Name,long Start,bool Death,bool HeroDeath)>>();
        void Add(long t,Sprite icon,string name,long start,bool death=false,bool heroDeath=false)
        {
            if(!groups.TryGetValue(t,out var list)) groups[t]=list=new();
            list.Add((icon,name,start,death,heroDeath));
        }
        foreach(var e in combatantEvents)
            if(!e.Enemy || showEnemies) Add(e.Time,e.Icon,e.Name,-1,e.Death,e.Death && !e.Enemy);
        if(showAbilityEvents) foreach(var group in abilityEvents)
            foreach(var e in group.Value)
                if(damageHistory.TryGetValue(e.Hero,out var h) && (selectedHistory==null || selectedHistory==h))
                    Add(group.Key,e.Icon,e.Name,-1);
        void AddKeyword(KeywordTrack k,long end,long start)
        {
            if(k.Rush ? !showRush : !showStall) return;
            if(selectedHistory != null && k.HasOwner &&
                (!damageHistory.TryGetValue(k.Owner,out var hero) || selectedHistory != hero)) return;
            Add(end,k.Icon,k.Name+(k.Rush?" · Rush":" · Stall"),k.Rush?start:-1);
        }
        long fightEnd=steps.Count>0 ? steps[steps.Count-1].Clock : FP.FromFloat_UNSAFE(duration).RawValue;
        foreach(var e in keywordEvents)
            AddKeyword(e.Track,e.Track.Rush ? Math.Min(e.End,fightEnd) : e.End,e.Start);
        // Keep every event at its recorded time. Stack the badges when their screen positions overlap.
        var markers=new List<(float X,List<(Sprite Icon,string Name,long Start,bool Death,bool HeroDeath,float Seconds)> Events)>();
        float width=Mathf.Max(1,plot.rect.width);
        float lastCenter=float.NegativeInfinity;
        foreach(var group in groups)
        {
            float seconds=FP.FromRaw(group.Key).AsFloat;
            float x=Mathf.Clamp01(seconds/duration);
            var lineColor=group.Value.Exists(e=>e.HeroDeath) ? new Color(1f,.20f,.22f,.9f) : new Color(.82f,.82f,.75f,.48f);
            for(int j=0;j<12;j++)
                Line(plot,new(x-.5f,j/12f-.5f),new(x-.5f,(j+.35f)/12f-.5f),lineColor);
            float center=Mathf.Clamp(x*width,8.5f,width-8.5f);
            if(center-lastCenter>=18f)
            {
                markers.Add((x,new()));
                lastCenter=center;
            }
            var stack=markers[markers.Count-1].Events;
            foreach(var e in group.Value) stack.Add((e.Icon,e.Name,e.Start,e.Death,e.HeroDeath,seconds));
        }
        foreach(var marker in markers)
        {
            float x=marker.X;
            var events=marker.Events;
            string tip="";
            foreach(var e in events) tip+=(tip.Length==0?"":"\n")+Mathf.FloorToInt(e.Seconds)+"s · "+e.Name;
            for(int j=0;j<Math.Min(events.Count,3);j++)
            {
                var rect=Area(plot,"Ability use",x,0,0,0);
                float pitch=Mathf.Min(18f,markerSpace/Math.Min(events.Count,3));
                float diameter=Mathf.Min(17f,pitch*.88f);
                rect.pivot=new Vector2(.5f,.5f);
                rect.sizeDelta=Vector2.one*diameter;
                float half=diameter*.5f;
                rect.anchoredPosition=new Vector2(Mathf.Clamp(x*plot.rect.width,half,plot.rect.width-half)-x*plot.rect.width,
                    -(j+.5f)*pitch);
                CircleBadge(rect);
                if(j==2)
                {
                    for(int k=0;k<16;k++)
                    {
                        float a=k*Mathf.PI/8,b=(k+1)*Mathf.PI/8;
                        Line(rect,new Vector2(Mathf.Cos(a),Mathf.Sin(a))*.48f,new Vector2(Mathf.Cos(b),Mathf.Sin(b))*.48f,Inks[0]);
                    }
                    StatsText(rect,"…",14);
                }
                else if(!events[j].Icon)
                {
                    bool rush=events[j].Start>=0;
                    string label=events[j].Death ? "×" : rush ? "R" : events[j].Name.EndsWith(" · Stall") ? "S" : "•";
                    StatsText(rect,label,14).color=events[j].Death ? Color.red : rush ? Inks[2] : Inks[3];
                }
                else
                {
                    var icon=Area(rect,"Source icon",.12f,.12f,.76f,.76f).gameObject.AddComponent<Image>();icon.sprite=events[j].Icon;icon.preserveAspect=true;icon.raycastTarget=false;
                }
                if(events[j].Death && j<2)
                    for(int edge=0;edge<20;edge++)
                    {
                        float a=edge*Mathf.PI/10,b=(edge+1)*Mathf.PI/10;
                        Line(rect,new Vector2(Mathf.Cos(a),Mathf.Sin(a))*.48f,new Vector2(Mathf.Cos(b),Mathf.Sin(b))*.48f,Color.red);
                    }
                long start=events[j].Start;
                eventTips.Add((rect,j<2 ? Mathf.FloorToInt(events[j].Seconds)+"s · "+events[j].Name : tip,start<0?-1:FP.FromRaw(start).AsFloat/duration,events[j].Seconds/duration));
            }
        }
    }

    private readonly List<(DamageHistory Hero,Image Image)> strokes=new();
    private DamageHistory focusedHero;
    private void UpdateStatsHover()
    {
        if (!previousRecap || !previousRecap.activeInHierarchy) UpdateKeywordTooltip();
        else if (arrowOrigin || (keywordTooltip && keywordTooltip.gameObject.activeSelf))
        {
            HideSummaryArrows();
            if (keywordTooltip) keywordTooltip.gameObject.SetActive(false);
        }
        if (panel && summaryRow && !playing && !statsHeader && Time.unscaledTime >= nextStatsHeaderCheck)
        {
            nextStatsHeaderCheck=Time.unscaledTime+.5f;
            AddStatsTab();
        }
        if (previousRecap && previousRecap.activeInHierarchy)
        {
            recapCharts?.UpdateChartHover();
            return;
        }
        UpdateChartHover();
    }

    private void UpdateChartHover()
    {
        if (!statsPage || !statsPage.activeInHierarchy || damageHistory.Count==0 || statsCaptureFailed || Mouse.current == null) return;
        var canvas=statsPage.GetComponentInParent<Canvas>().rootCanvas;
        var camera=canvas.renderMode==RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var mouse=Mouse.current.position.ReadValue();
        DamageHistory focus=null;
        string tip=null;
        marker.gameObject.SetActive(false);
        for(int k=0;k<tools.Length;k++) if(RectTransformUtility.RectangleContainsScreenPoint(tools[k],mouse,camera)) tip=ToolNames[k];
        if(highlightedBar) highlightedBar.color=highlightedInk;
        highlightedBar=null;
        if(deltaMode && (!statViewport || RectTransformUtility.RectangleContainsScreenPoint(statViewport,mouse,camera)))
            foreach(var bar in deltaBars)
                if(RectTransformUtility.RectangleContainsScreenPoint(bar.Image.rectTransform,mouse,camera))
                {
                    highlightedBar=bar.Image; highlightedInk=bar.Ink;
                    bar.Image.color=Color.Lerp(bar.Ink,Color.white,.55f); tip=bar.Tip; break;
                }
        foreach(int c in chartIndices)
        {
            if(deltaMode) break;
            if(statViewport && !RectTransformUtility.RectangleContainsScreenPoint(statViewport,mouse,camera)) break;
            var r=plots[c];
            int i=sampleTimes.Count-1;
            bool hover=RectTransformUtility.ScreenPointToLocalPointInRectangle(r,Mouse.current.position.ReadValue(),camera,out var local) && r.rect.Contains(local);
            if(hover)
            {
                float time=Mathf.InverseLerp(r.rect.xMin,r.rect.xMax,local.x)*sampleTimes[i];
                i=sampleTimes.BinarySearch(time);
                if(i<0) { i=Math.Min(~i,sampleTimes.Count-1); if(i>0 && time-sampleTimes[i-1]<sampleTimes[i]-time) i--; }
                int left=i;
                if(sampleTimes[i]>time && i>0) left--;
                int right=Math.Min(left+1,sampleTimes.Count-1);
                float fraction=Mathf.InverseLerp(sampleTimes[left],sampleTimes[right],time);
                float best=12;
                foreach(var hero in VisibleHistories())
                {
                    if(selectedHistory!=null && selectedHistory!=hero) continue;
                    float y=(Mathf.Lerp(Value(hero,c,left),Value(hero,c,right),fraction)-chartMin[c])/(chartMax[c]-chartMin[c]);
                    float distance=Mathf.Abs(local.y-(r.rect.yMin+y*r.rect.height));
                    if(distance>=best) continue;
                    best=distance;
                    focus=hero;
                }
                if(focus==null) continue;
                float x=sampleTimes[i]/Math.Max(.001f,sampleTimes[sampleTimes.Count-1]);
                marker.position=r.TransformPoint(new Vector2(r.rect.xMin+x*r.rect.width,r.rect.yMin+r.rect.height*(Value(focus,c,i)-chartMin[c])/(chartMax[c]-chartMin[c])));
                marker.gameObject.SetActive(true);
                tip=$"{focus.Name}   {sampleTimes[i]:0.#}s   {Value(focus,c,i):#,0.##}";
            }
        }
        if(focusedHero!=focus)
        {
            focusedHero=focus;
            foreach(var stroke in strokes)
                stroke.Image.color=focus==null ? stroke.Hero.Ink : stroke.Hero==focus ?
                    Color.Lerp(stroke.Hero.Ink,Color.white,.45f) : Color.Lerp(stroke.Hero.Ink,Paper,.75f);
        }
        float from=-1,to=0;
        foreach(var e in eventTips) if((!statViewport || RectTransformUtility.RectangleContainsScreenPoint(statViewport,mouse,camera)) && RectTransformUtility.RectangleContainsScreenPoint(e.Rect,mouse,camera)) {tip=e.Tip;from=e.Start;to=e.End;break;}
        foreach(int c in chartIndices){var band=rushBands[c];band.gameObject.SetActive(from>=0);if(from>=0){band.anchorMin=new Vector2(from,0);band.anchorMax=new Vector2(to,1);}}
        hoverTip.gameObject.SetActive(tip!=null);
        if(tip==null) return;
        var page=statsPage.GetComponent<RectTransform>();
        RectTransformUtility.ScreenPointToLocalPointInRectangle(page,mouse,camera,out var pointer);
        float halfHeight=16+12*(tip.Split((char)10).Length-1);
        hoverTip.sizeDelta=new Vector2(220,halfHeight*2);
        hoverTip.localPosition=new Vector2(Mathf.Clamp(pointer.x+120,page.rect.xMin+110,page.rect.xMax-110),Mathf.Clamp(pointer.y+halfHeight+7,page.rect.yMin+halfHeight,page.rect.yMax-halfHeight));
        tipText.text=tip;
    }
}
