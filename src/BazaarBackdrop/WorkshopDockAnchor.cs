using System;
using System.Reflection;
using BepInEx.Bootstrap;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace BazaarBackdrop;

internal static class BppWorkshopDockPatch
{
    private const string Prefix = "BazaarPlusPlus.Game.Settings.";
    internal static Button? Book;
    internal static object? Controller, Placement, Sprite;
    internal static MethodInfo? Clone, CanvasSync, ButtonSync;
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
        Placement = Method(placement.Name, "ForButton", typeof(string), id).Invoke(null,
            new[] { "BazaarBackdrop_Workshop_MainMenu", Enum.Parse(id, "MainMenu") });
        Sprite = Enum.Parse(sprite, "CollectionPanel");
        Clone = Method("BppNativeSettingsButtonClone", "FindOrCreate", button, placement, sprite);
        CanvasSync = Method("BppPanelDockButtonsController", "SyncDockCanvas", rect);
        ButtonSync = Method("BppPanelDockButtonsController", "SyncDockButtonPlacement");
        var layout = Method("BppDockButtonScreenLayout", "TryResolveAndApplyCollection",
            typeof(Button[]), button, rect, typeof(float), typeof(string).MakeByRefType(), rect, typeof(bool));
        if (!CanvasSync.IsStatic)
            harmony.Patch(CanvasSync, postfix: new HarmonyMethod(typeof(BppWorkshopDockPatch), nameof(Observe)));
        harmony.Patch(layout, postfix: new HarmonyMethod(typeof(BppWorkshopDockPatch), nameof(Postfix)));
        Ready = true;
    }

    private static void Observe(object __instance) => Controller = __instance;

    private static void Postfix(Button[] __0, Button __1, bool __result)
    {
        const string key = "BPP_DockButton_CollectionPanel_MainMenu";
        var book = __1 != null && __1.name == key ? __1 :
            __0 == null ? null : Array.Find(__0, button => button != null && button.name == key);
        if (book != null) Book = __result ? book : null;
    }
}

internal sealed class WorkshopDockAnchor
{
    private Button? _clone;
    private bool _failed;

    internal bool Place(Transform menu, UnityAction open)
    {
        var book = BppWorkshopDockPatch.Book;
        if (_failed || !BppWorkshopDockPatch.Ready || book == null || !book.isActiveAndEnabled)
        {
            Hide();
            return false;
        }
        try
        {
            if (_clone == null)
            {
                var gear = menu.Find("MainCanvas/Right/Resources_Tabs_P/BtnContainer_Settings/Btn_Settings")
                    ?.GetComponent<Button>();
                if (gear == null) return false;
                var controller = BppWorkshopDockPatch.Controller;
                var sync = BppWorkshopDockPatch.CanvasSync!;
                if (!sync.IsStatic && controller == null) return false;
                var result = BppWorkshopDockPatch.Clone!.Invoke(null, new object?[]
                    { gear, BppWorkshopDockPatch.Placement, BppWorkshopDockPatch.Sprite });
                if (result is not Button clone || clone == gear || clone == book) return false;
                _clone = clone;
                clone.onClick = new Button.ButtonClickedEvent();
                clone.onClick.AddListener(open);
                foreach (var icon in clone.GetComponentsInChildren<Image>(true))
                    if (icon.name == "BPP_DockButtonIcon") icon.enabled = false;
                WorkshopArt.Icon(clone.transform);
                if (sync.Invoke(controller, new object[] { (RectTransform)clone.transform }) is false ||
                    BppWorkshopDockPatch.ButtonSync!.Invoke(controller, null) is false)
                    throw new InvalidOperationException("BPP 布局不可用");
            }
            // Follow the book in its own canvas, including resolution and UI scale changes.
            var reference = (RectTransform)book.transform;
            var rect = (RectTransform)_clone.transform;
            if (reference.rect.height <= 0 || reference.rect.width <= 0 || !book.isActiveAndEnabled)
            {
                Hide();
                return false;
            }
            if (rect.parent != reference.parent) rect.SetParent(reference.parent, false);
            rect.anchorMin = reference.anchorMin;
            rect.anchorMax = reference.anchorMax;
            rect.pivot = reference.pivot;
            rect.sizeDelta = reference.sizeDelta;
            rect.localScale = reference.localScale;
            rect.anchoredPosition = reference.anchoredPosition -
                Vector2.up * (reference.rect.height * reference.localScale.y + 8);
            _clone.interactable = true;
            _clone.gameObject.SetActive(true);
            return _clone.isActiveAndEnabled;
        }
        catch (Exception e)
        {
            _failed = true;
            Plugin.Warn($"BPP 工坊按钮定位失败: {e.GetBaseException().Message}");
            Hide();
            return false;
        }
    }

    private void Hide()
    {
        if (_clone != null) _clone.gameObject.SetActive(false);
    }

    internal void Reset()
    {
        Hide();
        if (_clone != null) UnityEngine.Object.Destroy(_clone.gameObject);
        _clone = null;
        _failed = false;
    }
}
