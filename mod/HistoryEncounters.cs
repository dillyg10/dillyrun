using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace Dillyrun;

internal sealed partial class MatchArchive
{
    // Guildrun Demo 0.5.14 represents both kinds of fight rules as one-fight
    // relics. They are separate from the player's inventory and its rewards.
    internal static bool IsChallenge(int id) => id is >=5000 and <=5005 or >=5011 and <=5016;
    internal static bool IsTrialRule(int id) => id is >=5500 and <=5511;
    // Temporary stat changes and start-of-combat effects only. Entries that
    // award items, currency or relics on expiry must never pay out in a replay.
    internal static bool IsCombatEventEffect(int id) =>
        id is >=5100 and <=5112 or 5115 or 5118 or 5120 or 5127 or 5128;
    internal static int TrialGroup(int stage) => (stage/100) switch
    {
        501 => 5500, 502 => 5503, 503 => 5506, 504 => 5509, _ => 0
    };
    internal static string TrialName(int group) => group switch
    {
        5500 => "Single Combat", 5503 => "Endurance", 5506 => "Demolition", 5509 => "Rematch", _ => "Trial"
    };
    internal static string ChallengeName(int rule) => rule switch
    {
        5000 or 5011 => "Rapid Growth", 5001 or 5012 => "Steady Growth",
        5002 or 5013 => "Pain", 5003 or 5014 => "Improvidence", 5004 or 5015 => "Decay",
        5005 or 5016 => "Immunity", _ => ""
    };

    internal static string EncounterHint(Fight fight)
    {
        int rule=fight.Encounter?.Rule??0;
        if (!fight.Trial)
        {
            if (fight.Encounter==null) return "";
            string name=ChallengeName(rule);
            string effect=fight.Encounter.Description??RuleText(rule);
            return "Challenge  •  "+(name.Length==0 ? "" : name+"  •  ")+effect;
        }
        int group=TrialGroup(fight.Stage);
        if (IsTrialRule(rule)) return "Trial  •  "+RuleText(rule);
        return group!=0 ? "Trial  •  "+TrialName(group) : "Trial  •  Objective unavailable";
    }

    internal static string RuleText(int id) => id switch
    {
        5000 => "Rush (9) gives enemies 150% increased stats.",
        5011 => "Rush (10) gives enemies 66% increased stats.",
        5001 => "After Stall (15), enemies have 40% increased stats.",
        5012 => "After Stall (15), enemies have 55% increased stats.",
        5002 => "Heroes take 2.5% of their Max HP as damage each second.",
        5013 => "Heroes take 7% of their Max HP as damage each second.",
        5003 => "Enemies heal 3% Max HP each second.",
        5014 => "Enemies heal 5% Max HP each second.",
        5004 => "Heroes have 20% decreased basic stats.",
        5015 => "Heroes have 15% decreased basic stats.",
        5005 or 5016 => "Enemies are immune to damage during Rush.",
        5500 or 5501 or 5502 => "Single Combat",
        5503 or 5504 or 5505 => $"Endurance · Survive {30+(id-5503)*10}s",
        5506 or 5507 or 5508 => "Demolition · Defeat the turtle in under 20s",
        5509 => "Rematch · Duel with 10% reduced basic stats",
        5510 => "Rematch · Defeat the boss in under 20s",
        5511 => "Rematch · 50% reduced basic stats",
        _ => ""
    };

    // Old battle JSON omits the limited relics. Store only the missing
    // metadata, never rebuild the frozen index or add new runs from logs.
    internal sealed class Encounter
    {
        public int Rule;
        public string Description;
    }
    private Dictionary<string,Encounter> oldEncounters;

    private static int PathRule(string text,int chunk)
    {
        int kind=text switch
        {
            _ when text.Contains("Rush") && text.Contains("immune") => 5,
            _ when text.Contains("Rush") && text.Contains("increased stats") => 0,
            _ when text.Contains("Stall") && text.Contains("increased stats") => 1,
            _ when text.Contains("Heroes take damage") => 2,
            _ when text.Contains("enemies heal") => 3,
            _ when text.Contains("decreased basic stats") => 4,
            _ => -1
        };
        return kind<0 || chunk is <0 or >1 ? 0 : (chunk==0 ? 5000 : 5011)+kind;
    }

    private static int TrialRule(int group,int reward,bool solo)
    {
        // The same trial stage can have multiple objectives. Never pick a
        // timed Rematch just because the first offer or reward was a relic.
        if (group==5509) return solo ? 5509 : 0;
        if (group==5500) return reward switch { 20=>5500, -1=>5501, -2=>5502, _=>0 };
        return reward is 10 or 20 or 30 ? group+reward/10-1 : 0;
    }

