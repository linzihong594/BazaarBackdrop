using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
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
    private PerfMonitor _perf = null!;
    private BackdropConfig Config => _plugin.Settings;
    internal long ThumbnailGpuBytes => _textures.EstimatedGpuBytes;
    private CanvasGroup _motion = null!;
    private RectTransform _canvas = null!, _panel = null!, _content = null!;
    private GameObject? _modal;
    private Font _font = null!;
    private Text _percent = null!;
    private GameObject _scrim = null!, _shadow = null!, _peekBar = null!;
    private CancellationTokenSource? _session;
    private PointerButton _updateButton = null!;
    private Text _updateTitle = null!, _updateStatus = null!;
    private UpdateState _updateState;
    private UpdateCheckResult? _available;
    private string _updateMessage = "";
    private bool _reading, _legacy = true;

    private enum GalleryTab { Local, Online, Diagnostics }
    private GalleryTab _tab = GalleryTab.Local;
    private RectTransform _galleryRoot = null!;
    private RectTransform? _gallery;
    private CancellationTokenSource? _catalogCts, _downloadCts;
    private OnlineBackdropItem[]? _onlineItems;
    private Dictionary<OnlineBackdropItem, string> _installed = new();
    private OnlineBackdropItem? _downloading, _failedDownload;
    private DownloadProgress? _progress;

    private const float DiagRefreshInterval = 0.5f;
    private float _nextDiagAt;
    private Text? _diagStatus, _diagFpsBody, _diagDecodeBody, _diagMemBody, _diagAdvice, _diagOverlayLabel;
    private PointerButton? _diagOverlayButton;
    private string _diagFeedback = "";
    private float _diagFeedbackUntil;

    // Each transfer owns its mailbox so late callbacks cannot affect a reopened workshop.
    private sealed class DownloadProgress
    {
        internal volatile int Percent;
        internal volatile bool Dirty = true;
        internal void Report(int value) { Percent = value; Dirty = true; }
    }

    private sealed record OnlineView(OnlineBackdropItem Item, Text Status, Text Action, RectTransform Bar);

    private sealed class Card(string fileName, BackdropMediaKind kind, OnlineView? online, RawImage preview, PointerButton button, Image badge,
        GameObject glow, GameObject? play)
    {
        internal readonly string FileName = fileName;
        internal readonly BackdropMediaKind Kind = kind;
        internal readonly OnlineView? Online = online;
        internal readonly RawImage Preview = preview;
        internal readonly PointerButton Button = button;
        internal readonly Image Badge = badge;
        internal readonly GameObject Glow = glow;
        internal readonly GameObject? Play = play;
        internal bool Failed;
    }

    internal void Init(Plugin plugin, PerfMonitor perf)
    {
        enabled = false;
        _plugin = plugin;
        _perf = perf;
        _canvas = Rect(transform, "BazaarBackdrop_UI");
        var canvas = _canvas.gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 25;
        var scaler = _canvas.gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
        _canvas.gameObject.AddComponent<GraphicRaycaster>();
        var button = Box(_canvas, "背景工坊", Ink, UiSprites.Circle, 52, 52);
        var rect = button.rectTransform;
        rect.anchorMin = rect.anchorMax = Vector2.one;
        rect.anchoredPosition = new Vector2(-73f, -244f);
        var ring = Box(rect, "Rim", new Color32(217,149,48,255), UiSprites.CircleRing, 52, 52);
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
        if (_progress is { Dirty: true } progress)
        {
            progress.Dirty = false;
            int value = progress.Percent;
            foreach (var card in _cards)
            {
                if (card.Online is not { } view || view.Item != _downloading) continue;
                card.Badge.gameObject.SetActive(true);
                view.Bar.gameObject.SetActive(true);
                view.Status.text = $"下载中 {value}%";
                view.Bar.anchorMax = new Vector2(value / 100f, 0);
            }
        }
        if (_legacy)
        {
            try { if (Input.GetKeyDown(KeyCode.Escape)) { Close(); return; } }
            catch (Exception) { _legacy = false; }
        }
        if (_panel.gameObject.activeSelf && _tab == GalleryTab.Diagnostics)
        {
            if (Time.unscaledTime >= _nextDiagAt)
            {
                _nextDiagAt = Time.unscaledTime + DiagRefreshInterval;
                RefreshDiagnosticsView();
            }
            return;
        }
        if (_panel.gameObject.activeSelf && !_reading && _cards.Count > 0) LoadVisible();
    }

    private static void Stretch(RectTransform rect, float inset = 0)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.one * inset;
        rect.offsetMax = Vector2.one * -inset;
    }

    private static void Pin(RectTransform rect, Vector2 anchor, Vector2 position)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
        rect.anchoredPosition = position;
    }

    private static Image Box(Transform parent, string name, Color color, Sprite? sprite = null,
        float width = 0, float height = 0)
    {
        var image = Rect(parent, name, width, height).gameObject.AddComponent<Image>();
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

    private static Image Layer(Transform parent, string name, Color color, Sprite sprite, float inset = 0)
    {
        var image = Box(parent, name, color, sprite);
        Stretch(image.rectTransform, inset);
        image.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        return image;
    }

    private static LayoutElement Size(RectTransform rect, float width, float height)
    {
        var element = rect.gameObject.AddComponent<LayoutElement>();
        element.minWidth = element.preferredWidth = width;
        element.minHeight = element.preferredHeight = height;
        // Horizontal groups control width only, so set the actual height as well.
        rect.sizeDelta = new Vector2(width, height);
        return element;
    }

    private static HorizontalLayoutGroup Row(RectTransform rect, float spacing)
    {
        var row = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.childAlignment = TextAnchor.MiddleLeft;
        row.childControlWidth = true;
        row.childControlHeight = false;
        row.childForceExpandWidth = row.childForceExpandHeight = false;
        row.spacing = spacing;
        return row;
    }

    private static void Spacer(Transform parent, float minimum)
    {
        var spacer = Rect(parent, "Spacer").gameObject.AddComponent<LayoutElement>();
        spacer.minWidth = minimum;
        spacer.flexibleWidth = 1;
    }

    private static int OpticalLift(int size) => Mathf.RoundToInt(size * .18f);

    private Text Label(Transform parent, string label, int size = 14,
        TextAnchor alignment = TextAnchor.MiddleCenter, bool bold = false, bool lift = true)
    {
        var rect = Rect(parent, "Label");
        Stretch(rect);
        if (lift)
        {
            // Microsoft YaHei sits ~18% of fontSize below geometric center in Unity Text.
            float shift = OpticalLift(size);
            rect.offsetMin = new Vector2(0, shift);
            rect.offsetMax = new Vector2(0, shift);
        }
        var text = rect.gameObject.AddComponent<Text>();
        text.font = _font;
        text.fontSize = size;
        text.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        text.resizeTextForBestFit = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.supportRichText = false;
        text.alignment = alignment;
        text.text = label;
        text.color = new Color(.94f, .93f, .89f);
        text.raycastTarget = false;
        return text;
    }

    private PointerButton ActionButton(Transform parent, string title, float width,
        Action action, bool accent = false, float height = 36, bool border = true, int fontSize = 15)
    {
        var face = Box(parent, title, accent ? Bronze : Slate);
        Size(face.rectTransform, width, height);
        if (border) Layer(face.transform, "Edge", Edge, UiSprites.RoundedBorder);
        Label(face.transform, title, fontSize);
        return Click(face, action);
    }

    private Image AutoPill(Transform parent, string name, Color bg, float height, int padX,
        int fontSize, out Text text, bool bold = false)
    {
        var pill = Box(parent, name, bg, UiSprites.RoundedRect, 0, height);
        var row = Row(pill.rectTransform, 0);
        // Bottom padding = 2 * lift shifts the layout child's visual ink up to exact optical center.
        row.padding = new RectOffset(padX, padX, 0, OpticalLift(fontSize) * 2);
        row.childAlignment = TextAnchor.MiddleCenter;
        var el = pill.gameObject.AddComponent<LayoutElement>();
        el.minHeight = el.preferredHeight = height;
        var labelRect = Rect(pill.transform, "Text");
        labelRect.sizeDelta = new Vector2(0, height);
        text = labelRect.gameObject.AddComponent<Text>();
        text.font = _font;
        text.fontSize = fontSize;
        text.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
        text.resizeTextForBestFit = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.supportRichText = false;
        text.alignment = TextAnchor.MiddleCenter;
        text.raycastTarget = false;
        return pill;
    }

    private static void Rule(Transform parent)
    {
        var rule = Box(parent, "Rule", new Color(.87f, .73f, .47f, .24f), UiSprites.DividerLine);
        Size(rule.rectTransform, 0, 1f);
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
            var root = Rect(_canvas, "Workshop");
            _modal = root.gameObject;
            Stretch(root);
            // Siblings keep clicks on the panel from bubbling up to the dismiss button.
            var scrim = Box(root, "Scrim", new Color(0, 0, 0, .36f));
            scrim.sprite = null;
            scrim.type = Image.Type.Simple;
            Stretch(scrim.rectTransform);
            Click(scrim, Close).EnableHover = false;
            _scrim = scrim.gameObject;
            var center = new Vector2(.5f, .5f);
            var shadow = Box(root, "SoftShadow", new Color(0, 0, 0, .62f), UiSprites.SoftShadow, 1284, 580);
            Pin(shadow.rectTransform, center, new Vector2(0, -4));
            _shadow = shadow.gameObject;
            var panel = Box(root, "Panel", new Color(.051f, .063f, .098f, .94f), UiSprites.PanelRect, 1240, 536);
            panel.raycastTarget = true;
            _panel = panel.rectTransform;
            Pin(_panel, center, Vector2.zero);
            panel.gameObject.AddComponent<Mask>().showMaskGraphic = true;
            var top = new Vector2(.5f, 1);
            var sheen = Layer(_panel, "TopSheen", new Color(1, .94f, .82f, .055f), UiSprites.TopSheen).rectTransform;
            Pin(sheen, top, new Vector2(0, -2));
            sheen.anchorMin = Vector2.up;
            sheen.anchorMax = Vector2.one;
            sheen.sizeDelta = new Vector2(-4, 58);
            Layer(_panel, "PanelBorder", new Color(.87f, .73f, .47f, .44f), UiSprites.PanelBorder);
            Layer(_panel, "InnerHairline", new Color(1, 1, 1, .05f), UiSprites.PanelBorder, 1);
            var gleam = Layer(_panel, "CenterGleam", new Color(.96f, .83f, .56f, .75f), UiSprites.CenterGleam);
            Pin(gleam.rectTransform, top, Vector2.zero);
            gleam.rectTransform.sizeDelta = new Vector2(380, 2);

            var content = Rect(_panel, "ContentRoot");
            Stretch(content);
            content.offsetMin = new Vector2(32, 26);
            content.offsetMax = new Vector2(-32, -26);
            var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(0, 0, 0, 0);
            layout.spacing = 14;
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            Header(content);
            Rule(content);
            _galleryRoot = Rect(content, "GalleryRoot");
            Size(_galleryRoot, 0, 314).flexibleHeight = 1;
            Rule(content);
            Controls(content);

            var pill = Box(root, "PeekBar", Ink, UiSprites.RoundedRect, 168, 42);
            Pin(pill.rectTransform, new Vector2(.5f, 0), new Vector2(0, 30));
            Layer(pill.transform, "Edge", Gold, UiSprites.RoundedBorder);
            Label(pill.transform, "返回背景工坊", 15).color = Gold;
            Click(pill, () => SetPeek(false));
            _peekBar = pill.gameObject;
            _peekBar.SetActive(false);
            ShowUpdate();
            RefreshGallery();
        }
        catch (Exception e) { Close(); Plugin.Warn(e.ToString()); }
    }

    private void Rebuild()
    {
        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(_panel);
    }

    private void SetPeek(bool peek)
    {
        _scrim.SetActive(!peek);
        _shadow.SetActive(!peek);
        _panel.gameObject.SetActive(!peek);
        _peekBar.SetActive(peek);
        if (!peek) Rebuild();
    }

    private void Header(Transform parent)
    {
        var header = Rect(parent, "Header");
        Size(header, 0, 46);
        Row(header, 8);
        // Wrap title in a fixed box so the nested Label's optical lift isn't overwritten by Row.
        var titleWrap = Rect(header, "TitleWrap");
        Size(titleWrap, 102, 38);
        var title = Label(titleWrap, "背景工坊", 24, TextAnchor.MiddleLeft, true);
        title.color = new Color32(240, 200, 124, 255);
        AutoPill(header, "Version", Slate, 24, 10, 12, out var verText, bold: true);
        verText.text = $"v{Plugin.PluginVersion}";
        verText.color = new Color(.84f, .87f, .92f, .90f);
        var tabs = Segments(header, "GalleryTabs", 234, 34, 3);
        void Tab(string name, GalleryTab tab)
        {
            var button = ActionButton(tabs, name, 74, () => SwitchTab(tab), height: 28, border: false, fontSize: 13);
            _choices.Add((button, () => _tab == tab));
        }
        Tab("本地背景", GalleryTab.Local);
        Tab("在线图库", GalleryTab.Online);
        Tab("性能诊断", GalleryTab.Diagnostics);
        var status = AutoPill(header, "UpdateStatus", Glass, 26, 12, 13, out _updateStatus);
        _updateStatus.color = Gold;
        Layer(status.transform, "Edge", new Color(.87f, .73f, .47f, .24f), UiSprites.RoundedBorder);
        status.gameObject.SetActive(_updateMessage.Length > 0);
        Spacer(header, 8);
        _updateButton = ActionButton(header, "检查更新", 102, UpdateClicked, fontSize: 14);
        _updateTitle = _updateButton.GetComponentInChildren<Text>();
        ActionButton(header, "预览", 60, () => SetPeek(true), fontSize: 14);
        ActionButton(header, "打开目录", 90, Folder, true, fontSize: 14);
        ActionButton(header, "刷新", 58, () => RefreshGallery(true), fontSize: 14);
        ActionButton(header, "恢复原版", 90, () => Change(c => c.SelectedFile = ""), fontSize: 14);
        ActionButton(header, "关闭", 58, Close, fontSize: 14);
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
        var badge = _updateStatus.transform.parent.gameObject;
        bool visible = _updateMessage.Length > 0;
        badge.SetActive(visible);
        Rebuild();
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
                _updateMessage = result.Scheduled ? "已就绪 · 退出游戏后更新"
                    : result.Message == PluginUpdater.WindowsOnly ? "自动更新仅支持 Windows"
                    : "更新失败 · 点击重新检查";
            }
            else
            {
                var check = await PluginUpdater.CheckAsync(Config.UpdateFeedUrl, Plugin.PluginVersion, token);
                token.ThrowIfCancellationRequested();
                if (check.ErrorMessage != null) throw new InvalidDataException(check.ErrorMessage);
                _available = check.Available ? check : null;
                _updateState = check.Available ? UpdateState.Available : UpdateState.UpToDate;
                _updateMessage = check.Available ? "有新版本" : "已是最新";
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

    private const int Columns = 3, CardWidth = 380, CardHeight = 236, GlowPad = 10;
    private const int RowGap = 16, RowStep = CardHeight + RowGap, GridPadding = 32;

    private void SwitchTab(GalleryTab tab)
    {
        if (_tab == tab) return;
        _tab = tab;
        RefreshGallery();
    }

    private void ClearGallery()
    {
        _catalogCts?.Cancel();
        _catalogCts?.Dispose();
        _catalogCts = null;
        _videoThumbs.Cancel();
        _reading = false;
        _recent.Clear();
        _cards.Clear();
        _textures.ReleaseAll();
        _diagStatus = _diagFpsBody = _diagDecodeBody = _diagMemBody = _diagAdvice = _diagOverlayLabel = null;
        _diagOverlayButton = null;
        RemoveGallery();
    }

    private void RemoveGallery()
    {
        if (_gallery != null)
        {
            _gallery.gameObject.SetActive(false);
            Destroy(_gallery.gameObject);
            _gallery = null;
        }
    }

    private RectTransform NewGallery()
    {
        RemoveGallery();
        _gallery = Rect(_galleryRoot, "Gallery");
        Stretch(_gallery);
        return _gallery;
    }

    private void GalleryMessage(string message, string? action = null, Action? click = null)
    {
        var gallery = NewGallery();
        var empty = gallery.gameObject.AddComponent<VerticalLayoutGroup>();
        empty.childAlignment = TextAnchor.MiddleCenter;
        empty.childControlWidth = empty.childControlHeight = true;
        empty.childForceExpandWidth = empty.childForceExpandHeight = false;
        empty.spacing = 12;
        Label(gallery, message, 15);
        if (action != null) ActionButton(gallery, action, 104, click!, true);
    }

    private async void RefreshGallery(bool reload = false)
    {
        if (_tab == GalleryTab.Diagnostics)
        {
            if (_diagFpsBody == null)
            {
                ClearGallery();
                BuildDiagnosticsView(NewGallery());
            }
            _nextDiagAt = Time.unscaledTime + DiagRefreshInterval;
            if (reload) SetDiagFeedback("已刷新诊断数据");
            RefreshDiagnosticsView();
            Highlight();
            Rebuild();
            return;
        }
        ClearGallery();
        _catalogCts = new();
        var token = _catalogCts.Token;
        try
        {
            if (_tab == GalleryTab.Local)
            {
                var items = BackdropLibrary.Scan(_plugin.Folder);
                if (items.Count == 0)
                    GalleryMessage("将 PNG、JPG、WebP 图片或 H.264 MP4 视频放入目录，然后点击「刷新」。", "打开目录", Folder);
                else
                {
                    BuildGrid(NewGallery(), items.Count);
                    foreach (var item in items) AddCard(item.FileName, item.Kind);
                }
            }
            else
            {
                GalleryMessage("正在加载在线图库…");
                Highlight();
                Rebuild();
                if (reload) _onlineItems = null;
                var cached = _onlineItems;
                string folder = _plugin.Folder, url = Config.CatalogUrl;
                var result = await Task.Run(async () =>
                {
                    var items = cached ?? (await OnlineCatalogClient.FetchCatalogAsync(url, token)).Items;
                    var installed = new Dictionary<OnlineBackdropItem, string>();
                    foreach (var item in items)
                    {
                        token.ThrowIfCancellationRequested();
                        if (BackdropCatalog.FindInstalledFileName(folder, item) is string name)
                            installed[item] = name;
                    }
                    return (items, installed);
                }, token);
                if (token.IsCancellationRequested) return;
                _onlineItems = result.items;
                _installed = result.installed;
                if (_onlineItems.Length == 0) GalleryMessage("在线图库暂无背景");
                else
                {
                    BuildGrid(NewGallery(), _onlineItems.Length);
                    foreach (var item in _onlineItems) AddCard(item.FileName, item.Kind, item);
                }
            }
            Highlight();
            Rebuild();
        }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            Plugin.Warn(e.Message);
            ClearGallery();
            string reason = e is InvalidDataException ? "图库格式无效" :
                e is OperationCanceledException ? "请求超时" : "请检查网络或图库地址";
            GalleryMessage(_tab == GalleryTab.Online ? "无法连接在线图库 · " + reason : "无法读取背景目录",
                "重试", () => RefreshGallery(true));
            Rebuild();
        }
    }

    private void SetDiagFeedback(string message, float seconds = 2.6f)
    {
        _diagFeedback = message;
        _diagFeedbackUntil = Time.unscaledTime + seconds;
        if (_diagStatus != null) _diagStatus.text = message;
    }

    private void BuildDiagnosticsView(RectTransform gallery)
    {
        var layout = gallery.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 12;
        layout.childAlignment = TextAnchor.UpperCenter;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;

        // Row 1 (36px): Status + 4 action PointerButtons
        var topRow = Rect(gallery, "DiagActions");
        Size(topRow, 0, 36);
        Row(topRow, 10);
        var statusWrap = Rect(topRow, "DiagStatusWrap");
        var statusEl = Size(statusWrap, 240, 36);
        statusEl.flexibleWidth = 1;
        _diagStatus = Label(statusWrap, "", 13, TextAnchor.MiddleLeft);
        _diagStatus.color = new Color(.84f, .87f, .92f, .92f);

        _diagOverlayButton = ActionButton(topRow, Config.ShowPerfOverlay ? "悬浮监控：开" : "悬浮监控：关",
            128, () =>
            {
                Change(c => c.ShowPerfOverlay = !c.ShowPerfOverlay);
                _perf.SyncOverlay();
                SetDiagFeedback(Config.ShowPerfOverlay ? "已开启左上角悬浮监控" : "已关闭悬浮监控");
                RefreshDiagnosticsView();
            }, accent: Config.ShowPerfOverlay, height: 34, fontSize: 13);
        _diagOverlayLabel = _diagOverlayButton.GetComponentInChildren<Text>();

        ActionButton(topRow, "重置采样", 86, () =>
        {
            _perf.ResetSamples();
            SetDiagFeedback("已重置采样窗口，可开始 A/B 对比");
            RefreshDiagnosticsView();
        }, height: 34, fontSize: 13);

        ActionButton(topRow, "复制摘要", 86, () =>
        {
            try
            {
                GUIUtility.systemCopyBuffer = _perf.BuildReportText();
                SetDiagFeedback("已复制诊断摘要到剪贴板");
            }
            catch (Exception e)
            {
                Plugin.Warn(e.Message);
                SetDiagFeedback("复制失败");
            }
        }, height: 34, fontSize: 13);

        ActionButton(topRow, "导出报告", 86, () =>
        {
            try
            {
                string fileName = _perf.ExportReportFile();
                SetDiagFeedback($"已导出 {fileName}", 4.0f);
            }
            catch (Exception e)
            {
                Plugin.Warn(e.Message);
                SetDiagFeedback("导出失败");
            }
        }, accent: true, height: 34, fontSize: 13);

        // Row 2 (200px): 3 equal obsidian metric cards
        var cardsRow = Rect(gallery, "DiagCards");
        Size(cardsRow, 0, 200);
        var cardRowLayout = cardsRow.gameObject.AddComponent<HorizontalLayoutGroup>();
        cardRowLayout.spacing = 14;
        cardRowLayout.childAlignment = TextAnchor.UpperCenter;
        cardRowLayout.childControlWidth = true;
        cardRowLayout.childControlHeight = true;
        cardRowLayout.childForceExpandWidth = true;
        cardRowLayout.childForceExpandHeight = true;

        Text MakeCard(string heading)
        {
            var card = Box(cardsRow, heading, new Color(.078f, .094f, .141f, .92f), UiSprites.RoundedRect);
            var el = card.gameObject.AddComponent<LayoutElement>();
            el.flexibleWidth = 1;
            el.minHeight = el.preferredHeight = 200;
            Layer(card.transform, "Edge", Edge, UiSprites.RoundedBorder);

            var col = card.gameObject.AddComponent<VerticalLayoutGroup>();
            col.padding = new RectOffset(16, 16, 14, 14);
            col.spacing = 8;
            col.childAlignment = TextAnchor.UpperLeft;
            col.childControlWidth = col.childControlHeight = true;
            col.childForceExpandWidth = true;
            col.childForceExpandHeight = false;

            var titleWrap = Rect(card.transform, "TitleWrap");
            Size(titleWrap, 0, 24);
            var title = Label(titleWrap, heading, 15, TextAnchor.MiddleLeft, bold: true);
            title.color = Gold;
            Rule(card.transform);

            var bodyWrap = Rect(card.transform, "BodyWrap");
            Size(bodyWrap, 0, 128).flexibleHeight = 1;
            var body = Label(bodyWrap, "", 13, TextAnchor.UpperLeft, lift: false);
            body.horizontalOverflow = HorizontalWrapMode.Wrap;
            body.verticalOverflow = VerticalWrapMode.Truncate;
            body.lineSpacing = 1.38f;
            body.color = new Color(.91f, .92f, .95f, .96f);
            return body;
        }

        _diagFpsBody = MakeCard("帧率与卡顿");
        _diagDecodeBody = MakeCard("当前背景与解码");
        _diagMemBody = MakeCard("显存与内存占用");

        // Row 3 (54px): Full-width advice banner
        var banner = Box(gallery, "DiagAdvice", Glass, UiSprites.RoundedRect);
        Size(banner.rectTransform, 0, 54);
        Layer(banner.transform, "Edge", new Color(.87f, .73f, .47f, .28f), UiSprites.RoundedBorder);
        var adviceRect = Rect(banner.transform, "AdviceText");
        Stretch(adviceRect);
        adviceRect.offsetMin = new Vector2(16, 6);
        adviceRect.offsetMax = new Vector2(-16, -6);
        _diagAdvice = adviceRect.gameObject.AddComponent<Text>();
        _diagAdvice.font = _font;
        _diagAdvice.fontSize = 13;
        _diagAdvice.resizeTextForBestFit = false;
        _diagAdvice.horizontalOverflow = HorizontalWrapMode.Wrap;
        _diagAdvice.verticalOverflow = VerticalWrapMode.Truncate;
        _diagAdvice.supportRichText = false;
        _diagAdvice.alignment = TextAnchor.MiddleLeft;
        _diagAdvice.lineSpacing = 1.2f;
        _diagAdvice.color = new Color(.95f, .86f, .66f, .96f);
        _diagAdvice.raycastTarget = false;
    }

    private void RefreshDiagnosticsView()
    {
        if (_diagFpsBody == null || _diagDecodeBody == null || _diagMemBody == null || _diagAdvice == null) return;
        var frames = _perf.ComputeFrames();
        var backdrop = _perf.CaptureBackdrop();
        var mem = _perf.SampleMemory();
        var lastMatch = _perf.LastMatchSummary;

        if (_diagStatus != null)
        {
            if (_diagFeedback.Length > 0 && Time.unscaledTime < _diagFeedbackUntil)
                _diagStatus.text = _diagFeedback;
            else
            {
                _diagFeedback = "";
                string phase = _perf.InMatch ? "对局" : "大厅";
                _diagStatus.text = $"采样中 · {phase} · 样本 {_perf.SampleCount}/{_perf.SampleCapacity}（0.5s 刷新）";
            }
        }
        if (_diagOverlayButton != null && _diagOverlayLabel != null)
        {
            _diagOverlayLabel.text = Config.ShowPerfOverlay ? "悬浮监控：开" : "悬浮监控：关";
            Tint(_diagOverlayButton, Config.ShowPerfOverlay ? Bronze : Slate);
        }

        string matchLine = lastMatch == null
            ? "对局对比：尚无记录（进出一次对局后生成）"
            : $"最近对局：平均 {lastMatch.Frames.AvgFps:0} FPS · 1% Low {lastMatch.Frames.Low1PercentFps:0} · 显存 {PerfReportFormatter.FormatBytes(lastMatch.BackdropGpuBytes)}";
        _diagFpsBody.text = frames.SampleCount == 0
            ? $"实时 / 平均：采样中…\n1% Low / 最大：--\n卡顿帧：>33ms 0 | >50ms 0\n{matchLine}"
            : $"实时 / 平均：{frames.CurrentFps:0} / {frames.AvgFps:0} FPS\n1% Low / 最大：{frames.Low1PercentFps:0} FPS / {frames.MaxFrameMs:0.0} ms\n卡顿帧：>33ms {frames.Stutter33Count} | >50ms {frames.Stutter50Count}\n{matchLine}";

        string safeFile = PerfReportFormatter.SanitizeFileName(backdrop.SelectedFile);
        if (safeFile.Length == 0) safeFile = "（原版大厅背景）";
        else if (safeFile.Length > 26) safeFile = safeFile.Substring(0, 25) + "…";
        string srcLine = backdrop.SourceWidth > 0
            ? $"{backdrop.SourceWidth}×{backdrop.SourceHeight}" + (backdrop.VideoFps > 0 ? $" @ {backdrop.VideoFps:0.#}fps" : "")
            : "--";
        string rtLine = backdrop.RenderWidth > 0
            ? $"{backdrop.RenderWidth}×{backdrop.RenderHeight}" + (backdrop.IsDownscaled ? "（已降采样）" : backdrop.Is4KSource ? "（原生高分）" : "")
            : "--";
        string sizeLine = backdrop.FileSizeBytes > 0
            ? PerfReportFormatter.FormatBytes(backdrop.FileSizeBytes) +
              (backdrop.EstimatedBitrateMbps > 0 ? $" · ~{backdrop.EstimatedBitrateMbps:0.0} Mbps" : "")
            : "--";
        string prepLine = backdrop.PrepareElapsedMs > 0 ? $"{backdrop.PrepareElapsedMs:0.0} ms" : "--";
        _diagDecodeBody.text =
            $"文件：{safeFile}\n源尺寸：{srcLine}\n渲染纹理：{rtLine}\n体积 / 准备：{sizeLine} · {prepLine}";

        string releaseLine = lastMatch != null
            ? (lastMatch.BackdropGpuBytes == 0
                ? $"已清零（释放耗时 {lastMatch.ReleaseElapsedMs:0.0} ms）"
                : $"未清零：{PerfReportFormatter.FormatBytes(lastMatch.BackdropGpuBytes)}")
            : (backdrop.LastReleaseElapsedMs > 0
                ? $"最近释放 {backdrop.LastReleaseElapsedMs:0.0} ms"
                : "待进对局校验");
        _diagMemBody.text =
            $"背景 RT / 纹理：{PerfReportFormatter.FormatBytes(backdrop.BackdropGpuBytes)}\n" +
            $"工坊缩略图缓存：{PerfReportFormatter.FormatBytes(backdrop.ThumbnailGpuBytes)}\n" +
            $"进程内存 / 托管：{PerfReportFormatter.FormatBytes(mem.WorkingSetBytes)} / {PerfReportFormatter.FormatBytes(mem.ManagedHeapBytes)}\n" +
            $"对局释放校验：{releaseLine}";

        _diagAdvice.text = "诊断结论：" + PerfReportFormatter.EvaluateAdvice(
            backdrop, _perf.InMatch && _perf.LastLobbySummary != null ? _perf.LastLobbySummary.Frames : frames, lastMatch);
    }

    private async void OnlineClicked(OnlineBackdropItem item)
    {
        if (_installed.TryGetValue(item, out var installed)) { Change(c => c.SelectedFile = installed); return; }
        if (_downloading == item) { _downloadCts?.Cancel(); return; }
        if (_downloadCts != null) return;

        using var source = new CancellationTokenSource();
        _downloadCts = source;
        _downloading = item;
        _failedDownload = null;
        var progress = _progress = new DownloadProgress();
        string folder = _plugin.Folder;
        Highlight();
        try
        {
            string saved = await Task.Run(() => OnlineCatalogClient.DownloadBackdropAsync(item, folder,
                progress.Report, source.Token), source.Token);
            if (source.IsCancellationRequested || _downloadCts != source) return;
            _installed[item] = saved;
            Change(c => c.SelectedFile = saved);
            // A concurrent scan may have passed this file before it was moved.
            if (_tab == GalleryTab.Local || _cards.Count == 0) RefreshGallery();
        }
        catch (Exception e)
        {
            if (!source.IsCancellationRequested && _downloadCts == source)
            {
                _failedDownload = item;
                Plugin.Warn(e.Message);
            }
        }
        finally
        {
            if (_downloadCts == source)
            {
                _downloadCts = null;
                _downloading = null;
                _progress = null;
                Highlight();
            }
        }
    }

    private void BuildGrid(RectTransform gallery, int count)
    {
        // Expand viewport horizontally by GlowPad so active card glow never clips
        // while Card 1 left edge and Card 3 right edge stay 0px flush with Header & Footer.
        var viewport = Box(gallery, "Viewport", Color.clear);
        Stretch(viewport.rectTransform);
        viewport.rectTransform.offsetMin = new Vector2(-GlowPad, 0);
        viewport.rectTransform.offsetMax = new Vector2(GlowPad, 0);
        viewport.raycastTarget = true;
        viewport.gameObject.AddComponent<RectMask2D>();
        var scroll = gallery.gameObject.AddComponent<ScrollRect>();
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;
        scroll.scrollSensitivity = 14f;
        scroll.decelerationRate = 0.08f;
        scroll.viewport = viewport.rectTransform;
        int rows = (count + Columns - 1) / Columns;
        _content = Rect(viewport.transform, "Cards", 0, 2 * GridPadding + rows * RowStep - RowGap);
        _content.anchorMin = Vector2.up;
        _content.anchorMax = Vector2.one;
        _content.pivot = new Vector2(.5f, 1);
        scroll.content = _content;
        var grid = _content.gameObject.AddComponent<GridLayoutGroup>();
        grid.padding = new RectOffset(GlowPad, GlowPad, GridPadding, GridPadding);
        grid.cellSize = new Vector2(CardWidth, CardHeight);
        grid.spacing = new Vector2(18, RowGap);
        grid.childAlignment = TextAnchor.UpperCenter;
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = Columns;
        if (rows > 1)
        {
            var track = Box(gallery, "Scroll", Slate);
            var rect = track.rectTransform;
            rect.anchorMin = Vector2.right;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0, .5f);
            rect.sizeDelta = new Vector2(5, -24);
            rect.anchoredPosition = new Vector2(8, 0);
            track.raycastTarget = true;
            var handle = Box(track.transform, "Handle", Gold);
            var bar = track.gameObject.AddComponent<Scrollbar>();
            bar.direction = Scrollbar.Direction.BottomToTop;
            bar.handleRect = handle.rectTransform;
            bar.targetGraphic = handle;
            scroll.verticalScrollbar = bar;
        }
    }

    private void AddCard(string fileName, BackdropMediaKind kind, OnlineBackdropItem? online = null)
    {
        var frame = Rect(_content, "Card");
        var glow = Layer(frame, "Glow", new Color(.95f, .77f, .42f, .24f), UiSprites.SoftShadow, -GlowPad);
        var body = Box(frame, "Media", Slate);
        Stretch(body.rectTransform);
        body.gameObject.AddComponent<Mask>().showMaskGraphic = true;
        var preview = Rect(body.transform, "Preview").gameObject.AddComponent<RawImage>();
        Stretch(preview.rectTransform);
        preview.raycastTarget = false;
        preview.enabled = false;
        GameObject? play = null;
        if (kind == BackdropMediaKind.Video)
        {
            play = Rect(body.transform, "Play", 32, 32).gameObject;
            var art = play.AddComponent<WorkshopArt>();
            art.raycastTarget = false;
            art.Play = true;
        }
        var format = Path.GetExtension(fileName).Substring(1).ToUpperInvariant();
        if (format == "JPEG") format = "JPG";
        if (online != null) format += " · " + BackdropCatalog.FormatFileSize(online.Size);
        var type = Box(body.transform, "Format", Glass, UiSprites.RoundedRect, online == null ? 52 : 102, 24);
        Pin(type.rectTransform, Vector2.one, new Vector2(-12, -12));
        Label(type.transform, format, 12, bold: true).color = Gold;
        var badge = Box(body.transform, "Active", new Color(.34f, .21f, .09f, .94f), UiSprites.RoundedRect, online == null ? 64 : 96, 24);
        Pin(badge.rectTransform, Vector2.up, new Vector2(12, -12));
        var status = Label(badge.transform, "使用中", 12, bold: true);
        status.color = Gold;
        var gradient = Box(body.transform, "Gradient", Color.white, UiSprites.BottomGradient, 0, 60).rectTransform;
        gradient.anchorMin = Vector2.zero;
        gradient.anchorMax = Vector2.right;
        gradient.pivot = new Vector2(.5f, 0);
        gradient.anchoredPosition = Vector2.zero;
        string full = online?.Title.Replace('\r', ' ').Replace('\n', ' ') ?? BackdropLibrary.DisplayName(fileName, 24);
        var title = Label(body.transform, full, 15, TextAnchor.MiddleLeft, lift: false);
        var caption = title.rectTransform;
        caption.anchorMin = caption.pivot = Vector2.zero;
        caption.anchorMax = Vector2.right;
        caption.offsetMin = new Vector2(14, 12);
        caption.offsetMax = new Vector2(-14, 38);
        OnlineView? view = null;
        if (online != null)
        {
            caption.offsetMax = new Vector2(-104, 38);
            for (int n = full.Length - 1; n > 0 && title.preferredWidth > CardWidth - 118; n--)
                if (!char.IsLowSurrogate(full[n])) title.text = full.Substring(0, n) + "…";
            var action = Label(body.transform, "", 12, TextAnchor.MiddleRight, lift: false);
            action.color = new Color(.88f, .76f, .54f);
            Pin(action.rectTransform, Vector2.right, new Vector2(-14, 12));
            action.rectTransform.sizeDelta = new Vector2(88, 26);
            var bar = Box(body.transform, "Progress", Gold, UiSprites.DividerLine, 0, 3).rectTransform;
            Pin(bar, Vector2.zero, Vector2.zero);
            badge.gameObject.SetActive(false);
            bar.gameObject.SetActive(false);
            view = new(online, status, action, bar);
        }
        var edge = Layer(frame, "Edge", Color.white, UiSprites.RoundedBorder);
        var button = Click(body, () =>
        {
            if (online != null) OnlineClicked(online);
            else Change(c => c.SelectedFile = fileName);
        }, edge);
        _cards.Add(new(fileName, kind, view, preview, button, badge, glow.gameObject, play));
    }

    // One pending decode at a time. Keep the current rows and a small look-ahead hot.
    private async void LoadVisible()
    {
        int first = Math.Max(0, (int)((_content.anchoredPosition.y - GridPadding) / RowStep)) * Columns;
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
        var token = _catalogCts!.Token;
        try
        {
            if (next.Online is { } view)
            {
                if (view.Item.ThumbnailUrl.Length == 0) { Publish(next, null, token); return; }
                var data = await OnlineCatalogClient.FetchThumbnailBytesAsync(view.Item.ThumbnailUrl, token);
                if (token.IsCancellationRequested) return;
                bool webp = data.Length >= 12 && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P';
                Publish(next, MediaDecoder.CreateThumbnailTexture(data, webp, 480, 270, view.Item.Title, _textures), token);
                return;
            }
            var path = BackdropLibrary.ResolveSafeFile(_plugin.Folder, next.FileName)
                ?? throw new FileNotFoundException(next.FileName);
            if (next.Kind == BackdropMediaKind.Video)
            {
                _videoThumbs.Capture(path, token, texture => Publish(next, texture, token));
                return;
            }
            var bytes = await MediaDecoder.ReadBytesAsync(path, token);
            if (token.IsCancellationRequested) return;
            Publish(next, MediaDecoder.CreateThumbnailTexture(bytes, next.Kind == BackdropMediaKind.WebP,
                480, 270, next.FileName, _textures), token);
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
            Label(card.Preview.transform.parent, "预览不可用", 15);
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
        var uv = BackdropMath.ComputeStaticUv(CardWidth, CardHeight,
            texture.width, texture.height,
            BackdropFitMode.Cover, StaticMotionMode.None, 0);
        card.Preview.texture = texture;
        card.Preview.uvRect = new Rect(uv.X, uv.Y, uv.Width, uv.Height);
        card.Preview.enabled = true;
        card.Play?.SetActive(false);
        _recent.AddFirst(card);
    }

    private static RectTransform Segments(Transform parent, string name, float width, int height = 40, int padding = 4)
    {
        var box = Box(parent, name, Glass).rectTransform;
        Size(box, width, height);
        Layer(box, "Edge", Edge, UiSprites.RoundedBorder);
        var row = Row(box, padding);
        row.padding = new RectOffset(padding, padding, padding, padding);
        row.childAlignment = TextAnchor.MiddleCenter;
        return box;
    }

    private void Controls(Transform parent)
    {
        var footer = Rect(parent, "Footer");
        Size(footer, 0, 50);
        Row(footer, 0);

        RectTransform Group(string name)
        {
            var group = Rect(footer, name, 0, 40);
            Row(group, 12);
            var wrap = Rect(group, name + "Label");
            Size(wrap, 68, 38);
            Label(wrap, name, 15, TextAnchor.MiddleLeft).color = Gold;
            return group;
        }

        void Choice(Transform group, string name, int width, Func<bool> active, Action<BackdropConfig> change)
        {
            var face = ActionButton(group, name, width, () => Change(change), height: 32, border: false, fontSize: 14);
            _choices.Add((face, active));
        }

        var fit = Segments(Group("填充模式"), "Fit", 200);
        Choice(fit, "铺满裁剪", 94, () => Config.FitMode == BackdropFitMode.Cover, c => c.FitMode = BackdropFitMode.Cover);
        Choice(fit, "完整适应", 94, () => Config.FitMode == BackdropFitMode.Contain, c => c.FitMode = BackdropFitMode.Contain);

        Spacer(footer, 16);
        var motion = Segments(Group("静态微效"), "Motion", 211);
        _motion = motion.gameObject.AddComponent<CanvasGroup>();
        Choice(motion, "静止", 65, () => Config.StaticMotion == StaticMotionMode.None, c => c.StaticMotion = StaticMotionMode.None);
        Choice(motion, "呼吸", 65, () => Config.StaticMotion == StaticMotionMode.Breathing, c => c.StaticMotion = StaticMotionMode.Breathing);
        Choice(motion, "视差", 65, () => Config.StaticMotion == StaticMotionMode.Parallax, c => c.StaticMotion = StaticMotionMode.Parallax);

        Spacer(footer, 16);
        var dim = Group("画面压暗");
        var track = Box(dim, "Opacity", Color.clear);
        Size(track.rectTransform, 200, 38);
        track.raycastTarget = true;
        var pctWrap = Rect(dim, "Percent");
        Size(pctWrap, 44, 38);
        _percent = Label(pctWrap, "", 15, TextAnchor.MiddleRight);
        const int diameter = 16;
        var rail = Box(track.transform, "Rail", Slate, UiSprites.RoundedRect, -diameter, 6);
        var handles = Rect(track.transform, "Handle area", -diameter, diameter);
        rail.rectTransform.anchorMin = handles.anchorMin = new Vector2(0, .5f);
        rail.rectTransform.anchorMax = handles.anchorMax = new Vector2(1, .5f);
        var fill = Box(rail.transform, "Fill", Gold);
        var knob = Box(handles, "Knob", Gold, UiSprites.Circle, diameter, 0);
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
            bool active = card.FileName == Config.SelectedFile;
            if (card.Online is { } view)
            {
                bool installed = _installed.TryGetValue(view.Item, out var name);
                active = installed && name == Config.SelectedFile;
                bool downloading = !installed && view.Item == _downloading;
                card.Badge.color = active ? new Color(.34f, .21f, .09f, .94f) :
                    downloading ? new Color(.48f, .26f, .04f, .94f) : new Color(.06f, .30f, .30f, .94f);
                if (downloading) _progress!.Dirty = true;
                else
                {
                    card.Badge.gameObject.SetActive(installed);
                    view.Bar.gameObject.SetActive(false);
                    view.Status.text = active ? "使用中" : "已下载";
                }
                view.Action.text = active ? "当前使用" : installed ? "点击应用" : downloading ? "点击取消" :
                    view.Item == _failedDownload ? "失败 · 点击重试" : "点击下载";
            }
            else card.Badge.gameObject.SetActive(active);
            card.Glow.SetActive(active);
            card.Button.NormalColor = active ? new Color(.95f, .77f, .42f) : Edge;
            card.Button.HoverColor = active ? new Color(1, .92f, .65f) : new Color(.87f, .73f, .47f, .8f);
            card.Button.PressedColor = Bronze;
            card.Button.RefreshVisual();
        }
        bool video = Config.SelectedFile.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
        foreach (var choice in _choices)
        {
            choice.Button.Interactable = !video || choice.Button.transform.parent != _motion.transform;
            Tint(choice.Button, choice.Active() ? Bronze : Color.clear);
        }
        _percent.text = Mathf.RoundToInt(Config.DimOpacity * 100) + "%";
        _motion.alpha = video ? .40f : 1;
        _motion.interactable = !video;
        if (_diagOverlayButton != null && _diagOverlayLabel != null)
        {
            _diagOverlayLabel.text = Config.ShowPerfOverlay ? "悬浮监控：开" : "悬浮监控：关";
            Tint(_diagOverlayButton, Config.ShowPerfOverlay ? Bronze : Slate);
        }
    }

    private void Close()
    {
        ClearGallery();
        _downloadCts?.Cancel();
        _downloadCts = null;
        _downloading = _failedDownload = null;
        _progress = null;
        _onlineItems = null;
        _installed.Clear();
        _tab = GalleryTab.Local;
        if (_updateState is UpdateState.Checking or UpdateState.Downloading)
        {
            _updateState = UpdateState.Idle;
            _updateMessage = "";
        }
        _session?.Cancel();
        _session?.Dispose();
        _session = null;
        if (_modal != null) { _modal.SetActive(false); Destroy(_modal); }
        _modal = null;
        _choices.Clear();
        if (_font != null) Destroy(_font);
        _font = null!;
    }

    private void OnDestroy()
    {
        Close();
        Dock.Bind(null);
    }
}
