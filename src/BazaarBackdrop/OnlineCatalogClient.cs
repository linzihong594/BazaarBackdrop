using System;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BazaarBackdrop.Core;

namespace BazaarBackdrop;

internal static class OnlineCatalogClient
{
    private const int ChunkSize = 64 * 1024, ThumbnailLimit = 1024 * 1024;

    private static class Network
    {
        internal static readonly HttpClient Client = Create();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static HttpClient Create()
        {
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
                { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"BazaarBackdrop/{Plugin.PluginVersion}");
            return client;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<HttpResponseMessage> GetAsync(Uri uri, CancellationToken ct)
    {
        for (int hop = 0; hop <= 8; hop++)
        {
            if (!BackdropCatalog.IsHttps(uri.AbsoluteUri)) throw new InvalidDataException("地址无效");
            var response = await Network.Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            try
            {
                if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
                    throw new InvalidDataException("重定向无效");
                if (response.IsSuccessStatusCode) return response;
                if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri location)
                    uri = new Uri(uri, location);
                else response.EnsureSuccessStatusCode();
            }
            catch { response.Dispose(); throw; }
            response.Dispose();
        }
        throw new InvalidDataException("重定向次数过多");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task StreamAsync(string url, Stream output, long limit, CancellationToken ct,
        SHA256? hash = null, Action<int>? onPercent = null)
    {
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = stall.Token;
        var timeout = TimeSpan.FromSeconds(30);
        stall.CancelAfter(timeout);
        using var response = await GetAsync(new Uri(url), token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("文件过大");
        using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var registration = token.Register(input.Dispose);
        var buffer = new byte[ChunkSize];
        long total = 0;
        int last = 0;
        onPercent?.Invoke(0);
        while (true)
        {
            stall.CancelAfter(timeout);
            int count = await input.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, limit - total + 1), token)
                .ConfigureAwait(false);
            stall.CancelAfter(Timeout.InfiniteTimeSpan);
            token.ThrowIfCancellationRequested();
            if (count == 0) break;
            total += count;
            if (total > limit) throw new InvalidDataException("文件过大");
            hash?.TransformBlock(buffer, 0, count, buffer, 0);
            await output.WriteAsync(buffer, 0, count, ct).ConfigureAwait(false);
            // Reserve 100 for a verified and published file.
            int percent = Math.Min(99, (int)(total * 100 / limit));
            if (percent != last) onPercent?.Invoke(last = percent);
        }
    }

    internal static async Task<OnlineBackdropCatalog> FetchCatalogAsync(string catalogUrl, CancellationToken ct)
    {
        using var data = new MemoryStream();
        await StreamAsync(catalogUrl, data, 512 * 1024, ct).ConfigureAwait(false);
        return BackdropCatalog.ParseCatalog(new UTF8Encoding(false, true).GetString(data.ToArray()).TrimStart('\uFEFF'));
    }

    internal static async Task<byte[]> FetchThumbnailBytesAsync(string thumbnailUrl, CancellationToken ct)
    {
        using var hash = SHA256.Create();
        string key = BackdropCatalog.Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(thumbnailUrl)));
        string directory = Path.Combine(Path.GetTempPath(), "BazaarBackdrop-thumbs");
        string path = Path.Combine(directory, "online-" + key + ".img");
        if (File.Exists(path) && new FileInfo(path).Length is > 0 and <= ThumbnailLimit)
            return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);

        using var data = new MemoryStream();
        await StreamAsync(thumbnailUrl, data, ThumbnailLimit, ct).ConfigureAwait(false);
        var bytes = data.ToArray();
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
                File.Move(temp, path);
            }
            finally { File.Delete(temp); }
        }
        catch (IOException) { /* Cache is optional, including concurrent writers. */ }
        catch (UnauthorizedAccessException) { }
        return bytes;
    }

    internal static async Task<string> DownloadBackdropAsync(OnlineBackdropItem item, string backgroundsDirectory,
        Action<int> onPercent, CancellationToken ct)
    {
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(TimeSpan.FromMinutes(10));
        var token = overall.Token;
        var root = Directory.CreateDirectory(backgroundsDirectory);
        void CheckDirectory()
        {
            if ((File.GetAttributes(root.FullName) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("背景目录无效");
        }
        CheckDirectory();
        string name = BackdropCatalog.ResolveDownloadTargetFileName(root.FullName, item);
        string target = Path.GetFullPath(Path.Combine(root.FullName, name));
        if (Path.GetRelativePath(root.FullName, target) != name) throw new IOException("下载路径无效");
        string? installed = BackdropCatalog.FindInstalledFileName(root.FullName, item);
        token.ThrowIfCancellationRequested();
        if (installed != null) { onPercent(100); return installed; }
        if (File.Exists(target) || Directory.Exists(target)) throw new IOException("文件名冲突");

        string tmp = Path.Combine(root.FullName, $".{Guid.NewGuid():N}.download.tmp");
        try
        {
            using var hash = SHA256.Create();
            using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, ChunkSize, true))
            {
                await StreamAsync(item.Url, output, item.Size, token, hash, onPercent).ConfigureAwait(false);
                hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                if (output.Length != item.Size || BackdropCatalog.Hex(hash.Hash!) != item.Sha256)
                    throw new InvalidDataException("文件校验失败");
            }
            CheckDirectory();
            token.ThrowIfCancellationRequested();
            File.Move(tmp, target);
            onPercent(100);
            return name;
        }
        finally { File.Delete(tmp); }
    }
}
