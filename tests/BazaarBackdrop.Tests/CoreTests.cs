using BazaarBackdrop.Core;
using Xunit;

namespace BazaarBackdrop.Tests;

public sealed class FileTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("Backdrop-").FullName;
    private string FileAt(string name) => Path.Combine(_root, name);
    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void DefaultsAndCloneAreIndependent()
    {
        var c = new BackdropConfig();
        Assert.Equal("", c.SelectedFile);
        Assert.Equal(BackdropFitMode.Cover, c.FitMode);
        Assert.Equal(StaticMotionMode.None, c.StaticMotion);
        Assert.Equal(.15f, c.DimOpacity);
        Assert.Equal((1920, 1080), (c.MaxVideoWidth, c.MaxVideoHeight));
        Assert.True(c.ReleaseOnMatchEnter);
        var copy = c.Clone();
        copy.SelectedFile = "new.mp4";
        Assert.Equal("", c.SelectedFile);
    }

    [Theory]
    [InlineData(-1, 0, 320, 180)]
    [InlineData(5000, .75f, 3840, 2160)]
    public void NormalizeClampsAndRepairsEnums(int input, float opacity, int w, int h)
    {
        var c = new BackdropConfig
        {
            MaxVideoHeight = input, MaxVideoWidth = input, DimOpacity = input,
            StaticMotion = (StaticMotionMode)19, FitMode = (BackdropFitMode)22, SelectedFile = null!
        };
        c.Normalize();
        Assert.Equal((w, h, opacity), (c.MaxVideoWidth, c.MaxVideoHeight, c.DimOpacity));
        Assert.Equal("", c.SelectedFile);
        Assert.Equal(StaticMotionMode.None, c.StaticMotion);
        Assert.Equal(BackdropFitMode.Cover, c.FitMode);
        c.DimOpacity = float.NaN;
        c.Normalize();
        Assert.Equal(.15f, c.DimOpacity);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{oops")]
    [InlineData("{\"FitMode\":\"Unknown\"}")]
    public void BadConfigWarnsAndDefaults(string? data)
    {
        string path = FileAt("config.json");
        if (data != null) File.WriteAllText(path, data);
        var warnings = new List<string>();
        Assert.Equal(.15f, BackdropConfigStore.Load(path, warnings.Add).DimOpacity);
        Assert.Single(warnings);
    }

    [Fact]
    public void AtomicReplacementLeavesOldReaderIntactAndNoTemporaryFile()
    {
        var path = FileAt("settings.json");
        BackdropConfigStore.Save(path, new() { SelectedFile = "first.jpg" });
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete));
        BackdropConfigStore.Save(path, new()
        {
            SelectedFile = "星空.png", StaticMotion = StaticMotionMode.Parallax,
            FitMode = BackdropFitMode.Contain, DimOpacity = 3
        });
        Assert.Contains("first.jpg", reader.ReadToEnd());
        var json = File.ReadAllText(path);
        Assert.Contains("\"Contain\"", json);
        Assert.Contains("\"Parallax\"", json);
        var loaded = BackdropConfigStore.Load(path);
        Assert.Equal("星空.png", loaded.SelectedFile);
        Assert.Equal(.75f, loaded.DimOpacity);
        Assert.Equal(StaticMotionMode.Parallax, loaded.StaticMotion);
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void ScanIsShallowNaturalCaseInsensitiveAndTyped()
    {
        foreach (string name in new[] { "a10.JPG", "A2.pNg", "a1.jPeG", "B.MP4", "c.WeBP", "other.gif", "x.mov" })
            File.WriteAllText(FileAt(name), "123");
        Directory.CreateDirectory(FileAt("inner"));
        File.WriteAllText(FileAt("inner/hidden.jpg"), "");
        var items = BackdropLibrary.Scan(_root);
        Assert.Equal(new[] { "a1.jPeG", "A2.pNg", "a10.JPG", "B.MP4", "c.WeBP" }, items.Select(i => i.FileName));
        Assert.Equal(BackdropMediaKind.Image, items[0].Kind);
        Assert.Equal(BackdropMediaKind.Video, items[3].Kind);
        Assert.Equal(BackdropMediaKind.WebP, items[4].Kind);
        Assert.All(items, item =>
        {
            Assert.Equal(3, item.SizeBytes);
            Assert.Equal(DateTimeKind.Utc, item.LastWriteUtc.Kind);
            Assert.Equal(item.FullPath, BackdropLibrary.ResolveSafeFile(_root, item.FileName));
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("a..png")]
    [InlineData("../a.png")]
    [InlineData(@"..\a.png")]
    [InlineData(@"C:\a.png")]
    [InlineData("a.png:stream.jpg")]
    [InlineData("/a.png")]
    [InlineData("./a.png")]
    [InlineData("file.txt")]
    [InlineData("missing.png")]
    public void RejectsUnsafeNames(string name)
    {
        foreach (var file in new[] { "file.txt", "a.png", "a..png" }) File.WriteAllText(FileAt(file), "");
        Assert.Null(BackdropLibrary.ResolveSafeFile(_root, name));
        Assert.Null(BackdropLibrary.ResolveSafeFile(_root, FileAt("a.png")));
    }

    [Fact]
    public void IgnoresLinksEvenWhenTargetIsInFolder()
    {
        File.WriteAllText(FileAt("original.png"), "data");
        try { File.CreateSymbolicLink(FileAt("alias.png"), FileAt("original.png")); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return; }
        Assert.Null(BackdropLibrary.ResolveSafeFile(_root, "alias.png"));
        Assert.Equal("original.png", Assert.Single(BackdropLibrary.Scan(_root)).FileName);
    }
}

public sealed class MathTests
{
    [Theory]
    [InlineData(16, 9, 16, 9)]
    [InlineData(32, 9, 9, 16)]
    [InlineData(9, 16, 21, 9)]
    [InlineData(4, 3, 3, 2)]
    public void MotionNeverExposesEdgesOrStretchesPixels(float w, float h, float tw, float th)
    {
        foreach (var motion in Enum.GetValues<StaticMotionMode>())
        for (int i = -100; i < 200; i++)
        {
            var uv = BackdropMath.ComputeStaticUv(w, h, tw, th, BackdropFitMode.Cover, motion, i / 3f);
            Assert.InRange(uv.X, 0, 1 - uv.Width);
            Assert.InRange(uv.Y, 0, 1 - uv.Height);
            Assert.Equal(w / h, uv.Width * tw / (uv.Height * th), 5);
            Assert.Equal(new UvRect(0, 0, 1, 1),
                BackdropMath.ComputeStaticUv(w, h, tw, th, BackdropFitMode.Contain, motion, i));
        }
        var (sx, sy) = BackdropMath.ComputeContainScale(w, h, tw, th);
        Assert.Equal(1, Math.Max(sx, sy));
        Assert.True(Math.Min(sx, sy) > 0);
        Assert.Equal(tw / th, w * sx / (h * sy), 5);
    }

    [Fact]
    public void CenterCropAndMotionAmplitudes()
    {
        Assert.Equal(new UvRect(.25f, 0, .5f, 1),
            BackdropMath.ComputeStaticUv(1, 1, 2, 1, BackdropFitMode.Cover, StaticMotionMode.None, 0));
        UvRect At(StaticMotionMode m, float t) => BackdropMath.ComputeStaticUv(1, 1, 1, 1, BackdropFitMode.Cover, m, t);
        Assert.Equal(1, At(StaticMotionMode.Breathing, 0).Width);
        Assert.Equal(1 / 1.03f, At(StaticMotionMode.Breathing, MathF.PI / .6f).Width, 5);
        var start = At(StaticMotionMode.Parallax, 0);
        Assert.Equal(.012f, At(StaticMotionMode.Parallax, MathF.PI / .64f).X - start.X, 5);
        Assert.Equal(.008f, At(StaticMotionMode.Parallax, MathF.PI / .42f).Y - start.Y, 5);
    }

    [Theory]
    [InlineData(3840, 2160, 1920, 1080)]
    [InlineData(1080, 1920, 608, 1080)]
    [InlineData(640, 360, 640, 360)]
    [InlineData(1, 0, 2, 2)]
    public void VideoFits(int w, int h, int expectedW, int expectedH)
    {
        Assert.Equal((expectedW, expectedH), BackdropMath.ComputeVideoTargetSize(w, h, 1920, 1080));
        var (x, y) = BackdropMath.ComputeVideoTargetSize(w, h, 999, 501);
        Assert.InRange(x, 2, 999);
        Assert.InRange(y, 2, 501);
        Assert.Equal(0, (x | y) & 1);
    }

    [Fact]
    public void GateOnlyReturnsForCurrentMatchOrExplicitLobby()
    {
        var state = new LobbyState();
        Assert.True(state.Probe(0));
        Assert.False(state.Probe(.499f));
        Assert.True(state.Probe(.5f));
        state.EnterMatch(8);
        state.EnterMatch(9);
        state.Returned(8);
        Assert.True(state.InMatch);
        Assert.False(state.Probe(99));
        state.Returned(9);
        Assert.True(state.Probe(99));
        state.EnterMatch(10);
        state.Returned();
        Assert.False(state.InMatch);
        Assert.True(state.Probe(99));
    }
}
