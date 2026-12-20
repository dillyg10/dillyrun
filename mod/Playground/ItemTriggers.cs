using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.SimulationBridge;
using Il2CppEmber.Balancing.SimulationBridge.Effects;
using Il2CppEmber.Balancing.SimulationBridge.Effects.Actions;
using Il2CppEmber.Balancing.Utilities;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Items;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard;
using Il2CppEmber.Scopes.GameRun.UI.Slots;
using Il2CppPhoton.Deterministic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private sealed class ItemScaling
    {
        private readonly Func<int,int> bonus;
        internal ItemScaling(GiveItemLegacyStackAndIncrementCustomDataActionAndUpdateStats gain)
            =>bonus=count=>gain.CalculateStatBonus((FP)count);
        internal ItemScaling(int amount,int interval)
            =>bonus=count=>checked(count/Math.Max(1,interval)*amount);
        internal int Bonus(int count)=>bonus(count);
    }
    private readonly Dictionary<int,ItemScaling> scalingRules=new();
    private readonly Dictionary<ItemId,int> itemCounts=new();
    private readonly Dictionary<int,ItemId> itemBindings=new();
    private readonly List<(PlaceholderSlotView Slot,RectTransform Icon,Camera Camera,HeroData Hero,int Position)> itemViews=new();

    // The same instance can appear in the party, on the board, and in the
    // inspection card. The slot index or sheet ID alone cannot distinguish copies.
    private static void ItemBound(PlaceholderSlotView __instance,IReadOnlyItemData __0)
    {
        var e=live;
        if(e==null || e.finishing || !__instance) return;
        try
        {
            int view=__instance.GetInstanceID();
            if(__0?.TryCast<ItemData>() is {} item) e.itemBindings[view]=item.Id;
            else e.itemBindings.Remove(view);
        }
        catch(Exception ex) { e.Report(ex); }
    }

    private ItemScaling Scaling(int id)
    {
        if(scalingRules.TryGetValue(id,out var cached)) return cached;
        ItemScaling rule=null;
        if(catalog.Items.TryGetValue(id,out var option) && option.Entry is ItemEntry item)
        {
            try
            {
                // Class items such as Assassin's Hood put the scaling rule in
                // special effects, separate from the ordinary stat modifiers.
                foreach(var effects in new[]{item._specialEffects,item.GetAllEffects()})
                {
                    if(effects is null) continue;
                    foreach(var effect in effects)
                    {
                        if(effect?.TryCast<ModularEffect>()?.Actions is not {} actions) continue;
                        foreach(var action in actions)
                        {
                            if(action?.TryCast<GiveItemLegacyStackAndIncrementCustomDataActionAndUpdateStats>() is {} gain)
                                return scalingRules[id]=new(gain);
                            if(action?.TryCast<ApplyItemStatsFromLegacyStacksAction>() is {} apply)
                                rule=new(apply.amountPerStack,apply.increment);
                        }
                    }
                }
            }
            catch(Exception ex){ log($"Item scaling unavailable for {option.Name}. {ex.Message}"); }
        }
        return scalingRules[id]=rule;
    }

    private void SetItemCount(ItemId item,ItemScaling rule,int count)
    {
        // Guildrun stores raw events on the item and displays the bonus on
        // tracking channel 1. Its constant effect grants the stat to the wearer.
        int bonus=rule.Bonus(count);
        registry.SetPermanentCustomDataElement(item,CustomDataConstants.LegacyStacks,(FP)count);
        registry.SetPermanentCustomDataElement(item,CustomDataConstants.GetCustomDataTrackingKey(1),(FP)bonus);
        itemCounts[item]=count;
        if(recordedItems.TryGetValue(item,out var recorded))
        {
            recorded.Data??=new();
            recorded.Data[CustomDataConstants.LegacyStacks]=count;
            recorded.Data[CustomDataConstants.GetCustomDataTrackingKey(1)]=bonus;
        }
    }

    private static RectTransform ItemRect(PlaceholderSlotView slot)=>
        slot._activeSlotImage && slot._activeSlotImage.gameObject.activeInHierarchy ?
            slot._activeSlotImage.rectTransform : slot.GetComponent<RectTransform>();

    private bool InspectCardItems(HeroCardView card,HeroData hero,Camera camera)
    {
        if(card._equipmentSlots is not {} slots) return false;
        for(int i=0;i<slots.Count;i++)
        {
            var slot=slots[i];
            if(!slot || !slot._activeSlotParent || !slot._activeSlotParent.activeInHierarchy) continue;
            if(OverNative(ItemRect(slot),camera) || OverNative(slot.GetComponent<RectTransform>(),camera))
                return ItemHover(slot,hero,i);
        }
        return false;
    }

    private bool InspectItem()
    {
        foreach(var view in itemViews)
            if(view.Slot && (OverNative(view.Icon,view.Camera) ||
                (tooltipOwner && tooltipOwner._activeRaycastTarget && tooltipOwner._activeRaycastTarget==view.Slot._tooltipRaycastTarget &&
                 OverNative(view.Slot.GetComponent<RectTransform>(),view.Camera))) &&
                ItemHover(view.Slot,view.Hero,view.Position))
                return true;
        return false;
    }

    private ItemId? ResolveItem(PlaceholderSlotView slot,HeroData hero,int position)
    {
        // SetItemSlot has two overloads. The ID-based path can bypass ItemBound,
        // so resolve the live equipment or inventory position as well.
        int index=slot.SlotIndex;
        bool bound=itemBindings.TryGetValue(slot.GetInstanceID(),out var id);
        if(hero is not null)
        {
            var items=EquippedItems(hero);
            index=CardTargets.EquipmentIndex(slot.IsHeroEquipmentSlot,index,position,items.Length);
            if(index>=0 && items[index].HasValue) return items[index];
            if(bound && hero.IsItemEquipped(id)) return id;
            return null;
        }
        var bagItems=registry.Data.UnequippedItems;
        if(index>=0 && index<bagItems.Count && registry.Data.Items.ContainsKey(bagItems[index])) return bagItems[index];
        return bound && bagItems.Contains(id) ? id : null;
    }

    private bool ItemHover(PlaceholderSlotView slot,HeroData hero,int position)
    {
        bool click=Mouse.current?.rightButton.wasPressedThisFrame==true;
        if(click && hero is not null) equipped.Remove(hero.HeroId);
        if(ResolveItem(slot,hero,position) is not {} id || !registry.Data.Items.TryGetValue(id,out var item))
        {
            if(click) log($"No sandbox item at slot {slot.SlotIndex}.");
            return false;
        }
        int entry=item.ItemRef.Id.SequentialId;
        if(Scaling(entry) is not {} rule)
        {
            if(click) log($"Item {entry} has no supported scaling effect.");
            return false;
        }
        EditHint("Right click to edit triggers",225);
        if(click)
        {
            log($"Editing {catalog.Items[entry].Name} triggers.");
            EditNumber(catalog.Items[entry].Name,"Triggers",itemCounts.GetValueOrDefault(id),0,value=>{
                if(!registry.Data.Items.ContainsKey(id)) return;
                SetItemCount(id,rule,value);
                flow._effectsService.RefreshConstantEffects();
                log($"Set {catalog.Items[entry].Name} to {value} triggers.");
            });
        }
        return true;
    }
}
