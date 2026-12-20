using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Il2CppEmber.Balancing;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Balancing.Sheets.Characters.Classes;
using Il2CppEmber.Balancing.Sheets.Characters.Heroes;
using Il2CppEmber.Balancing.Sheets.Characters.Specializations;
using Il2CppEmber.Balancing.Sheets.Encounters.Stages;
using Il2CppEmber.Balancing.Sheets.Items;
using Il2CppEmber.Balancing.Sheets.RankModifierPools;
using Il2CppEmber.Balancing.Sheets.RankModifiers;
using Il2CppEmber.Balancing.Sheets.Relics;
using Il2CppEmber.Balancing.Sheets.Abilities.ActiveAbilities;
using Il2CppEmber.Balancing.Sheets.Abilities.PassiveAbilities;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace Dillyrun.Playground;

internal enum Kind { None, Fight, Hero, Specialization, Modifier, Item, Relic, Enemy }

internal sealed class Option
{
    internal int Id, Group, Floor, Tier;
    internal string Units;
    internal string Name, Search;
    internal Sprite Icon;
    internal Il2CppObjectBase Entry;
    internal HeroSpecializationEntry Spec;
    internal Kind Kind;
    internal Option(Kind kind,int id,string name,string description,Sprite icon,Il2CppObjectBase entry)
    {
        Id=id; Name=name; Icon=icon; Entry=entry; Kind=kind;
        Search=name+" "+Regex.Replace(description??"","<[^>]+>", " ")+" "+description;
    }

    internal void AddItemStat(TargetStatType stat)
    {
        if(stat==TargetStatType.None) return;
        // Give base stats the same searchable keyword as the game's effect text.
        Search+=$" {Editor.StatCaption(stat)} <{stat}>";
    }

    internal bool Matches(string[] words,string extra)
    {
        const StringComparison comparison=StringComparison.OrdinalIgnoreCase;
        if(Kind==Kind.Item)
        {
            // The Attack keyword excludes attack speed, range and auto-attack triggers.
            if(words.Length==1 && words[0].Equals("attack",comparison))
                return Search.Contains("<attack>",comparison);
            if(words.Length==2 && words[0].Equals("attack",comparison) && words[1].Equals("speed",comparison))
                return Search.Contains("attack speed",comparison) || Search.Contains("<attackspeed>",comparison);
        }
        foreach(var word in words)
            if(!Search.Contains(word,comparison) && extra?.Contains(word,comparison)!=true) return false;
        return true;
    }
}

internal sealed partial class Catalog
{
    internal readonly Dictionary<int,Option> Heroes=new(), Items=new(), Relics=new(), Stages=new(), Specs=new(), Mods=new();
    private readonly Dictionary<int,int[]> choices=new();
    private readonly Dictionary<(int Class,int Rank),int[]> pools=new();
    internal readonly List<Option> Fights=new();

