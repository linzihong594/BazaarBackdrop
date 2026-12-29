using System;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using static BazaarBackdrop.BppWorkshopDockPatch;

namespace BazaarBackdrop;

internal static class BppWorkshopDockPatch
{
    private const string Prefix = "BazaarPlusPlus.Game.Settings.";
    internal static Type ControllerType = null!;
    internal static object MainMenu = null!, CollectionIcon = null!;
    internal static MethodInfo CreatePlacement = null!, Clone = null!, SyncCanvas = null!, SyncController = null!;
    internal static bool Ready;

    internal static void Install(Harmony harmony)
    {
        Ready = false;
        if (!Chainloader.PluginInfos.TryGetValue("BazaarPlusPlus", out var info)) return;
        var assembly = info.Instance.GetType().Assembly;
        Type Resolve(string name) => assembly.GetType(Prefix + name, true)!;
        MethodInfo Method(string type, string name, params Type[] args) =>
            AccessTools.Method(Resolve(type), name, args) ?? throw new MissingMethodException(type, name);

        var id = Resolve("SettingsNativeButtonId");
        var sprite = Resolve("BppDockButtonSpriteId");
        var placement = Resolve("BppSettingsDockPlacement");
        var button = typeof(Button);
        var rect = typeof(RectTransform);
        MainMenu = Enum.Parse(id, "MainMenu");
        CollectionIcon = Enum.Parse(sprite, "CollectionPanel");
        CreatePlacement = Method(placement.Name, "ForButton", typeof(string), id);
        Clone = Method("BppNativeSettingsButtonClone", "FindOrCreate", button, placement, sprite);
        ControllerType = Resolve("BppPanelDockButtonsController");
        SyncCanvas = Method(ControllerType.Name, "SyncDockCanvas", rect);
        SyncController = Method(ControllerType.Name, "SyncDockButtonPlacement");
        var layout = Method("BppDockButtonScreenLayout", "TryResolveAndApplyCollection",
            typeof(Button[]), button, rect, typeof(float), typeof(string).MakeByRefType(), rect, typeof(bool));
        harmony.Patch(layout, postfix: new HarmonyMethod(typeof(BppWorkshopDockPatch), nameof(Postfix)));
        Ready = true;
    }

    private static void Postfix(MethodBase __originalMethod, object __instance, bool __result,
        Button[] __0, Button __1, RectTransform __2, float __3) =>
        Plugin.WorkshopUi?.Dock.Sync(__originalMethod, __instance, __0, __1, __2, __3, __result);
}

internal sealed class WorkshopDockAnchor(GameObject fallback, UnityAction open)
{
    private Button? _entry, _gear;
    private bool _failed, _syncing;

    internal void Bind(Transform? lobby)
    {
        var gear = lobby?.Find("MainCanvas/Right/Resources_Tabs_P/BtnContainer_Settings/Btn_Settings")
            ?.GetComponent<Button>();
        if (gear != _gear || lobby == null)
        {
            RemoveEntry();
            _gear = gear;
            _failed = false;
        }
        fallback.SetActive(lobby != null && (!Ready || gear == null));
        if (lobby == null || !Ready || gear == null) return;
        try
        {
            var controller = gear.GetComponent(ControllerType);
            if (controller != null) SyncController.Invoke(controller, null);
        }
        catch (Exception e) { Fail(e); }
    }

    internal void Sync(MethodBase resolver, object layout, Button[] sceneButtons, Button gear,
        RectTransform book, float gap, bool bookPlaced)
    {
        if (_syncing || gear != _gear || book.name != "BPP_DockButton_CollectionPanel_MainMenu") return;
        if (!bookPlaced)
        {
            if (_entry != null) _entry.gameObject.SetActive(false);
            fallback.SetActive(false);
            return;
        }
        if (_failed)
        {
            fallback.SetActive(true);
            return;
        }
        _syncing = true;
        try
        {
            RectTransform? rect;
            if (_entry == null)
            {
                var placement = CreatePlacement.Invoke(null, new object[] { "BazaarBackdrop_Workshop_MainMenu", MainMenu });
                rect = (RectTransform?)Clone.Invoke(null, new object?[] { gear, placement, CollectionIcon });
                if (rect == null || rect == book || rect == gear.transform) return;
                _entry = rect.GetComponent<Button>();
                _entry.onClick = new Button.ButtonClickedEvent();
                _entry.onClick.AddListener(open);
                foreach (var icon in rect.GetComponentsInChildren<Image>(true))
                    if (icon.name == "BPP_DockButtonIcon") icon.enabled = false;
                WorkshopArt.Add(rect, border: false);
            }
            else rect = (RectTransform)_entry.transform;
            rect.sizeDelta = book.sizeDelta;
            SyncCanvas.Invoke(gear.GetComponent(ControllerType), new object[] { rect });
            bool placed = resolver.Invoke(layout, new object?[]
                { sceneButtons, gear, rect, gap, null, book, false }) is true;
            rect.gameObject.SetActive(placed);
            fallback.SetActive(!placed);
        }
        catch (Exception e) { Fail(e); }
        finally { _syncing = false; }
    }

    private void Fail(Exception e)
    {
        _failed = true;
        RemoveEntry();
        fallback.SetActive(true);
        Plugin.Warn($"BPP 工坊按钮定位失败: {e.GetBaseException().Message}");
    }

    private void RemoveEntry()
    {
        if (_entry == null) return;
        _entry.gameObject.SetActive(false);
        _entry.gameObject.name += "_Removed";
        UnityEngine.Object.Destroy(_entry.gameObject);
        _entry = null;
    }
}
