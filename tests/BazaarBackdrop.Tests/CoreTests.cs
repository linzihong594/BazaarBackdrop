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

public sealed class CatalogTests
{
    private static readonly string Sha = new('A', 64);
    private static readonly string Entry = $$"""
        {"id":"moon-1","title":"  月河  ","fileName":"Moon.MP4","size":1024,
         "sha256":"{{Sha}}","url":"https://example.org/moon?key=abc","thumbnailUrl":""}
        """;

    private static string Catalog(string entry) => "{\"schemaVersion\":1,\"items\":[" + entry + "]}";
    private static OnlineBackdropItem Parse(string entry) =>
        Assert.Single(BackdropCatalog.ParseCatalog(Catalog(entry)).Items);

    [Fact]
    public void ValidCatalog()
    {
        var item = Parse(Entry);
        Assert.Equal("月河", item.Title);
        Assert.Equal(Sha.ToLowerInvariant(), item.Sha256);
        Assert.Equal(BackdropMediaKind.Video, item.Kind);
        Assert.Equal((0, 0, 0), (item.Width, item.Height, item.DurationSeconds));
        var full = Entry.Replace("Moon.MP4", "sky.WeBp").Replace("1024", "125829120")
            .Replace("\"thumbnailUrl\":\"\"", """
                "kind":"webp","width":7680,"height":4320,"durationSeconds":600,
                "thumbnailUrl":"https://example.org/preview.png"
                """);
        Assert.Equal(BackdropMediaKind.WebP, Parse(full).Kind);
        Assert.Equal(BackdropMediaKind.Image, Parse(Entry.Replace("Moon.MP4", "photo.JPEG")).Kind);
        Assert.Equal("2020-01-01T00:00:00Z", Parse(Entry.Replace("  月河  ", "2020-01-01T00:00:00Z")).Title);
        Assert.Empty(BackdropCatalog.ParseCatalog(Catalog("")).Items);
    }

    [Fact]
    public void RejectsMalformedCatalogs()
    {
        var entries = Enumerable.Range(0, 201).Select(i => Entry.Replace("moon-1", $"id{i}")).ToArray();
        Assert.Equal(200, BackdropCatalog.ParseCatalog(Catalog(string.Join(",", entries.Take(200)))).Items.Length);
        foreach (string json in new[] { "", "{", "[]", "{}", Catalog("null"), Catalog("") + "{}",
            Catalog("").Replace(":1", ":2"), Catalog("").Replace("[]", "{}"),
            Catalog(Entry + "," + Entry), Catalog(Entry.Replace("\"size\"", "\"size\":1024,\"size\"")),
            Catalog(string.Join(",", entries)) })
            Assert.Throws<InvalidDataException>(() => BackdropCatalog.ParseCatalog(json));
    }

