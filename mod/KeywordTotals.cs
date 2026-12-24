using System;
using System.Collections.Generic;

namespace Dillyrun;

// One source is a single ability, upgrade, equipped item or owned relic.
// Timers belong to that instance. Two copies of an item can fire together.
internal sealed class KeywordTotals
{
    private readonly HashSet<(bool ReserveOnly,long Duration)> timers=new();
    private int rush,stall,backupRush,backupStall;
    internal int Rush { get; private set; }
    internal int Stall { get; private set; }

    internal void AddRush(bool reserveOnly)
    {
        if (reserveOnly) backupRush++;
        else rush++;
    }

    internal void AddStall(bool reserveOnly,long duration)
    {
        // Several game effects can be attached to one scheduled activation.
        // Keep effects without a known time independent.
        if (duration>0 && !timers.Add((reserveOnly,duration))) return;
        if (reserveOnly) backupStall++;
        else stall++;
    }

    internal void FinishSource(bool reserve=false,bool backup=false,bool hasRush=false,bool hasStall=false)
    {
        // Explicit Backup Only effects replace the field portion in reserve.
        // A duration on an active ability is a fallback for a missing effect.
        Rush+=reserve ? (backupRush>0 ? backupRush : backup ? rush : 0) : Math.Max(rush,hasRush?1:0);
        Stall+=reserve ? (backupStall>0 ? backupStall : backup ? stall : 0) : Math.Max(stall,hasStall?1:0);
        rush=stall=backupRush=backupStall=0;
        timers.Clear();
    }
}
