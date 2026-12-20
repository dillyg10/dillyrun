using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Scopes.Battle.UI.Hud;
using Il2CppEmber.Balancing.SimulationBridge;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.UI.Relics;
using Il2CppEmber.Scopes.GameRun.UI.Slots;
using Il2CppEmber.Scopes.GameRun.UI.Slots.Equipment;
using Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private sealed class Hotspot
    {
        internal RectTransform Rect, Anchor;
        internal Action Action;
        internal TextMeshProUGUI Text;
        internal bool HoverOnly, Remove, Assigned;
        internal Vector2 Offset;
        internal Image Pulse;
        internal RectTransform Highlight;
        internal int Stamp;
    }

    private readonly Dictionary<(int Anchor,int Rank),Hotspot> controls=new();

    private readonly Dictionary<int,(HealthBarView Bar,HeroId Hero)> bars=new();
    private BottomHeroPanelUIController party;
    private ItemReserveUIController bag;
    private RelicUIController relics;
    private Hotspot pressedRemove,pressedUpgrade;
    private int stamp;
    private float refreshAt;
    private static void BarBound(HealthBarView __instance,HeroId __0)
    {
        if(live!=null) live.bars[__instance.GetInstanceID()]=(__instance,__0);
    }

    private static void BarGone(HealthBarView __instance)=>live?.bars.Remove(__instance.GetInstanceID());

    private void Spot(RectTransform anchor,int size,Action action,bool hover=false,bool remove=false,bool upgrade=false,Vector2 offset=default,int rank=0)
    {
        if(!anchor || !anchor.gameObject.activeInHierarchy) return;
        var id=(anchor.GetInstanceID(),rank);
        if(controls.TryGetValue(id,out var existing) &&
           (existing.HoverOnly!=hover || existing.Remove!=remove || (existing.Pulse!=null)!=upgrade))
        {
            // Some HUD layouts reuse the same transform for an empty circle
            // and its occupied portrait. Replace the old click behavior too.
            Remove(existing.Rect);
            controls.Remove(id);
        }
        if(!controls.TryGetValue(id,out var spot))
        {
            var r=Box(screen,"Add",0,0,size,size);
            r.pivot=new Vector2(.5f,.5f);
            // Occupied diamonds must leave the native tooltip raycast intact.
            Fill(r,Color.clear,!remove && (rank==0 || upgrade));
            spot=new Hotspot { Rect=r,Anchor=anchor,HoverOnly=hover,Remove=remove,Assigned=rank>0 && !upgrade };
            controls.Add(id,spot);
            if(remove)
            {
                // Let the native relic receive the entire hover. Only a click in
                // the corner is handled here, without a second raycast target.
                var shield=Box(r,"Remove",size-17,-2,19,19);
                Fill(shield,new Color(.56f,.10f,.075f,.99f));
                Frame(shield,new Color(.85f,.5f,.36f));
                spot.Text=Label(shield,"X",0,0,19,19,15,Color.white,true);
            }
            else
            {
                if(spot.Assigned)
                {
                    var highlight=spot.Highlight=Box(r,"Edit upgrade",size/2f,size/2f,25,25);
                    highlight.pivot=new Vector2(.5f,.5f);
                    highlight.localRotation=Quaternion.Euler(0,0,45);
                    Fill(highlight,new Color(1,.78f,.12f,.22f));
                    Frame(highlight,new Color(1,.86f,.25f));
                    var pencil=Box(highlight,"Pencil",2,-5,16,5);
                    Fill(pencil,Ink);
                    Fill(Box(pencil,"Barrel",1,1,11,3),Gold);
                    Fill(Box(pencil,"Tip",13,1,2,3),Ivory);
                    highlight.gameObject.SetActive(false);
                }
                if(upgrade)
                {
                    var diamond=Box(r,"Available upgrade",size/2f,size/2f,23,23);
                    diamond.pivot=new Vector2(.5f,.5f);
                    diamond.localRotation=Quaternion.Euler(0,0,45);
                    spot.Pulse=Fill(diamond,Gold);
                    Frame(diamond,Gold);
                }
                spot.Text=Label(r,spot.Assigned?"":"+",0,0,size,size,upgrade?22:Math.Min(size-9,28),Gold,true);
                if(!spot.Assigned)
                    Click(r,()=>{ if(!popup && !delete.gameObject.activeSelf) spot.Action(); });
            }
            spot.Text.fontStyle=FontStyles.Bold;
        }
        spot.Offset=offset;
        spot.Action=action;
        spot.Stamp=stamp;
    }

    // The HUD can hide its placeholder graphics while the slot is still empty.
    // Check equipped IDs once per hero, sharing the result across both HUDs.
    private readonly Dictionary<HeroId,ItemId?[]> equipped=new();

    private ItemId?[] EquippedItems(HeroData hero)
    {
        if(equipped.TryGetValue(hero.HeroId,out var items)) return items;
        items=new ItemId?[hero.ItemSlotCount];
        var ids=hero.ToSaveDto().ItemIds;
        for(int j=0;j<Math.Min(ids.Length,items.Length);j++)
        {
            var id=new ItemId(ids[j]);
            if(registry.Data.Items.ContainsKey(id)) items[j]=id;
        }
        return equipped[hero.HeroId]=items;
    }

    private void Equipment(PlaceholderSlotView slot,HeroData hero,int position=-1)
    {
        if(!slot || !slot.gameObject.activeInHierarchy) return;
        int index=slot.SlotIndex;
        if(slot._activeSlotParent && slot._activeSlotParent.activeInHierarchy &&
            ((slot._activeSlotImage && slot._activeSlotImage.gameObject.activeInHierarchy) ||
             !slot._emptySlotParent || !slot._emptySlotParent.activeInHierarchy))
        {
            var icon=ItemRect(slot);
            if(icon) itemViews.Add((slot,icon,NativeCamera(icon),hero,position));
            return;
        }
        if(hero is not null)
        {
            var occupied=EquippedItems(hero);
            index=CardTargets.EquipmentIndex(slot.IsHeroEquipmentSlot,index,position,occupied.Length);
            // The bottom panel can pack empty placeholders after hidden slots.
            if(index<0 || index>=occupied.Length || occupied[index].HasValue)
            {
                if(!slot._emptySlotParent || !slot._emptySlotParent.activeInHierarchy) return;
                index=Array.IndexOf(occupied,null);
                if(index<0) return;
            }
        }
        else if(slot._activeSlotParent && slot._activeSlotParent.activeInHierarchy) return;
        var anchor=slot._emptySlotParent && slot._emptySlotParent.activeInHierarchy ?
            slot._emptySlotParent.GetComponent<RectTransform>() : slot.GetComponent<RectTransform>();
        Spot(anchor,hero is null?42:37,()=>Open("ADD ITEM",catalog.Items.Values,3,
            o=>GiveItem(o.Id,hero,index)),hover:true);
    }

    private void HeroSlot(BottomHeroView slot,int index,bool reserve)
    {
        if(!slot || !slot.isActiveAndEnabled) return;
        if(slot.IsEmpty)
        {
            var frame=slot._frameImage ? slot._frameImage.rectTransform : null;
            if(!frame || !frame.gameObject.activeInHierarchy) frame=slot.DragTransform?.GetComponent<RectTransform>();
            if(!frame || !frame.gameObject.activeInHierarchy) frame=slot.GetComponent<RectTransform>();
            Spot(frame,54,()=>Open(reserve?"ADD TO RESERVE":"ADD TO PARTY",
                catalog.Heroes.Values.Where(x=>!members.Values.Any(h=>h.Id==x.Id)),2,
                o=>CreateMember(new UnitPlan { Id=o.Id, Reserve=reserve?index:-1 })),true);
            return;
        }
        int view=slot.GetInstanceID();
        if(!bindings.TryGetValue(view,out var id) || !members.ContainsKey(id))
        {
            // Mirror BottomHeroPanelUIController.UpdateSlots for reused views.
            // Its active section is ordered, but the reserve has explicit slots.
            bool found=false;
            int activeIndex=0;
            foreach(var candidate in registry.Data.Heroes.Values)
            {
                var key=candidate.HeroId;
                if(registry._dataReader.IsHeroInReserve(key)!=reserve) continue;
                int slotIndex=reserve ? registry._dataReader.GetHeroReserveIndex(key) : activeIndex++;
                if(slotIndex!=index) continue;
                bindings[view]=id=key;
                found=true;
                break;
            }
            if(!found) return;
        }
        if(!members.TryGetValue(id,out var unit) || !registry.Data.Heroes.TryGetValue(id,out var hero)) return;
        if(slot._itemSlotViews is { } equipment)
            for(int i=0;i<equipment.Length;i++) Equipment(equipment[i],hero,i);

        var portrait=slot._heroIcon ? slot._heroIcon.rectTransform : slot.GetComponent<RectTransform>();
        if(!portrait || !portrait.gameObject.activeInHierarchy) portrait=slot.GetComponent<RectTransform>();
        var origin=Center(portrait);
        // Empty ability components can be inactive, or absent altogether. The
        // portrait remains live and follows the native layout in either case.
        var positions=new List<Vector2>();
        if(slot._abilitiesView && slot._abilitiesView._abilities is { } abilities)
            foreach(var ability in abilities)
            {
                if(!ability) continue;
                var frame=ability._frameImage ? ability._frameImage.rectTransform : ability.GetComponent<RectTransform>();
                if(!frame) continue;
                var p=Center(frame)-origin;
                if(p.x>20 && p.x<125 && Mathf.Abs(p.y)<60 && !positions.Any(q=>(p-q).sqrMagnitude<16))
                    positions.Add(p);
            }
        var top=positions.Where(p=>p.y < -7 && p.x>35).OrderBy(p=>p.y).FirstOrDefault();
        if(top==Vector2.zero) top=new Vector2(65,-20);
        if(BaseTrigger(unit)!=null)
            Spot(portrait,27,()=>EditUpgrade(id,1),offset:top,rank:1);
        for(int r=2;r<=Math.Min(4,unit.Rank+1);r++)
        {
            int rank=r;
            var offset=positions.Count==4 ? rank switch {
                2=>positions.OrderBy(p=>p.x).First(),
                3=>positions.OrderByDescending(p=>p.x).First(),
                _=>positions.OrderByDescending(p=>p.y).First()
            } : top+new Vector2(rank==2?-20:rank==3?20:0,rank==4?40:20);
            Spot(portrait,27,()=>EditUpgrade(id,rank),upgrade:rank>unit.Rank,offset:offset,rank:rank);
        }
    }

    private RectTransform relicAdd;
    private void RelicSlots()
    {
        if(!relics || !relics._iconHolderParent || relics._relicViews is null) return;
        var holder=relics._iconHolderParent;
        int count=0;
        RectTransform first=null,second=null;
        foreach(var pair in relics._relicViews)
        {
            var view=pair.Value;
            if(!view || !view.gameObject.activeInHierarchy) continue;
            // Text-only enemy relics (e.g. Decay) disable their icon child.
            var anchor=view._frameImage && view._frameImage.gameObject.activeInHierarchy ?
                view._frameImage.rectTransform : view.GetComponent<RectTransform>();
            var id=pair.Key;
            int index=view.transform.GetSiblingIndex();
            if(index==0) first=anchor;
            else if(index==1) second=anchor;
            count++;
            Spot(anchor,48,()=>deferred=()=>RemoveRelic(id),true,true);
        }
        if(!relicAdd)
        {
            relicAdd=Box(screen,"Add relic",0,0,40,40);
            relicAdd.pivot=new Vector2(.5f,.5f);
            relicAdd.localRotation=Quaternion.Euler(0,0,45);
            Fill(relicAdd,Ink);
            Frame(relicAdd,Gold);
            var plus=Label(relicAdd,"+",0,0,40,40,30,Gold,true);
            plus.rectTransform.pivot=new Vector2(.5f,.5f);
            plus.rectTransform.anchoredPosition=new Vector2(20,-20);
            plus.rectTransform.localRotation=Quaternion.Euler(0,0,-45);
            Click(relicAdd,()=>Open("ADD RELIC",catalog.Relics.Values.Where(o=>!setup.Relics.Contains(o.Id)),3,o=>{
                PickRelic(o.Id);
                relics.UpdateRelicView();
            }));
        }
        var start=first ? Center(first) : new Vector2(46,46);
        int per=Math.Max(1,relics._iconsPerRow);
        int col=count%per;
        float dx=relics._iconWidth+relics._horizontalSpacing;
        float dy=relics._iconHeight+relics._verticalSpacing;
        var canvas=holder.GetComponentInParent<Canvas>();
        float factor=canvas ? canvas.rootCanvas.scaleFactor*root.rect.height/Screen.height : 1;
        // The native offset is half the icon height plus the full spacing.
        var step=first && second && per>1 ? Center(second)-start :
            new Vector2(dx*factor,(relics._iconHeight*.5f+relics._verticalSpacing)*factor);
        relicAdd.anchoredPosition=new Vector2(start.x+step.x*col,
            -start.y-dy*factor*(count/per)-(col%2)*step.y);
    }

    private void RefreshSlots()
    {
        refreshAt=Time.unscaledTime+.22f;
        PositionButtons();
        stamp++;
        equipped.Clear();
        itemViews.Clear();
        if(!party) party=Object.FindObjectOfType<BottomHeroPanelUIController>(true);
        if(!bag) bag=Object.FindObjectOfType<ItemReserveUIController>(true);
        if(!relics) relics=Object.FindObjectOfType<RelicUIController>(true);
        if(party)
        {
            void Section(BottomHeroPanelView panel,bool reserve)
            {
                if(!panel || panel.HeroViews is not { } slots) return;
                for(int i=0;i<slots.Length;i++) HeroSlot(slots[i],i,reserve);
            }
            Section(party._activeHeroPanel,false);
            Section(party._reserveHeroPanel,true);
        }
        if(bag && bag._sideBarGameObject)
            foreach(var item in bag._sideBarGameObject.GetComponentsInChildren<PlaceholderSlotView>(false)) Equipment(item,null);
        foreach(var pair in bars.Values)
        {
            if(!pair.Bar || !pair.Bar.isActiveAndEnabled || !registry.Data.Heroes.TryGetValue(pair.Hero,out var h) ||
                registry._dataReader.IsHeroInReserve(pair.Hero) || pair.Bar._itemSlotViews is not { } slots) continue;
            for(int i=0;i<slots.Length;i++) Equipment(slots[i],h,i);
        }
        RelicSlots();
        foreach(var id in controls.Keys.ToArray())
            if(controls[id].Stamp!=stamp){ Remove(controls[id].Rect); controls.Remove(id); }
    }

    private void TickUI()
    {
        if(Mouse.current?.leftButton.isPressed!=true || !Application.isFocused) pendingEnemy=null;
        if(Time.unscaledTime>=noticeUntil && notice && notice.text.Length!=0) notice.text="";
        if(!popup && !Typing && Keyboard.current?.hKey.wasPressedThisFrame==true) ToggleControls();
        if(TickClear() || hidden) return;
        TickCarets();
        if(popup){ ClearEditHint(); TickPicker(); return; }
        if(enemyDrag!=null){ TickEnemyDrag(); return; }
        bool dragging=Time.frameCount-dragFrame<=2 && deletion!=null;
        if(delete.gameObject.activeSelf!=dragging) delete.gameObject.SetActive(dragging);
        if(dragging)
        {
            bool hit=Over(delete);
            delete.GetComponent<Image>().color=hit ? new Color(.78f,.14f,.10f) : new Color(.40f,.085f,.08f);
            if(Mouse.current?.leftButton.wasReleasedThisFrame==true)
            {
                var discard=deletion;
                deletion=null;
                deferred=()=>{
                    if(hit) discard();
                    Changed();
                };
            }
        }
        else
        {
            if(deletion!=null)
            {
                deletion=null;
                saveAt=Time.unscaledTime+.3f;
            }
            if(Time.unscaledTime>=refreshAt) RefreshSlots();
        }

        if(dragging) ClearEditHint();
        else if(TickInspection()) return;
        else if(Over(metaButton)) EditHint("Edit run meta",150);
        else if(Over(enemyButton)) EditHint("Add enemy",128);
        else if(!OverInspectedCard() && TryPressEnemy()) return;
        if(Mouse.current?.leftButton.isPressed!=true) pressedHero=null;

        foreach(var spot in controls.Values)
        {
            bool visible=!dragging && spot.Anchor && spot.Anchor.gameObject.activeInHierarchy;
            if(visible)
            {
                var p=Center(spot.Anchor)+spot.Offset;
                if(spot.Pulse)
                {
                    float intensity=.13f+.13f*(.5f+.5f*Mathf.Sin(Time.unscaledTime*4f));
                    spot.Pulse.color=new Color(Gold.r,Gold.g,Gold.b,Over(spot.Rect)?.4f:intensity);
                }
                spot.Rect.anchoredPosition=new Vector2(p.x,-p.y);
            }
            if(spot.Rect.gameObject.activeSelf!=visible) spot.Rect.gameObject.SetActive(visible);
            if(visible && spot.Highlight)
            {
                bool highlight=Over(spot.Rect);
                if(spot.Highlight.gameObject.activeSelf!=highlight) spot.Highlight.gameObject.SetActive(highlight);
                if(highlight && Mouse.current!=null)
                {
                    if(Mouse.current.leftButton.wasPressedThisFrame) pressedUpgrade=spot;
                    if(Mouse.current.leftButton.wasReleasedThisFrame && pressedUpgrade==spot)
                    {
                        pressedUpgrade=null;
                        spot.Action();
                        return;
                    }
                }
            }
            if(visible && spot.HoverOnly)
            {
                if(!spot.Remove)
                {
                    bool over=Over(spot.Rect);
                    spot.Text.color=over?Gold:Color.clear;
                    if(spot.Rect.rect.width<50) spot.Rect.GetComponent<Image>().color=over?new Color(.08f,.10f,.10f,.86f):Color.clear;
                    continue;
                }
                var corner=spot.Text.rectTransform;
                var badge=corner.parent.gameObject;
                bool show=Over(spot.Rect) || Over(corner);
                if(badge.activeSelf!=show) badge.SetActive(show);
                if(!show || !Over(corner) || Mouse.current==null) continue;
                if(Mouse.current.leftButton.wasPressedThisFrame) pressedRemove=spot;
                if(Mouse.current.leftButton.wasReleasedThisFrame && pressedRemove==spot) spot.Action();
            }
        }
        if(Mouse.current?.leftButton.isPressed!=true) pressedRemove=pressedUpgrade=null;
    }

    private void Changed()
    {
        foreach(var id in members.Keys.ToArray())
            if(!registry.Data.Heroes.ContainsKey(id)) members.Remove(id);
        if(party)
        {
            if(party._activeHeroPanel) party._activeHeroPanel.UpdateSlotsVisibility();
            if(party._reserveHeroPanel) party._reserveHeroPanel.UpdateSlotsVisibility();
            party.UpdateSlots();
        }
        if(bag) bag.UpdateSlots();
        refreshAt=0;
        CompleteQuests();
        SaveLayout();
    }
}