    [Theory]
    [InlineData("moon-1", "_moon")]
    [InlineData("moon-1", "Moon")]
    [InlineData("moon-1", "moon\\n")]
    [InlineData("月河", "  ")]
    [InlineData("月河", "12345678901234567890123456789012345678901")]
    [InlineData("Moon.MP4", "../mine.mp4")]
    [InlineData("Moon.MP4", "dir\\\\mine.mp4")]
    [InlineData("Moon.MP4", "C:mine.mp4")]
    [InlineData("Moon.MP4", "bad?.mp4")]
    [InlineData("Moon.MP4", "mine.exe")]
    [InlineData("1024", "1023")]
    [InlineData("1024", "125829121")]
    [InlineData("1024", "1024.0")]
    [InlineData("1024", "9999999999999999999999999999")]
    [InlineData("1024", "1024,\"width\":7681")]
    [InlineData("1024", "1024,\"height\":-1")]
    [InlineData("1024", "1024,\"durationSeconds\":601")]
    [InlineData("1024", "1024,\"kind\":\"image\"")]
    [InlineData("AAAA", "XYZ1")]
    [InlineData("AAAA", "A")]
    [InlineData("https://", "http://")]
    [InlineData("https://", "https://user:pass@")]
    [InlineData("key=abc", "key=abc#frag")]
    [InlineData("\"thumbnailUrl\":\"\"", "\"thumbnailUrl\":\"http://example.org/a\"")]
    public void RejectsBadFields(string original, string replacement) =>
        Assert.Throws<InvalidDataException>(() => Parse(Entry.Replace(original, replacement)));

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(839680, "820 KB")]
    [InlineData(5138022, "4.9 MB")]
    [InlineData(125829120, "120 MB")]
    public void FormatsBinarySize(long size, string expected) =>
        Assert.Equal(expected, BackdropCatalog.FormatFileSize(size));

    [Fact]
    public void MatchesOnlyByLengthAndHashAndPreservesConflicts()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            byte[] bytes = new byte[1024];
            var item = Parse(Entry) with
            {
                Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()
            };
            string primary = Path.Combine(root.FullName, item.FileName);
            const string alternate = "Moon-moon-1.MP4";
            string? Installed() => BackdropCatalog.FindInstalledFileName(root.FullName, item);
            string Target() => BackdropCatalog.ResolveDownloadTargetFileName(root.FullName, item);
            Assert.Null(Installed());
            Assert.Equal(item.FileName, Target());
            File.WriteAllText(primary, "mine");
            Assert.Null(Installed());
            Assert.Equal(alternate, Target());
            Assert.Equal("mine", File.ReadAllText(primary));
            var other = new byte[1024];
            other[0] = 1;
            File.WriteAllBytes(primary, other);
            Assert.Null(Installed());
            Assert.Equal(alternate, Target());
            File.WriteAllBytes(Path.Combine(root.FullName, Target()), bytes);
            Assert.Equal(alternate, Installed());
            Assert.Equal(other, File.ReadAllBytes(primary));
            File.WriteAllBytes(primary, bytes);
            Assert.Equal(item.FileName, Target());
            Assert.Equal(item.FileName, Installed());
            Assert.Throws<InvalidDataException>(() => BackdropCatalog.ResolveDownloadTargetFileName(
                root.FullName, item with { Id = "../escape" }));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CatalogUrlClonesAndNormalizes()
    {
        var config = new BackdropConfig();
        Assert.Equal(BackdropConfig.DefaultCatalogUrl, config.CatalogUrl);
        config.CatalogUrl = "https://example.org/catalog.json";
        var copy = config.Clone();
        copy.Normalize();
        Assert.Equal(config.CatalogUrl, copy.CatalogUrl);
        foreach (var invalid in new[] { "", "http://example.org", "https://user@example.org", "https://example.org/?q" })
        {
            copy.CatalogUrl = invalid;
            copy.Normalize();
            Assert.Equal(BackdropConfig.DefaultCatalogUrl, copy.CatalogUrl);
        }
    }
}

public sealed class PerfTests
{
    private static BackdropRuntimeSnapshot MakeBackdrop(
        string file = "4k-loop.mp4",
        bool active = true,
        bool video = true,
        int sw = 3840,
        int sh = 2160,
        int rw = 1920,
        int rh = 1080,
        double fps = 60,
        double duration = 10,
        long size = 25_000_000,
        long gpu = 8_294_400,
        string error = "") =>
        new(file, video ? BackdropMediaKind.Video : BackdropMediaKind.Image,
            active, video, active && video, active && video,
            sw, sh, rw, rh, 1920, 1080, fps, duration, size,
            42.5, 3.2, gpu, 2_000_000, error);

    [Fact]
    public void FrameWindowHandlesEmptySingleConstantAndReset()
    {
        var w = new FrameWindow(240);
        Assert.Equal(240, w.Capacity);
        Assert.Equal(0, w.SampleCount);
        Assert.Equal(default, w.Compute());

        w.Record(16.6667f);
        var single = w.Compute();
        Assert.Equal(1, single.SampleCount);
        Assert.InRange(single.CurrentFps, 59.5f, 60.5f);
        Assert.InRange(single.AvgFps, 59.5f, 60.5f);
        Assert.InRange(single.Low1PercentFps, 59.5f, 60.5f);
        Assert.Equal(0, single.Stutter33Count);
        Assert.Equal(0, single.Stutter50Count);

        w.Reset();
        Assert.Equal(0, w.SampleCount);
        for (int i = 0; i < 60; i++) w.Record(8.3333f);
        var s120 = w.Compute();
        Assert.Equal(60, s120.SampleCount);
        Assert.InRange(s120.AvgFps, 119f, 121f);
    }

    [Fact]
    public void FrameWindowDetectsSpikesStuttersWrapAroundAndRejectsInvalid()
    {
        var w = new FrameWindow(240);
        w.Record(0f);
        w.Record(-5f);
        w.Record(float.NaN);
        w.Record(float.PositiveInfinity);
        Assert.Equal(0, w.SampleCount);

        // Record 260 samples so the first 20 (including an old 90ms spike) wrap out.
        w.Record(90f);
        for (int i = 0; i < 237; i++) w.Record(10f);
        w.Record(40f);
        w.Record(60f);
        w.Record(9999f); // clamped to 5000f

        var stats = w.Compute();
        Assert.Equal(240, stats.SampleCount);
        Assert.Equal(5000f, stats.MaxFrameMs);
        Assert.Equal(3, stats.Stutter33Count);
        Assert.Equal(2, stats.Stutter50Count);
        Assert.True(stats.Low1PercentFps < 1f);
        Assert.InRange(stats.CurrentFps, 0.19f, 0.21f);
    }

