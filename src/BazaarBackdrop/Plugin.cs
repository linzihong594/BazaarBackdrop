using System;
using System.IO;
using BazaarBackdrop.Core;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace BazaarBackdrop;

[BepInDependency("BazaarPlusPlus", BepInDependency.DependencyFlags.SoftDependency)]
[BepInPlugin("bazaar.backdrop.workshop", "背景工坊", Plugin.PluginVersion)]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginVersion = "0.1.3";
    internal static WorkshopUiController? WorkshopUi { get; private set; }
    internal string PluginDllPath => Info.Location;
    private static Plugin? _instance;
    private readonly Harmony _patches = new("bazaar.backdrop.workshop");
    private GameObject _host = null!;
    private LobbyBackdropController _background = null!;
    internal BackdropConfig Settings { get; private set; } = new();
    internal string Folder { get; private set; } = "";
    private static string ConfigFile => Path.Combine(Paths.ConfigPath, "BazaarBackdrop.json");
    internal static void Warn(string message) => _instance?.Logger.LogWarning(message);

    private void Awake()
    {
        _instance = this;
        Folder = Path.Combine(Path.GetDirectoryName(Info.Location)!, "Backgrounds");
        try { Directory.CreateDirectory(Folder); }
        catch (Exception e) { Warn(e.Message); }
        Settings = BackdropConfigStore.Load(ConfigFile, Warn);
        _host = new GameObject("BazaarBackdrop_Host");
        DontDestroyOnLoad(_host);
        _background = _host.AddComponent<LobbyBackdropController>();
        _background.Init(this);
        WorkshopUi = _host.AddComponent<WorkshopUiController>();
        WorkshopUi.Init(this);
        try { LobbyMenuEntryPatch.Install(_patches); }
        catch (Exception e) { Warn($"主菜单挂钩失败: {e.Message}"); }
        try { BppWorkshopDockPatch.Install(_patches); }
        catch (Exception e) { Warn($"使用独立工坊按钮: {e.Message}"); }
        _host.AddComponent<SceneLifecycleCoordinator>().Init(_background, WorkshopUi);
    }

    public void SaveConfig(BackdropConfig config)
    {
        Settings = config.Clone();
        Settings.Normalize();
        _background.Apply();
        try { BackdropConfigStore.Save(ConfigFile, Settings); }
        catch (Exception e) { Warn($"无法保存配置: {e.Message}"); }
    }

    private void OnDestroy()
    {
        WorkshopUi = null;
        UiSprites.Dispose();
        if (_host != null) Destroy(_host);
        _patches.UnpatchSelf();
        _instance = null;
    }
}
