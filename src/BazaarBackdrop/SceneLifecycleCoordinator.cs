using System;
using BazaarBackdrop.Core;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BazaarBackdrop;

internal static class LobbyMenuEntryPatch
{
    internal static Type? ViewType;
    internal static SceneLifecycleCoordinator? Coordinator;

    internal static void Install(Harmony harmony)
    {
        ViewType = AccessTools.TypeByName("TheBazaar.UI.MainMenu.MainMenuBaseView");
        if (ViewType == null) throw new TypeLoadException("MainMenuBaseView");
        foreach (string method in new[] { "OnEnable", "OnDisable" })
        {
            var original = AccessTools.DeclaredMethod(ViewType, method);
            if (original != null)
                harmony.Patch(original, postfix: new HarmonyMethod(typeof(LobbyMenuEntryPatch), method));
        }
    }

    private static void OnEnable(Component __instance) => Coordinator?.Show(__instance);
    private static void OnDisable(Component __instance) => Coordinator?.Hide(__instance);
}

internal sealed class SceneLifecycleCoordinator : MonoBehaviour
{
    private readonly LobbyState _state = new();
    private Component? _view;
    private LobbyBackdropController _background = null!;
    private WorkshopUiController _ui = null!;
    private PerfMonitor _perf = null!;

    internal void Init(LobbyBackdropController background, WorkshopUiController ui, PerfMonitor perf)
    {
        _background = background;
        _ui = ui;
        _perf = perf;
        LobbyMenuEntryPatch.Coordinator = this;
        SceneManager.activeSceneChanged += Changed;
        SceneManager.sceneLoaded += Loaded;
        SceneManager.sceneUnloaded += Unloaded;
        for (int i = 0; i < SceneManager.sceneCount; i++)
            if (Match(SceneManager.GetSceneAt(i))) Enter(SceneManager.GetSceneAt(i));
    }

    private static bool Named(Scene s, string token) =>
        s.IsValid() && s.name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
    private static bool Match(Scene s) => Named(s, "GameScene");
    private static bool Lobby(Scene s) => Named(s, "MainMenu") || Named(s, "HeroSelect");

    private void Changed(Scene oldScene, Scene current)
    {
        if (Match(current)) Enter(current);
        else if (Lobby(current)) _state.Returned();
    }

    private void Loaded(Scene scene, LoadSceneMode mode)
    {
        if (Match(scene)) Enter(scene);
        else if (Lobby(scene) && !Match(SceneManager.GetActiveScene())) _state.Returned();
    }

    private void Unloaded(Scene scene)
    {
        if (Match(scene)) _state.Returned(scene.handle);
        if (Lobby(scene) && (_view == null || _view.gameObject.scene == scene)) Clear();
    }

    private void Enter(Scene scene)
    {
        _state.EnterMatch(scene.handle);
        var preRelease = _perf.CaptureBackdrop();
        Clear();
        _perf.OnEnteredMatch(_background.LastReleaseElapsedMs, preRelease);
    }

    private void Clear()
    {
        _view = null;
        _background.OnEnteredMatch();
        _ui.Leave();
    }

    internal void Show(Component view)
    {
        if (_state.InMatch || view == null || _view == view || Match(SceneManager.GetActiveScene())) return;
        _view = view;
        _perf.OnEnteredLobby();
        _background.Bind(view.transform);
        _ui.Enter(view.transform);
    }

    internal void Hide(Component view)
    {
        if (_view == view) Clear();
    }

    private void Update()
    {
        if (!_state.Probe(Time.unscaledTime)) return;
        if (_view != null && _view.gameObject.activeInHierarchy &&
            !(_view is Behaviour b && !b.enabled)) return;
        if (_background.enabled || _ui.enabled) Clear();
        var type = LobbyMenuEntryPatch.ViewType;
        if (type != null && FindFirstObjectByType(type) is Component view &&
            !(view is Behaviour behaviour && !behaviour.enabled)) Show(view);
    }

    private void OnDestroy()
    {
        LobbyMenuEntryPatch.Coordinator = null;
        SceneManager.activeSceneChanged -= Changed;
        SceneManager.sceneLoaded -= Loaded;
        SceneManager.sceneUnloaded -= Unloaded;
    }
}
