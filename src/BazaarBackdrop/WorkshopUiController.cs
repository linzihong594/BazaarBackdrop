using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using BazaarBackdrop.Core;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using static BazaarBackdrop.WorkshopArt;

namespace BazaarBackdrop;

// BPP treats every active UI Button as an obstacle when placing its book.
internal sealed class PointerButton : MonoBehaviour, IPointerClickHandler, IPointerEnterHandler,
    IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
{
    internal Action? OnClick;
    internal Graphic? Target;
    internal Color NormalColor, HoverColor, PressedColor;
    internal bool EnableHover = true, Interactable = true;
    private bool _hovered, _pressed;

    internal void RefreshVisual()
    {
        if (Target == null) return;
        Target.color = !EnableHover || !Interactable ? NormalColor :
            _pressed ? PressedColor : _hovered ? HoverColor : NormalColor;
    }

    public void OnPointerEnter(PointerEventData e)
    {
        _hovered = EnableHover && Interactable;
        RefreshVisual();
    }

    public void OnPointerExit(PointerEventData e)
    {
        _hovered = false;
        RefreshVisual();
    }

    public void OnPointerDown(PointerEventData e)
    {
        if (e.button != PointerEventData.InputButton.Left) return;
        _pressed = EnableHover && Interactable;
        RefreshVisual();
    }

    public void OnPointerUp(PointerEventData e)
    {
        if (e.button != PointerEventData.InputButton.Left) return;
        _pressed = false;
        RefreshVisual();
    }

    public void OnPointerClick(PointerEventData e)
    {
        if (Interactable && e.button == PointerEventData.InputButton.Left) OnClick?.Invoke();
    }

    private void OnDisable()
    {
        _hovered = _pressed = false;
        RefreshVisual();
    }
}

internal sealed class WorkshopUiController : MonoBehaviour
{
    private static readonly Color Ink = new(.055f, .063f, .095f, .92f);
    private static readonly Color Slate = new(.13f, .16f, .22f, .88f);
    private static readonly Color Bronze = new(.62f, .40f, .17f, .92f);
    private static readonly Color Edge = new(1, .88f, .68f, .16f);
    private static readonly Color Glass = new(.03f, .04f, .07f, .80f);
    internal WorkshopDockAnchor Dock { get; private set; } = null!;
    private VideoThumbnailer _videoThumbs = null!;
    private readonly AssetLifetime _textures = new();
    private readonly LinkedList<Card> _recent = new();
    private readonly List<Card> _cards = new();
    private readonly List<(PointerButton Button, Func<bool> Active)> _choices = new();
    private Plugin _plugin = null!;
    private BackdropConfig Config => _plugin.Settings;
    private CanvasGroup _motion = null!;
    private RectTransform _canvas = null!, _panel = null!, _content = null!;
    private GameObject? _modal;
    private Font _font = null!;
    private Text _percent = null!, _hint = null!;
    private CancellationTokenSource? _session;
    private PointerButton _updateButton = null!;
    private Text _updateTitle = null!, _updateStatus = null!;
    private UpdateState _updateState;
    private UpdateCheckResult? _available;
    private string _updateMessage = "";
    private bool _reading, _legacy = true;

    private sealed class Card(BackdropItem item, RawImage preview, PointerButton button, GameObject badge,
        GameObject glow, GameObject? play)
    {
        internal readonly BackdropItem Item = item;
        internal readonly RawImage Preview = preview;
        internal readonly PointerButton Button = button;
        internal readonly GameObject Badge = badge, Glow = glow;
        internal readonly GameObject? Play = play;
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
        scaler.referenceResolution = new Vector2(1760, 990);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        _canvas.gameObject.AddComponent<GraphicRaycaster>();
        var button = Box(_canvas, "背景工坊", 52, 52, 0, 0, Ink, UiSprites.Circle);
        var rect = button.rectTransform;
        rect.anchorMin = rect.anchorMax = Vector2.one;
        rect.anchoredPosition = new Vector2(-73f, -244f);
        var ring = Box(rect, "Rim", 52, 52, 0, 0, new Color32(217,149,48,255), UiSprites.CircleRing);
        WorkshopArt.Add(button.transform, border: false);
        Click(button, Toggle, ring);
        Dock = new WorkshopDockAnchor(button.gameObject, Toggle);
        _videoThumbs = new VideoThumbnailer(transform, _textures);
        _canvas.gameObject.SetActive(false);
    }

