using System;
using System.Collections.Generic;

namespace Dillyrun.Playground;

// The balancing ID identifies a stat variant, not an individual. Two copies
// of the same monster keep separate coordinates and manual adjustments.
internal sealed class EnemyPlan
{
    public int Id {get;set;}
    public int X {get;set;}
    public int Y {get;set;}
    public int Direction {get;set;}
    public Dictionary<int,int> Scaling {get;set;}=new();
    public Dictionary<int,int> Bonuses {get;set;}=new();

    internal static bool InBounds(int x,int y,int width,int height)=>
        x>=0 && x<width && y>=height/2 && y<height;

    internal static bool Valid(List<EnemyPlan> units,int width,int height)
    {
        var used=new HashSet<(int,int)>();
        foreach(var unit in units)
            if(unit==null || unit.Id<=0 || !InBounds(unit.X,unit.Y,width,height) ||
               !used.Add((unit.X,unit.Y))) return false;
        return true;
    }

    // Work on a copy so cancelling or failing to save never moves a unit.
    internal static List<EnemyPlan> Drop(List<EnemyPlan> units,EnemyPlan piece,int x,int y,
        int width,int height,bool discard)
    {
        var next=new List<EnemyPlan>(units);
        int slot=next.IndexOf(piece);
        if(discard)
        {
            if(slot<0) return null;
            next.RemoveAt(slot);
            return next;
        }
        if(!InBounds(x,y,width,height) || next.Exists(e=>e.X==x && e.Y==y)) return null;
        var dropped=(EnemyPlan)piece.MemberwiseClone();
        dropped.X=x;
        dropped.Y=y;
        if(slot<0) next.Add(dropped);
        else next[slot]=dropped;
        return next;
    }

    // 0/1 are the two regular acts. Trial and Endless entries have their
    // own stat tables. Never substitute a boss trial for a normal variant
    // when the chosen type has an ordinary row.
    internal static int Match(int group,int floor,int tier,int otherGroup,int otherFloor,int otherTier)
    {
        if(group==3 && otherGroup==3) return 0;
        int pool=group==2 && otherGroup==2 ? 0 : otherGroup<2 ? (group<2?0:1) : 2;
        int level=group==3?12:floor;
        int difficulty=group==2 && otherGroup==2?tier:3;
        return pool*10000+Math.Abs(difficulty-otherTier)*100+Math.Abs(level-otherFloor);
    }

    internal static int ScaleBonus(int value,double from,double to)
    {
        if(value<=0 || from<=0 || to<=0) return 0;
        return (int)Math.Clamp(Math.Round(value*(to/from)),1,9999999)-value;
    }
}
