using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Il2CppEmber.Balancing.Sheets.Abilities.ActiveAbilities;
using Il2CppEmber.Balancing.Sheets.Abilities.PassiveAbilities;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppEmber.Balancing.Sheets.Characters.Specializations;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.RankModifiers;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using UnityEngine;
using Entry=Dillyrun.HistorySearch.Entry;
using Key=Dillyrun.HistorySearch.Key;
using Kind=Dillyrun.HistorySearch.Kind;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private readonly Dictionary<Key,Art> catalogArt=new();
        private bool warnedCatalog;

        // Resolve Unity objects on the main thread, once per distinct option.
        // Searches then touch only small managed strings and the archive index.
        private void NameEntry(Entry option)
        {
            var key=option.Key;
            int id=key.Id;
            Art art=default;
            try
            {
                switch (key.Kind)
                {
                    case Kind.Encounter:
                        option.Name=string.Join("\n",Enemies(option.Encounter).Select(enemy=>enemy.Name));
                        return;
                    case Kind.Result:
                        bool won=id==(int)MatchArchive.Outcome.Victory;
                        option.Name=won ? "Win" : "Loss";
                        option.Aliases=won ? "Victory Won" : "Defeat Lost";
                        art=new Art(won ? null : SummaryIcon(2),option.Name);
                        break;
                    case Kind.Difficulty:
                        option.Name=MatchArchive.DifficultyName(id);
                        option.Aliases="Difficulty "+option.Name;
                        art=id==MatchArchive.RedRift ? Picture("Relic",id) : new Art(null,DifficultyHint(id));
                        option.Description=DifficultyHint(id);
                        break;
                    case Kind.Specialization:
                        OptionsFor(option.Owner);
                        var choice=choiceEntries[id];
                        var ability=choice._activeAbilityId>0 ? Picture("Active",choice._activeAbilityId) : PassiveChoice(choice);
                        art=new Art(ability.Icon,ability.Name,ability.Frame,ability.Entry,choice.Cast<IHeroSpecializationEntry>());
                        option.Name=option.Aliases=ability.Name;
                        option.Name=SourceName(choice,choice.Title);
                        if (string.IsNullOrWhiteSpace(option.Name)) option.Name=ability.Name;
                        break;
                    default:
                        art=Picture(key.Kind.ToString(),id);
                        option.Name=key.Kind==Kind.Passive && art.Entry==null ? "" : art.Name;
                        break;
                }
            }
            catch (Exception ex)
            {
                if (!warnedCatalog) mod.LoggerInstance.Warning($"History filter {key}: {ex.Message}");
                warnedCatalog=true;
            }
            option.Name??=key.Kind==Kind.Passive ? "" : $"{key.Kind} {id}";
            catalogArt[key]=art;
        }

        private static string StatName(string name) => Regex.Replace(name,@"(?<=[a-z])(?=[A-Z])"," ")
            .Replace("Max Health","Max HP").Replace("Omni Vamp","Omnivamp").Replace("Health Regen","HP Per Second");

        private string SearchDescription(Art art)
        {
            string text="",raw="";
            try
            {
                switch (art.Entry)
                {
                    case HeroEntry h:
                        text=h.Subtitle+" "+string.Join(" ",h._tags??Array.Empty<string>());
                        foreach (var id in new[]{h._class1ID,h._class2ID})
                            if (id>0 && ClassEntry(id) is {} c) text+=" "+SourceName(c,c.TagName);
                        if (h.HasPassiveAbility)
                        {
                            var passive=Picture("Passive",h.Id.SequentialId);
                            text+=" "+passive.Name+" "+SearchDescription(passive);
                        }
                        if (h.HasActiveAbility)
                        {
                            var active=Picture("Active",h._activeAbilityID);
                            text+=" "+active.Name+" "+SearchDescription(active);
                        }
                        break;
                    case ItemEntry i:
                        text=$"{i.Rarity} Item {i.QuestRequirementsEnglishText} {i.QuestRewardsEnglishText} {i.DataTrackingDescriptionLocaKey?.EnglishText}";
                        if (i.StatModifications!=null)
                            foreach (var change in i.StatModifications) text+=$" {change.Value:+0.##;-0.##;0} {StatName(change.TargetStat.ToString())}";
                        raw=i.DescriptionLocaKey?.EnglishText;
                        text+=" "+DescriptionHelper.GetItemDescription(i.Cast<IItemEntry>(),false);
                        break;
                    case RelicEntry r:
                        text=$"{r.Rarity} Relic {r.QuestRequirementsEnglishText} {r.QuestRewardsEnglishText} {r.DataTrackingDescriptionLocaKey?.EnglishText}";
                        raw=r.DescriptionLocaKey?.EnglishText;
                        text+=" "+DescriptionHelper.GetRelicDescription(r.Cast<IRelicEntry>(),false);
                        break;
                    case ActiveAbilityEntry a:
                        raw=a.DescriptionLocaKey?.EnglishText ?? a.DescriptionText?.EnglishText;
                        text="Active Ability "+a.DataTrackingDescriptionLocaKey?.EnglishText+" "+DescriptionHelper.GetActiveAbilityDescription(a.Cast<IActiveAbilityEntry>(),false);
                        break;
                    case PassiveAbilityEntry p:
                        raw=p.DescriptionLocaKey?.EnglishText ?? p.DescriptionText?.EnglishText;
                        text="Passive Ability "+p.DataTrackingDescriptionLocaKey?.EnglishText+" "+DescriptionHelper.GetPassiveAbilityDescription(p.Cast<IPassiveAbilityEntry>(),false);
                        break;
                    case RankModifierEntry m:
                        raw=m.DescriptionLocaKey?.EnglishText ?? m.DescriptionText?.EnglishText;
                        text="Class Upgrade "+m.DataTrackingDescriptionLocaKey?.EnglishText+" "+DescriptionHelper.GetRankModifierDescription(m.Cast<IRankModifierEntry>(),false);
                        break;
                }
                text+=" "+art.Specialization?.ClassDescriptionBonusLocaKey?.EnglishText;
            }
            catch (Exception) { /* A localization key can be absent in older entries. */ }
            text+=" "+raw;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try
                {
                    var keywordsParser=ApplicationKeywordParser.Instance ?? new ApplicationKeywordParser();
                    text+=" "+keywordsParser.SimpleParse(raw,null);
                }
                catch (Exception) { /* Keep the literal text if a token needs an active battle. */ }
            }
            // Preserve the keyword in tags such as [10]<AttackSpeed> as well
            // as the localized text that replaces it in the actual tooltip.
            var keywords=Regex.Replace(text,@"<([A-Za-z]+)>",KeywordName);
            return Regex.Replace(PlainCountText(text+" "+keywords),@"\s+"," ");
        }

        private static string KeywordName(Match m)=>" "+StatName(m.Groups[1].Value)+" ";

        private HistoryHit CatalogHit(Entry entry) => CatalogHit(catalogArt[entry.Key],
            entry.Key.Kind==Kind.Difficulty ? DifficultyHint(entry.Key.Id) : entry.Name,
            entry.Owner,entry.Key.Kind==Kind.Upgrade ? 3 : 2);

        // The picker and the Stats overview describe a game entry without
        // borrowing equipment, quest progress or counters from a specific run.
        private static HistoryHit CatalogHit(Art art,string caption,int owner,int rank=2)
        {
            var hero=new MatchArchive.Hero{Id=owner,Rank=rank,
                Classes=Array.Empty<int>(),Items=Array.Empty<int>(),Modifiers=Array.Empty<int>()};
            if (art.Entry is HeroEntry h)
            {
                hero.Id=h.Id.SequentialId;
                hero.Rank=1;
                hero.Classes=h._class2ID>0 ? new[]{h._class1ID,h._class2ID} : new[]{h._class1ID};
                hero.Active=h.StartWithActiveAbility ? h._activeAbilityID : 0;
            }
            return new HistoryHit{Art=art,Caption=caption,
                Hero=hero,Catalog=true,Slot=-1,Fight=new MatchArchive.Fight()};
        }

        private static string DifficultyHint(int id)=>id switch {
            MatchArchive.Base=>"Base • No difficulty modifiers",
            MatchArchive.C=>"C • Heroes start combat with 10% less health",
            MatchArchive.B=>"B • Enemies are more durable",
            MatchArchive.A=>"A • Earn 1 fewer shard per surviving hero",
            MatchArchive.S=>"S • Heroes can equip one item per rank",
            MatchArchive.SS=>"SS • Enemies are deadlier",
            MatchArchive.SSS=>"SSS • Act bosses influence battles throughout their act",
            MatchArchive.BOrA=>"B or A • The log does not distinguish the survivor payout",
            _=>"Red Rift"
        };
    }
}
