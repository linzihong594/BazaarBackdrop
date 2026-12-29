using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using BazaarBackdrop.Core;
using UnityEngine;
using UnityEngine.UI;
using static BazaarBackdrop.WorkshopArt;

namespace BazaarBackdrop;

internal sealed class PerfMonitor : MonoBehaviour
{
    private const float OverlayRefreshInterval = 0.5f;
    private const float MemoryRefreshInterval = 1.0f;
    private const int OverlayFontSize = 13;

    private readonly FrameWindow _window = new(240);
    private Plugin _plugin = null!;
    private LobbyBackdropController _background = null!;
    private WorkshopUiController _ui = null!;
    private Process? _process;
    private MemorySnapshot _lastMemory;
    private float _nextOverlayAt;
    private float _nextMemoryAt;
    private bool _inMatch;

    private GameObject? _overlayRoot;
    private Text? _overlayText;
    private Font? _overlayFont;

    internal bool InMatch => _inMatch;
    internal int SampleCount => _window.SampleCount;
    internal int SampleCapacity => _window.Capacity;
    internal PhasePerfSummary? LastLobbySummary { get; private set; }
    internal PhasePerfSummary? LastMatchSummary { get; private set; }

    internal void Init(Plugin plugin, LobbyBackdropController background, WorkshopUiController ui)
    {
        _plugin = plugin;
        _background = background;
        _ui = ui;
        try { _process = Process.GetCurrentProcess(); }
        catch (Exception e) { Plugin.Warn($"性能监控无法读取进程信息: {e.Message}"); }
        SyncOverlay();
    }

    private void Update()
    {
        // Zero per-frame allocations: only record deltaTime into the fixed ring buffer.
        _window.Record(Time.unscaledDeltaTime * 1000f);

        if (_plugin.Settings.ShowPerfOverlay && Time.unscaledTime >= _nextOverlayAt)
        {
            _nextOverlayAt = Time.unscaledTime + OverlayRefreshInterval;
            RefreshOverlayText();
        }
    }

    internal MemorySnapshot SampleMemory(bool force = false)
    {
        float now = Time.unscaledTime;
        if (!force && now < _nextMemoryAt) return _lastMemory;
        _nextMemoryAt = now + MemoryRefreshInterval;

        long workingSet = 0, privateMem = 0;
        if (_process != null)
        {
            try
            {
                _process.Refresh();
                workingSet = _process.WorkingSet64;
                privateMem = _process.PrivateMemorySize64;
            }
            catch (Exception)
            {
                workingSet = 0;
                privateMem = 0;
            }
        }
        long managed = 0;
        try { managed = GC.GetTotalMemory(false); }
        catch (Exception) { managed = 0; }

        _lastMemory = new MemorySnapshot(workingSet, privateMem, managed);
        return _lastMemory;
    }

    internal BackdropRuntimeSnapshot CaptureBackdrop() => _background.CaptureStats(_ui.ThumbnailGpuBytes);

    internal FrameStats ComputeFrames() => _window.Compute();

    internal void OnEnteredLobby()
    {
        if (!_inMatch) return;
        if (_window.SampleCount > 0)
        {
            var mem = SampleMemory(force: true);
            var backdrop = CaptureBackdrop();
            LastMatchSummary = new PhasePerfSummary(
                PhaseName: "对局",
                BackdropFile: backdrop.SelectedFile,
                Frames: _window.Compute(),
                BackdropGpuBytes: backdrop.BackdropGpuBytes,
                WorkingSetBytes: mem.WorkingSetBytes,
                ReleaseElapsedMs: backdrop.LastReleaseElapsedMs,
                CapturedAtUtc: DateTimeOffset.UtcNow);
        }
        _inMatch = false;
        _window.Reset();
        if (_plugin.Settings.ShowPerfOverlay) RefreshOverlayText();
    }

    internal void OnEnteredMatch(double releaseElapsedMs, BackdropRuntimeSnapshot preReleaseSnapshot)
    {
        if (_inMatch) return;
        if (_window.SampleCount > 0)
        {
            var mem = SampleMemory(force: true);
            LastLobbySummary = new PhasePerfSummary(
                PhaseName: "大厅",
                BackdropFile: preReleaseSnapshot.SelectedFile,
                Frames: _window.Compute(),
                BackdropGpuBytes: preReleaseSnapshot.BackdropGpuBytes,
                WorkingSetBytes: mem.WorkingSetBytes,
                ReleaseElapsedMs: releaseElapsedMs,
                CapturedAtUtc: DateTimeOffset.UtcNow);
        }
        _inMatch = true;
        _window.Reset();
        if (_plugin.Settings.ShowPerfOverlay) RefreshOverlayText();
    }

    internal void ResetSamples()
    {
        _window.Reset();
        if (_plugin.Settings.ShowPerfOverlay) RefreshOverlayText();
    }

