using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Common;
using Il2CppEmber.Balancing.Rewards;
using Il2CppEmber.Balancing.Sheets.Characters.Guilds;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppEmber.Balancing.Sheets.Characters.Specializations;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.RelicPools;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Scopes.Application.Difficulty;
using Il2CppEmber.Scopes.MainMenu.UI;
using Il2Cppgg.leyline.balancing.Data;
using Il2CppTMPro;
using UnityEngine;
using Object=UnityEngine.Object;
using Totals=Dillyrun.MatchArchive.StatsTotals;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private readonly Dictionary<string,Sprite> statsSymbols=new(StringComparer.OrdinalIgnoreCase);
        private readonly record struct Highlight(Art Art,int Count,int Id=0);

        private int? ReadRedRiftRecord()
        {
            try
            {
                // Use the same profile as the game's leaderboard, also when
                // History was opened from the pause menu.
                var progression=Object.FindObjectOfType<MainMenuUIController>(true)?._progressionReader ??
                    Object.FindObjectOfType<DifficultyUIController>(true)?._progressionReader ??
                    Il2CppEmber.Scopes.GameRun.Analytics.RunAnalyticsSource.Progression;
                return progression?.CalculateHighestChallengeStreak();
            }
            catch (Exception ex)
            {
                mod.LoggerInstance.Warning("Red Rift profile record unavailable: "+ex.Message);
                return null;
            }
        }

        private void LoadStatsSymbols()
        {
            if (statsSymbols.Count!=0) return;
            // The tab menu's keyword atlas is available before entering a run.
            // The battle HUD can also supply smaller copies of these sprites.
            TMP_SpriteAsset atlas=null;
            try { atlas=Resources.Load<TMP_SpriteAsset>("Sprite Assets/StatsIconAtlas"); }
            catch (Exception ex) { mod.LoggerInstance.Warning("Using loaded HUD icons: "+ex.Message); }
            foreach (var sprite in Resources.FindObjectsOfTypeAll<Sprite>())
            {
                if (!sprite) continue;
                string key=sprite.name;
                if (key is not ("Rush" or "Stall" or "Shard" or "Shard_S" or "Fire" or "Crown" or
                    "Star_Golden" or "FightRoom" or "Warrior_NoFrame" or "Damage" or "Difficulty_SSS" or
                    "Rank_SSS" or "RedRiftLogo_2" or "RelicFrame_C" or "RelicFrame_A" or
                    "RelicFrame_S" or "RelicFrame_Z" or "ItemFrame_C" or "ItemFrame_A" or
                    "ItemFrame_S" or "ItemFrame_Z")) continue;
                if (!statsSymbols.TryGetValue(key,out var old) || sprite.rect.height>old.rect.height)
                    statsSymbols[key]=sprite;
            }
            GC.KeepAlive(atlas);
        }

        private Sprite Symbol(string key,string alternative=null)
        {
            if (statsSymbols.TryGetValue(key,out var sprite) && sprite) return sprite;
            return alternative==null ? null : statsSymbols.GetValueOrDefault(alternative);
        }

        private HashSet<int> StartingRelicPool()
        {
            var ids=new HashSet<int>();
            void Add(BalancingRef<IRelicPoolEntry> reference)
            {
                if (reference is null || BalancingExtensions.ToEntry(reference)?.WeightedRelics is not {} entries) return;
                foreach (var row in entries)
                    if (row is { Weight:>0 } && row.Element is {} relic && relic.Id.SequentialId>0)
                        ids.Add(relic.Id.SequentialId);
            }
            try
            {
                var selection=EmberBalancing.Instance.GetSingleton<IRewardSelectionSingleton>();
                Add(selection?.BasicInitialSelectionRelicPool);
                Add(selection?.SpecialInitialSelectionRelicPool);
            }
            catch (Exception ex) { mod.LoggerInstance.Warning("Reading starting relic pools: "+ex.Message); }
            if (ids.Count==0)
            {
                // The demo's Starting Pool can also be resolved directly when
                // the menu has loaded the sheets before the reward singleton.
                try { Add(new BalancingRef<IRelicPoolEntry>(new BalancingEntryId("RelicPool",200))); }
                catch (Exception ex) { mod.LoggerInstance.Warning("Starting Pool unavailable: "+ex.Message); }
            }
            return ids;
        }

        private Highlight[] Favorites(string type,Dictionary<int,int> frequencies,bool starting=false)
        {
            var results=new Highlight[4];
            int index=0;
            foreach (var pair in frequencies.OrderByDescending(x=>x.Value).ThenBy(x=>x.Key))
            {
                var art=Picture(type,pair.Key);
                if (art.Entry==null) continue;
                if (type=="Item" && art.Entry.TryCast<ItemEntry>()?.Rarity==RarityType.SingleBattleBoost) continue;
                if (type=="Relic" && !starting)
                {
                    var relic=art.Entry.TryCast<RelicEntry>();
                    if (relic?.Rarity is not (RarityType.Common or RarityType.Rare or RarityType.Epic or RarityType.Legendary)) continue;
                }
                results[index++]=new(art,pair.Value,pair.Key);
                if (index==results.Length) break;
            }
            return results;
        }

        private Art FavoriteUpgrade(Totals totals,int heroId)
        {
            if (!totals.Specializations.TryGetValue(heroId,out var counts)) return default;
            OptionsFor(heroId);
            foreach (var pair in counts.OrderByDescending(p=>p.Value).ThenBy(p=>p.Key))
            {
                if (!choiceEntries.TryGetValue(pair.Key,out var choice)) continue;
                var skill=choice._activeAbilityId>0 ? Picture("Active",choice._activeAbilityId) : PassiveChoice(choice);
                string name=SourceName(choice,choice.Title);
                return new Art(skill.Icon,string.IsNullOrWhiteSpace(name)?skill.Name:name,skill.Frame,
                    skill.Entry,choice.Cast<IHeroSpecializationEntry>());
            }
            return default;
        }

        private Highlight FavoriteGuild(Totals totals,out List<Art> members)
        {
            // Read the banner and the displayed name from the same Compendium
            // entry. GuildEntry.Title is an internal label (e.g. "Street").
            members=new List<Art>();
            var heroes=EmberBalancing.Instance.GetAll<IHeroEntry>();
            int count=heroes.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<IHeroEntry>>().Count;
            var votes=new Dictionary<int,int>();
            var roster=new List<(int Guild,int Hero)>();
            var guilds=new Dictionary<int,GuildEntry>();
            for (int i=0;i<count;i++)
            {
                var hero=heroes[i]?.TryCast<HeroEntry>();
                if (hero==null || hero.DisabledInGame || hero._guildID<=0 || hero.GuildRef is not {} reference) continue;
                int guildId=reference.Id.SequentialId, heroId=hero.Id.SequentialId;
                if (!guilds.ContainsKey(guildId))
                {
                    var guild=BalancingExtensions.ToEntry(reference)?.TryCast<GuildEntry>();
                    if (guild==null) continue;
                    guilds.Add(guildId,guild);
                }
                roster.Add((guildId,heroId));
                if (totals.Heroes.TryGetValue(heroId,out int appearances))
                    Totals.Count(votes,guildId,appearances);
            }
            if (votes.Count==0) return default;
            var top=votes.OrderByDescending(x=>x.Value).ThenBy(x=>x.Key).First();
            foreach (var row in roster)
                if (row.Guild==top.Key) members.Add(Picture("Hero",row.Hero));
            members.Sort((a,b)=>StringComparer.CurrentCultureIgnoreCase.Compare(a.Name,b.Name));
            var winner=guilds[top.Key];
            string name=null;
            try { name=winner.NameLocaKey?.LocalizedString?.GetLocalizedString(); }
            catch (Exception ex) { mod.LoggerInstance.Warning("Guild name localization unavailable: "+ex.Message); }
            if (string.IsNullOrWhiteSpace(name)) name=winner.NameLocaKey?.EnglishText;
            return new Highlight(new Art(winner.Icon,name,entry:winner),top.Value,top.Key);
        }
    }
}
