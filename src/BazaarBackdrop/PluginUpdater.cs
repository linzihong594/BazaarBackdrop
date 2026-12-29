using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BazaarBackdrop.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace BazaarBackdrop;

internal enum UpdateState { Idle, Checking, UpToDate, Available, Downloading, Ready, Error }
internal sealed record UpdateCheckResult(bool UpToDate, bool Available, UpdateManifest? Manifest,
    Uri? DownloadUri, string? ErrorMessage);

internal static class PluginUpdater
{
    internal const string WindowsOnly = "仅支持在 Windows 上自动应用更新。";

    // Keep HTTP types off the startup path, including static field initialization.
    private static class Network
    {
        internal static readonly HttpClient Client = CreateClient();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"BazaarBackdrop/{Plugin.PluginVersion}");
            return client;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task ReadAsync(Uri uri, Stream output, long limit, SHA256? hash, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(Network.Client.Timeout);
        var token = timeout.Token;
        using var response = await Network.Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps ||
            response.Content.Headers.ContentLength > limit) throw new InvalidDataException("下载响应无效");
        using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var registration = token.Register(input.Dispose);
        var buffer = new byte[16384];
        while (true)
        {
            int count = await input.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, limit - output.Length + 1), token)
                .ConfigureAwait(false);
            if (count == 0) break;
            if (output.Length + count > limit) throw new InvalidDataException("下载超出大小限制");
            hash?.TransformBlock(buffer, 0, count, buffer, 0);
            await output.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
        }
        token.ThrowIfCancellationRequested();
    }

    internal static async Task<UpdateCheckResult> CheckAsync(string feedUrl, string currentVersion, CancellationToken ct)
    {
        try
        {
            var uri = BackdropUpdater.ResolveDownloadUri(feedUrl, "BazaarBackdrop.dll");
            using var data = new MemoryStream();
            await ReadAsync(new Uri(feedUrl), data, 16384, null, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var manifest = BackdropUpdater.ParseManifest(new UTF8Encoding(false, true).GetString(data.ToArray()));
            var newer = BackdropUpdater.IsNewerVersion(currentVersion, manifest.Version);
            return new(!newer, newer, manifest, uri, null);
        }
        catch (Exception e)
        {
            ct.ThrowIfCancellationRequested();
            return new(false, false, null, null, e.Message);
        }
    }

    internal static async Task<(bool Scheduled, string Message)> DownloadAndScheduleAsync(
        UpdateManifest manifest, Uri downloadUri, string targetDllPath, CancellationToken ct)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return (false, WindowsOnly);

        string? folder = null;
        try
        {
            var temp = Path.GetTempPath();
            folder = Path.Combine(temp, $"bazaar-backdrop-update-{Guid.NewGuid():N}");
            Directory.CreateDirectory(folder);
            var staged = Path.Combine(folder, "BazaarBackdrop.dll");
            using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var hash = SHA256.Create())
            {
                await ReadAsync(downloadUri, file, manifest.Size, hash, ct).ConfigureAwait(false);
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                file.Position = 0;
                if (file.Length != manifest.Size || file.ReadByte() != 'M' || file.ReadByte() != 'Z' ||
                    !string.Equals(BitConverter.ToString(hash.Hash!).Replace("-", ""), manifest.Sha256,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("更新文件校验失败");
            }

            using var game = Process.GetCurrentProcess();
            var apply = new UpdateApplyManifest(game.Id, staged, targetDllPath, manifest.Sha256);
            var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(apply, new JsonSerializerSettings
            {
                ContractResolver = new CamelCasePropertyNamesContractResolver()
            }));
            var path = Path.Combine(folder, "manifest.json");
            File.WriteAllBytes(path, bytes);
            var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var start = new ProcessStartInfo
            {
                FileName = File.Exists(shell) ? shell : "powershell.exe",
                WorkingDirectory = temp,
                UseShellExecute = false,
                CreateNoWindow = true,
                Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " +
                    BackdropUpdater.EncodePowerShellCommand(BackdropUpdater.BuildApplyScript())
            };
            using var sha = SHA256.Create();
            start.EnvironmentVariables["BBD_UPDATE_MANIFEST"] = path;
            start.EnvironmentVariables["BBD_UPDATE_HASH"] = Convert.ToBase64String(sha.ComputeHash(bytes));
            ct.ThrowIfCancellationRequested();
            using var helper = Process.Start(start) ?? throw new IOException("无法启动更新程序");
            folder = null; // The helper owns the staged files from here on.
            return (true, $"已就绪 v{manifest.Version} · 关闭游戏后自动更新");
        }
        catch (Exception e)
        {
            ct.ThrowIfCancellationRequested();
            return (false, e.Message);
        }
        finally
        {
            if (folder != null)
            {
                try { Directory.Delete(folder, true); }
                catch (Exception e) { Plugin.Warn(e.Message); }
            }
        }
    }
}
