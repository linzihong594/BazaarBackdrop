using BazaarBackdrop.Core;
using Xunit;

namespace BazaarBackdrop.Tests;

public sealed class FileTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("Backdrop-").FullName;
    private string FileAt(string name) => Path.Combine(_root, name);
    public void Dispose() => Directory.Delete(_root, true);

    [Theory]
    [InlineData("  Moon.river  .mp4", "Moon.river")]
    [InlineData("Dawn", "Dawn")]
    [InlineData("月河夜影.webp", "月河夜影")]
    [InlineData("abcdefghijklmnopqrstuvwxy.jpg", "abcdefghijklmnopqrstuvw…")]
    public void DisplayNameStripsOnlyExtensionAndTrims(string file, string expected) =>
        Assert.Equal(expected, BackdropLibrary.DisplayName(file));

    [Theory]
    [InlineData("星尘秘境.png", 4, "星尘秘境")]
    [InlineData("星尘秘境夜景.png", 4, "星尘秘…")]
    [InlineData("星尘秘境.png", 3, "星尘秘境")]
    [InlineData("夜空🌙漫游.mp4", 4, "夜空…")]
    public void DisplayNameHonorsLimit(string file, int limit, string expected) =>
        Assert.Equal(expected, BackdropLibrary.DisplayName(file, limit));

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

public sealed class UpdaterTests
{
    private const string Feed = "https://example.org/releases/latest/backdrop-update.json";
    private const string Dll = "BazaarBackdrop.dll";
    private static readonly string Hash = new('A', 64);

    private static string Manifest(string version = "0.1.1", long size = 1024, string notes = " 更新说明 ") =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            schemaVersion = 1, version, file = Dll, size, sha256 = Hash, notes
        });

    [Fact]
    public void ManifestNormalizesTextAndAcceptsSizeLimits()
    {
        var m = BackdropUpdater.ParseManifest(Manifest(" 0.1.1 "));
        Assert.Equal(new UpdateManifest(1, "0.1.1", Dll, 1024, Hash.ToLowerInvariant(), "更新说明"), m);
        var max = BackdropUpdater.ParseManifest(Manifest("1.2.3.4", 16 * 1024 * 1024, "  " + new string('中', 501)));
        Assert.Equal(new string('中', 500), max.Notes);
        Assert.Equal("1.2.3.4", max.Version);
    }

    [Theory]
    [InlineData("schemaVersion\":1", "schemaVersion\":2")]
    [InlineData("schemaVersion\":1", "schemaVersion\":\"1\"")]
    [InlineData("BazaarBackdrop.dll", "../BazaarBackdrop.dll")]
    [InlineData("BazaarBackdrop.dll", "BazaarBackdrop.DLL")]
    [InlineData("AAAA", "AAAz")]
    [InlineData("AAAA", "AAA")]
    [InlineData("AAAA", "AAAAA")]
    [InlineData("1024", "1023")]
    [InlineData("1024", "16777217")]
    [InlineData("1024", "999999999999999999999999999")]
    [InlineData("1024", "1024.0")]
    [InlineData("0.1.1", "1.2")]
    [InlineData("0.1.1", "1.2.3.4.5")]
    [InlineData("0.1.1", "v0.1.1")]
    [InlineData("0.1.1", "1.+2.3")]
    [InlineData("0.1.1", "2147483648.2.3")]
    public void RejectsInvalidManifestFields(string from, string to) =>
        Assert.Throws<InvalidDataException>(() => BackdropUpdater.ParseManifest(Manifest().Replace(from, to)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("not json")]
    [InlineData("{\"version\":")]
    public void RejectsInvalidJson(string? json) =>
        Assert.Throws<InvalidDataException>(() => BackdropUpdater.ParseManifest(json!));

    [Theory]
    [InlineData("0.1.0", "0.1.0.0", false)]
    [InlineData("0.1.0.0", "0.1.0", false)]
    [InlineData("0.1.0", "0.1.0.1", true)]
    [InlineData("0.1.0", "0.1.1", true)]
    [InlineData("0.1.0", "0.2.0", true)]
    [InlineData("0.2.0", "0.1.9", false)]
    [InlineData("0.9.0", "0.10.0", true)]
    [InlineData("invalid", "1.0.0", false)]
    [InlineData("0.1.0", "invalid", false)]
    public void ComparesNumericVersions(string current, string latest, bool expected) =>
        Assert.Equal(expected, BackdropUpdater.IsNewerVersion(current, latest));

    [Fact]
    public void ResolvesOnlyPluginSibling()
    {
        Assert.Equal("https://example.org/releases/latest/BazaarBackdrop.dll",
            BackdropUpdater.ResolveDownloadUri(Feed, Dll).AbsoluteUri);
        Assert.Throws<InvalidDataException>(() => BackdropUpdater.ResolveDownloadUri(Feed, "other.dll"));
        Assert.Throws<InvalidDataException>(() => BackdropUpdater.ResolveDownloadUri(Feed, "../" + Dll));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("relative.json")]
    [InlineData("https://")]
    [InlineData("http://example.org/feed")]
    [InlineData("https://user:pass@example.org/feed")]
    [InlineData("https://@example.org/feed")]
    [InlineData("https://example.org/feed?q=1")]
    [InlineData("https://example.org/feed#part")]
    public void InvalidFeedsAreRejectedAndReset(string? url)
    {
        var config = new BackdropConfig { UpdateFeedUrl = url! };
        config.Normalize();
        Assert.Equal(BackdropConfig.DefaultUpdateFeedUrl, config.UpdateFeedUrl);
        Assert.Throws<InvalidDataException>(() => BackdropUpdater.ResolveDownloadUri(url!, Dll));
    }

    [Fact]
    public void FeedSurvivesNormalizationAndClone()
    {
        var config = new BackdropConfig();
        Assert.Equal(BackdropConfig.DefaultUpdateFeedUrl, config.UpdateFeedUrl);
        config.UpdateFeedUrl = Feed;
        config.Normalize();
        var copy = config.Clone();
        config.UpdateFeedUrl = "";
        Assert.Equal(Feed, copy.UpdateFeedUrl);
    }

    [Fact]
    public void EncodedHelperUsesVerifiedManifestAndGuardedReplacement()
    {
        var script = BackdropUpdater.BuildApplyScript();
        var encoded = BackdropUpdater.EncodePowerShellCommand(script);
        Assert.Equal(script, System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(encoded)));
        foreach (var required in new[]
        {
            "$env:BBD_UPDATE_MANIFEST", "$env:BBD_UPDATE_HASH", "ToBase64String", "ReparsePoint",
            "GetDirectoryName", "Get-Process -Id $m.waitPid", "AddSeconds(3600)", "Milliseconds 500",
            "Get-FileHash", "SHA256", "-ine $m.expectedSha256", ".bak", "Copy($backup, $target",
            "-lt 20", "Milliseconds 350", "^bazaar-backdrop-update-[0-9a-fA-F]{32}$", "Delete($manifestPath)"
        }) Assert.Contains(required, script);
        Assert.DoesNotContain("Stop-Process", script);
        Assert.DoesNotContain("-Recurse", script);
        Assert.True(script.IndexOf("Get-Process", StringComparison.Ordinal) < script.IndexOf("Get-FileHash", StringComparison.Ordinal));
    }
}
