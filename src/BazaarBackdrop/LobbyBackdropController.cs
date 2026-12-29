using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using BazaarBackdrop.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.Video;

namespace BazaarBackdrop;

internal sealed class LobbyBackdropController : MonoBehaviour
{
    private readonly AssetLifetime _assets = new();
    private Plugin _plugin = null!;
    private Transform _root = null!;
    private Canvas _canvas = null!, _menu = null!;
    private SortingGroup _scenery = null!;
    private RawImage _image = null!;
    private Image _back = null!, _dim = null!;
    private VideoPlayer? _player;
    private CancellationTokenSource? _read;
    private string? _selection;
    private float _next;
    private bool _ready, _video;
    private readonly Stopwatch _prepareWatch = new();
    private double _prepareElapsedMs, _lastReleaseElapsedMs, _videoFps, _videoDurationSeconds;
    private int _sourceWidth, _sourceHeight, _renderWidth, _renderHeight;
    private long _fileSizeBytes;
    private BackdropMediaKind? _mediaKind;
    private string _lastError = "";

    internal double LastReleaseElapsedMs => _lastReleaseElapsedMs;

    internal void Init(Plugin plugin)
    {
        _plugin = plugin;
        enabled = false;
        var rect = WorkshopArt.Rect(transform, "BazaarBackdrop_Canvas");
        _canvas = rect.gameObject.AddComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceCamera;
        _canvas.overrideSorting = true;
        _back = Layer<Image>("Backing");
        _back.color = Color.black;
        _image = Layer<RawImage>("Backdrop");
        _dim = Layer<Image>("Dim");
        _canvas.gameObject.SetActive(false);
    }

    private T Layer<T>(string name) where T : Graphic
    {
        var rect = WorkshopArt.Rect(_canvas.transform, name);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        var graphic = rect.gameObject.AddComponent<T>();
        graphic.raycastTarget = false;
        return graphic;
    }

    internal void Bind(Transform root)
    {
        OnEnteredMatch();
        _root = root;
        enabled = true;
        _next = 0;
    }

    private bool AwaitLayer()
    {
        if (_root == null) return false;
        _menu = _root.Find("MainCanvas")?.GetComponent<Canvas>()!;
        _scenery = _root.Find("BackgroundHolder/MainMenu_Animated_Background")?.GetComponent<SortingGroup>()!;
        if (_menu == null || _scenery == null || _menu.renderMode != RenderMode.ScreenSpaceCamera ||
            _menu.sortingLayerID != _scenery.sortingLayerID) return false;
        var camera = _menu.worldCamera;
        int order = _scenery.sortingOrder + 1;
        if (camera == null || camera.pixelWidth <= 0 || camera.pixelHeight <= 0 ||
            order >= 0 || order >= _menu.sortingOrder) return false;
        _canvas.gameObject.layer = _menu.gameObject.layer;
        foreach (Transform child in _canvas.transform) child.gameObject.layer = _canvas.gameObject.layer;
        _canvas.worldCamera = camera;
        _canvas.planeDistance = Mathf.Lerp(camera.nearClipPlane, camera.farClipPlane, .9f);
        _canvas.sortingLayerID = _menu.sortingLayerID;
        _canvas.sortingOrder = order;
        return true;
    }

    private void Update()
    {
        if (Time.unscaledTime >= _next)
        {
            _next = Time.unscaledTime + .25f;
            bool wasReady = _ready;
            _ready = AwaitLayer();
            if (!_ready) _canvas.gameObject.SetActive(false);
            else if (!wasReady) Apply();
        }
        if (_ready && _image.texture != null) Layout();
    }

    internal async void Apply()
    {
        if (!enabled || !_ready) return;
        try
        {
            var settings = _plugin.Settings;
            if (_selection == settings.SelectedFile)
            {
                if (_image.texture != null) Layout();
                return;
            }
            Release();
            _selection = settings.SelectedFile;
            if (_selection.Length == 0) return;
            var path = BackdropLibrary.ResolveSafeFile(_plugin.Folder, _selection);
            if (path == null) throw new FileNotFoundException($"背景不可用: {_selection}");
            string extension = Path.GetExtension(path).ToLowerInvariant();
            _video = extension == ".mp4";
            _mediaKind = _video ? BackdropMediaKind.Video : extension == ".webp" ? BackdropMediaKind.WebP : BackdropMediaKind.Image;
            try { _fileSizeBytes = new FileInfo(path).Length; }
            catch (Exception) { _fileSizeBytes = 0; }
            _prepareWatch.Restart();
            if (_video)
            {
                if (_player == null)
                {
                    _player = gameObject.AddComponent<VideoPlayer>();
                    _player.playOnAwake = false;
                    _player.isLooping = true;
                    _player.renderMode = VideoRenderMode.RenderTexture;
                    _player.audioOutputMode = VideoAudioOutputMode.None;
                    _player.skipOnDrop = true;
                }
                _player.enabled = true;
                _player.prepareCompleted += Prepared;
                _player.errorReceived += Error;
                _player.url = new Uri(path).AbsoluteUri;
                _player.Prepare();
                return;
            }
            _read = new();
            var token = _read.Token;
            byte[] bytes;
            try { bytes = await MediaDecoder.ReadBytesAsync(path, token); }
            catch (Exception) when (token.IsCancellationRequested) { return; }
            if (token.IsCancellationRequested) return;
            var texture = MediaDecoder.LoadImageTexture(bytes, _selection, extension == ".webp", _assets);
            if (texture == null) { Release(); return; }
            _prepareWatch.Stop();
            _prepareElapsedMs = _prepareWatch.Elapsed.TotalMilliseconds;
            _sourceWidth = _renderWidth = texture.width;
            _sourceHeight = _renderHeight = texture.height;
            _lastError = "";
            _image.texture = texture;
            if (_ready) Layout();
        }
        catch (Exception e) { Fail(e.Message); }
    }

