using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarBackdrop.Core;

public sealed record UpdateManifest(int SchemaVersion, string Version, string File, long Size, string Sha256, string Notes);
public sealed record UpdateApplyManifest(int WaitPid, string StagedDll, string TargetDll, string ExpectedSha256);

public static class BackdropUpdater
{
    private const string DllName = "BazaarBackdrop.dll";

    public static UpdateManifest ParseManifest(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("更新清单为空");
        try
        {
            using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
            var obj = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read()) throw new InvalidDataException("更新清单包含多余内容");
            JToken Field(string key, JTokenType type)
            {
                var token = obj.GetValue(key, StringComparison.OrdinalIgnoreCase);
                return token?.Type == type ? token : throw new InvalidDataException($"无效的更新字段 {key}");
            }

            var version = Field("version", JTokenType.String).ToString().Trim();
            var sha = Field("sha256", JTokenType.String).ToString();
            var size = (long)Field("size", JTokenType.Integer);
            if ((long)Field("schemaVersion", JTokenType.Integer) != 1 ||
                Field("file", JTokenType.String).ToString() != DllName ||
                size is < 1024 or > 16 * 1024 * 1024 ||
                !Regex.IsMatch(version, @"\A[0-9]+(\.[0-9]+){2,3}\z") || !Version.TryParse(version, out _) ||
                !Regex.IsMatch(sha, @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidDataException("更新清单校验失败");

            var notes = obj.GetValue("notes", StringComparison.OrdinalIgnoreCase) == null
                ? "" : Field("notes", JTokenType.String).ToString().Trim();
            return new(1, version, DllName, size, sha.ToLowerInvariant(), notes.Substring(0, Math.Min(500, notes.Length)));
        }
        catch (Exception e) when (e is JsonException or OverflowException or FormatException or ArgumentException)
        {
            throw new InvalidDataException("无法读取更新清单", e);
        }
    }

    public static bool IsNewerVersion(string currentVersion, string latestVersion)
    {
        static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
        return Version.TryParse(currentVersion, out var current) && Version.TryParse(latestVersion, out var latest)
            && Normalize(latest) > Normalize(current);
    }

    internal static bool IsValidFeedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsWellFormedOriginalString() && uri.Host.Length > 0 && uri.UserInfo.Length == 0 &&
        uri.Query.Length == 0 && uri.Fragment.Length == 0 && !url.StartsWith("https://@", StringComparison.OrdinalIgnoreCase);

    public static Uri ResolveDownloadUri(string feedUrl, string fileName)
    {
        if (!IsValidFeedUrl(feedUrl) || fileName != DllName) throw new InvalidDataException("更新地址无效");
        var feed = new Uri(feedUrl);
        var download = new Uri(feed, fileName);
        if (download.Host != feed.Host || !IsValidFeedUrl(download.AbsoluteUri))
            throw new InvalidDataException("下载地址无效");
        return download;
    }

    public static string EncodePowerShellCommand(string script) =>
        Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    public static string BuildApplyScript() => """
        $ErrorActionPreference = 'Stop'
        $manifestPath = $env:BBD_UPDATE_MANIFEST
        $cleanup = $false
        function Assert-SafePath([string]$path) {
            if (![IO.Path]::IsPathRooted($path)) { throw 'Expected absolute path' }
            $path = [IO.Path]::GetFullPath($path)
            while ($path) {
                try {
                    if ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) {
                        throw 'Unsafe update path'
                    }
                } catch [IO.FileNotFoundException] {
                } catch [IO.DirectoryNotFoundException] {
                }
                $path = [IO.Path]::GetDirectoryName($path)
            }
        }
        try {
            Assert-SafePath $manifestPath
            $bytes = [IO.File]::ReadAllBytes($manifestPath)
            $sha = [Security.Cryptography.SHA256]::Create()
            try {
                if ([Convert]::ToBase64String($sha.ComputeHash($bytes)) -cne $env:BBD_UPDATE_HASH) {
                    throw 'Invalid manifest hash'
                }
            } finally { $sha.Dispose() }
            $m = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
            $staged = $m.stagedDll
            $target = $m.targetDll
            $backup = $target + '.bak'
            Assert-SafePath $staged
            Assert-SafePath $target
            $deadline = [DateTime]::UtcNow.AddSeconds(3600)
            while (Get-Process -Id $m.waitPid -ErrorAction SilentlyContinue) {
                if ([DateTime]::UtcNow -ge $deadline) { throw 'Game still running' }
                Start-Sleep -Milliseconds 500
            }
            Assert-SafePath $staged
            # Hold the verified file open without write/delete sharing through all retries.
            $source = [IO.File]::OpenRead($staged)
            try {
                if ((Get-FileHash -InputStream $source -Algorithm SHA256).Hash -ine $m.expectedSha256) {
                    throw 'Invalid DLL hash'
                }
                for ($i = 0; $i -lt 20; $i++) {
                    Assert-SafePath $target
                    Assert-SafePath $backup
                    $saved = $false
                    $writing = $false
                    try {
                        if ([IO.File]::Exists($target)) {
                            [IO.File]::Copy($target, $backup, $true)
                            $saved = $true
                        }
                        $source.Position = 0
                        $output = [IO.File]::Create($target)
                        $writing = $true
                        try { $source.CopyTo($output) } finally { $output.Dispose() }
                        if ($saved) { [IO.File]::Delete($backup) }
                        break
                    } catch {
                        # A sharing violation on Create leaves the original intact.
                        if ($writing) {
                            Assert-SafePath $target
                            Assert-SafePath $backup
                            if ($saved) { [IO.File]::Copy($backup, $target, $true) }
                            else { [IO.File]::Delete($target) }
                        }
                        if ($saved) { [IO.File]::Delete($backup) }
                        if ($i -eq 19) { throw }
                        Start-Sleep -Milliseconds 350
                    }
                }
            } finally { $source.Dispose() }
            $folder = [IO.Path]::GetDirectoryName($staged)
            $cleanup = [IO.Path]::GetFileName($folder) -cmatch '^bazaar-backdrop-update-[0-9a-fA-F]{32}$'
            if ($cleanup) {
                Assert-SafePath $staged
                [IO.File]::Delete($staged)
            }
        } finally {
            Assert-SafePath $manifestPath
            [IO.File]::Delete($manifestPath)
            if ($cleanup) {
                Assert-SafePath $folder
                [IO.Directory]::Delete($folder, $false)
            }
        }
        """;
}
