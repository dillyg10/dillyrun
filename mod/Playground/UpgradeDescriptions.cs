using System;
using System.Collections.Generic;
using System.Linq;
using Il2Cppgg.leyline.balancing.Data;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Extensions;
using Il2CppEmber.Balancing.Utilities;
using Il2CppEmber.Balancing.Sheets.Abilities.ActiveAbilities;
using Il2CppEmber.Balancing.Sheets.Abilities.PassiveAbilities;
using Il2CppEmber.Balancing.Sheets.Characters;
using Il2CppEmber.Balancing.Sheets.RankModifiers;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using Il2CppEmber.Scopes.Application.UI.Tooltips.Sources;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard.Elements;
using Il2CppTMPro;
using UnityEngine;

namespace Dillyrun.Playground;

internal sealed partial class Editor
{
    private readonly Dictionary<Option,(string Name,string Body,string Detail,string Extra)> descriptions=new();

    private string ResolveTracker(string text,Option option)
    {
        var totals=new Dictionary<string,long>(otherTrackers);
        if(pendingTriggers.TryGetValue(option,out var trigger))
            trigger.Accumulate(totals,pendingCounts.GetValueOrDefault(option));
        return TrackingText.Format(text,keys,setup.Counters,totals,CustomDataConstants.GetCustomDataTrackingKey);
    }

    private static string BuiltIn(string localized,string fallback)=>
        string.IsNullOrWhiteSpace(localized)?fallback:localized;

    private static string UpgradeText(Option option)
    {
        var entry=option.Entry;
        string raw=null;
        try
        {
            raw=entry switch {
                ActiveAbilityEntry a=>DescriptionHelper.GetActiveAbilityDescription(a.Cast<IActiveAbilityEntry>(),false),
                PassiveAbilityEntry p=>DescriptionHelper.GetPassiveAbilityDescription(p.Cast<IPassiveAbilityEntry>(),false),
                RankModifierEntry m=>DescriptionHelper.GetRankModifierDescription(m.Cast<IRankModifierEntry>(),false),
                _=>null
            };
        }
        catch(Exception) { /* Uninitialized localization in a sandbox scope. */ }
        if(string.IsNullOrWhiteSpace(raw) && entry?.TryCast<INamedDescriptionBalancingEntry>() is {} description)
        {
            try { raw=BalancingLocalizationExtensions.GetLocalizedDescription(description); }
            catch(Exception) { /* Use the sheet's fallback text. */ }
        }
        if(string.IsNullOrWhiteSpace(raw))
            raw=entry switch {
                ActiveAbilityEntry a=>BuiltIn(a.DescriptionLocaKey?.EnglishText,a.DescriptionText?.EnglishText),
                PassiveAbilityEntry p=>BuiltIn(p.DescriptionLocaKey?.EnglishText,p.DescriptionText?.EnglishText),
                RankModifierEntry m=>BuiltIn(m.DescriptionLocaKey?.EnglishText,m.DescriptionText?.EnglishText),
                _=>""
            };
        var bonus=option.Spec?.ClassDescriptionBonusLocaKey?.EnglishText;
        if(!string.IsNullOrWhiteSpace(bonus) && raw?.Contains(bonus)!=true) raw=bonus+"\n"+raw;
        return raw??"";
    }

    // A picker option has no applied ability instance. PopulateActiveAbility
    // assumes one exists for tracked effects, so use a display-only context.
    private void PrepareDescriptions()
    {
        parser=(ApplicationKeywordParser.Instance??new ApplicationKeywordParser()).Cast<IKeywordParser>();
        foreach(var option in source)
        {
            if(option.Kind!=Kind.None) { DescribeUpgrade(option); continue; }
            descriptions[option]=("None",pickerRank switch {
                2=>"Remove this specialization and both later upgrades.",
                3=>"Remove this upgrade and the S upgrade.",
                _=>"Remove the S upgrade."
            },null,null);
        }
    }

