using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Dillyrun.Playground;

internal static class TrackingText
{
    internal static readonly Regex Tracker=new(@"\[([^\[\]]+)\]<(global)?datatracking>",RegexOptions.IgnoreCase);

    internal static string Format(string text,string[] keys,int[] counters,
        Dictionary<string,long> totals,Func<int,string> trackingKey)
    {
        string Value(Match match)
        {
            long count=0;
            foreach(string name in match.Groups[1].Value.Split('+'))
            {
                string key=name.Trim();
                int index=Array.IndexOf(keys,key);
                if(index>=0) count+=counters[index];
                else if(!match.Groups[2].Success)
                {
                    // Unformatted fallback localization uses {0} for channel 1.
                    if(key.Length>=3 && key[0]=='{' && key[^1]=='}' && int.TryParse(key[1..^1],out int slot))
                        key=(slot+1).ToString();
                    if(int.TryParse(key,out int id) && id is >=1 and <=10) key=trackingKey(id);
                    count+=totals.GetValueOrDefault(key);
                }
            }
            return count.ToString("N0");
        }
        string resolved=Tracker.Replace(text??"",Value);
        for(int i=0;i<keys.Length;i++)
            resolved=resolved.Replace(keys[i],counters[i].ToString("N0"));
        return resolved;
    }
}