    [Fact]
    public void BackdropSnapshotComputes4KDownscaleAndBitrate()
    {
        var downscaled = MakeBackdrop();
        Assert.True(downscaled.Is4KSource);
        Assert.True(downscaled.IsDownscaled);
        Assert.Equal(20.0, downscaled.EstimatedBitrateMbps, 3);

        var qhdNative = MakeBackdrop(sw: 2560, sh: 1440, rw: 2560, rh: 1440, duration: 0);
        Assert.True(qhdNative.Is4KSource);
        Assert.False(qhdNative.IsDownscaled);
        Assert.Equal(0.0, qhdNative.EstimatedBitrateMbps);

        var fhd = MakeBackdrop(sw: 1920, sh: 1080, rw: 1920, rh: 1080);
        Assert.False(fhd.Is4KSource);
        Assert.False(fhd.IsDownscaled);
    }

    [Fact]
    public void FormatterFormatsBytesAdviceOverlayAndRedactsPaths()
    {
        Assert.Equal("0 B", PerfReportFormatter.FormatBytes(-5));
        Assert.Equal("0 B", PerfReportFormatter.FormatBytes(0));
        Assert.Equal("512 B", PerfReportFormatter.FormatBytes(512));
        Assert.Equal("2.0 KB", PerfReportFormatter.FormatBytes(2048));
        Assert.Equal("8.0 MB", PerfReportFormatter.FormatBytes(8 * 1024 * 1024));
        Assert.Equal("1.50 GB", PerfReportFormatter.FormatBytes((long)(1.5 * 1024 * 1024 * 1024)));

        var mem = new MemorySnapshot(1_900_000_000, 2_100_000_000, 120_000_000);
        var frames = new FrameStats(120, 118, 115, 38, 8.7f, 62f, 4, 3);
        var matchOk = new PhasePerfSummary("对局", "4k-loop.mp4", frames, 0, 1_750_000_000, 4.1, DateTimeOffset.UtcNow);
        var matchLeak = matchOk with { BackdropGpuBytes = 8_294_400 };

        var downscaled = MakeBackdrop(file: @"C:\Users\alice\Videos\4k-loop.mp4");
        string adviceDown = PerfReportFormatter.EvaluateAdvice(downscaled, frames, matchOk);
        Assert.Contains("自动缩放", adviceDown);
        Assert.Contains("码率偏高", adviceDown);
        Assert.Contains("恢复原版", adviceDown);
        Assert.Contains("已清零", adviceDown);

        var native = MakeBackdrop(rw: 3840, rh: 2160, gpu: 33_177_600);
        string adviceNative = PerfReportFormatter.EvaluateAdvice(native, frames, matchLeak);
        Assert.Contains("原生高分", adviceNative);
        Assert.Contains("仍检测到背景显存", adviceNative);

        var overlayLobby = PerfReportFormatter.FormatOverlayLine(false, downscaled, frames, mem);
        Assert.Contains("大厅", overlayLobby);
        Assert.Contains("4K→1080p", overlayLobby);
        var overlayMatch = PerfReportFormatter.FormatOverlayLine(true, downscaled with { BackdropGpuBytes = 0, ThumbnailGpuBytes = 0 }, frames, mem);
        Assert.Contains("对局", overlayMatch);
        Assert.Contains("插件显存 0 B", overlayMatch);

        var report = PerfReportFormatter.FormatReport("0.1.7", "1920×1080", false, downscaled, frames, mem, null, matchOk);
        Assert.Contains("4k-loop.mp4", report);
        Assert.DoesNotContain(@"C:\Users\alice", report);
        Assert.DoesNotContain("alice", report);
    }

    [Fact]
    public void ShowPerfOverlayDefaultsFalseAndIsBackwardCompatible()
    {
        var root = Directory.CreateTempSubdirectory("BackdropPerf-");
        try
        {
            var path = Path.Combine(root.FullName, "config.json");
            Assert.False(new BackdropConfig().ShowPerfOverlay);

            File.WriteAllText(path, "{\"SelectedFile\":\"old.mp4\",\"DimOpacity\":0.2}");
            var legacy = BackdropConfigStore.Load(path);
            Assert.Equal("old.mp4", legacy.SelectedFile);
            Assert.False(legacy.ShowPerfOverlay);

            legacy.ShowPerfOverlay = true;
            BackdropConfigStore.Save(path, legacy);
            Assert.True(BackdropConfigStore.Load(path).ShowPerfOverlay);
        }
        finally { root.Delete(true); }
    }
}
