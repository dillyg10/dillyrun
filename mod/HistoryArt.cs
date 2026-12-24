using System;
using System.Collections.Generic;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Sheets.Abilities.ActiveAbilities;
using Il2CppEmber.Balancing.Sheets.Abilities.PassiveAbilities;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Balancing.Sheets.Characters.Specializations;
using Il2CppEmber.Balancing.Sheets.Encounters.Stages;
using Il2CppEmber.Balancing.Sheets.Events;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.RankModifiers;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Scopes.Application.Compendium;
using Il2CppEmber.Scopes.Application.UI.Common;
using Il2CppEmber.Scopes.GameRun.UI.HeroCard.Elements;
using Il2CppEmber.Scopes.GameRun.UI.Slots.HeroPanel;
using Il2Cppgg.leyline.balancing.Data;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private readonly struct Art
        {
            internal readonly Sprite Icon,Frame;
            internal readonly string Name;
            internal readonly Il2CppObjectBase Entry;
            internal readonly IHeroSpecializationEntry Specialization;
            internal readonly bool Estimated;
            internal Art(Sprite icon,string name,Sprite frame=null,Il2CppObjectBase entry=null,IHeroSpecializationEntry specialization=null,bool estimated=false)
            { Icon=icon; Name=name; Frame=frame; Entry=entry; Specialization=specialization; Estimated=estimated; }
        }
        private readonly Dictionary<string,List<Art>> encounters=new();
        private List<Art> Enemies(MatchArchive.Fight fight)
        {
            int stage=fight.Stage;
            var key=fight.EncounterKey;
            if (encounters.TryGetValue(key,out var list)) return list;
            encounters[key]=list=new();
            try
            {
                var refs=new List<BalancingRef<IEnemyEntry>>();
                if (fight.HasEnemyList)
                    foreach (int id in fight.Enemies)
                        refs.Add(new BalancingRef<IEnemyEntry>(new BalancingEntryId(fight.EnemyPrefix,id)));
                else
                {
                    var encounter=BalancingExtensions.ToEntry(new BalancingRef<IStageEntry>(
                        new BalancingEntryId("Stage",stage)))?.TryCast<StageEntry>();
                    if (encounter?.EnemyPlacements!=null)
                        foreach (var placement in encounter.EnemyPlacements)
                            if (placement!=null) refs.Add(placement.EnemyRef);
                }
                foreach (var reference in refs)
                {
                    var enemy=BalancingExtensions.ToEntry(reference)?.TryCast<EnemyEntry>();
                    if (enemy==null) { list.Add(new Art(null,"Unknown enemy")); continue; }
                    var visual=enemy.VisualConfig;
                    var icon=visual?.SmallPortraitSprite;
                    if (!icon) icon=visual?.SquarePortraitSprite;
                    if (!icon) icon=visual?.PortraitSprite;
                    string name=null;
                    try { name=SourceName(enemy,enemy.Title); }
                    catch (Exception) { /* Boss names may have no localized entry. */ }
                    if (string.IsNullOrWhiteSpace(name)) name=enemy.NameLocaKey?.EnglishText;
                    if (string.IsNullOrWhiteSpace(name) && visual?.Prefab)
                    {
                        name=visual.Prefab.name.Replace("(Clone)","").Replace('_',' ').Trim();
                        name=System.Text.RegularExpressions.Regex.Replace(name,@"(?<=[a-z])(?=[A-Z])"," ");
                    }
                    if (string.IsNullOrWhiteSpace(name)) name=$"Enemy {reference.Id.SequentialId}";
                    list.Add(new Art(icon,name,null,enemy));
                }
            }
            catch (Exception ex) { mod.LoggerInstance.Warning($"History stage {stage}: {ex.Message}"); }
            return list;
        }
        private readonly Dictionary<(string,int),Art> pictures=new();
        private readonly Dictionary<int,Sprite> relicFrames=new();
        private Il2CppReferenceArray<Sprite> heroFrames, itemFrames;
        private Sprite passiveFrame,activeFrame,emptyFrame,defaultRelic;
        private Material desaturated;

        // Use the game's own UI assets, without creating fake inventory instances or
        // binding historical data to the live party's drag and drop controllers.
        private void LoadArt()
        {
            LoadPortraitStyle();
            foreach (var v in Resources.FindObjectsOfTypeAll<BottomHeroView>())
                if (v && v._frameSpritesPerRank?.Length>0) { heroFrames=v._frameSpritesPerRank; break; }
            if (heroFrames==null)
                foreach (var v in Resources.FindObjectsOfTypeAll<HeroPortraitView>())
                    if (v && v._rankFrameSprites?.Length>0) { heroFrames=v._rankFrameSprites; break; }
            foreach (var v in Resources.FindObjectsOfTypeAll<HeroCardAbilityView>())
            {
                if (!v || !v._abilityFrame) continue;
                passiveFrame=v._abilityFrame; activeFrame=v._activeAbilityFrame; emptyFrame=v._emptyFrame;
                break;
            }
            foreach (var v in Resources.FindObjectsOfTypeAll<ItemVisuals>())
                if (v && v._rarityFrameSprites?.Length>0) { itemFrames=v._rarityFrameSprites; break; }
            foreach (var v in Resources.FindObjectsOfTypeAll<RelicVisuals>())
            {
                if (!v || v._rarityFrames==null) continue;
                defaultRelic=v._fallbackFrameSprite;
                foreach (var frame in v._rarityFrames)
                    if (frame!=null && frame.BackgroundSprite) relicFrames[(int)frame.Rarity]=frame.BackgroundSprite;
            }
            foreach (var v in Resources.FindObjectsOfTypeAll<HeroDamageIndicatorView>())
                if (v && v._desaturatedMaterial) { desaturated=v._desaturatedMaterial; break; }
            if (!desaturated)
                foreach (var v in Resources.FindObjectsOfTypeAll<IconCompendiumView>())
                    if (v && v._desaturatedMaterial) { desaturated=v._desaturatedMaterial; break; }
            mod.LoggerInstance.Msg($"History art: {heroFrames?.Length ?? 0} portrait frames, {itemFrames?.Length ?? 0} item frames, {relicFrames.Count} relic frames.");
        }

        private static Sprite FrameAt(Il2CppReferenceArray<Sprite> frames,int index)
        {
            if (frames==null || index<0) return null;
            return index<frames.Length ? frames[index] : null;
        }

        private static HeroEntry ResolveHero(int id) => BalancingExtensions.ToEntry(
            new BalancingRef<IHeroEntry>(new BalancingEntryId("Hero",id)))?.TryCast<HeroEntry>();

        private Art Picture(string kind,int id)
        {
            if (id<=0) return default;
            var key=(kind,id);
            if (pictures.TryGetValue(key,out var value)) return value;
            try { value=ReadArt(kind,id); }
            catch (Exception ex)
            {
                if (pictures.Count<10) mod.LoggerInstance.Warning($"History {kind} {id}: {ex.Message}");
            }
            if (value.Name==null) value=new Art(value.Icon,$"{kind} {id}",value.Frame,value.Entry);
            pictures[key]=value;
            return value;
        }

        private Art ReadArt(string kind,int id)
        {
            switch (kind)
            {
                case "Trial":
                    var trial=BalancingExtensions.ToEntry(new BalancingRef<IEventEntry>(
                        new BalancingEntryId("Event",id)))?.TryCast<EventEntry>();
                    return new Art(trial?.EventIcon,trial?.Title);
                case "Hero":
                    var hero=ResolveHero(id);
                    if (hero==null) return default;
                    var visual=hero.VisualConfig;
                    var icon=visual?.SmallPortraitSprite;
                    if (!icon) icon=visual?.SquarePortraitSprite;
                    return new Art(icon,SourceName(hero,hero.Title),null,hero);
                case "Item":
                    // "tem" is the literal prefix in the demo's own serialized item refs.
                    var item=BalancingExtensions.ToEntry(new BalancingRef<IItemEntry>(
                        new BalancingEntryId("tem",id)))?.TryCast<ItemEntry>();
                    if (item==null) return default;
                    // ItemVisuals stores Common at slot zero. RarityType reserves
                    // zero for None and has additional values beyond the array.
                    int slot=itemFrames?.Length>0 ? Math.Clamp((int)item.Rarity-1,0,itemFrames.Length-1) : -1;
                    return new Art(item.Icon,SourceName(item,item.Title),FrameAt(itemFrames,slot),item);
                case "Relic":
                    var relic=BalancingExtensions.ToEntry(new BalancingRef<IRelicEntry>(
                        new BalancingEntryId("Relic",id)))?.TryCast<RelicEntry>();
                    if (relic==null) return default;
                    return new Art(relic.Icon,SourceName(relic,relic.Title),
                        relicFrames.TryGetValue((int)relic.Rarity,out var frame) ? frame : defaultRelic,relic);
                case "Upgrade":
                    var upgrade=BalancingExtensions.ToEntry(new BalancingRef<IRankModifierEntry>(
                        new BalancingEntryId("RankModifier",id)))?.TryCast<RankModifierEntry>();
                    return upgrade==null ? default : new Art(upgrade.Icon,SourceName(upgrade,upgrade.Title),passiveFrame,upgrade);
                case "Active":
                    var active=BalancingExtensions.ToEntry(new BalancingRef<IActiveAbilityEntry>(
                        new BalancingEntryId("ActiveAbility",id)))?.TryCast<ActiveAbilityEntry>();
                    return active==null ? default : new Art(active.Icon,SourceName(active,active.Title),activeFrame,active);
                case "Passive":
                    var entry=ResolveHero(id);
                    if (entry==null || !entry.HasPassiveAbility) return default;
                    var passive=BalancingExtensions.ToEntry(entry.PassiveAbilityRef)?.TryCast<PassiveAbilityEntry>();
                    return passive==null ? default : new Art(passive.Icon,SourceName(passive,passive.Title),passiveFrame,passive);
                default: return default;
            }
        }

        private readonly Dictionary<int,HistoryChoices.Option[]> optionsByHero=new();
        private readonly Dictionary<int,HeroSpecializationEntry> choiceEntries=new();
        private readonly Dictionary<int,Art> choiceArt=new();
        private readonly Dictionary<MatchArchive.Hero,int> selected=new();
        private readonly Dictionary<MatchArchive.Hero,int> estimates=new();
        private readonly Dictionary<MatchArchive.Hero,HistoryChoices.Option[]> ambiguous=new();
        private readonly HashSet<MatchArchive.Run> resolvedRuns=new();
        private bool warnedChoice;
        private const string UnrecordedChoice="B-rank choice not recorded";

        private void ClearSpecializations()
        {
            selected.Clear();
            estimates.Clear();
            ambiguous.Clear();
            resolvedRuns.Clear();
        }

        private HistoryChoices.Option[] OptionsFor(int hero)
        {
            if (optionsByHero.TryGetValue(hero,out var cached)) return cached;
            var options=new List<HistoryChoices.Option>();
            try
            {
                // This sheet is available even before the Compendium UI is opened.
                var sheet=BalancingExtensions.ToEntry(new BalancingRef<IHeroSpecializationChoiceEntry>(
                    new BalancingEntryId("HeroSpecializationChoice",hero)));
                if (sheet?.SpecializationChoices!=null)
                    foreach (var reference in sheet.SpecializationChoices)
                    {
                        var entry=BalancingExtensions.ToEntry(reference)?.TryCast<HeroSpecializationEntry>();
                        if (entry==null) continue;
                        int id=entry.Id.SequentialId;
                        choiceEntries[id]=entry;
                        options.Add(new(id,entry._activeAbilityId,entry._passiveAbilityId,entry._classId));
                    }
            }
            catch (Exception ex)
            {
                if (!warnedChoice) mod.LoggerInstance.Warning($"History specialization for hero {hero}: {ex.Message}");
                warnedChoice=true;
            }
            // A menu can have the specialization entries loaded before the
            // choice list. The demo numbers each hero's options 01, 02, 03.
            if (options.Count==0 || (options.Count<3 && warnedChoice))
            {
                options.Clear();
                for (int n=1;n<=3;n++)
                {
                    int id=hero*100+n;
                    try
                    {
                        var entry=BalancingExtensions.ToEntry(new BalancingRef<IHeroSpecializationEntry>(
                            new BalancingEntryId("HeroSpecialization",id)))?.TryCast<HeroSpecializationEntry>();
                        if (entry==null || entry.Id.SequentialId!=id) continue;
                        choiceEntries[id]=entry;
                        options.Add(new(id,entry._activeAbilityId,entry._passiveAbilityId,entry._classId));
                    }
                    catch (Exception) { /* No matching entry for this version. */ }
                }
                if (options.Count<3) options.Clear();
            }
            return optionsByHero[hero]=options.ToArray();
        }

        private void ResolveSpecializations(MatchArchive.Run run)
        {
            if (!resolvedRuns.Add(run)) return;
            foreach (var (hero,choices) in HistoryChoices.Resolve(run,OptionsFor,estimates))
            {
                if (choices.Length==1)
                {
                    if (run.RecordingId!=null) OptionsFor(hero.Id);
                    selected[hero]=choices[0].Id;
                    continue;
                }
                ambiguous[hero]=choices;
            }
        }

        private HeroSpecializationEntry SelectedSpecialization(MatchArchive.Hero h) =>
            selected.TryGetValue(h,out var id) ? choiceEntries.GetValueOrDefault(id) : null;

        private Art Specialization(MatchArchive.Hero h)
        {
            if (estimates.TryGetValue(h,out var id) && choiceEntries.TryGetValue(id,out var entry))
            {
                var art=PassiveChoice(entry);
                if (art.Icon) return new Art(art.Icon,art.Name,art.Frame,art.Entry,art.Specialization,estimated:true);
            }
            if (ambiguous.ContainsKey(h)) return new Art(null,UnrecordedChoice,passiveFrame);
            return PassiveChoice(SelectedSpecialization(h));
        }

        private Art PassiveChoice(HeroSpecializationEntry opt)
        {
            if (opt==null || opt._passiveAbilityId<=0) return default;
            int id=opt.Id.SequentialId;
            if (choiceArt.TryGetValue(id,out var found)) return found;
            var ability=BalancingExtensions.ToEntry(opt.PassiveAbilityRef)?.TryCast<PassiveAbilityEntry>();
            if (ability==null) return default;
            string name=ability.Title;
            try { name=SourceName(ability,name); } catch (Exception) { }
            if (string.IsNullOrWhiteSpace(name)) name=ability.NameLocaKey?.EnglishText ?? opt.Title;
            return choiceArt[id]=new Art(ability.Icon,name,passiveFrame,
                ability,opt.Cast<IHeroSpecializationEntry>());
        }
    }
}
