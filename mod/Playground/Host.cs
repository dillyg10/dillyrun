using System;
using System.IO;
using HarmonyLib;
using Il2CppCysharp.Threading.Tasks;
using Il2CppEmber.Scopes.Application.GameFlow;
using Il2CppEmber.Scopes.Application.GamePlatform;
using Il2CppEmber.Scopes.Application.Mastery.Services;
using Il2CppEmber.Scopes.Application.Persistence.Data;
using Il2CppEmber.Scopes.Application.Persistence.Services;
using Il2CppEmber.Scopes.Application.Progression.Services;
using Il2CppEmber.Scopes.Application.Unlock.Services;
using Il2CppEmber.Scopes.GameRun.Persistence.Services;
using Il2CppEmber.Scopes.MainMenu.UI;
using Il2CppEmber.Scopes.SandboxBattle.UI;
using Il2CppEmber.System.Bootstrap;
using Il2Cppgg.leyline.core.Bootstrap;
using UnityEngine;
using UnityEngine.UI;

namespace Dillyrun.Playground;

internal static partial class Host
{
    private static Action<string> log, warn;
    private static Editor editor;
    private static ScopeService scopes;
    private static UniTask transition;
    private static bool entered, returning;
    private static Button menuButton;
    private static float nextMenuCheck;
    private static MainMenuUIController pendingMenu;
    private static MainMenuUIController currentMenu;

    internal static void Install(HarmonyLib.Harmony harmony, Action<string> info, Action<string> warning)
    {
        log = info;
        warn = warning;
        void Guard(Type type, string handler, params string[] names)
        {
            foreach (string name in names)
            {
                var target = AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(type.FullName, name);
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(Host), handler));
            }
        }

        // The editor, battle, and results share the game's run services. Install
        // every guard before exposing the launcher, and keep them through unload.
        Guard(typeof(GameRunPersistenceService), nameof(AllowPersistence),
            "Init", "SaveGameRunData", "StopSavingAndDeleteRun");
        Guard(typeof(PersistenceService), nameof(AllowPersistence), "SaveRun", "DeleteRunData");
        Guard(typeof(PersistenceReader), nameof(AllowCampaign), "get_HasGameRunMetadata");
        Guard(typeof(GameFlowService), nameof(AllowCampaign), "ReportCompletedRun");
        Guard(typeof(SteamPlatformService), nameof(AllowCampaign), "SubmitScore", "SubmitChallengeScore");
        Guard(typeof(UnlockService), nameof(AllowCampaign), "ProcessRunEnd");
        Guard(typeof(MasteryService), nameof(AllowCampaign), "UpdateSpecializationMastery", "UpdateHighestRankMastery");
        Guard(typeof(ProgressionService), nameof(AllowCampaign), "OnRunStarted", "OnBossDefeated",
            "IncrementChallengeWinstreak", "ResetChallengeWinstreak", "GiveBonusToken", "ConsumeBonusToken", "TryIncreaseBonusTokens");
        Guard(typeof(MainMenuUIController), nameof(AllowCampaign), "UpdateInput");
        Editor.Install(harmony);
        harmony.Patch(AccessTools.DeclaredMethod(typeof(SandboxBattleUIController), "OnStart"),
            postfix: new HarmonyMethod(typeof(Host), nameof(StageReady)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(MainMenuUIController), "OnStart"),
            prefix: new HarmonyMethod(typeof(Host), nameof(ReturnedToMenu)),
            postfix: new HarmonyMethod(typeof(Host), nameof(MenuReady)));
        log("Playground hooks installed.");
    }

    internal static bool Active => editor != null;
    private static bool AllowCampaign() => !Active;

    private static bool AllowPersistence(ref UniTask __result)
    {
        if (AllowCampaign()) return true;
        __result = UniTask.CompletedTask;
        return false;
    }

    internal static bool AtMainMenu => !Active && transition==null && currentMenu is not null && currentMenu &&
        currentMenu.isActiveAndEnabled && currentMenu._gameFlowService?._scopeService?.CurrentScope.ScopeIndex==
            ScopeIdentifiers.MainMenu.ScopeIndex;

    // Check before creating the editor. Its isolation hooks hide campaign
    // metadata from the sandbox as soon as it becomes active.
    internal static bool CanOpen => AtMainMenu && currentMenu._persistenceReader?.HasGameRunMetadata==false;

    internal static bool Play(Setup battle) => battle?.History!=null && Open(currentMenu,battle);

    private static bool Open(MainMenuUIController menu,Setup battle=null)
    {
        if (!CanOpen || menu!=currentMenu) return false;
        try
        {
            if (menuButton) menuButton.interactable = false;
            scopes = menu._gameFlowService._scopeService;
            // Keep layouts made with the standalone integrated editor.
            var path = Path.Combine(Application.persistentDataPath, "IntegratedSandbox", "setup.json");
            editor = new Editor(path, log, Switch,battle);
            Switch(ScopeIdentifiers.SandboxBattle, false);
            return true;
        }
        catch (Exception ex) { Failed(ex); return false; }
    }

    private static void Switch(ScopeIdentifier scope, bool reset) =>
        transition = scopes.SwitchToScopeAsync(scope, reset);

    private static void StageReady(SandboxBattleUIController __instance)
    {
        if (editor == null) return;
        entered = true;
        try { editor.Prepare(__instance); }
        catch (Exception ex) { Failed(ex); }
    }

    // Restore the campaign before the menu checks whether to show Continue.
    private static void ReturnedToMenu()
    {
        var old = editor;
        editor = null;
        scopes = null;
        nextMenuCheck=0;
        entered = returning = false;
        try { old?.Dispose(); }
        catch (Exception ex) { warn($"Playground cleanup failed: {ex}"); }
    }

    private static void MenuReady(MainMenuUIController __instance) => currentMenu=pendingMenu=__instance;

    internal static void Tick()
    {
        if (pendingMenu is not null)
        {
            var menu = pendingMenu;
            pendingMenu = null;
            try { if (menu) AddMenuButton(menu); }
            catch (Exception ex) { warn($"Could not add Playground to the main menu: {ex}"); }
        }
        try
        {
            if (transition != null)
            {
                var awaiter = transition.GetAwaiter();
                if (!awaiter.IsCompleted) return;
                transition = null;
                awaiter.GetResult();
            }
            // Abandon Run can change eligibility without rebuilding the menu.
            if (!Active && menuButton && Time.unscaledTime>=nextMenuCheck)
            {
                nextMenuCheck=Time.unscaledTime+.25f;
                menuButton.interactable=CanOpen;
            }
            if (!returning) editor?.Tick();
        }
        catch (Exception ex) { Failed(ex); }
    }

    private static void Failed(Exception ex)
    {
        transition = null;
        warn($"Playground transition failed: {ex}");
        if (!entered && currentMenu && currentMenu.gameObject.activeInHierarchy)
        {
            ReturnedToMenu();
        }
        else if (editor != null && !returning)
        {
            // Never resume campaign writes inside a partially loaded battle.
            returning = true;
            try { Switch(ScopeIdentifiers.MainMenu, true); }
            catch (Exception failure) { warn($"Could not return to the main menu: {failure}"); }
        }
    }

    internal static void Shutdown()
    {
        menuButton=null;
        currentMenu=null;
        pendingMenu = null;
        transition = null;
        ReturnedToMenu();
    }
}