    private void Prepared(VideoPlayer player)
    {
        if (!enabled || !_video || !player.isPrepared) return;
        try
        {
            if (player.width == 0 || player.height == 0) throw new InvalidDataException("MP4 视频尺寸无效");
            var cfg = _plugin.Settings;
            var (w, h) = BackdropMath.ComputeVideoTargetSize((int)player.width, (int)player.height,
                cfg.MaxVideoWidth, cfg.MaxVideoHeight);
            var rt = _assets.Track(new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32)
            {
                useMipMap = false, autoGenerateMips = false, wrapMode = TextureWrapMode.Clamp
            });
            if (!rt.Create()) throw new InvalidOperationException("视频纹理创建失败");
            player.targetTexture = rt;
            _image.texture = rt;
            _prepareWatch.Stop();
            _prepareElapsedMs = _prepareWatch.Elapsed.TotalMilliseconds;
            _sourceWidth = (int)player.width;
            _sourceHeight = (int)player.height;
            _renderWidth = w;
            _renderHeight = h;
            _videoFps = player.frameRate;
            _videoDurationSeconds = player.length;
            _lastError = "";
            player.Play();
            if (_ready) Layout();
        }
        catch (Exception e) { Fail(e.Message); }
    }

    private void Layout()
    {
        var camera = _canvas.worldCamera;
        var tex = _image.texture;
        if (camera == null || tex == null) return;
        var cfg = _plugin.Settings;
        float w = camera.pixelWidth, h = camera.pixelHeight;
        bool contain = cfg.FitMode == BackdropFitMode.Contain;
        _back.enabled = contain;
        _dim.color = new Color(0, 0, 0, cfg.DimOpacity);
        var (sx, sy) = contain ? BackdropMath.ComputeContainScale(w, h, tex.width, tex.height) : (1f, 1f);
        _image.rectTransform.localScale = new Vector3(sx, sy, 1);
        var uv = BackdropMath.ComputeStaticUv(w, h, tex.width, tex.height, cfg.FitMode,
            _video ? StaticMotionMode.None : cfg.StaticMotion, Time.unscaledTime);
        _image.uvRect = new Rect(uv.X, uv.Y, uv.Width, uv.Height);
        _canvas.gameObject.SetActive(true);
    }

    private void Error(VideoPlayer player, string message) => Fail(message);
    private void Fail(string message)
    {
        _lastError = message ?? "";
        _prepareWatch.Stop();
        Plugin.Warn(_lastError);
        Release();
    }

    internal BackdropRuntimeSnapshot CaptureStats(long thumbnailGpuBytes)
    {
        var cfg = _plugin.Settings;
        bool hasTexture = _image != null && _image.texture != null;
        bool hasPlayer = _player != null;
        bool isPlaying = hasPlayer && _player!.isPlaying;
        bool isPrepared = hasPlayer && _player!.isPrepared;
        return new BackdropRuntimeSnapshot(
            SelectedFile: cfg.SelectedFile,
            MediaKind: _mediaKind,
            IsActive: hasTexture,
            IsVideo: _video,
            IsPlaying: isPlaying,
            IsPrepared: isPrepared,
            SourceWidth: _sourceWidth,
            SourceHeight: _sourceHeight,
            RenderWidth: _renderWidth,
            RenderHeight: _renderHeight,
            MaxVideoWidth: cfg.MaxVideoWidth,
            MaxVideoHeight: cfg.MaxVideoHeight,
            VideoFps: _videoFps,
            VideoDurationSeconds: _videoDurationSeconds,
            FileSizeBytes: _fileSizeBytes,
            PrepareElapsedMs: _prepareElapsedMs,
            LastReleaseElapsedMs: _lastReleaseElapsedMs,
            BackdropGpuBytes: _assets.EstimatedGpuBytes,
            ThumbnailGpuBytes: thumbnailGpuBytes,
            LastError: _lastError);
    }

    private void Release()
    {
        _selection = null;
        _video = false;
        _mediaKind = null;
        _sourceWidth = _sourceHeight = _renderWidth = _renderHeight = 0;
        _videoFps = _videoDurationSeconds = _prepareElapsedMs = 0;
        _fileSizeBytes = 0;
        _prepareWatch.Reset();
        _read?.Cancel();
        _read?.Dispose();
        _read = null;
        if (_canvas != null) _canvas.gameObject.SetActive(false);
        if (_image != null) _image.texture = null;
        if (_player != null)
        {
            _player.prepareCompleted -= Prepared;
            _player.errorReceived -= Error;
            try { _player.Stop(); }
            catch (Exception e) { Plugin.Warn(e.Message); }
            try
            {
                _player.targetTexture = null;
                _player.enabled = false;
                _player.url = "";
            }
            catch (Exception e)
            {
                Plugin.Warn(e.Message);
                Destroy(_player);
                _player = null;
            }
        }
        _assets.ReleaseAll();
    }

    internal void OnEnteredMatch()
    {
        enabled = false;
        _ready = false;
        var watch = Stopwatch.StartNew();
        Release();
        watch.Stop();
        _lastReleaseElapsedMs = watch.Elapsed.TotalMilliseconds;
    }

    private void OnDestroy() => Release();
}
