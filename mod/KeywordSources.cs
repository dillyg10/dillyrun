using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using RankChoice=Il2CppEmber.Scopes.GameRun.UI.RankModifiers.RankModifierChoiceView;
using SpecializationChoice=Il2CppEmber.Scopes.GameRun.UI.HeroSpecializations.SpecializationChoiceView;
using Compendium=Il2CppEmber.Scopes.Application.Compendium;
using EntryTips=Il2CppEmber.Scopes.Application.UI.Tooltips.Sources;
using Il2CppEmber.Balancing.SimulationBridge.Effects;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using Il2CppEmber.Scopes.GameRun.UI.Relics;
using Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel;
using Il2CppEmber.Scopes.GameRun.Utilities.Tooltips.Sources;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;
using Sheets=Il2CppEmber.Balancing.Sheets;
using Effects=Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Il2CppEmber.Balancing.SimulationBridge.Effects.IEffect>;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private RectTransform arrowOrigin, summaryArrowLayer;

    private void HideSummaryArrows()
    {
        arrowOrigin=null;
        if(summaryArrowLayer)
        {
            summaryArrowLayer.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(summaryArrowLayer.gameObject);
            summaryArrowLayer=null;
        }
    }

    private void ShowSummaryArrows(RectTransform origin,bool rush)
    {
        HideSummaryArrows();
        arrowOrigin=origin;
        var canvas=origin.GetComponentInParent<Canvas>().rootCanvas;
        summaryArrowLayer=Area(canvas.transform,"Summary source arrows",0,0,1,1);
        var tracks=new HashSet<KeywordTrack>();
        foreach(var e in keywordEvents) if(e.Track.Rush==rush) tracks.Add(e.Track);

        Vector2 Center(RectTransform rect)
        {
            var host=rect.GetComponentInParent<Canvas>().rootCanvas;
            var screen=RectTransformUtility.WorldToScreenPoint(host.renderMode==RenderMode.ScreenSpaceOverlay?null:host.worldCamera,rect.TransformPoint(rect.rect.center));
            RectTransformUtility.ScreenPointToLocalPointInRectangle(summaryArrowLayer,screen,canvas.renderMode==RenderMode.ScreenSpaceOverlay?null:canvas.worldCamera,out var point);
            return point;
        }
        var start=Center(origin);
        var targets=new HashSet<int>();
        void Draw(Image icon)
        {
            if(!icon || !icon.isActiveAndEnabled || !targets.Add(icon.GetInstanceID())) return;
            var end=Center(icon.rectTransform);
            var dir=(end-start).normalized;
            var wing=new Vector2(-dir.y,dir.x)*4;
            PlaceStroke(WarningStroke(summaryArrowLayer),start+dir*25,end,2);
            PlaceStroke(WarningStroke(summaryArrowLayer),end-dir*9+wing,end,2);
            PlaceStroke(WarningStroke(summaryArrowLayer),end-dir*9-wing,end,2);
        }

        var slots=UnityEngine.Object.FindObjectsOfType<BottomHeroView>();
        var relics=UnityEngine.Object.FindObjectOfType<RelicUIController>();
        foreach(var track in tracks)
        {
            if(track.HudOwner is Il2CppEmber.Balancing.SimulationBridge.RelicId relicId)
            {
                if(relics && relics._relicViews.TryGetValue(relicId,out var relic) && relic) Draw(relic._iconImage);
                continue;
            }
            Image uniqueIcon=null;
            bool ambiguous=false,matched=false;
            foreach(var slot in slots)
            {
                if(slot.IsEmpty) continue;
                void Candidate(Image icon)
                {
                    if(!icon || !icon.isActiveAndEnabled || !track.Icon || icon.sprite!=track.Icon) return;
                    if(uniqueIcon && uniqueIcon!=icon) ambiguous=true;
                    uniqueIcon=icon;
                }
                if(track.HudOwner is Il2CppEmber.Balancing.SimulationBridge.ItemId itemId)
                {
                    foreach(var item in slot._itemSlotViews)
                    {
                        if(!item || !item._activeSlotParent || !item._activeSlotParent.activeInHierarchy) continue;
                        Candidate(item._activeSlotImage);
                        if(item.ItemId is {} id && id.HasValue && itemId.Guid.Equals(id.Value.Guid))
                        {
                            Draw(item._activeSlotImage);
                            matched=true;
                        }
                    }
                    continue;
                }
                if(!slot._abilitiesView) continue;
                var owner=track.HudOwner is Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters.HeroId hero ? hero :
                    heroMapping.TryGetValue(track.Owner,out var mapped) ? mapped : default;
                var holder=instance.partyBindings.TryGetValue(slot.GetInstanceID(),out var binding) ? binding.Id : slot.HeroId.Value;
                bool owns=owner.Guid.Equals(holder.Guid);
                bool found=false;
                foreach(var ability in slot._abilitiesView._abilities)
                {
                    if(!ability) continue;
                    var icon=ability._abilityIcon;
                    Candidate(icon);
                    if(owns && icon && icon.isActiveAndEnabled && track.Icon && icon.sprite==track.Icon)
                    {
                        Draw(icon);
                        found=true;
                    }
                }
                if(owns)
                {
                    if(!found) Draw(slot._heroIcon);
                    matched=true;
                }
            }
            if(!matched && !ambiguous) Draw(uniqueIcon);
        }
    }

    private void InstallSourceTooltips()
    {
        foreach(var source in new[]{typeof(RelicInstanceTooltipSource),
            typeof(AbilityInstanceTooltipSource),typeof(EntryTips.AbilityEntryTooltipSource),
            typeof(EntryTips.RelicEntryTooltipSource)})
            Patch(source,"PopulateView",nameof(AppendKeywordCounts));
        foreach(var source in new[]{typeof(ItemInstanceTooltipSource),typeof(EntryTips.ItemEntryTooltipSource)})
            Patch(source,"PopulateView",nameof(AppendItemKeywordCounts));
        Patch(typeof(SpecializationChoice),nameof(SpecializationChoice.SetChoice),nameof(SpecializationChosen));
        foreach(var method in typeof(RankChoice).GetMethods())
            if(method.DeclaringType==typeof(RankChoice) && method.Name==nameof(RankChoice.SetChoice))
                HarmonyInstance.Patch(method,postfix:Hook(nameof(RankChoiceShown)));
        Patch(typeof(Compendium.HeroAbilityCompendiumView),"SetupSpecialization",nameof(CompendiumAbilityCounts));
        Patch(typeof(Compendium.HeroAbilityCompendiumView),"SetupBaseAbility",nameof(CompendiumAbilityCounts));
        Patch(typeof(Compendium.RankModifierCompendiumView),"SetModifier",nameof(CompendiumModifierCounts));
    }

    private static void SpecializationChosen(SpecializationChoice __instance)
    {
        if(__instance._descriptionText) AnnotateKeywordLabels(__instance._descriptionText.transform);
    }

    private static void RankChoiceShown(RankChoice __instance)
    {
        if(__instance._modifierDescriptionText) AnnotateKeywordLabels(__instance._modifierDescriptionText.transform);
    }

    private static void AppendItemKeywordCounts(TooltipView __0)
    {
        if(__0 && __0._sectionsContainer) AnnotateKeywordLabels(__0._sectionsContainer,__0,true);
    }

    private static void AppendKeywordCounts(TooltipView __0)
    {
        if(__0 && __0._sectionsContainer) AnnotateKeywordLabels(__0._sectionsContainer,__0);
    }

    private static void CompendiumAbilityCounts(Compendium.HeroAbilityCompendiumView __instance)
        => AnnotateKeywordLabels(__instance.transform);

    private static void CompendiumModifierCounts(Compendium.RankModifierCompendiumView __instance)
        => AnnotateKeywordLabels(__instance.transform);

    private static readonly Regex TriggerPhrase=new(
        @"\b(?:(?<k>Rush|Stall)(?:es|s)?(?:\s+(?:or|and)\s+(?<k>Rush|Stall))?\s+(?:you['’]ve\s+)?trigger(?:ed|s)?|trigger(?:ed)?\s+(?<k>Rush|Stall)(?:\s+(?:or|and)\s+(?<k>Rush|Stall))?)\b",
        RegexOptions.IgnoreCase);
    private static readonly Regex TriggerCounter=new(@"^\s*(Rush|Stall)\s+Triggered\s*:\s*[\d,]+\s*$",RegexOptions.IgnoreCase);
    private static string PlainCountText(string text)=>Regex.Replace(text,@"<[^>]*>|[\[\]]","");
    private static string StripActiveCounts(string text)
    {
        return string.Join("\n",Array.FindAll((text??"").Split('\n'),line=>
            !Regex.IsMatch(PlainCountText(line),@"^\s*(Rush|Stall) Active:\s*\d+\s*$")));
    }
    private static string FormatActive(string keyword,int value,string template)
    {
        if(template!=null)
        {
            // Preserve the native rich text around the keyword, caption and value.
            var line=Regex.Replace(template,"Triggered","Active",RegexOptions.IgnoreCase);
            foreach(Match part in Regex.Matches(line,@"<[^>]*>|[\d,]+"))
                if(part.Value[0]!='<') return line.Remove(part.Index,part.Length).Insert(part.Index,value.ToString());
            return line;
        }
        string color=keyword=="Rush"?"#f9f39a":"#babeec";
        return $"<color={color}>{keyword}</color> Active: {value}";
    }

    private static void AnnotateKeywordLabels(Transform root,TooltipView tooltip=null,bool itemTooltip=false)
    {
        // Unity may retain old child objects until the end of the frame.
        // Only the native section list belongs to this tooltip population.
        var labels=new List<TMP_Text>();
        var priorities=new Dictionary<int,int>();
        if(tooltip)
        {
            foreach(var section in tooltip._sections)
            {
                if(!section.Item1 || section.Item1.transform.parent!=root ||
                    section.Item2==TooltipSectionVisibilityMode.Never) continue;
                foreach(var text in section.Item1.GetComponentsInChildren<TMP_Text>(true))
                {
                    labels.Add(text);
                    priorities[text.GetInstanceID()]=section.Item2==TooltipSectionVisibilityMode.Always ? 2 :
                        section.Item2==TooltipSectionVisibilityMode.Summary ? 1 : 0;
                }
            }
        }
        else labels.AddRange(root.GetComponentsInChildren<TMP_Text>(true));
        int Priority(TMP_Text text)=>priorities.TryGetValue(text.GetInstanceID(),out var value)?value:0;
        TMP_Text description=null,counter=null,hint=null;
        bool hasRush=false,hasStall=false;
        string rushTemplate=null,stallTemplate=null;
        foreach(var label in labels)
        {
            if(string.IsNullOrEmpty(label.text)) continue;
            var plain=PlainCountText(label.text);
            if(plain.IndexOf("Hold [Shift]",StringComparison.OrdinalIgnoreCase)>=0 ||
               plain.IndexOf("Hold Shift",StringComparison.OrdinalIgnoreCase)>=0) hint=label;
            foreach(Match match in TriggerPhrase.Matches(plain))
                foreach(Capture keyword in match.Groups["k"].Captures)
                {
                    if(!description || Priority(label)>Priority(description)) description=label;
                    if(keyword.Value.Equals("Rush",StringComparison.OrdinalIgnoreCase)) hasRush=true;
                    else hasStall=true;
                }
            foreach(var line in label.text.Split('\n'))
            {
                var match=TriggerCounter.Match(PlainCountText(line));
                if(!match.Success) continue;
                if(!counter || Priority(label)>=Priority(counter)) counter=label;
                if(match.Groups[1].Value.Equals("Rush",StringComparison.OrdinalIgnoreCase)) rushTemplate=line;
                else stallTemplate=line;
            }
        }
        if(!description) return;
        CountPartyKeywords(out var rush,out var stall);
        var lines=new List<string>();
        if(hasRush) lines.Add(FormatActive("Rush",rush,rushTemplate));
        if(hasStall) lines.Add(FormatActive("Stall",stall,stallTemplate));
        string counts=string.Join("\n",lines);
        Transform hintRow=hint?hint.transform:null;
        while(hintRow && hintRow.parent!=root) hintRow=hintRow.parent;
        Transform divider=null;
        if(tooltip && hintRow && hintRow.GetSiblingIndex()>0)
        {
            var before=root.GetChild(hintRow.GetSiblingIndex()-1);
            if(before.name.StartsWith(tooltip._separatorPrefab.name,StringComparison.Ordinal)) divider=before;
        }
        var target=counter?counter:description;
        bool conditionalItem=itemTooltip && !counter && target.GetComponentInParent<ConditionalBonusView>();
        string spacing=conditionalItem ? "\n\n" : "\n";
        string Append(string text)=>StripActiveCounts(text).TrimEnd('\r','\n')+spacing+counts;
        target.text=Append(target.text);
        var card=target.GetComponentInParent<Il2CppEmber.Scopes.GameRun.UI.HeroSpecializations.SpecializationChoiceView>();
        if(card && card._descriptionText==target)
        {
            card._formattedText=Append(card._formattedText);
            if(!string.IsNullOrEmpty(card._detailsText)) card._detailsText=Append(card._detailsText);
        }
        var rankCard=target.GetComponentInParent<RankChoice>();
        if(rankCard && rankCard._modifierDescriptionText==target)
        {
            rankCard._formattedText=Append(rankCard._formattedText);
            if(!string.IsNullOrEmpty(rankCard._detailsText)) rankCard._detailsText=Append(rankCard._detailsText);
        }
        if(tooltip && hintRow && !divider)
        {
            int previous=root.childCount;
            tooltip.AddSmartSeparator();
            if(root.childCount>previous) root.GetChild(root.childCount-1).SetSiblingIndex(hintRow.GetSiblingIndex());
        }
    }

    private static void CountPartyKeywords(out int rush,out int stall)
    {
        int r=0,s=0;
        void Count(Effects effects,bool hasRush=false,bool hasStall=false,bool reserve=false,bool backup=false)
        {
            int regularRush = 0, regularStall = 0, backupRush = 0, backupStall = 0;
            if (effects != null)
            {
                foreach (var effect in effects)
                {
                    if (effect is null) continue;
                    var keyword = effect.Keyword;
                    if (keyword != EffectKeywordType.Rush && keyword != EffectKeywordType.Stall) continue;
                    bool reserveOnly = effect.TryCast<ReserveOnlyModularEffect>() is not null;
                    if (keyword == EffectKeywordType.Rush)
                    {
                        if (reserveOnly) backupRush++;
                        else regularRush++;
                    }
                    else if (reserveOnly) backupStall++;
                    else regularStall++;
                }
            }
            // A Backup tag can describe the whole ability. Explicit Backup Only
            // effects replace the field portion for that keyword in reserve.
            if (reserve)
            {
                r += backupRush > 0 ? backupRush : backup ? regularRush : 0;
                s += backupStall > 0 ? backupStall : backup ? regularStall : 0;
            }
            else
            {
                r += Math.Max(regularRush, hasRush ? 1 : 0);
                s += Math.Max(regularStall, hasStall ? 1 : 0);
            }
        }
        foreach(var slot in UnityEngine.Object.FindObjectsOfType<BottomHeroView>(true))
        {
            if(slot.IsEmpty) continue;
            bool reserve = slot.IsReserveSlot;
            foreach(var item in slot._itemSlotViews)
                if(item && item._activeSlotParent && item._activeSlotParent.activeSelf)
                    Count(item._itemTooltipSource?._itemEntry?.TryCast<Sheets.Items.ItemEntry>()?.GetAllEffects(),reserve:reserve);
            if(!slot._abilitiesView) continue;
            foreach(var view in slot._abilitiesView._abilities)
            {
                if(!view || !view.gameObject.activeSelf) continue;
                var source=view._abilityTooltipSource;
                var active=source?._activeAbilityEntry?.TryCast<Sheets.Abilities.ActiveAbilities.ActiveAbilityEntry>();
                if(active is not null)
                {
                    Count(active.GetAllEffects(),!reserve && active.RushDuration.RawValue>0,
                        !reserve && active.StallDuration.RawValue>0,reserve);
                }
                else
                {
                    var passive = source?._passiveAbilityEntry?.TryCast<Sheets.Abilities.PassiveAbilities.PassiveAbilityEntry>();
                    var modifier = source?._rankModifierEntry?.TryCast<Sheets.RankModifiers.RankModifierEntry>();
                    bool backup = false;
                    if (reserve && modifier?._tags != null)
                        foreach (var tag in modifier._tags)
                            backup |= string.Equals(tag,"Backup",StringComparison.OrdinalIgnoreCase);
                    Count(passive?.GetAllEffects() ?? modifier?.GetAllEffects(),reserve:reserve,backup:backup);
                }
            }
        }
        var relics=UnityEngine.Object.FindObjectOfType<RelicUIController>(true);
        if(relics && relics._relicViews!=null)
            foreach(var pair in relics._relicViews)
                if(pair.Value) Count(pair.Value._relicInstanceTooltipSource?._relicEntry?.TryCast<Sheets.Relics.RelicEntry>()?.GetAllEffects());
        rush=r; stall=s;
    }
}
