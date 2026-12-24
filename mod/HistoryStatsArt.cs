using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Common;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Balancing.Sheets.Characters.Guilds;
using Il2CppEmber.Balancing.Sheets.Characters.Specializations;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Scopes.Application.Difficulty;
using Il2CppEmber.Scopes.MainMenu.UI;
using Il2CppTMPro;
using UnityEngine;
using Object=UnityEngine.Object;
using Totals=Dillyrun.MatchArchive.StatsTotals;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    private sealed partial class HistoryWindow
    {
        private readonly Dictionary<int,Sprite> statsEnemies=new();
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

        private Highlight[] Favorites(string type,Dictionary<int,int> frequencies)
        {
            var results=new Highlight[4];
            int index=0;
            foreach (var pair in frequencies.OrderByDescending(x=>x.Value).ThenBy(x=>x.Key))
            {
                var art=Picture(type,pair.Key);
                if (art.Entry==null) continue;
                if (type=="Relic")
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

        private Highlight FavoriteGuild(Totals totals)
        {
            // One final hero appearance contributes one vote to their guild.
            // Using the Compendium's reference keeps guild membership current.
            var counts=new Dictionary<int,int>();
            var guilds=new Dictionary<int,GuildEntry>();
            foreach (var pair in totals.Heroes)
            {
                var hero=Picture("Hero",pair.Key).Entry?.TryCast<Il2CppEmber.Balancing.Sheets.Characters.Heroes.HeroEntry>();
                if (hero==null || hero._guildID<=0 || hero.GuildRef is not {} guildRef) continue;
                int id=guildRef.Id.SequentialId;
                if (!guilds.ContainsKey(id))
                {
                    var guild=BalancingExtensions.ToEntry(guildRef)?.TryCast<GuildEntry>();
                    if (guild==null) continue;
                    guilds[id]=guild;
                }
                Totals.Count(counts,id,pair.Value);
            }
            if (counts.Count==0) return default;
            var top=counts.OrderByDescending(x=>x.Value).ThenBy(x=>x.Key).First();
            var winner=guilds[top.Key];
            return new Highlight(new Art(winner.Icon,SourceName(winner,winner.Title),entry:winner),top.Value,top.Key);
        }

        private Sprite StatsEnemySprite(Art art)
        {
            var model=art.Entry?.TryCast<EnemyEntry>()?.VisualConfig?.Prefab;
            if (!model) return art.Icon;
            int key=model.GetInstanceID();
            if (statsEnemies.TryGetValue(key,out var cached)) return cached;
            try
            {
                var texture=Playground.Editor.RenderModel(model,320);
                if (texture)
                {
                    var sprite=Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),new Vector2(.5f,.5f));
                    if (sprite) return statsEnemies[key]=sprite;
                    Object.Destroy(texture);
                }
            }
            catch (Exception ex) { mod.LoggerInstance.Warning("Stats enemy preview: "+ex.Message); }
            return art.Icon;
        }

        private Highlight[] EnemyHighlights(Totals totals)
        {
            // Old logs sometimes only know the stage. Resolve each unique stage once
            // on the game thread, weighting each placement by the number of wins.
            // A Mushroom Archer on two floors can have different balancing IDs.
            var counts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            var artByName=new Dictionary<string,Art>(StringComparer.OrdinalIgnoreCase);
            void Add(MatchArchive.Fight fight,int amount,Dictionary<string,int> deaths=null)
            {
                var seen=deaths==null?null:new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var art in Enemies(fight))
                {
                    var entry=art.Entry?.TryCast<EnemyEntry>();
                    if (entry==null) continue;
                    string name=entry.NameLocaKey?.EnglishText;
                    if (string.IsNullOrWhiteSpace(name)) name=art.Name;
                    int n=amount;
                    // The old log lists heroes and monsters together. Only
                    // use names belonging to this formation, once per type.
                    if (deaths!=null && (!seen.Add(name) ||
                        (!deaths.TryGetValue(name,out n) && !deaths.TryGetValue(art.Name,out n)))) continue;
                    Totals.Count(counts,name,n);
                    artByName[name]=art;
                }
            }
            foreach (var stage in totals.Stages) Add(new MatchArchive.Fight { Stage=stage.Key },stage.Value);
            foreach (var stage in totals.StageDeaths) Add(new MatchArchive.Fight { Stage=stage.Key },0,stage.Value);
            foreach (var killed in totals.Enemies)
            {
                var pair=killed.Key.Split(':');
                if (pair.Length==2 && int.TryParse(pair[1],out int id))
                    Add(new MatchArchive.Fight { EnemyPrefix=pair[0],Enemies=new[]{id} },killed.Value);
            }
            var results=new Highlight[4];
            int next=1;
            foreach (var pair in counts.OrderByDescending(x=>x.Value).ThenBy(x=>x.Key,StringComparer.Ordinal))
            {
                var art=artByName[pair.Key];
                bool dragon=pair.Key.Contains("dragon",StringComparison.OrdinalIgnoreCase) ||
                    (art.Entry?.TryCast<EnemyEntry>()?.VisualConfig?.Prefab?.name?.Contains("dragon",StringComparison.OrdinalIgnoreCase)??false);
                var result=new Highlight(art,pair.Value);
                if (dragon && results[0].Count==0) results[0]=result;
                // The sidebar is the overall enemy leaderboard, including bosses.
                if (next<results.Length) results[next++]=result;
                if (results[0].Count>0 && next==results.Length) break;
            }
            return results;
        }
    }
}