    internal void Enter(Transform menu)
    {
        Leave();
        enabled = true;
        _canvas.gameObject.SetActive(true);
        Dock.Bind(menu);
    }

    internal void Leave()
    {
        enabled = false;
        Close();
        Dock.Bind(null);
        _canvas.gameObject.SetActive(false);
    }

    private void Update()
    {
        if (_modal == null) return;
        _videoThumbs.Tick();
        if (_legacy)
        {
            try { if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; } }
            catch (Exception) { _legacy = false; }
        }
        if (!_reading && _cards.Count > 0) LoadVisible();
    }

    private static Image Box(Transform parent, string name, float w, float h, float x, float y,
        Color color, Sprite? sprite = null)
    {
        var image = Rect(parent, name, w, h, x, y).gameObject.AddComponent<Image>();
        image.color = color;
        image.sprite = sprite ?? UiSprites.RoundedRect;
        if (image.sprite.border != Vector4.zero) image.type = Image.Type.Sliced;
        image.raycastTarget = false;
        return image;
    }

    private static PointerButton Click(Image face, Action action, Image? target = null)
    {
        face.raycastTarget = true;
        var button = face.gameObject.AddComponent<PointerButton>();
        button.Target = target ?? face;
        button.OnClick = action;
        Tint(button, button.Target.color);
        return button;
    }

    private static void Tint(PointerButton button, Color normal)
    {
        button.NormalColor = normal;
        button.HoverColor = Color.Lerp(normal, new Color(1, .82f, .52f), .18f);
        button.PressedColor = Color.Lerp(normal, Color.black, .22f);
        button.RefreshVisual();
    }

    private Text Label(Transform parent, string label, float x, float y, float w, int size,
        bool left = false, bool gold = false)
    {
        var text = Rect(parent, "Label", w, size + 14, x, y).gameObject.AddComponent<Text>();
        text.font = _font;
        text.fontSize = size;
        text.resizeTextForBestFit = true;
        text.resizeTextMinSize = 11;
        text.resizeTextMaxSize = size;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        text.supportRichText = false;
        text.alignment = left ? TextAnchor.MiddleLeft : TextAnchor.MiddleCenter;
        text.text = label;
        text.color = gold ? Gold : new Color(.94f, .93f, .89f);
        text.raycastTarget = false;
        return text;
    }

    private PointerButton ActionButton(Transform parent, string title, float x, float y, float width,
        Action action, bool accent = false)
    {
        var face = Box(parent, title, width, 36, x, y, accent ? Bronze : Slate);
        var button = Click(face, action);
        Box(face.transform, "Edge", width, 36, 0, 0, Edge,
            UiSprites.RoundedBorder);
        Label(face.transform, title, 0, 0, width - 8, 16);
        return button;
    }

    private Text Pill(Transform parent, string title, float x, float y, float width, Color color)
    {
        var face = Box(parent, "Badge", width, 26, x, y, color);
        return Label(face.transform, title, 0, 0, width - 8, 14, gold: true);
    }

    private void Rule(float y) =>
        Box(_panel, "Rule", 1092, 1.5f, 0, y, new Color(.87f, .73f, .47f, .22f), UiSprites.CenterGleam);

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
            var root = Rect(_canvas, "Workshop");
            _modal = root.gameObject;
            root.anchorMin = Vector2.zero;
            root.anchorMax = Vector2.one;
            // Siblings keep clicks on the panel from bubbling up to the dismiss button.
            var scrim = Box(root, "Scrim", 0, 0, 0, 0, new Color(0, 0, 0, .08f));
            scrim.rectTransform.anchorMin = Vector2.zero;
            scrim.rectTransform.anchorMax = Vector2.one;
            Click(scrim, Close).EnableHover = false;
            var dock = new Vector2(.5f, 0);
            var shadow = Box(root, "SoftShadow", 1184, 500, 0, 6,
                new Color(0, 0, 0, .58f), UiSprites.SoftShadow).rectTransform;
            shadow.anchorMin = shadow.anchorMax = shadow.pivot = dock;
            var panel = Box(root, "Panel", 1148, 464, 0, 24,
                new Color(.047f, .058f, .094f, .91f), UiSprites.PanelRect);
            panel.raycastTarget = true;
            _panel = panel.rectTransform;
            _panel.anchorMin = _panel.anchorMax = _panel.pivot = dock;
            panel.gameObject.AddComponent<Mask>().showMaskGraphic = true;
            var top = new Vector2(.5f, 1);
            var sheen = Box(_panel, "TopSheen", 1144, 56, 0, -2,
                new Color(1, .94f, .82f, .055f), UiSprites.TopSheen).rectTransform;
            sheen.anchorMin = sheen.anchorMax = sheen.pivot = top;
            Box(_panel, "PanelBorder", 1148, 464, 0, 0, new Color(.87f, .73f, .47f, .42f), UiSprites.PanelBorder);
            Box(_panel, "InnerHairline", 1144, 460, 0, 0, new Color(1, 1, 1, .05f), UiSprites.PanelBorder);
            var gleam = Box(_panel, "CenterGleam", 360, 2, 0, -1,
                new Color(.96f, .83f, .56f, .72f), UiSprites.CenterGleam).rectTransform;
            gleam.anchorMin = gleam.anchorMax = top;
            Header();
            ShowUpdate();
            BuildGrid();
            Controls();
            Highlight();
        }
        catch (Exception e) { Close(); Plugin.Warn(e.ToString()); }
    }

    private void Header()
    {
        const float y = 187;
        var title = Label(_panel, "背景工坊", -489, y, 106, 24, true);
        title.fontStyle = FontStyle.Bold;
        title.color = new Color32(238, 194, 114, 255);
        Pill(_panel, $"v{Plugin.PluginVersion}", -392, y, 74, Slate);
        _updateStatus = Pill(_panel, "", -187, y, 308, Glass);
        _updateButton = ActionButton(_panel, "检查更新", 48, y, 150, UpdateClicked);
        _updateTitle = _updateButton.GetComponentInChildren<Text>();
        ActionButton(_panel, "打开目录", 190, y, 110, Folder, true);
        ActionButton(_panel, "刷新", 294, y, 74, Open);
        ActionButton(_panel, "恢复原版", 398, y, 110, () => Change(c => c.SelectedFile = ""));
        ActionButton(_panel, "收起", 503.5f, y, 77, Close);
        Rule(151);
    }

    private void ShowUpdate()
    {
        if (_modal == null) return;
        Tint(_updateButton, _updateState == UpdateState.Available ? Bronze : Slate);
        _updateTitle.text = _updateState switch
        {
            UpdateState.Checking => "检查中…",
            UpdateState.Downloading => "下载中…",
            UpdateState.Available => $"更新 v{_available!.Manifest!.Version}",
            UpdateState.Ready => "更新已就绪",
            _ => "检查更新"
        };
        _updateStatus.text = _updateMessage;
        _updateStatus.transform.parent.gameObject.SetActive(_updateMessage.Length > 0);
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
                _updateMessage = check.Available ? "有新版本可用" : "已是最新版本";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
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

    private const int RowStep = 232;

    private void BuildGrid()
    {
        var items = BackdropLibrary.Scan(_plugin.Folder);
        if (items.Count == 0)
        {
            Label(_panel, "将 PNG、JPG、WebP 图片或 H.264 MP4 视频放入目录，然后点击「刷新」。",
                0, 30, 1000, 20);
            ActionButton(_panel, "打开目录", 0, -30, 160, Folder, true);
            return;
        }
        var gallery = Box(_panel, "Gallery", 1102, 244, 0, 5, Color.clear);
        gallery.raycastTarget = true;
        var viewport = gallery.rectTransform;
        viewport.gameObject.AddComponent<RectMask2D>();
        var scroll = viewport.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 42;
        scroll.viewport = viewport;
        _content = Rect(viewport, "Cards", 1084, 244 + (items.Count - 1) / 3 * RowStep);
        _content.anchorMin = _content.anchorMax = _content.pivot = new Vector2(.5f, 1);
        scroll.content = _content;
        var grid = _content.gameObject.AddComponent<GridLayoutGroup>();
        grid.padding = new RectOffset(0, 0, 13, 13);
        grid.cellSize = new Vector2(350, 218);
        grid.spacing = new Vector2(17, 14);
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = 3;
        if (items.Count > 3)
        {
            var track = Box(_panel, "Scroll", 6, 244, 554, 5, Slate);
            track.raycastTarget = true;
            var handle = Box(track.transform, "Handle", 0, 0, 0, 0, Gold);
            var bar = track.gameObject.AddComponent<Scrollbar>();
            bar.direction = Scrollbar.Direction.BottomToTop;
            bar.handleRect = handle.rectTransform;
            bar.targetGraphic = handle;
            scroll.verticalScrollbar = bar;
        }
        foreach (var item in items) AddCard(item);
    }

    private void AddCard(BackdropItem item)
    {
        var frame = Rect(_content, "Card", 350, 218);
        var glow = Box(frame, "Glow", 368, 236, 0, 0, new Color(.95f, .77f, .42f, .24f), UiSprites.SoftShadow);
        var body = Box(frame, "Media", 350, 218, 0, 0, Slate);
        body.gameObject.AddComponent<Mask>().showMaskGraphic = true;
        var preview = Rect(body.transform, "Preview", 350, 218).gameObject.AddComponent<RawImage>();
        preview.raycastTarget = false;
        preview.enabled = false;
        GameObject? play = null;
        if (item.Kind == BackdropMediaKind.Video)
        {
            play = Rect(body.transform, "Play", 32, 32).gameObject;
            var art = play.AddComponent<WorkshopArt>();
            art.raycastTarget = false;
            art.Play = true;
        }
        var format = Path.GetExtension(item.FileName).Substring(1).ToUpperInvariant();
        Pill(body.transform, format == "JPEG" ? "JPG" : format, 129, 83, 66, Glass);
        var badge = Pill(body.transform, "使用中", -125, 83, 74, new Color(.34f, .21f, .09f, .94f));
        Box(body.transform, "Gradient", 350, 58, 0, -80, Color.white, UiSprites.BottomGradient);
        Label(body.transform, BackdropLibrary.DisplayName(item.FileName, 24), 0, -82, 316, 18, true);
        var edge = Box(frame, "Edge", 350, 218, 0, 0, Color.white, UiSprites.RoundedBorder);
        var button = Click(body, () => Change(c => c.SelectedFile = item.FileName), edge);
        _cards.Add(new(item, preview, button, badge.transform.parent.gameObject, glow.gameObject, play));
    }

    // One pending decode at a time. Keep the current rows and a small look-ahead hot.
    private async void LoadVisible()
    {
        int first = Math.Max(0, (int)(_content.anchoredPosition.y / RowStep)) * 3;
        Card? next = null;
        for (int i = first; i < Math.Min(first + 12, _cards.Count); i++)
        {
            var card = _cards[i];
            if (card.Failed) continue;
            if (card.Preview.texture == null) next ??= card;
            else if (_recent.Remove(card)) _recent.AddFirst(card);
        }
        if (next == null) return;
        _reading = true;
        var token = _session!.Token;
        try
        {
            var item = next.Item;
            var path = BackdropLibrary.ResolveSafeFile(_plugin.Folder, item.FileName)
                ?? throw new FileNotFoundException(item.FileName);
            if (item.Kind == BackdropMediaKind.Video)
            {
                _videoThumbs.Capture(path, token, texture => Publish(next, texture, token));
                return;
            }
            var bytes = await MediaDecoder.ReadBytesAsync(path, token);
            if (token.IsCancellationRequested) return;
            Publish(next, MediaDecoder.CreateThumbnailTexture(bytes, item.Kind == BackdropMediaKind.WebP,
                480, 270, item.FileName, _textures), token);
        }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            Plugin.Warn(e.Message);
            Publish(next, null, token);
        }
    }

    private void Publish(Card card, Texture2D? texture, CancellationToken token)
    {
        if (token.IsCancellationRequested) { _textures.Release(texture); return; }
        _reading = false;
        if (texture == null)
        {
            card.Failed = true;
            card.Play?.SetActive(false);
            Label(card.Preview.transform.parent, "预览不可用", 0, 0, 180, 15);
            return;
        }
        if (_recent.Count >= 24)
        {
            var old = _recent.Last!.Value;
            _recent.RemoveLast();
            _textures.Release(old.Preview.texture);
            old.Preview.texture = null;
            old.Preview.enabled = false;
            old.Play?.SetActive(true);
        }
        var uv = BackdropMath.ComputeStaticUv(350, 218, texture.width, texture.height,
            BackdropFitMode.Cover, StaticMotionMode.None, 0);
        card.Preview.texture = texture;
        card.Preview.uvRect = new Rect(uv.X, uv.Y, uv.Width, uv.Height);
        card.Preview.enabled = true;
        card.Play?.SetActive(false);
        _recent.AddFirst(card);
    }

    private void Controls()
    {
        Rule(-141);
        const float y = -181;
        void Choice(Transform group, string name, int x, int w, Func<bool> active, Action<BackdropConfig> change)
        {
            var face = ActionButton(group, name, x, 0, w, () => Change(change));
            _choices.Add((face, active));
        }

        Label(_panel, "填充模式", -504, y, 76, 17, true, true);
        var fit = Box(_panel, "Fit", 218, 42, -346, y, Glass).transform;
        Choice(fit, "铺满裁剪", -53, 104, () => Config.FitMode == BackdropFitMode.Cover, c => c.FitMode = BackdropFitMode.Cover);
        Choice(fit, "完整适应", 53, 104, () => Config.FitMode == BackdropFitMode.Contain, c => c.FitMode = BackdropFitMode.Contain);

        Label(_panel, "静态微效", -145, y, 76, 17, true, true);
        _hint = Label(_panel, "", -145, y - 21, 82, 12, true);
        var motion = Box(_panel, "Motion", 222, 42, 16, y, Glass);
        _motion = motion.gameObject.AddComponent<CanvasGroup>();
        Choice(motion.transform, "静止", -72, 70, () => Config.StaticMotion == StaticMotionMode.None, c => c.StaticMotion = StaticMotionMode.None);
        Choice(motion.transform, "呼吸", 0, 70, () => Config.StaticMotion == StaticMotionMode.Breathing, c => c.StaticMotion = StaticMotionMode.Breathing);
        Choice(motion.transform, "视差", 72, 70, () => Config.StaticMotion == StaticMotionMode.Parallax, c => c.StaticMotion = StaticMotionMode.Parallax);

        Label(_panel, "画面压暗", 226, y, 76, 17, true, true);
        _percent = Label(_panel, "", 514, y, 56, 18);
        _percent.alignment = TextAnchor.MiddleRight;
        var track = Box(_panel, "Opacity", 216, 42, 379, y, Color.clear);
        track.raycastTarget = true;
        var rail = Box(track.transform, "Rail", 198, 6, 0, 0, Slate);
        var fill = Box(rail.transform, "Fill", 0, 0, 0, 0, new Color32(217,149,48,255));
        var handles = Rect(track.transform, "Handle area", 198, 18);
        var knob = Box(handles, "Knob", 18, 0, 0, 0, Gold, UiSprites.Circle);
        knob.raycastTarget = true;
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
        foreach (var card in _cards)
        {
            bool active = card.Item.FileName == Config.SelectedFile;
            card.Glow.SetActive(active);
            card.Badge.SetActive(active);
            card.Button.NormalColor = active ? new Color(.95f, .77f, .42f) : Edge;
            card.Button.HoverColor = active ? new Color(1, .92f, .65f) : new Color(.87f, .73f, .47f, .8f);
            card.Button.PressedColor = Bronze;
            card.Button.RefreshVisual();
        }
        bool video = Config.SelectedFile.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
        foreach (var choice in _choices)
        {
            choice.Button.Interactable = !video || choice.Button.transform.parent != _motion.transform;
            Tint(choice.Button, choice.Active() ? Bronze : Slate);
        }
        _percent.text = Mathf.RoundToInt(Config.DimOpacity * 100) + "%";
        _motion.alpha = video ? .42f : 1;
        _motion.interactable = !video;
        _hint.text = video ? "动态视频" : Config.FitMode == BackdropFitMode.Contain ? "仅铺满生效" : "";
    }

    private void Close()
    {
        _videoThumbs.Cancel();
        if (_updateState is UpdateState.Checking or UpdateState.Downloading)
        {
            _updateState = UpdateState.Idle;
            _updateMessage = "";
        }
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
        Dock.Bind(null);
    }
}
