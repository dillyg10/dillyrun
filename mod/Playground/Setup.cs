using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dillyrun.Playground;

// Deliberately no engine objects or campaign save DTOs in this file.
internal sealed class UnitPlan
{
    internal MatchArchive.Hero Recorded;
    internal RecordedEffect[] EquippedEffects;
    public int Id {get;set;}
    public int B {get;set;}
    public int A {get;set;}
    public int S {get;set;}
    public int X {get;set;}=-1;
    public int Y {get;set;}=-1;
    public int Reserve {get;set;}=-1;
    public int[] Triggers {get;set;}=new int[4];
    public int[] Equipment {get;set;}=Array.Empty<int>();
    public int[] EquipmentTriggers {get;set;}=Array.Empty<int>();
    // Manual adjustments are independent of the item's or ability's bonuses.
    public Dictionary<int,int> StatBonuses {get;set;}=new();
    internal int Upgrade(int rank)=>rank switch { 2=>B,3=>A,4=>S,_=>throw new ArgumentOutOfRangeException(nameof(rank)) };

    internal void SetUpgrade(int rank,int value)
    {
        if(rank<2 || rank>4 || rank>Rank+1) throw new ArgumentOutOfRangeException(nameof(rank));
        if(value!=Upgrade(rank)) Triggers[rank-1]=0;
        if(rank==2) B=value;
        if(rank==3) A=value;
        if(rank==4) S=value;
        if(B==0) A=0;
        if(A==0) S=0;
        for(int i=Rank;i<Triggers.Length;i++) Triggers[i]=0;
    }

    [JsonIgnore] public int Rank=>B==0 ? 1 : A==0 ? 2 : S==0 ? 3 : 4;
}

internal sealed class Setup
{
    // Imported sessions live only in memory. They never replace setup.json.
    internal HistoryBattle History;
    internal readonly List<RecordedEffect> BagEffects=new();
    public int EndlessFloor {get;set;}=1;
    public int Stage {get;set;}=30000;
    public int Rule {get;set;}
    internal static int FirstChallenge(int actIndex)=>actIndex==0 ? 5000 : 5011;
    internal static bool SoloRule(int rule)=>rule is 5500 or 5501 or 5502 or 5509;

    // An imported trial can have a recorded objective different from the
    // default for its enemy tier. A fresh selection uses the tier instead.
    internal static int FightRule(int stage,int section,int tier,int selected)
    {
        if(section is 0 or 1)
        {
            int first=FirstChallenge(section);
            return selected>=first && selected<first+6 ? selected : 0;
        }
        int group=MatchArchive.TrialGroup(stage);
        if(section!=2 || group==0) return 0;
        if(selected>=group && selected<group+3) return selected;
        return tier is >=1 and <=3 ? group+tier-1 : 0;
    }
    [JsonIgnore] internal int EndlessIndex=>Math.Max(1,EndlessFloor)-1;
    public List<UnitPlan> Heroes {get;set;}=new();
    // null follows the original encounter. An empty list is a deliberately cleared board.
    public List<EnemyPlan> Enemies {get;set;}
    public List<int> Inventory {get;set;}=new();
    public List<int> InventoryTriggers {get;set;}=new();
    public List<int> Relics {get;set;}=new();
    public int Shards {get;set;}=-1;
    public int[] Counters {get;set;}=new int[4];

    internal IEnumerable<(int Id,RecordedEffect Recorded,bool Grant)> RelicsToRestore(IEnumerable<int> initial)
    {
        // Guildrun can grant difficulty relics before we load the layout.
        // Match each starting copy once, keeping the saved order and per-copy data.
        var unclaimed=new List<int>(initial);
        for(int i=0;i<Relics.Count;i++)
        {
            int id=Relics[i];
            var recorded=History!=null && i<History.Relics.Count ? History.Relics[i] : null;
            yield return (id,recorded,!unclaimed.Remove(id));
        }
    }

    internal Setup WithoutTeam(int shards)=>new()
    {
        Stage=Stage, Rule=Rule, EndlessFloor=EndlessFloor, Shards=shards, Enemies=Enemies
    };

    internal static (int Chunk,int Node) FloorPosition(int floor,int[] chunkSizes)
    {
        int index=Math.Max(0,floor-1);
        for(int i=0;i<chunkSizes.Length;i++)
        {
            if(index<chunkSizes[i]) return (i,index);
            index-=chunkSizes[i];
        }
        throw new InvalidDataException("Floor outside the current act");
    }

    internal static Setup Load(string path)
    {
        if(!File.Exists(path)) return new();
        var s=JsonSerializer.Deserialize<Setup>(File.ReadAllText(path));
        if(s?.Counters?.Length==3) s.Counters=new[]{s.Counters[0],s.Counters[1],s.Counters[2],0};
        if(s?.Counters?.Length!=4 || s.Heroes==null || s.Inventory==null || s.Relics==null ||
           s.Heroes.Exists(h=>h?.Equipment==null)) throw new InvalidDataException("Invalid sandbox layout");
        if(s.Enemies!=null)
            foreach(var enemy in s.Enemies)
                if(enemy!=null){ enemy.Bonuses??=new(); enemy.Scaling??=new(); }
        foreach(var unit in s.Heroes)
        {
            if(unit.Triggers?.Length!=4) unit.Triggers=new int[4];
            if(unit.EquipmentTriggers?.Length!=unit.Equipment.Length) unit.EquipmentTriggers=new int[unit.Equipment.Length];
            unit.StatBonuses??=new();
        }
        if(s.InventoryTriggers?.Count!=s.Inventory.Count) s.InventoryTriggers=new List<int>(new int[s.Inventory.Count]);
        return s;
    }

    internal void FitParty(int limit,int reserves)
    {
        var used=new HashSet<int>();
        int party=0;
        var overflow=new List<UnitPlan>();
        foreach(var hero in Heroes)
        {
            if(hero.Reserve>=0 && hero.Reserve<reserves && used.Add(hero.Reserve)) continue;
            if(hero.Reserve<0 && party<limit) { party++; continue; }
            overflow.Add(hero);
        }
        foreach(var hero in overflow)
        {
            int slot=0;
            while(slot<reserves && used.Contains(slot)) slot++;
            if(slot<reserves) { used.Add(slot); hero.Reserve=slot; }
            else if(party<limit) { hero.Reserve=-1; hero.X=hero.Y=-1; party++; }
            else throw new InvalidDataException("Too many heroes for this party and reserve.");
        }
    }

    internal void Save(string path)
    {
        if (path==null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(this));
        File.Move(path+".tmp",path,true);
    }
}
