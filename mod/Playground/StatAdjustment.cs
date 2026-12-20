using System;

namespace Dillyrun.Playground;

// Only the preview callback is used to search. It evaluates a fresh copy of
// CharacterStatsComponent, so no trial bonuses enter the hero's history.
internal static class StatAdjustment
{
    internal static int? Find(int target,int current,long bonusPercent,long totalPercent,Func<int,int> preview)
    {
        long difference=(long)target-current;
        if(difference==0) return 0;
        // Guildrun multiplies flat bonuses by both of these Q16 modifiers.
        // Bound the search from those real modifiers, never from the apparent
        // response to a write. Allow one display unit for integer rounding.
        const double one=65536;
        double scale=(1+bonusPercent/one)*(1+totalPercent/one);
        if(scale<=0) return null;
        int sign=Math.Sign(difference);
        int high=(int)Math.Min(int.MaxValue,Math.Ceiling((Math.Abs(difference)+1)/scale));
        int low=1;
        while(low<high)
        {
            int mid=low+(high-low)/2;
            int value=preview(sign*mid);
            if(sign>0 ? value<target : value>target) low=mid+1;
            else high=mid;
        }
        int delta=sign*low;
        return preview(delta)==target ? delta : null;
    }

    // Validate after effects have been rebuilt, including when abilities
    // change other stats. A failed or interrupted edit must never be saved.
    internal static bool Commit(int target,int delta,Action<int> add,Func<int> refreshAndRead)
    {
        if(delta==0) return true;
        bool accepted=false;
        add(delta);
        try { return accepted=refreshAndRead()==target; }
        finally
        {
            if(!accepted)
            {
                add(-delta);
                refreshAndRead();
            }
        }
    }
}