    internal string BuildReportText()
    {
        var backdrop = CaptureBackdrop();
        var frames = _window.Compute();
        var mem = SampleMemory(force: true);
        string resolution = $"{Screen.width}×{Screen.height}";
        return PerfReportFormatter.FormatReport(
            Plugin.PluginVersion,
            resolution,
            _inMatch,
            backdrop,
            frames,
            mem,
            LastLobbySummary,
            LastMatchSummary);
    }

    internal string ExportReportFile()
    {
        string dir = Path.GetDirectoryName(_plugin.PluginDllPath)!;
        Directory.CreateDirectory(dir);
        string fileName = $"BazaarBackdrop-perf-{DateTime.Now:yyyyMMdd-HHmmss}.txt";
        string fullPath = Path.Combine(dir, fileName);
        File.WriteAllText(fullPath, BuildReportText(), new UTF8Encoding(false));
        return fileName;
    }

    internal void SyncOverlay()
    {
        if (_plugin == null) return;
        if (_plugin.Settings.ShowPerfOverlay)
        {
            EnsureOverlay();
            _overlayRoot!.SetActive(true);
            _nextOverlayAt = 0f;
            RefreshOverlayText();
        }
        else
        {
            DestroyOverlay();
        }
    }

    private void EnsureOverlay()
    {
        if (_overlayRoot != null) return;
        _overlayFont = Font.CreateDynamicFontFromOSFont(
            new[] { "Microsoft YaHei", "SimHei", "SimSun", "Arial" }, 16);

        // Separate ScreenSpaceOverlay Canvas with NO GraphicRaycaster and NO UI.Button
        // so it never intercepts clicks or triggers BPP's button obstacle scanner.
        var canvasRect = Rect(transform, "BazaarBackdrop_PerfHUD");
        var canvas = canvasRect.gameObject.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 26;
        var scaler = canvasRect.gameObject.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

        var pillRect = Rect(canvasRect, "Pill");
        pillRect.anchorMin = pillRect.anchorMax = pillRect.pivot = Vector2.up;
        pillRect.anchoredPosition = new Vector2(20f, -18f);

        var bg = pillRect.gameObject.AddComponent<Image>();
        bg.sprite = UiSprites.RoundedRect;
        bg.type = Image.Type.Sliced;
        bg.color = new Color(.045f, .055f, .085f, .86f);
        bg.raycastTarget = false;

        int lift = Mathf.RoundToInt(OverlayFontSize * .18f);
        var row = pillRect.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.padding = new RectOffset(14, 14, 0, lift * 2);
        row.childAlignment = TextAnchor.MiddleLeft;
        row.childControlWidth = true;
        row.childControlHeight = false;
        row.childForceExpandWidth = row.childForceExpandHeight = false;

        var fitter = pillRect.gameObject.AddComponent<ContentSizeFitter>();
        fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

        var minSize = pillRect.gameObject.AddComponent<LayoutElement>();
        minSize.minHeight = minSize.preferredHeight = 30f;

        var borderRect = Rect(pillRect, "Border");
        borderRect.anchorMin = Vector2.zero;
        borderRect.anchorMax = Vector2.one;
        borderRect.offsetMin = borderRect.offsetMax = Vector2.zero;
        borderRect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        var border = borderRect.gameObject.AddComponent<Image>();
        border.sprite = UiSprites.RoundedBorder;
        border.type = Image.Type.Sliced;
        border.color = new Color(.87f, .73f, .47f, .42f);
        border.raycastTarget = false;

        var labelRect = Rect(pillRect, "Text", 0, 30f);
        var text = labelRect.gameObject.AddComponent<Text>();
        text.font = _overlayFont;
        text.fontSize = OverlayFontSize;
        text.resizeTextForBestFit = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.supportRichText = false;
        text.alignment = TextAnchor.MiddleLeft;
        text.color = new Color(.95f, .92f, .84f);
        text.raycastTarget = false;

        _overlayRoot = canvasRect.gameObject;
        _overlayText = text;
    }

    private void RefreshOverlayText()
    {
        if (_overlayText == null) return;
        _overlayText.text = PerfReportFormatter.FormatOverlayLine(
            _inMatch, CaptureBackdrop(), _window.Compute(), SampleMemory());
    }

    private void DestroyOverlay()
    {
        if (_overlayRoot != null)
        {
            _overlayRoot.SetActive(false);
            Destroy(_overlayRoot);
            _overlayRoot = null;
            _overlayText = null;
        }
        if (_overlayFont != null)
        {
            Destroy(_overlayFont);
            _overlayFont = null;
        }
    }

    private void OnDestroy()
    {
        DestroyOverlay();
        _process?.Dispose();
        _process = null;
    }
}