    private void DescribeUpgrade(Option option)
    {
        var hero=catalog.Heroes[heroContext].Entry.Cast<ICharacterEntry>();
        string name=option.Entry switch {
            ActiveAbilityEntry a=>a.NameLocaKey?.EnglishText,
            PassiveAbilityEntry p=>p.NameLocaKey?.EnglishText,
            _=>option.Name
        };
        string raw=UpgradeText(option);
        var tracking=option.Entry switch {
            ActiveAbilityEntry a=>a.DataTrackingDescriptionLocaKey?.EnglishText,
            PassiveAbilityEntry p=>p.DataTrackingDescriptionLocaKey?.EnglishText,
            RankModifierEntry m=>m.DataTrackingDescriptionLocaKey?.EnglishText,
            _=>null
        };
        if(!string.IsNullOrWhiteSpace(tracking) && !TrackingText.Tracker.IsMatch(raw) && TrackingText.Tracker.IsMatch(tracking))
            raw+="\n"+tracking;
        raw=ResolveTracker(raw,option);
        string body=null,detail=null,extra=null;
        try
        {
            var provider=new DisplayOnlyTooltipProvider(hero,pickerRank).BoxIl2CppObject().Cast<ITooltipDataProvider>();
            var parsed=parser.Parse(raw,provider);
            body=parsed.FormattedText;
            detail=parsed.DetailsText;
            extra=parsed.ExtraInfo;
        }
        catch(Exception) { /* Fall back to the same description without hero scaling. */ }
        if(string.IsNullOrWhiteSpace(body))
        {
            try { body=parser.SimpleParse(raw,null); } catch(Exception) { }
            if(string.IsNullOrWhiteSpace(body)) body=raw;
        }
        descriptions[option]=(string.IsNullOrWhiteSpace(name)?option.Name:name,body,detail,extra);
    }

    private void DrawUpgradeRow(RectTransform row,Option option)
    {
        var copy=descriptions[option];
        float width=cellWidth-96;
        if(option.Kind!=Kind.None)
        {
            if(!abilityArt) abilityArt=Resources.FindObjectsOfTypeAll<HeroCardAbilityView>()
                .FirstOrDefault(a=>a && a._abilityFrame);
            Sprite rim=abilityArt ? option.Entry is ActiveAbilityEntry ? abilityArt._activeAbilityFrame : abilityArt._abilityFrame : null;
            if(rim) Fill(Box(row,"Ability frame",7,34,64,64),Color.white).sprite=rim;
            else
            {
                var diamond=Box(row,"Ability frame",39,66,43,43);
                diamond.pivot=new Vector2(.5f,.5f);
                diamond.localRotation=Quaternion.Euler(0,0,45);
                Fill(diamond,Ink);
                Frame(diamond,Gold);
            }
            if(option.Icon)
            {
                var icon=Fill(Box(row,"Ability",20,47,38,38),Color.white);
                icon.sprite=option.Icon;
                icon.preserveAspect=true;
            }
        }
        var title=option.Name;
        if(copy.Name!=title) title+="   ·   "+copy.Name;
        bool editable=pendingCounts.ContainsKey(option);
        var heading=Label(row,title,79,6,width-(editable?182:0),27,18,Gold);
        heading.enableAutoSizing=true;
        heading.fontSizeMin=14;
        heading.fontSizeMax=18;
        var text=Label(row,copy.Body,79,35,width,89,16,Ivory);
        text.enableWordWrapping=true;
        text.richText=true;
        text.alignment=TextAlignmentOptions.TopLeft;
        text.enableAutoSizing=true;
        text.fontSizeMin=13;
        text.fontSizeMax=16;
        if(editable) DrawTriggerInput(row,option,text);
    }

    private void ShowUpgradeDescription(Option option)
    {
        var copy=descriptions[option];
        var hero=catalog.Heroes[heroContext].Entry.Cast<ICharacterEntry>();
        tooltip.SetTitle(copy.Name,option.Entry is ActiveAbilityEntry?"Active Ability":
            option.Kind==Kind.Modifier?"Class Upgrade":"Passive Ability");
        if(option.Entry is ActiveAbilityEntry)
            tooltip.SetActiveAbility(hero.StartingMana,hero.MaxMana,hero.ManaRegen);
        void Describe(string text)
        {
            if(!string.IsNullOrWhiteSpace(text))
                tooltip.WithDescription(text,TooltipSectionVisibilityMode.Always,new Il2CppSystem.Nullable<Color>());
        }
        Describe(details && !string.IsNullOrEmpty(copy.Detail)?copy.Detail:copy.Body);
        if(!string.IsNullOrWhiteSpace(copy.Extra))
            Describe(details?copy.Extra:"<color=#999999>Hold [Shift] for more detail</color>");
    }
}
