using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace BazaarBackdrop.Core;

public readonly record struct FrameStats(
    int SampleCount,
    float CurrentFps,
    float AvgFps,
    float Low1PercentFps,
    float AvgFrameMs,
    float MaxFrameMs,
    int Stutter33Count,
    int Stutter50Count);

public sealed class FrameWindow
{
    private const float MaxFrameDeltaMs = 5000f;
    private readonly float[] _samples;
    private readonly float[] _scratch;
    private int _head;
    private float _latest;

    public FrameWindow(int capacity = 240)
    {
        if (capacity < 10) capacity = 10;
        _samples = new float[capacity];
        _scratch = new float[capacity];
    }

    public int Capacity => _samples.Length;
    public int SampleCount { get; private set; }

    public void Record(float deltaMs)
    {
        if (float.IsNaN(deltaMs) || float.IsInfinity(deltaMs) || deltaMs <= 0f) return;
        float clamped = deltaMs > MaxFrameDeltaMs ? MaxFrameDeltaMs : deltaMs;
        _samples[_head] = clamped;
        _latest = clamped;
        _head = (_head + 1) % _samples.Length;
        if (SampleCount < _samples.Length) SampleCount++;
    }

    public void Reset()
    {
        SampleCount = 0;
        _head = 0;
        _latest = 0f;
    }

    public FrameStats Compute()
    {
        int count = SampleCount;
        if (count == 0) return default;

        double sum = 0.0;
        int stutter33 = 0;
        int stutter50 = 0;
        for (int i = 0; i < count; i++)
        {
            float ms = _samples[i];
            _scratch[i] = ms;
            sum += ms;
            if (ms > 33.33f) stutter33++;
            if (ms > 50f) stutter50++;
        }

        Array.Sort(_scratch, 0, count);
        float avgMs = (float)(sum / count);
        float maxMs = _scratch[count - 1];

        int worstCount = Math.Max(1, (int)Math.Ceiling(count * 0.01));
        double worstSum = 0.0;
        for (int i = count - worstCount; i < count; i++) worstSum += _scratch[i];
        float worstAvgMs = (float)(worstSum / worstCount);

        float currentFps = _latest > 0f ? 1000f / _latest : 0f;
        float avgFps = avgMs > 0f ? 1000f / avgMs : 0f;
        float low1Fps = worstAvgMs > 0f ? 1000f / worstAvgMs : 0f;

        return new FrameStats(count, currentFps, avgFps, low1Fps, avgMs, maxMs, stutter33, stutter50);
    }
}

public sealed record BackdropRuntimeSnapshot(
    string SelectedFile,
    BackdropMediaKind? MediaKind,
    bool IsActive,
    bool IsVideo,
    bool IsPlaying,
    bool IsPrepared,
    int SourceWidth,
    int SourceHeight,
    int RenderWidth,
    int RenderHeight,
    int MaxVideoWidth,
    int MaxVideoHeight,
    double VideoFps,
    double VideoDurationSeconds,
    long FileSizeBytes,
    double PrepareElapsedMs,
    double LastReleaseElapsedMs,
    long BackdropGpuBytes,
    long ThumbnailGpuBytes,
    string LastError)
{
    public bool Is4KSource => SourceWidth >= 2560 || SourceHeight >= 1440;

    public bool IsDownscaled =>
        IsVideo && SourceWidth > 0 && RenderWidth > 0 &&
        (RenderWidth < SourceWidth || RenderHeight < SourceHeight);

    public double EstimatedBitrateMbps =>
        FileSizeBytes > 0 && VideoDurationSeconds > 0
            ? FileSizeBytes * 8.0 / VideoDurationSeconds / 1_000_000.0
            : 0.0;
}

public readonly record struct MemorySnapshot(
    long WorkingSetBytes,
    long PrivateMemoryBytes,
    long ManagedHeapBytes);

public sealed record PhasePerfSummary(
    string PhaseName,
    string BackdropFile,
    FrameStats Frames,
    long BackdropGpuBytes,
    long WorkingSetBytes,
    double ReleaseElapsedMs,
    DateTimeOffset CapturedAtUtc);

