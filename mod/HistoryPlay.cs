using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Dillyrun.Playground;
using UnityEngine;

namespace Dillyrun;

public sealed partial class UtilityMod
{
    // Keep only managed archive data and view settings across scene unload.
    // The loaded prefix is enough to reopen deep in a filtered list instantly.
    private readonly record struct HistoryPosition(MatchArchive.Page Page,List<MatchArchive.Run> Runs,
        HistorySearch Search,HistorySearch.Match[] Matches,HistorySearch.Key[] Filters,string Query,bool Advanced,
        bool IncludePossible,bool IncludeFights,int FirstChip,int Expanded,float ScrollTop);

    private sealed partial class HistoryWindow
    {
        private bool fromRun,playBlocked;
        private Task<Setup> launch;
        private HistoryPosition launchPosition;
        private CancellationTokenSource launchCancel;

        internal void SetLaunchContext(bool inRun)
        {
            fromRun=inRun;
            bool blocked=inRun || !Host.CanOpen;
            if (playBlocked==blocked) return;
            playBlocked=blocked;
            foreach (var row in pool) row.UpdatePlay();
        }

        private HistoryPosition SavePosition() => new(page,runs,search,matches,filters.ToArray(),
            appliedQuery??searchBox.text??"",advancedOpen,includePossible,includeFights,firstChip,expanded,content.anchoredPosition.y);

        internal void RestorePosition(HistoryPosition position)
        {
            LoadArt();
            page=position.Page;
            // Catalog text can be reused, but sprites belong to the old scene.
            if (position.Search==null) StartSearchIndex();
            else
            {
                search=position.Search;
                QueueNames();
            }
            filters.Clear();
            filters.AddRange(position.Filters);
            firstChip=position.FirstChip;
            includePossible=position.IncludePossible;
            includeFights=position.IncludeFights;
            searchBox.text=pendingQuery=appliedQuery=position.Query;
            if (advancedOpen!=position.Advanced) ToggleAdvanced();
            else RefreshChips();
            ResetRows(position.Matches,position.Runs);
            Expand(position.Expanded);
            reveal=target;
            details.sizeDelta=new Vector2(Width,reveal);
            float height=runs.Count*Height+reveal+(runs.Count<VisibleTotal?60:0);
            content.sizeDelta=new Vector2(Width,Mathf.Max(ViewHeight,height));
            content.anchoredPosition=new Vector2(0,position.ScrollTop);
        }

        private (int Choice,bool Fallback) BattleChoice(MatchArchive.Hero hero)
        {
            if (selected.TryGetValue(hero,out var id)) return HistoryBattle.Pick(id,null);
            if (estimates.TryGetValue(hero,out id) && Specialization(hero).Icon) return HistoryBattle.Pick(id,null);
            // Preserve the exact order shown by the question-mark tooltip.
            if (!ambiguous.TryGetValue(hero,out var possible) || possible.Length==0)
                possible=OptionsFor(hero.Id);
            return HistoryBattle.Pick(0,possible);
        }

        private void PlayFight(MatchArchive.Run run,MatchArchive.Fight fight)
        {
            if (launch!=null || mod.history!=this || filterOverlay.gameObject.activeSelf || fromRun || !Host.CanOpen) return;
            try
            {
                scroll.StopMovement();
                launchPosition=SavePosition();
                var setup=HistoryBattle.Create(run,fight,BattleChoice);
                int selected=run.Fights.IndexOf(fight);
                bool needsRewind=!fight.RewindActive.HasValue && selected>0;
                if (!needsRewind && setup.History.ActBossEffect.HasValue &&
                    !HistoryBattle.NeedsPartyOrder(fight) && !setup.History.NeedsEnemyIds &&
                    (run.RecordingId!=null || fight.Fingerprint==0))
                {
                    launch=Task.FromResult(setup);
                    return;
                }
                var logs=Path.Combine(Application.dataPath,"Logs");
                launchCancel=new CancellationTokenSource();
                var token=launchCancel.Token;
                launch=Task.Run(()=>
                {
                    HistoryBattle.RecoverLegacy(setup,logs,run.Date,run.Elapsed,fight.Fingerprint,token,run,selected);
                    return setup;
                },token);
            }
            catch (Exception ex) { LaunchError(ex); }
        }

        internal void CancelLaunch()
        {
            launchCancel?.Cancel();
            launchCancel?.Dispose();
            launchCancel=null;
            launch=null;
            launchPosition=default;
            if (count && page!=null) UpdateCount();
        }

        private void LaunchError(Exception ex)
        {
            CancelLaunch();
            mod.LoggerInstance.Warning($"Could not open historical fight: {ex}");
            count.text="Couldn’t open this fight";
        }

        private bool UpdateLaunch()
        {
            if (launch==null) return false;
            count.text="Opening Playground…";
            if (!launch.IsCompleted) return true;
            try
            {
                var setup=launch.GetAwaiter().GetResult();
                var position=launchPosition;
                // The archive lookup may have finished after the menu changed.
                if (fromRun || !Host.Play(setup))
                {
                    CancelLaunch();
                    SetLaunchContext(fromRun);
                    return true;
                }
                mod.historyReturn=position;
                mod.CloseHistory();
                mod.DiscardParkedHistory();
            }
            catch (Exception ex) { LaunchError(ex); }
            return true;
        }
    }
}
