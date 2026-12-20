using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Il2CppEmber.Balancing.Sheets.Characters.Enemies;
using Il2CppEmber.Balancing.Sheets.Encounters.Stages;
using Il2CppEmber.Balancing.Sheets.Items;

namespace Dillyrun.Playground;

internal sealed partial class Catalog
{
    internal readonly Dictionary<int,Option> Enemies=new();
    private readonly Dictionary<int,List<Option>> appearances=new();
    private readonly Dictionary<int,int> models=new();

    private void RegisterEnemy(EnemyEntry enemy)
    {
        int id=enemy.Id.SequentialId;
        if(id<=0 || Enemies.ContainsKey(id)) return;
        var visual=enemy.VisualConfig;
        var icon=visual.SmallPortraitSprite;
        if(!icon) icon=visual.SquarePortraitSprite;
        if(!icon) icon=visual.PortraitSprite;
        models[id]=visual.GetInstanceID();
        Enemies[id]=new(Kind.Enemy,id,Name(enemy.NameLocaKey?.EnglishText,enemy.Title),"",icon,enemy);
    }

    private void NameEnemies(Dictionary<int,string> names)
    {
        foreach(var option in Enemies.Values)
        {
            var visual=((EnemyEntry)option.Entry).VisualConfig;
            if(!names.TryGetValue(models[option.Id],out var name))
            {
                name=visual.Prefab ? visual.Prefab.name : visual.name;
                name=Regex.Replace(name??"","(?i)^(?:prefab|enemy|pf|visualconfig)[_ -]*","").Replace('_',' ');
                name=Regex.Replace(name,"(?<=[a-z])(?=[A-Z])"," ").Trim();
            }
            option.Name=Name(option.Name,Name(name,"Enemy "+option.Id));
            option.Search=$"{option.Name} {name} {visual.name} {option.Id}";
        }
    }

    private void RecordAppearance(int id,Option stage)
    {
        if(!appearances.TryGetValue(id,out var rows)) appearances[id]=rows=new();
        rows.Add(stage);
    }

    private (int Score,Option Stage) Closest(int id,Option target)
    {
        if(!appearances.TryGetValue(id,out var stages)) return (int.MaxValue,null);
        return stages.Select(s=>(Score:s.Id==target.Id ? -1 :
            EnemyPlan.Match(target.Group,target.Floor,target.Tier,s.Group,s.Floor,s.Tier),Stage:s))
            .MinBy(x=>x.Score);
    }

    // Only one picker tile per named model. The underlying enemy sheet
    // contains many stat variants of each monster for different formations.
    internal IEnumerable<Option> EnemyOptions(Option target)=>
        Enemies.Values.GroupBy(o=>(models[o.Id],o.Name))
            .Select(g=>g.OrderBy(o=>Closest(o.Id,target).Score).ThenBy(o=>o.Id).First());

    internal EnemyPlan NewEnemy(Option choice,Option target,Func<TargetStatType,double> endlessMedian)
    {
        var stage=(StageEntry)target.Entry;
        var plan=new EnemyPlan { Id=choice.Id,Direction=(int)stage.EnemyPlacements[0].Direction };
        var (score,native)=Closest(choice.Id,target);
        // An exact floor row already includes difficulty. Endless uses the
        // game's per-cycle scaling on top of its own rows.
        if(score<=0) return plan;
        var entry=(EnemyEntry)choice.Entry;
        // For monsters absent on this floor, transfer the relative strength
        // from their home formation to this one. Use the original roster as
        // the reference so repeated additions and manual edits never compound.
        double Median(Option fight,Func<EnemyEntry,int> stat)
        {
            if(fight==null) return stat(entry);
            var values=((StageEntry)fight.Entry).EnemyPlacements
                .Select(s=>Enemies.GetValueOrDefault(s.EnemyRef.Id.SequentialId))
                .Where(o=>o!=null).Select(o=>stat((EnemyEntry)o.Entry)).Where(x=>x>0).OrderBy(x=>x).ToArray();
            return values.Length==0?0:((double)values[(values.Length-1)/2]+values[values.Length/2])/2;
        }
        void Match(TargetStatType type,Func<EnemyEntry,int> stat)
        {
            double goal=target.Group==3?endlessMedian(type):Median(target,stat);
            int adjustment=EnemyPlan.ScaleBonus(stat(entry),Median(native,stat),goal);
            if(adjustment!=0) plan.Scaling[(int)type]=adjustment;
        }
        Match(TargetStatType.MaxHealth,e=>e.MaxHealth);
        Match(TargetStatType.BaseAttackDamage,e=>e.BaseAttackDamage);
        Match(TargetStatType.Attack,e=>e.Attack);
        Match(TargetStatType.Magic,e=>e.Magic);
        return plan;
    }
}