public static class PerfReportFormatter
{
    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        if (bytes < 1024L) return $"{bytes} B";
        double value = bytes / 1024.0;
        if (value < 1024.0) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} KB", value);
        value /= 1024.0;
        if (value < 1024.0) return string.Format(CultureInfo.InvariantCulture, "{0:0.0} MB", value);
        value /= 1024.0;
        return string.Format(CultureInfo.InvariantCulture, "{0:0.00} GB", value);
    }

    public static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var clean = name.Replace('\r', ' ').Replace('\n', ' ').Trim();
        // Strip Windows and POSIX directory prefixes without throwing on unusual characters.
        int slash = Math.Max(clean.LastIndexOf('/'), clean.LastIndexOf('\\'));
        if (slash >= 0 && slash + 1 < clean.Length) clean = clean.Substring(slash + 1);
        else if (slash == clean.Length - 1) return "";
        return Path.GetFileName(clean);
    }

    public static string EvaluateAdvice(
        BackdropRuntimeSnapshot backdrop,
        FrameStats lobbyFrames,
        PhasePerfSummary? lastMatch)
    {
        var parts = new StringBuilder();

        void Append(string sentence)
        {
            if (parts.Length > 0) parts.Append(' ');
            parts.Append(sentence);
        }

        if (!string.IsNullOrWhiteSpace(backdrop.LastError))
            Append($"异常提示：{backdrop.LastError.Replace('\r', ' ').Replace('\n', ' ').Trim()}。");

        string safeFile = SanitizeFileName(backdrop.SelectedFile);
        if (!backdrop.IsActive && safeFile.Length == 0)
        {
            Append("当前使用原版大厅背景，可作为性能基准；切换回动态背景后点击「重置采样」即可做 A/B 对比。");
        }
        else if (backdrop.IsVideo && backdrop.Is4KSource)
        {
            if (backdrop.IsDownscaled)
                Append($"检测到高分视频源（{backdrop.SourceWidth}×{backdrop.SourceHeight}），已自动缩放到 {backdrop.RenderWidth}×{backdrop.RenderHeight} 渲染以降低显存压力，但解码器仍需硬解/软解原片。");
            else
                Append($"当前以原生高分纹理渲染（{backdrop.RenderWidth}×{backdrop.RenderHeight}），显存与采样带宽较高；如需更稳，可在配置中将 MaxVideoWidth/Height 设为 1920/1080。");
        }
        else if (backdrop.IsVideo && backdrop.IsPrepared)
        {
            Append($"当前视频 {backdrop.SourceWidth}×{backdrop.SourceHeight} → 渲染 {backdrop.RenderWidth}×{backdrop.RenderHeight}，解码管线正常。");
        }

        if (backdrop.IsVideo && backdrop.EstimatedBitrateMbps > 16.0)
            Append(string.Format(CultureInfo.InvariantCulture,
                "估算码率偏高（{0:0.0} Mbps），建议压制为 1080p 30fps H.264（4–8 Mbps）。",
                backdrop.EstimatedBitrateMbps));

        if (lobbyFrames.SampleCount >= 30 && (lobbyFrames.Low1PercentFps < 45f || lobbyFrames.Stutter50Count >= 3))
            Append(string.Format(CultureInfo.InvariantCulture,
                "检测到大厅帧 pacing 波动（1% Low {0:0} FPS，>50ms 卡顿 {1} 帧）；建议点击「恢复原版」对比，或转码为 1080p 30fps H.264。",
                lobbyFrames.Low1PercentFps, lobbyFrames.Stutter50Count));
        else if (lobbyFrames.SampleCount >= 30 && backdrop.IsActive)
            Append(string.Format(CultureInfo.InvariantCulture,
                "近期大厅帧率稳定（平均 {0:0} FPS，1% Low {1:0} FPS）。",
                lobbyFrames.AvgFps, lobbyFrames.Low1PercentFps));

        if (lastMatch != null)
        {
            if (lastMatch.BackdropGpuBytes == 0)
                Append($"最近一次对局背景显存已清零（释放耗时 {lastMatch.ReleaseElapsedMs.ToString("0.0", CultureInfo.InvariantCulture)} ms）。");
            else
                Append($"提示：最近一次对局仍检测到背景显存 {FormatBytes(lastMatch.BackdropGpuBytes)}，请反馈诊断报告。");
        }

        return parts.Length > 0 ? parts.ToString() : "正在收集采样数据，保持大厅运行几秒后即可查看 4K 诊断结论。";
    }

    public static string FormatOverlayLine(
        bool inMatch,
        BackdropRuntimeSnapshot backdrop,
        FrameStats frames,
        MemorySnapshot mem)
    {
        long totalPluginGpu = backdrop.BackdropGpuBytes + backdrop.ThumbnailGpuBytes;
        string phase = inMatch ? "对局" : "大厅";
        string fpsPart = frames.SampleCount > 0
            ? string.Format(CultureInfo.InvariantCulture,
                "FPS {0:0} · 1%Low {1:0} · Max {2:0}ms",
                frames.CurrentFps, frames.Low1PercentFps, frames.MaxFrameMs)
            : "FPS --";

        if (inMatch)
            return $"{phase} | {fpsPart} · 插件显存 {FormatBytes(totalPluginGpu)} | 内存 {FormatBytes(mem.WorkingSetBytes)}";

        string resTag = FormatCompactResolution(backdrop);
        return $"{phase} | {fpsPart} | {resTag} | 插件显存 {FormatBytes(totalPluginGpu)} | 内存 {FormatBytes(mem.WorkingSetBytes)}";
    }

    private static string FormatCompactResolution(BackdropRuntimeSnapshot b)
    {
        if (!b.IsActive && string.IsNullOrEmpty(b.SelectedFile)) return "原版";
        if (b.IsVideo && b.Is4KSource && b.IsDownscaled) return $"4K→{b.RenderHeight}p";
        if (b.IsVideo && b.Is4KSource) return "原生4K";
        if (b.IsVideo && b.RenderHeight > 0) return $"{b.RenderHeight}p视频";
        if (b.IsActive) return "静态图";
        return "加载中";
    }

    public static string FormatReport(
        string pluginVersion,
        string resolution,
        bool inMatch,
        BackdropRuntimeSnapshot backdrop,
        FrameStats currentFrames,
        MemorySnapshot mem,
        PhasePerfSummary? lastLobby,
        PhasePerfSummary? lastMatch)
    {
        var sb = new StringBuilder();
        string safeFile = SanitizeFileName(backdrop.SelectedFile);
        if (safeFile.Length == 0) safeFile = "(原版背景)";
        string phaseName = inMatch ? "对局" : "大厅";

        sb.AppendLine($"=== 背景工坊 BazaarBackdrop v{pluginVersion} 性能诊断报告 ===");
        sb.AppendLine($"生成时间 (UTC): {DateTimeOffset.UtcNow:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"当前阶段: {phaseName} | 窗口分辨率: {resolution}");
        sb.AppendLine();

        sb.AppendLine("[当前采样窗口]");
        AppendFrames(sb, currentFrames);
        sb.AppendLine();

        sb.AppendLine("[当前背景与解码]");
        sb.AppendLine($"文件: {safeFile}");
        sb.AppendLine($"类型: {(backdrop.IsVideo ? "MP4 视频" : backdrop.IsActive ? "静态图片" : "原版/未启用")} | 状态: {(backdrop.IsActive ? (backdrop.IsVideo ? (backdrop.IsPlaying ? "播放中" : backdrop.IsPrepared ? "已就绪" : "准备中") : "已显示") : "未启用")}");
        if (backdrop.SourceWidth > 0 && backdrop.SourceHeight > 0)
        {
            string fpsInfo = backdrop.VideoFps > 0 ? string.Format(CultureInfo.InvariantCulture, " @ {0:0.##} fps", backdrop.VideoFps) : "";
            sb.AppendLine($"源分辨率: {backdrop.SourceWidth}×{backdrop.SourceHeight}{fpsInfo}");
        }
        if (backdrop.RenderWidth > 0 && backdrop.RenderHeight > 0)
            sb.AppendLine($"渲染纹理: {backdrop.RenderWidth}×{backdrop.RenderHeight}（上限 {backdrop.MaxVideoWidth}×{backdrop.MaxVideoHeight}{(backdrop.IsDownscaled ? "，已自动降采样" : "")}）");
        if (backdrop.FileSizeBytes > 0)
        {
            string bitrate = backdrop.EstimatedBitrateMbps > 0
                ? string.Format(CultureInfo.InvariantCulture, " | 估算码率 {0:0.0} Mbps", backdrop.EstimatedBitrateMbps)
                : "";
            sb.AppendLine($"文件大小: {FormatBytes(backdrop.FileSizeBytes)}{bitrate}");
        }
        if (backdrop.PrepareElapsedMs > 0)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "准备耗时: {0:0.0} ms", backdrop.PrepareElapsedMs));
        if (backdrop.LastReleaseElapsedMs > 0)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "最近释放耗时: {0:0.0} ms", backdrop.LastReleaseElapsedMs));
        if (!string.IsNullOrWhiteSpace(backdrop.LastError))
            sb.AppendLine($"最近错误: {backdrop.LastError.Replace('\r', ' ').Replace('\n', ' ').Trim()}");
        sb.AppendLine();

        sb.AppendLine("[显存与内存]");
        sb.AppendLine($"插件背景显存: {FormatBytes(backdrop.BackdropGpuBytes)}");
        sb.AppendLine($"工坊缩略图显存: {FormatBytes(backdrop.ThumbnailGpuBytes)}");
        sb.AppendLine($"进程工作集: {FormatBytes(mem.WorkingSetBytes)} | 私有内存: {FormatBytes(mem.PrivateMemoryBytes)} | 托管堆: {FormatBytes(mem.ManagedHeapBytes)}");
        sb.AppendLine();

        if (lastLobby != null || lastMatch != null)
        {
            sb.AppendLine("[大厅 vs 对局对比]");
            if (lastLobby != null) AppendPhase(sb, lastLobby);
            if (lastMatch != null) AppendPhase(sb, lastMatch);
            sb.AppendLine();
        }

        sb.AppendLine("[诊断建议]");
        sb.AppendLine(EvaluateAdvice(backdrop, inMatch && lastLobby != null ? lastLobby.Frames : currentFrames, lastMatch));
        return sb.ToString();
    }

    private static void AppendFrames(StringBuilder sb, FrameStats f)
    {
        if (f.SampleCount == 0)
        {
            sb.AppendLine("样本数: 0（尚无数据）");
            return;
        }
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "样本数: {0} | 实时 {1:0.0} FPS | 平均 {2:0.0} FPS | 1% Low {3:0.0} FPS",
            f.SampleCount, f.CurrentFps, f.AvgFps, f.Low1PercentFps));
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "平均帧耗时 {0:0.0} ms | 最大帧耗时 {1:0.0} ms | >33ms: {2} 帧 | >50ms: {3} 帧",
            f.AvgFrameMs, f.MaxFrameMs, f.Stutter33Count, f.Stutter50Count));
    }

    private static void AppendPhase(StringBuilder sb, PhasePerfSummary s)
    {
        string file = SanitizeFileName(s.BackdropFile);
        if (file.Length == 0) file = "(原版背景)";
        string release = s.ReleaseElapsedMs > 0
            ? string.Format(CultureInfo.InvariantCulture, " | 释放 {0:0.0} ms", s.ReleaseElapsedMs)
            : "";
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "- {0} ({1}): 平均 {2:0.0} FPS | 1% Low {3:0.0} FPS | 最大 {4:0.0} ms | 插件显存 {5} | 内存 {6}{7}",
            s.PhaseName, file, s.Frames.AvgFps, s.Frames.Low1PercentFps, s.Frames.MaxFrameMs,
            FormatBytes(s.BackdropGpuBytes), FormatBytes(s.WorkingSetBytes), release));
    }
}
