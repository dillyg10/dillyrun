using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Extensions;
using Il2CppEmber.Scopes.GameRun.GameRegistry.Data.Characters;
using Il2CppEmber.Balancing.Sheets.Abilities.ActiveAbilities;
using Il2CppEmber.Balancing.Sheets.Abilities.PassiveAbilities;
using Il2CppEmber.Balancing.Sheets.Characters;
using Il2CppEmber.Balancing.Sheets.Characters.Classes;
using Il2CppEmber.Balancing.Sheets.Characters.Guilds;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.RankModifiers;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Scopes.Application.UI.Tooltips;
using Il2CppEmber.Scopes.Application.UI.Tooltips.Sources;
using Il2CppEmber.Simulation.Core.State.Components.Stats;
using Il2Cppgg.leyline.balancing.Data;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using FP = Il2CppPhoton.Deterministic.FP;
using Object = UnityEngine.Object;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    // Only this cloned view bypasses the live-roster Harmony postfix.
    private static TooltipView renderingHistoryTip;

    private sealed partial class HistoryWindow
    {
        private TooltipView view;
        private AppTooltipController controller;
        private HistoryHit previousHit;
        private bool shifted, warned;
        private MatchArchive.Fight countedFight;
        private KeywordTally countedKeywords;
        private IKeywordParser parser;

        private void ClearHistoryTip()
        {
            ShowHistoryTip(null,Vector2.zero);
            tip.transform.parent.gameObject.SetActive(false);
        }

        private bool ShowHistoryTip(HistoryHit hit,Vector2 point)
        {
            bool shift=Keyboard.current?.shiftKey.isPressed==true;
            if (hit!=previousHit || shift!=shifted)
            {
                previousHit=hit;
                shifted=shift;
                if (view) view.gameObject.SetActive(false);
                if (portraitCard) portraitCard.gameObject.SetActive(false);
                if (choicesCard) choicesCard.gameObject.SetActive(false);
                if (guildCard) guildCard.gameObject.SetActive(false);
                if (breakdownCard) breakdownCard.gameObject.SetActive(false);
                if (hit==null) return false;
                try
                {
                    if (hit==gamesHit || hit==winsHit)
                    {
                        ShowBreakdown(hit);
                        PositionPreview(breakdownCard,point);
                        return true;
                    }
                    if (hit.Art.Entry==null)
                    {
                        if (hit.Hero==null || hit.Art.Name!=UnrecordedChoice ||
                            !ambiguous.TryGetValue(hit.Hero,out var choices) || choices.Length==0) return false;
                        ShowChoices(hit.Hero,choices);
                        PositionPreview(choicesCard,point);
                        return true;
                    }
                    if (hit.Art.Entry is GuildEntry guild)
                    {
                        ShowGuild(hit.Art,guild.Id.SequentialId);
                        PositionPreview(guildCard,point);
                        return true;
                    }
                    if (hit.Art.Entry is HeroEntry or EnemyEntry)
                    {
                        ShowPortrait(hit);
                        PositionPreview(portraitCard,point);
                        return true;
                    }
                    if (!controller)
                    {
                        foreach (var candidate in Resources.FindObjectsOfTypeAll<AppTooltipController>())
                        {
                            if (!candidate || !candidate._tooltipView || !candidate._tooltipConfig) continue;
                            controller=candidate;
                            if (candidate.gameObject.activeInHierarchy) break;
                        }
                    }
                    if (!controller) throw new InvalidOperationException("No tooltip template in this menu.");
                    if (!view)
                    {
                        view=CloneHoverTooltip(panel,controller._tooltipView);
                        var group=view.GetComponent<CanvasGroup>();
                        if (!group) group=view.gameObject.AddComponent<CanvasGroup>();
                        group.blocksRaycasts=false;
                        // Always use the application parser. GameRunKeywordParser can
                        // consult the current player's registry even in an old run.
                        parser=(ApplicationKeywordParser.Instance ?? new ApplicationKeywordParser()).Cast<IKeywordParser>();
                    }
                    view.gameObject.SetActive(true);
                    view.Clear();
                    view.ClearTitle();
                    view.ClearActiveAbility();
                    view.SetDetailsMode(shift);
                    renderingHistoryTip=view;
                    PopulateHistoryTip(hit);
                    view.Show(shift);
                    if (view._canvasGroup) view._canvasGroup.alpha=1;
                    var rect=view.GetComponent<RectTransform>();
                    rect.SetAsLastSibling();
                    rect.anchorMin=rect.anchorMax=rect.pivot=new Vector2(.5f,.5f);
                    rect.localScale=Vector3.one;
                    LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
                }
                catch (Exception ex)
                {
                    if (breakdownCard) breakdownCard.gameObject.SetActive(false);
                    if (guildCard) guildCard.gameObject.SetActive(false);
                    if (choicesCard) choicesCard.gameObject.SetActive(false);
                    if (portraitCard) portraitCard.gameObject.SetActive(false);
                    if (view) view.gameObject.SetActive(false);
                    if (!warned) mod.LoggerInstance.Warning($"History tooltip: {ex}");
                    warned=true;
                    return false;
                }
                finally { renderingHistoryTip=null; }
            }
            if (breakdownCard && breakdownCard.gameObject.activeSelf) { PositionPreview(breakdownCard,point); return true; }
            if (guildCard && guildCard.gameObject.activeSelf) { PositionPreview(guildCard,point); return true; }
            if (choicesCard && choicesCard.gameObject.activeSelf) { PositionPreview(choicesCard,point); return true; }
            if (portraitCard && portraitCard.gameObject.activeSelf) { PositionPreview(portraitCard,point); return true; }
            if (!view || !view.gameObject.activeSelf) return false;
            PositionPreview(view.GetComponent<RectTransform>(),point);
            return true;
        }

        private RectTransform choicesCard;
        private MatchArchive.Hero choicesOwner;

        private void ShowChoices(MatchArchive.Hero hero,HistoryChoices.Option[] choices)
        {
            if (choicesCard && choicesOwner==hero) { choicesCard.gameObject.SetActive(true); return; }
            if (choicesCard) Object.Destroy(choicesCard.gameObject);
            choicesOwner=null;
            int height=79+42*choices.Length;
            choicesCard=Box(panel,"Possible specializations",0,0,316,height);
            choicesCard.anchorMin=choicesCard.anchorMax=choicesCard.pivot=new Vector2(.5f,.5f);
            choicesCard.gameObject.AddComponent<CanvasGroup>().blocksRaycasts=false;
            Fill(choicesCard,0,0,316,height,new Color(.068f,.074f,.074f,.995f));
            Border(choicesCard,Rule,1);
            Text(choicesCard,"B-RANK SPECIALIZATION",14,8,290,24,19,Ivory);
            Text(choicesCard,"Possible choices from this run",14,32,290,23,16,Muted);
            Fill(choicesCard,14,60,288,1,Rule);
            for (int i=0;i<choices.Length;i++)
            {
                var option=choiceEntries[choices[i].Id];
                var art=PassiveChoice(option);
                float y=72+i*42;
                if (art.Frame) Fill(choicesCard,12,y-3,38,38,Color.white).sprite=art.Frame;
                if (art.Icon) Fill(choicesCard,16,y+1,30,30,Color.white).sprite=art.Icon;
                Text(choicesCard,art.Name??option.Title,58,y,243,32,18,Ivory);
            }
            choicesOwner=hero;
        }

        private void PositionPreview(RectTransform tipRect,Vector2 point)
        {
            float size=Mathf.Min(1,(panel.rect.height-16)/Mathf.Max(1,tipRect.rect.height));
            tipRect.localScale=Vector3.one*size;
            float width=tipRect.rect.width*size, height=tipRect.rect.height*size;
            float x=Mathf.Max(0,(panel.rect.width-width)/2-8), y=Mathf.Max(0,(panel.rect.height-height)/2-8);
            tipRect.anchoredPosition=new Vector2(Mathf.Clamp(point.x+(point.x>0?-1:1)*(width/2+23),-x,x),
                Mathf.Clamp(point.y,-y,y));
        }

        private void Describe(string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                view.WithDescription(text,TooltipSectionVisibilityMode.Always,new Il2CppSystem.Nullable<Color>());
        }

        private void PopulateHistoryTip(HistoryHit hit)
        {
            var art=hit.Art;
            var hero=hit.Hero;
            var fight=hit.Fight;
            string tracking=null, abilityInfo=null;
            Dictionary<string,decimal> custom=hero?.Data;
            var config=controller._tooltipConfig;
            if (art.Entry is ItemEntry item)
            {
                var source=new ItemEntryTooltipSource();
                source.Set(item.Cast<IItemEntry>(),false,false);
                source.PopulateView(view,config,parser);
                if (hit.Catalog) return;
                tracking=item.DataTrackingDescriptionLocaKey?.EnglishText;
                custom=At(hero?.ItemData,hit.Slot);
                ApplyConditions(hit,item.HasQuestEffect ? item.QuestEffect?.RequiredProgress : null);
            }
            else if (art.Entry is RelicEntry relic)
            {
                var source=new RelicEntryTooltipSource();
                source.Set(relic.Cast<IRelicEntry>(),false);
                source.PopulateView(view,config,parser);
                if (hit.Catalog) return;
                tracking=relic.DataTrackingDescriptionLocaKey?.EnglishText;
                custom=At(fight.RelicData,hit.Slot);
                ApplyConditions(hit,relic.HasQuestEffect ? relic.QuestEffect?.RequiredProgress : null);
            }
            else
            {
                var character=ResolveHero(hero.Id).Cast<ICharacterEntry>();
                tracking=art.Entry switch {
                    ActiveAbilityEntry active=>active.DataTrackingDescriptionLocaKey?.EnglishText,
                    PassiveAbilityEntry passive=>passive.DataTrackingDescriptionLocaKey?.EnglishText,
                    RankModifierEntry upgrade=>upgrade.DataTrackingDescriptionLocaKey?.EnglishText,
                    _=>null
                };
                // The compendium may build only the tracking section when the
                // historical hero has no live registry entry. Build the description
                // and the saved counters separately, each exactly once.
                abilityInfo=AbilityDescription(hit,character,tracking);
                if (art.Estimated)
                {
                    view.AddSmartSeparator();
                    Describe("<color=#F2C968>Likely choice</color>\nLogan dealt Execution damage in several wins without gaining permanent Attack or Crit from The Momentous. The log omits kill credit and shield gains.");
                }
            }
            // A keyword that was removed by a game update should never hide the
            // item's whole native tooltip.
            try { if (!hit.Catalog) AddHistoryCounters(fight,tracking,custom,art.Entry is ItemEntry or RelicEntry); }
            catch (Exception ex)
            {
                if (!warned) mod.LoggerInstance.Warning($"History tooltip counters: {ex}");
                warned=true;
            }
            if (!string.IsNullOrWhiteSpace(abilityInfo))
            {
                view.AddSmartSeparator();
                Describe(shifted ? abilityInfo : "<color=#888888>Hold [Shift] for more detail</color>");
            }
        }

        private string AbilityDescription(HistoryHit hit,ICharacterEntry character,string tracking)
        {
            var entry=hit.Art.Entry;
            string title=entry is ActiveAbilityEntry ? "Active Ability" :
                entry is RankModifierEntry ? "Class Upgrade" : "Passive Ability";
            view.SetTitle(hit.Art.Name,title);
            if (entry is ActiveAbilityEntry)
                view.SetActiveAbility(character.StartingMana,character.MaxMana,character.ManaRegen);
            string raw=null;
            // Ask for the game's full localized text without its example counters.
            // Archived tracking values are supplied separately from the correct slot.
            try
            {
                raw=entry switch {
                    ActiveAbilityEntry a=>DescriptionHelper.GetActiveAbilityDescription(a.Cast<IActiveAbilityEntry>(),false),
                    PassiveAbilityEntry p=>DescriptionHelper.GetPassiveAbilityDescription(p.Cast<IPassiveAbilityEntry>(),false),
                    RankModifierEntry m=>DescriptionHelper.GetRankModifierDescription(m.Cast<IRankModifierEntry>(),false),
                    _=>null
                };
            }
            catch (Exception) { /* Some menus may not have initialized localization. */ }
            if (!string.IsNullOrWhiteSpace(tracking) && raw!=null)
                raw=raw.Replace(tracking,"").TrimEnd();
            if (string.IsNullOrWhiteSpace(raw) && entry.TryCast<INamedDescriptionBalancingEntry>() is {} description)
            {
                try { raw=BalancingLocalizationExtensions.GetLocalizedDescription(description); }
                catch (Exception) { /* Fall back to the entry's built-in text. */ }
            }
            if (string.IsNullOrWhiteSpace(raw))
                raw=entry switch {
                    ActiveAbilityEntry a=>a.DescriptionLocaKey?.EnglishText ?? a.DescriptionText?.EnglishText,
                    PassiveAbilityEntry p=>p.DescriptionLocaKey?.EnglishText ?? p.DescriptionText?.EnglishText,
                    RankModifierEntry m=>m.DescriptionLocaKey?.EnglishText ?? m.DescriptionText?.EnglishText,
                    _=>null
                };
            if (hit.Art.Specialization?.ClassDescriptionBonusLocaKey?.EnglishText is string bonus &&
                !string.IsNullOrWhiteSpace(bonus) && raw?.Contains(bonus)!=true)
                raw=bonus+"\n\n"+raw;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            if (TrackingToken.IsMatch(raw)) raw=TrackingText(raw,hit.Fight,hit.Hero.Data);
            string body=null,info=null;
            try
            {
                var context=new DisplayOnlyTooltipProvider(character,hit.Hero.Rank).BoxIl2CppObject().Cast<ITooltipDataProvider>();
                var parsed=parser.Parse(raw,context);
                body=shifted && !string.IsNullOrEmpty(parsed.DetailsText) ? parsed.DetailsText : parsed.FormattedText;
                info=parsed.ExtraInfo;
            }
            catch (Exception) { /* Some builds lack the display-only provider. */ }
            if (string.IsNullOrWhiteSpace(body))
            {
                try { body=parser.SimpleParse(raw,null); } catch (Exception) { }
                if (string.IsNullOrWhiteSpace(body)) body=PlainCountText(raw);
            }
            Describe(body);
            return info;
        }

        private MatchArchive.Quest FindQuest(HistoryHit hit)
        {
            if (hit.Quests==null) return null;
            var relic=hit.Art.Entry as RelicEntry;
            string id=hit.Hero?.ItemIds is {} ids && hit.Slot>=0 && hit.Slot<ids.Length ? ids[hit.Slot] : null;
            if (relic!=null && hit.Fight?.RelicIds is {} relics && hit.Slot>=0 && hit.Slot<relics.Length)
                id=relics[hit.Slot];
            MatchArchive.Quest byName=null;
            int matches=0;
            foreach (var q in hit.Quests)
            {
                if (q.Relic!=(relic!=null)) continue;
                if (id!=null && q.Item!=null)
                {
                    if (id==q.Item) return q;
                    continue;
                }
                if (string.Equals(q.Name,hit.Art.Name,StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(q.Name,relic?.Title,StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(q.Name,relic?.NameLocaKey?.EnglishText,StringComparison.OrdinalIgnoreCase))
                { byName=q; matches++; }
            }
            return matches==1 ? byName : null;
        }

        private void ApplyConditions(HistoryHit hit,int? goal)
        {
            var quest=goal.HasValue ? FindQuest(hit) : null;
            foreach (var section in view._sections)
            {
                if (!section.Item1 || section.Item2==TooltipSectionVisibilityMode.Never) continue;
                var bonus=section.Item1.GetComponentInChildren<ConditionalBonusView>(true);
                if (!bonus || !bonus._bonusText) continue;
                string text=bonus._bonusText.text;
                bool? unlocked=quest?.Complete;
                if (!goal.HasValue && hit.Hero!=null && PlainCountText(text).Contains("if held by",StringComparison.OrdinalIgnoreCase))
                {
                    var plain=PlainCountText(text);
                    foreach (int id in hit.Hero.Classes)
                    {
                        var cls=ClassEntry(id);
                        var name=cls?.NameLocaKey?.EnglishText;
                        if (!string.IsNullOrWhiteSpace(name) && Regex.IsMatch(plain,@"\b"+Regex.Escape(name)+@"s?\b",RegexOptions.IgnoreCase))
                            unlocked=true;
                    }
                }
                if (unlocked.HasValue)
                    bonus.SetConditionalBonus(new ConditionalBonusData(text,unlocked.Value,false));
            }
            if (!goal.HasValue) return;
            string progress=quest==null ? "Quest progress unavailable" :
                quest.Complete ? "<color=#9ce3b1>Quest completed</color>" :
                $"Quest progress   {quest.Progress} / {goal.Value}";
            BeforeHint(progress,false);
        }

        private void BeforeHint(string text,bool separator)
        {
            var root=view._sectionsContainer;
            if (!root || string.IsNullOrWhiteSpace(text)) return;
            int at=root.childCount;
            foreach (var section in view._sections)
            {
                if (!section.Item1 || section.Item1.transform.parent!=root) continue;
                foreach (var label in section.Item1.GetComponentsInChildren<TMP_Text>(true))
                {
                    if (!PlainCountText(label.text??"").Contains("Hold Shift",StringComparison.OrdinalIgnoreCase)) continue;
                    int index=section.Item1.transform.GetSiblingIndex();
                    if (index>0 && view._separatorPrefab && root.GetChild(index-1).name.StartsWith(view._separatorPrefab.name,StringComparison.Ordinal)) index--;
                    at=Math.Min(at,index);
                }
            }
            int before=root.childCount;
            if (separator) view.AddSmartSeparator();
            Describe(text);
            for (int i=before;i<root.childCount;i++) root.GetChild(i).SetSiblingIndex(at++);
        }

        private static Dictionary<string,decimal> At(Dictionary<string,decimal>[] records,int slot)
            => records!=null && slot>=0 && slot<records.Length ? records[slot] : null;

        private static readonly Regex TrackingToken=new(@"\[([^\[\]]+)\]<(global)?datatracking>",RegexOptions.IgnoreCase);

        // Resolve the game's data-tracking template using just this particular
        // item/relic slot or hero. Two copies of an item can have different stacks.
        private static string TrackingText(string text,MatchArchive.Fight fight,Dictionary<string,decimal> custom)
        {
            if (string.IsNullOrWhiteSpace(text) || !TrackingToken.IsMatch(text)) return "";
            string Resolve(Match m)
            {
                string key=m.Groups[1].Value;
                decimal number=0;
                if (m.Groups[2].Success)
                {
                    foreach (var field in key.Split('+'))
                    {
                        if (fight.Global!=null && fight.Global.TryGetValue(field,out var value)) number+=value;
                        else if (field=="totalRushTriggers" && fight.Rush>=0) number+=fight.Rush;
                        else if (field=="totalStallTriggers" && fight.Stall>=0) number+=fight.Stall;
                        else if (field=="globalShardsGenerated" && fight.Shards>=0) number+=fight.Shards;
                        else return "—";
                    }
                }
                else
                {
                    if (key.StartsWith("{") && int.TryParse(key.Trim('{','}'),out int offset)) key=(offset+1).ToString();
                    if (custom==null || !custom.TryGetValue("customDataTracking"+key,out number)) return "—";
                }
                return number.ToString("0.##",CultureInfo.InvariantCulture);
            }
            return TrackingToken.Replace(text,Resolve);
        }

        private void AddHistoryCounters(MatchArchive.Fight fight,string tracking,Dictionary<string,decimal> custom,bool nativeSample)
        {
            string extra=TrackingText(tracking,fight,custom);
            bool rush=false,stall=false;
            void Check(string text)
            {
                foreach (Match m in TriggerPhrase.Matches(PlainCountText(text??"")))
                foreach (Capture key in m.Groups["k"].Captures)
                    if (key.Value.Equals("Rush",StringComparison.OrdinalIgnoreCase)) rush=true;
                    else stall=true;
            }
            Check(extra);
            var replacements=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            // A compendium entry may include a sample tracking value (often 1).
            // Match the caption rather than the number, which can differ per item.
            static string Caption(string line)
            {
                string plain=PlainCountText(line);
                int colon=plain.IndexOf(':');
                return colon>0 ? Regex.Replace(plain[..colon],@"\s+","").Trim() : "";
            }
            if (extra.Length>0 && !extra.Contains('{'))
            {
                string formatted=parser.SimpleParse(extra,null);
                if (!string.IsNullOrEmpty(formatted))
                    foreach (string line in formatted.Split('\n',StringSplitOptions.RemoveEmptyEntries))
                        replacements[Caption(line)]=line;
            }
            var replaced=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var section in view._sections)
            {
                if (!section.Item1 || section.Item2==TooltipSectionVisibilityMode.Never) continue;
                foreach (var label in section.Item1.GetComponentsInChildren<TMP_Text>(true))
                {
                    if (string.IsNullOrEmpty(label.text)) continue;
                    Check(label.text);
                    // Only item/relic sources generate compendium sample values.
                    // Never rewrite an ability paragraph that mentions a counter.
                    if (!nativeSample || replacements.Count==0) continue;
                    string[] body=label.text.Split('\n');
                    bool changed=false;
                    for (int i=0;i<body.Length;i++)
                    {
                        var caption=Caption(body[i]);
                        if (caption.Length==0 || !replacements.TryGetValue(caption,out var saved)) continue;
                        body[i]=saved;
                        changed=true;
                        if (view.IsVisible(section.Item2))
                            replaced.Add(caption);
                    }
                    if (changed) label.text=string.Join("\n",body);
                }
            }
            var lines=new List<string>();
            foreach (var row in replacements) if (!replaced.Contains(row.Key)) lines.Add(row.Value);
            if (rush || stall)
            {
                var tally=HistoricalKeywords(fight);
                if (rush) lines.Add(FormatActive("Rush",tally.Rush,null));
                if (stall) lines.Add(FormatActive("Stall",tally.Stall,null));
            }
            if (lines.Count==0) return;
            if (nativeSample) BeforeHint(string.Join("\n",lines),replaced.Count==0);
            else
            {
                view.AddSmartSeparator();
                Describe(string.Join("\n",lines));
            }
        }

        private KeywordTally HistoricalKeywords(MatchArchive.Fight fight)
        {
            if (countedFight==fight) return countedKeywords;
            var tally=new KeywordTally();
            void Count(Art art,bool reserve)
            {
                if (art.Estimated) return;
                switch (art.Entry)
                {
                    case ActiveAbilityEntry active:
                        tally.Count(active.GetAllEffects(),active.RushDuration.RawValue>0,active.StallDuration.RawValue>0,reserve);
                        break;
                    case PassiveAbilityEntry passive: tally.Count(passive.GetAllEffects(),reserve:reserve); break;
                    case RankModifierEntry mod:
                        bool backup=false;
                        if (reserve && mod._tags!=null)
                            foreach (var tag in mod._tags) backup|=string.Equals(tag,"Backup",StringComparison.OrdinalIgnoreCase);
                        tally.Count(mod.GetAllEffects(),reserve:reserve,backup:backup);
                        break;
                    case ItemEntry item: tally.Count(item.GetAllEffects(),reserve:reserve); break;
                    case RelicEntry relic: tally.Count(relic.GetAllEffects()); break;
                }
            }
            void Team(MatchArchive.Hero[] team,bool reserve)
            {
                foreach (var hero in team)
                {
                    foreach (int id in hero.Items) Count(Picture("Item",id),reserve);
                    Count(Picture("Passive",hero.Id),reserve);
                    Count(Picture("Active",hero.Active),reserve);
                    Count(Specialization(hero),reserve);
                    foreach (int id in hero.Modifiers) Count(Picture("Upgrade",id),reserve);
                }
            }
            Team(fight.Party,false);
            Team(fight.Reserve,true);
            foreach (int id in fight.Relics) Count(Picture("Relic",id),false);
            countedFight=fight;
            return countedKeywords=tally;
        }


    }
}