    private static string Name(string text,string fallback)=>string.IsNullOrWhiteSpace(text)?fallback:text;
    internal Catalog(Action<string> log)
    {
        var b=EmberBalancing.Instance;
        // An invalid reference in one optional row must not hide the other choices.
        void Read<T>(Il2CppSystem.Collections.Generic.IReadOnlyList<T> source,Action<T> add)
            where T:Il2CppObjectBase
        {
            int count=source.Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<T>>().Count;
            int skipped=0;
            for(int i=0;i<count;i++)
            {
                try { add(source[i]); }
                catch(Exception ex)
                {
                    if(++skipped<=2) log($"Skipping {typeof(T).Name} row {i}. {ex}");
                }
            }
            if(skipped>2) log($"Skipped {skipped} invalid rows in {typeof(T).Name}.");
        }

        // Several higher-difficulty rows share a model but omit the display name.
        var names=new Dictionary<int,string>();
        Read(b.GetAll<IEnemyEntry>(),row=>
        {
            var enemy=row.TryCast<EnemyEntry>();
            if(enemy is null || !enemy.VisualConfig) return;
            string name=Name(enemy.NameLocaKey?.EnglishText,enemy.Title);
            if(!string.IsNullOrWhiteSpace(name)) names.TryAdd(enemy.VisualConfig.GetInstanceID(),name);
            RegisterEnemy(enemy);
        });
        Read(b.GetAll<IStageEntry>(),row=>
        {
            var e=row.TryCast<StageEntry>();
            if(e is null || e.DisabledInGame || e.Id.SequentialId<=0 || e.StageType==StageType.None ||
                e.EnemyPlacements is not { Length:>0 } || e.GroupName?.Contains("Test",StringComparison.OrdinalIgnoreCase)==true) return;
            var enemies=new List<string>();
            Sprite icon=null;
            foreach(var spawn in e.EnemyPlacements)
            {
                var enemy=BalancingExtensions.ToEntry(spawn.EnemyRef)?.TryCast<EnemyEntry>();
                if(enemy is null) continue;
                if(enemy.VisualConfig) RegisterEnemy(enemy);
                string name=Name(enemy.NameLocaKey?.EnglishText,enemy.Title);
                if(string.IsNullOrWhiteSpace(name) && enemy.VisualConfig)
                {
                    if(!names.TryGetValue(enemy.VisualConfig.GetInstanceID(),out name))
                    {
                        name=enemy.VisualConfig.Prefab ? enemy.VisualConfig.Prefab.name : enemy.VisualConfig.name;
                        name=Regex.Replace(name??"","(?i)^(?:prefab|enemy|pf|visualconfig)[_ -]*","").Replace('_',' ');
                        name=Regex.Replace(name,"(?<=[a-z])(?=[A-Z])"," ").Trim();
                    }
                }
                enemies.Add(Name(name,"Enemy "+enemy.Id.SequentialId));
                if(!icon && enemy.VisualConfig) icon=enemy.VisualConfig.SmallPortraitSprite;
            }
            if(enemies.Count==0) return;
            string units=string.Join(", ",enemies.GroupBy(x=>x).Select(g=>g.Count()==1 ? g.Key : $"{g.Count()}× {g.Key}"));
            int floor=e.FloorNumber+1;
            int group=e.StageType==StageType.Endless ? 3 : e.StageType==StageType.EventFight ? 2 : floor<=6 ? 0 : 1;
            int tier=group==2 && e.DifficultyIndex>=90 ? e.DifficultyIndex-90 : e.DifficultyIndex;
            string title=group==3 ? "Endless" : group==2 ? $"Challenge  ·  Floor {floor}" : $"Act {group+1}  ·  Floor {floor}";
            if(group==2) units=e.GroupName=="DealDamageFight" ? "Demolition  ·  Turtle" :
                Regex.Replace(e.GroupName??"","(?<=[a-z])(?=[A-Z])"," ")+"  ·  "+units;
            var option=new Option(Kind.Fight,e.Id.SequentialId,$"{title}  ·  {units}",
                $"{e.GroupName} {e.StageType} {e.Id.SequentialId}",icon,e)
                { Group=group, Floor=floor, Tier=tier, Units=units };
            Stages.Add(option.Id,option);
            foreach(var spawn in e.EnemyPlacements)
                RecordAppearance(spawn.EnemyRef.Id.SequentialId,option);
        });
        NameEnemies(names);
        if(Stages.Count==0) throw new InvalidOperationException("No playable encounters were found.");
        Fights.AddRange(Stages.Values.Where(x=>x.Group>=2 || x.Tier==3).OrderBy(x=>x.Group).ThenBy(x=>((StageEntry)x.Entry).DifficultyIndex).ThenBy(x=>x.Id));
        Read(b.GetAll<IHeroEntry>(),row=>
        {
            var e=row.TryCast<HeroEntry>();
            if(e is null || e.DisabledInGame || !e.VisualConfig) return;
            var icon=e.VisualConfig.SmallPortraitSprite;
            Heroes[e.Id.SequentialId]=new(Kind.Hero,e.Id.SequentialId,Name(e.NameLocaKey?.EnglishText,e.Title),
                e.Gameplay?.EnglishText,icon ? icon : e.VisualConfig.SquarePortraitSprite,e);
        });
        Read(b.GetAll<IHeroSpecializationChoiceEntry>(),row=>
        {
            var e=row.TryCast<HeroSpecializationChoiceEntry>();
            if(e is null || e.DisabledInGame) return;
            choices[e._heroId]=e._specializationIds.ToArray();
            foreach(var reference in e.SpecializationChoices)
            {
                int key=reference.Id.SequentialId;
                var spec=BalancingExtensions.ToEntry(reference)?.TryCast<HeroSpecializationEntry>();
                if(spec is null || spec.DisabledInGame) continue;
                var active=spec._activeAbilityId>0 ? BalancingExtensions.ToEntry(spec.ActiveAbilityRef)?.TryCast<ActiveAbilityEntry>() : null;
                var passive=spec._passiveAbilityId>0 ? BalancingExtensions.ToEntry(spec.PassiveAbilityRef)?.TryCast<PassiveAbilityEntry>() : null;
                var ability=(Il2CppObjectBase)active??passive;
                string text=$"{spec.ClassDescriptionBonusLocaKey?.EnglishText} {active?.NameLocaKey?.EnglishText} {active?.DescriptionLocaKey?.EnglishText} {passive?.NameLocaKey?.EnglishText} {passive?.DescriptionLocaKey?.EnglishText}";
                string cls=spec._classId>0 ? BalancingExtensions.ToEntry(spec.ClassRef)?.TryCast<HeroClassEntry>()?.NameLocaKey?.EnglishText : null;
                string label=Name(spec.NameLocaKey?.EnglishText,spec.Title);
                Specs[key]=new(Kind.Specialization,key,string.IsNullOrEmpty(cls)?label:$"{label}  ·  {cls}",
                    text,active?.Icon??passive?.Icon,ability) { Spec=spec };
            }
        });
        Read(b.GetAll<IRankModifierPoolEntry>(),row=>
        {
            var e=row.TryCast<RankModifierPoolEntry>();
            if(e is null || e.DisabledInGame || e._targetClassID<=0 || e.TargetRank is not (3 or 4) || e.Id.SequentialId==999) return;
            pools[(e._targetClassID,e.TargetRank)]=e.WeightedRankModifiers.Where(w=>w.Weight>0).Select(w=>w._elementId).ToArray();
        });
        Read(b.GetAll<IRankModifierEntry>(),row=>
        {
            var e=row.TryCast<RankModifierEntry>();
            if(e is null || e.DisabledInGame) return;
            Mods[e.Id.SequentialId]=new(Kind.Modifier,e.Id.SequentialId,Name(e.NameLocaKey?.EnglishText,e.Title),
                e.DescriptionLocaKey?.EnglishText??e.DescriptionText?.EnglishText,e.Icon,e);
        });
        Read(b.GetAll<IItemEntry>(),row=>
        {
            var e=row.TryCast<ItemEntry>();
            if(e is null || e.DisabledInGame) return;
            var item=new Option(Kind.Item,e.Id.SequentialId,Name(e.NameLocaKey?.EnglishText,e.Title),
                $"{e.DescriptionLocaKey?.EnglishText} {e.DataTrackingDescriptionLocaKey?.EnglishText} {e.QuestDescriptionLocaKey?.EnglishText} {e.QuestRewardDescriptionLocaKey?.EnglishText}",e.Icon,e);
            Items[item.Id]=item;
            if(e.StatModifications is {} stats)
                foreach(var change in stats) item.AddItemStat(change.TargetStat);
        });
        Read(b.GetAll<IRelicEntry>(),row=>
        {
            var e=row.TryCast<RelicEntry>();
            if(e is null || e.DisabledInGame) return;
            Relics[e.Id.SequentialId]=new(Kind.Relic,e.Id.SequentialId,Name(e.NameLocaKey?.EnglishText,e.Title),
                $"{e.DescriptionLocaKey?.EnglishText} {e.DataTrackingDescriptionLocaKey?.EnglishText} {e.QuestDescriptionLocaKey?.EnglishText} {e.QuestRewardDescriptionLocaKey?.EnglishText}",e.Icon,e);
        });
        log($"Playground loaded {Fights.Count} fights, {Enemies.Count} enemy variants, {Heroes.Count} heroes, {Specs.Count} specializations, {pools.Count} class pools, {Items.Count} items and {Relics.Count} relics.");
    }

    internal IEnumerable<Option> Upgrades(UnitPlan hero,int rank)
    {
        if(rank==2)
            return choices.TryGetValue(hero.Id,out var ids) ? ids.Where(Specs.ContainsKey).Select(id=>Specs[id]) : Array.Empty<Option>();
        var entry=(HeroEntry)Heroes[hero.Id].Entry;
        var classes=entry.GetClasses().Select(c=>c.Id.SequentialId).Append(Specs[hero.B].Spec._classId);
        var valid=new HashSet<int>();
        foreach(int cls in classes)
            if(pools.TryGetValue((cls,rank),out var pool)) valid.UnionWith(pool);
        if(rank==4) valid.Remove(hero.A);
        return valid.Where(Mods.ContainsKey).Select(id=>Mods[id]);
    }
}
