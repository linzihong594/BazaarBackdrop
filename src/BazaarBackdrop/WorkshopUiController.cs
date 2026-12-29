using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using BazaarBackdrop.Core;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using static BazaarBackdrop.WorkshopArt;

namespace BazaarBackdrop;

internal sealed class WorkshopUiController : MonoBehaviour
{
    private static readonly Color Ink = new(.065f, .08f, .12f, .96f);
    private static readonly Color Slate = new(.16f, .19f, .25f);
    private static readonly Color Bronze = new(.52f, .32f, .14f);
    private readonly WorkshopDockAnchor _dock = new();
    private readonly AssetLifetime _textures = new();
    private readonly LinkedList<Card> _recent = new();
    private readonly List<Card> _cards = new();
    private readonly List<(Image Face, Func<bool> Active)> _choices = new();
    private Plugin _plugin = null!;
    private BackdropConfig Config => _plugin.Settings;
    private Transform _menu = null!;
    private RectTransform _canvas = null!, _panel = null!, _content = null!;
    private GameObject _fallback = null!;
    private GameObject? _modal;
    private Font _font = null!;
    private Text _percent = null!, _hint = null!;
    private CancellationTokenSource? _session;
    private Image _updateButton = null!;
    private Text _updateTitle = null!, _updateStatus = null!;
    private UpdateState _updateState;
    private UpdateCheckResult? _available;
    private string _updateMessage = "";
    private float _nextDock;
    private bool _reading, _legacy = true;

    private sealed class Card(BackdropItem item, Image frame, RawImage? preview)
    {
        internal readonly BackdropItem Item = item;
        internal readonly Image Frame = frame;
        internal readonly RawImage? Preview = preview;
        internal bool Failed;
    }