    private void LoadEncounterIndex(CancellationToken cancel)
    {
        if (oldEncounters!=null) return;
        string path=Path.Combine(directory,"encounters-v1.json");
        try
        {
            if (File.Exists(path) && JsonSerializer.Deserialize<Dictionary<string,Encounter>>(File.ReadAllBytes(path),Format) is {} saved)
            { oldEncounters=saved; return; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { Errors++; }
        var found=new Dictionary<string,Encounter>();
        if (Directory.Exists(logs))
        {
            bool complete=true;
            foreach (var file in Directory.EnumerateFiles(logs,"*-game*.log"))
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,65536,FileOptions.SequentialScan);
                    using var reader=new StreamReader(stream);
                    ReadEncounters(reader,found,cancel);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Errors++; complete=false; }
            }
            if (complete)
            {
                try
                {
                    File.WriteAllBytes(path+".tmp",JsonSerializer.SerializeToUtf8Bytes(found,Format));
                    File.Move(path+".tmp",path,true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Errors++; }
            }
        }
        oldEncounters=found;
    }

    internal static void ReadEncounters(TextReader reader,Dictionary<string,Encounter> found,CancellationToken cancel)
    {
        string challenge=null;
        bool trial=false;
        int stage=0,reward=0;
        const string marker="Selected crossroads path: [Challenge:]<bold>";
        while (reader.ReadLine() is string line)
        {
            cancel.ThrowIfCancellationRequested();
            if (line.Contains("[SetupSelectedCrossroadsPath:") || line.Contains("[OnRunStarted:") ||
                line.Contains("[DeleteRunData:") || line.Contains("[SetActiveEvent:"))
            {
                int at=line.IndexOf(marker,StringComparison.Ordinal);
                challenge=at<0 ? null : Regex.Replace(line[(at+marker.Length)..],@"<[^>]+>|[\[\]]","").Trim();
                trial=line.Contains("Set active event to: Trial:");
                stage=reward=0;
            }
            else if (trial && line.Contains("Scheduling "))
            {
                if (line.Contains("delayed relic")) reward=-1;
                else if (line.Contains("delayed item")) reward=-2;
                else if (Regex.Match(line,@"Scheduling (\d+) delayed shards") is { Success:true } shards)
                    int.TryParse(shards.Groups[1].Value,out reward);
            }
            else if (trial && line.Contains("[AddToVictoryRewardModification:") &&
                Regex.Match(line,@"Modified victory shard reward by (\d+)") is { Success:true } bonus)
                int.TryParse(bonus.Groups[1].Value,out reward);
            else if ((trial || challenge!=null) && line.Contains("Initializing board for stage Stage_"))
                int.TryParse(line.AsSpan(line.LastIndexOf("Stage_",StringComparison.Ordinal)+6).Trim(),out stage);
            else if ((trial || challenge!=null) && line.Contains("Starting battle with config:"))
            {
                try
                {
                    int start=line.IndexOf('{');
                    if (start<0 || stage==0) continue;
                    using var doc=JsonDocument.Parse(line.AsMemory(start));
                    var root=doc.RootElement;
                    var team=root.GetProperty("HeroDtos");
                    if (team.GetArrayLength()==0) continue;
                    var owner=team[0].GetProperty("EntityId").GetGuid();
                    if (owner==Guid.Empty) continue;
                    int seed=root.GetProperty("Seed").GetInt32();
                    int group=TrialGroup(stage);
                    if (trial!=(group!=0)) continue;
                    int rule=trial ? TrialRule(group,reward,team.GetArrayLength()==1) :
                        PathRule(challenge,root.GetProperty("CurrentChunkIndex").GetInt32());
                    if (rule==0 && trial) continue;
                    found.TryAdd($"{owner:N}/{seed}/{stage}",new Encounter { Rule=rule, Description=challenge });
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
                finally { challenge=null; trial=false; reward=stage=0; }
            }
        }
    }

    internal static void ApplyEncounters(Run run,Dictionary<string,Encounter> found)
    {
        foreach (var f in run.Fights)
        {
            if (f.Encounter!=null || !Guid.TryParse(f.Party.FirstOrDefault()?.Entity,out var id)) continue;
            if (found.TryGetValue($"{id:N}/{f.Seed}/{f.Stage}",out var info)) f.Encounter=info;
        }
    }
}