    internal void Init(Plugin plugin)
    {
        enabled = false;
        _plugin = plugin;
        _canvas = Rect(transform, "BazaarBackdrop_UI");
        var canvas = _canvas.gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 25;
        var scaler = _canvas.gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1600, 900);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        _canvas.gameObject.AddComponent<GraphicRaycaster>();
        var button = Box(_canvas, "背景工坊", 52, 52, 0, 0, Ink);
        var rect = button.rectTransform;
        rect.anchorMin = rect.anchorMax = Vector2.one;
        rect.anchoredPosition = new Vector2(-73f, -244f);
        Icon(rect);
        Click(button, Toggle);
        _fallback = button.gameObject;
        _canvas.gameObject.SetActive(false);
    }

    internal void Enter(Transform menu)
    {
        Leave();
        _menu = menu;
        enabled = true;
        _nextDock = 0;
        _canvas.gameObject.SetActive(true);
    }

    internal void Leave()
    {
        enabled = false;
        Close();
        _dock.Reset();
        _canvas.gameObject.SetActive(false);
    }

    private void Update()
    {
        if (Time.unscaledTime >= _nextDock)
        {
            _nextDock = Time.unscaledTime + .25f;
            _fallback.SetActive(!_dock.Place(_menu, Toggle));
        }
        if (_modal == null) return;
        if (_legacy)
        {
            try { if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; } }
            catch (Exception) { _legacy = false; }
        }
        if (!_reading && _cards.Count > 0) LoadVisible();
    }

    private static Image Box(Transform parent, string name, float w, float h, float x, float y, Color color)
    {
        var image = Rect(parent, name, w, h, x, y).gameObject.AddComponent<Image>();
        image.color = color;
        return image;
    }

    private static void Click(Image face, UnityAction action)
    {
        var button = face.gameObject.AddComponent<Button>();
        button.targetGraphic = face;
        button.onClick.AddListener(action);
    }

    private Text Label(Transform parent, string label, float x, float y, float w, int size,
        bool left = false, bool gold = false)
    {
        var text = Rect(parent, "Label", w, size + 14, x, y).gameObject.AddComponent<Text>();
        text.font = _font;
        text.fontSize = size;
        text.supportRichText = false;
        text.alignment = left ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
        text.text = label;
        text.color = gold ? Gold : new Color(.94f, .93f, .89f);
        text.raycastTarget = false;
        return text;
    }

    private Image ActionButton(Transform parent, string title, float x, float y, float width,
        UnityAction action, bool accent = false)
    {
        var face = Box(parent, title, width, 42, x, y, accent ? Bronze : Slate);
        Click(face, action);
        Label(face.transform, title, 0, 0, width, 18);
        return face;
    }

    private void Toggle()
    {
        if (_modal != null) Close();
        else if (enabled) Open();
    }

    private void Open()
    {
        Close();
        try
        {
            if (_font == null)
                _font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "SimHei", "SimSun", "Arial" }, 20);
            _session = new();
            var scrim = Box(_canvas, "Scrim", 0, 0, 0, 0, new Color(0, 0, 0, .27f));
            _modal = scrim.gameObject;
            scrim.rectTransform.anchorMin = Vector2.zero;
            scrim.rectTransform.anchorMax = Vector2.one;
            _panel = Box(scrim.transform, "背景工坊", 1080, 756, 0, 0, Ink).rectTransform;
            Box(_panel, "Rule", 1020, 2, 0, 284, Bronze);
            Label(_panel, $"背景工坊 · v{Plugin.PluginVersion}", -356, 342, 300, 28, true, true);
            _updateButton = Box(_panel, "检查更新", 174, 42, -90, 342, Slate);
            Click(_updateButton, UpdateClicked);
            _updateTitle = Label(_updateButton.transform, "", 0, 0, 170, 18);
            ActionButton(_panel, "打开文件夹", 82, 342, 142, Folder, true);
            ActionButton(_panel, "刷新", 211, 342, 88, Open);
            ActionButton(_panel, "恢复原版", 333, 342, 128, () => Change(c => c.SelectedFile = ""));
            ActionButton(_panel, "关闭", 459, 342, 96, Close);
            var path = _plugin.Folder;
            Label(_panel, path.Length > 64 ? "…" + path.Substring(path.Length - 63) : path,
                -201, 303, 610, 15, true);
            _updateStatus = Label(_panel, "", 315, 303, 384, 15, false, true);
            _updateStatus.alignment = TextAnchor.MiddleRight;
            ShowUpdate();
            BuildGrid();
            Controls();
            Highlight();
        }
        catch (Exception e) { Close(); Plugin.Warn(e.ToString()); }
    }

    private void ShowUpdate()
    {
        if (_modal == null) return;
        _updateButton.color = _updateState == UpdateState.Available ? Bronze : Slate;
        _updateTitle.text = _updateState switch
        {
            UpdateState.Checking => "检查中…",
            UpdateState.Downloading => "下载中…",
            UpdateState.Available => $"更新 v{_available!.Manifest!.Version}",
            UpdateState.Ready => "更新已就绪",
            _ => "检查更新"
        };
        _updateStatus.text = _updateMessage;
    }

    private async void UpdateClicked()
    {
        if (_session == null || _updateState is UpdateState.Checking or UpdateState.Downloading or UpdateState.Ready)
            return;
        var token = _session.Token;
        var download = _updateState == UpdateState.Available;
        _updateState = download ? UpdateState.Downloading : UpdateState.Checking;
        _updateMessage = download ? "正在下载并校验…" : "正在检查更新…";
        ShowUpdate();
        try
        {
            if (download)
            {
                var result = await PluginUpdater.DownloadAndScheduleAsync(_available!.Manifest!,
                    _available.DownloadUri!, _plugin.PluginDllPath, token);
                // Preserve a successful launch even if Close ran before this continuation.
                if (!result.Scheduled)
                {
                    token.ThrowIfCancellationRequested();
                    Plugin.Warn(result.Message);
                }
                _updateState = result.Scheduled ? UpdateState.Ready : UpdateState.Error;
                _updateMessage = result.Scheduled || result.Message == PluginUpdater.WindowsOnly
                    ? result.Message : "更新失败 · 点击重新检查";
            }
            else
            {
                var check = await PluginUpdater.CheckAsync(Config.UpdateFeedUrl, Plugin.PluginVersion, token);
                token.ThrowIfCancellationRequested();
                if (check.ErrorMessage != null) throw new InvalidDataException(check.ErrorMessage);
                _available = check.Available ? check : null;
                _updateState = check.Available ? UpdateState.Available : UpdateState.UpToDate;
                _updateMessage = check.Available ? $"发现 v{check.Manifest!.Version} · 点击更新" : "已是最新版本";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _updateState = UpdateState.Idle;
            _updateMessage = "";
        }
        catch (Exception e)
        {
            Plugin.Warn(e.Message);
            _updateState = UpdateState.Error;
            _updateMessage = "更新失败 · 点击重新检查";
        }
        ShowUpdate();
    }

    private void Folder()
    {
        try
        {
            Directory.CreateDirectory(_plugin.Folder);
            Process.Start(new ProcessStartInfo(_plugin.Folder) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) { Plugin.Warn(e.Message); }
    }

    private void BuildGrid()
    {
        var items = BackdropLibrary.Scan(_plugin.Folder);
        if (items.Count == 0)
        {
            Label(_panel, "把 PNG、JPG、WebP 图片或 H.264 MP4 视频放入文件夹，然后点击「刷新」。",
                0, 73, 1000, 22);
            ActionButton(_panel, "打开文件夹", 0, 6, 200, Folder, true);
            return;
        }
        var viewport = Box(_panel, "Gallery", 1020, 492, 0, 22, Color.clear).rectTransform;
        viewport.gameObject.AddComponent<RectMask2D>();
        var scroll = viewport.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 42;
        scroll.viewport = viewport;
        _content = Rect(viewport, "Cards", 1020, ((items.Count + 2) / 3) * 214 - 12);
        _content.anchorMin = _content.anchorMax = _content.pivot = new Vector2(.5f, 1);
        scroll.content = _content;
        var grid = _content.gameObject.AddComponent<GridLayoutGroup>();
        grid.cellSize = new Vector2(332, 202);
        grid.spacing = new Vector2(12, 12);
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = 3;
        foreach (var item in items)
        {
            var frame = Box(_content, item.FileName, 332, 202, 0, 0, Slate);
            Click(frame, () => Change(c => c.SelectedFile = item.FileName));
            var body = Box(frame.transform, "Card", 326, 196, 0, 0, new Color(.1f, .125f, .18f));
            var area = Box(body.transform, "Media", 326, 152, 0, 22, new Color(.045f, .055f, .09f));
            RawImage? preview = null;
            if (item.Kind == BackdropMediaKind.Video)
            {
                Icon(area.transform, true);
                var badge = Box(area.transform, "Badge", 58, 26, -122, 52, Bronze);
                Label(badge.transform, "MP4", 0, 0, 56, 15);
            }
            else
            {
                preview = Rect(area.transform, "Preview", 326, 152).gameObject.AddComponent<RawImage>();
                preview.raycastTarget = false;
                preview.enabled = false;
            }
            Label(body.transform, item.FileName, -33, -76, 234, 16, true);
            Label(body.transform, Path.GetExtension(item.FileName).Substring(1).ToUpperInvariant(),
                121, -76, 70, 14, false, true);
            _cards.Add(new(item, frame, preview));
        }
    }

    // Only queue visible rows. A closed or refreshed session can never publish a texture.
    private async void LoadVisible()
    {
        int first = Math.Max(0, (int)(_content.anchoredPosition.y / 214)) * 3;
        Card? next = null;
        for (int i = first; i < Math.Min(first + 12, _cards.Count); i++)
        {
            var card = _cards[i];
            if (card.Preview == null || card.Failed) continue;
            if (card.Preview.texture == null) next ??= card;
            else
            {
                _recent.Remove(card);
                _recent.AddFirst(card);
            }
        }
        if (next == null) return;
        _reading = true;
        var token = _session!.Token;
        try
        {
            var item = next.Item;
            string path = BackdropLibrary.ResolveSafeFile(_plugin.Folder, item.FileName)
                ?? throw new FileNotFoundException(item.FileName);
            var bytes = await MediaDecoder.ReadBytesAsync(path, token);
            if (token.IsCancellationRequested) return;
            if (_recent.Count >= 24)
            {
                var old = _recent.Last!.Value.Preview!;
                _recent.RemoveLast();
                _textures.Release(old.texture);
                old.texture = null;
                old.enabled = false;
            }
            var tex = MediaDecoder.CreateThumbnailTexture(bytes, item.Kind == BackdropMediaKind.WebP,
                480, 270, item.FileName, _textures);
            if (tex == null) { next.Failed = true; return; }
            var preview = next.Preview!;
            preview.texture = tex;
            var uv = BackdropMath.ComputeStaticUv(326, 152, tex.width, tex.height,
                BackdropFitMode.Cover, StaticMotionMode.None, 0);
            preview.uvRect = new Rect(uv.X, uv.Y, uv.Width, uv.Height);
            preview.enabled = true;
            _recent.AddFirst(next);
        }
        catch (Exception e)
        {
            if (!token.IsCancellationRequested) { next.Failed = true; Plugin.Warn(e.Message); }
        }
        finally { if (!token.IsCancellationRequested) _reading = false; }
    }

    private void Controls()
    {
        Box(_panel, "Rule", 1020, 2, 0, -240, Bronze);
        void Choice(string name, int x, int w, Func<bool> active, Action<BackdropConfig> change)
        {
            var face = ActionButton(_panel, name, x, -321, w, () => Change(change));
            _choices.Add((face, active));
        }
        Label(_panel, "填充模式", -435, -271, 144, 17, true, true);
        Choice("铺满裁剪", -444, 126, () => Config.FitMode == BackdropFitMode.Cover, c => c.FitMode = BackdropFitMode.Cover);
        Choice("完整适应", -308, 126, () => Config.FitMode == BackdropFitMode.Contain, c => c.FitMode = BackdropFitMode.Contain);
        Label(_panel, "静态微效", -118, -271, 144, 17, true, true);
        _hint = Label(_panel, "", 16, -271, 207, 14, true);
        Choice("静止", -145, 90, () => Config.StaticMotion == StaticMotionMode.None, c => c.StaticMotion = StaticMotionMode.None);
        Choice("呼吸", -45, 90, () => Config.StaticMotion == StaticMotionMode.Breathing, c => c.StaticMotion = StaticMotionMode.Breathing);
        Choice("视差", 55, 90, () => Config.StaticMotion == StaticMotionMode.Parallax, c => c.StaticMotion = StaticMotionMode.Parallax);
        Label(_panel, "画面压暗", 240, -271, 144, 17, true, true);
        _percent = Label(_panel, "", 478, -271, 74, 18);
        var track = Box(_panel, "Opacity", 332, 42, 337, -321, Color.clear);
        var rail = Box(track.transform, "Rail", 332, 5, 0, 0, Slate);
        var fill = Box(rail.transform, "Fill", 0, 0, 0, 0, Bronze);
        var handles = Rect(track.transform, "Handle area", 332, 26);
        var knob = Box(handles, "Knob", 16, 0, 0, 0, Gold);
        var slider = track.gameObject.AddComponent<Slider>();
        slider.fillRect = fill.rectTransform;
        slider.handleRect = knob.rectTransform;
        slider.targetGraphic = knob;
        slider.maxValue = 75;
        slider.wholeNumbers = true;
        slider.value = Config.DimOpacity * 100;
        slider.onValueChanged.AddListener(v => Change(c => c.DimOpacity = v / 100));
    }

    private void Change(Action<BackdropConfig> change)
    {
        var copy = Config.Clone();
        change(copy);
        _plugin.SaveConfig(copy);
        Highlight();
    }

    private void Highlight()
    {
        foreach (var card in _cards) card.Frame.color = card.Item.FileName == Config.SelectedFile ? Gold : Slate;
        foreach (var choice in _choices) choice.Face.color = choice.Active() ? Bronze : Slate;
        _percent.text = Mathf.RoundToInt(Config.DimOpacity * 100) + "%";
        _hint.text = Config.SelectedFile.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
            ? "视频不使用微效" : Config.FitMode == BackdropFitMode.Contain ? "铺满裁剪时生效" : "";
    }

    private void Close()
    {
        _session?.Cancel();
        _session?.Dispose();
        _session = null;
        _reading = false;
        if (_modal != null) { _modal.SetActive(false); Destroy(_modal); }
        _modal = null;
        _recent.Clear();
        _cards.Clear();
        _choices.Clear();
        _textures.ReleaseAll();
        if (_font != null) Destroy(_font);
        _font = null!;
    }

    private void OnDestroy()
    {
        Close();
        _dock.Reset();
    }
}
