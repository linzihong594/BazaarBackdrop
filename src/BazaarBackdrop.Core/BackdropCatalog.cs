using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarBackdrop.Core;

public sealed record OnlineBackdropItem(string Id, string Title, string FileName, BackdropMediaKind Kind,
    int Width, int Height, int DurationSeconds, long Size, string Sha256, string Url, string ThumbnailUrl);
public sealed record OnlineBackdropCatalog(int SchemaVersion, OnlineBackdropItem[] Items);

public static class BackdropCatalog
{
    private const string IdPattern = @"\A[a-z0-9][a-z0-9_-]{0,63}\z";

    public static OnlineBackdropCatalog ParseCatalog(string json)
    {
        try
        {
            using var reader = new JsonTextReader(new StringReader(json ?? ""))
                { DateParseHandling = DateParseHandling.None };
            var root = JObject.Load(reader, new JsonLoadSettings
                { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (reader.Read() || Number(root, "schemaVersion", 1, 1) != 1 ||
                root["items"] is not JArray entries || entries.Count > 200)
                throw new InvalidDataException("图库格式无效");

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items = new List<OnlineBackdropItem>();
            foreach (var entry in entries)
            {
                if (entry is not JObject obj) throw new InvalidDataException("图库条目无效");
                string Field(string key) => obj[key]?.Type == JTokenType.String
                    ? obj[key]!.ToString() : throw new InvalidDataException(key);
                string id = Field("id"), title = Field("title").Trim(), name = Field("fileName");
                var kind = ValidateName(name);
                string sha = Field("sha256"), url = Field("url");
                string thumb = obj["thumbnailUrl"] == null ? "" : Field("thumbnailUrl");
                if (!Regex.IsMatch(id, IdPattern) || !ids.Add(id) || title.Length is 0 or > 40 ||
                    (obj["kind"] != null && !kind.ToString().Equals(Field("kind"), StringComparison.OrdinalIgnoreCase)) ||
                    !Regex.IsMatch(sha, @"\A[0-9a-fA-F]{64}\z") || !IsHttps(url) ||
                    (thumb.Length != 0 && !IsHttps(thumb))) throw new InvalidDataException("图库条目无效");
                items.Add(new(id, title, name, kind, (int)Number(obj, "width", 0, 7680),
                    (int)Number(obj, "height", 0, 4320), (int)Number(obj, "durationSeconds", 0, 600),
                    Number(obj, "size", 1024, 120L * 1024 * 1024), sha.ToLowerInvariant(), url, thumb));
            }
            return new(1, items.ToArray());
        }
        catch (JsonException e) { throw new InvalidDataException("图库 JSON 无效", e); }
    }

    private static long Number(JObject obj, string key, long min, long max)
    {
        if (obj[key] == null && min == 0) return 0;
        if (obj[key] is JValue { Type: JTokenType.Integer, Value: long n } && n >= min && n <= max) return n;
        throw new InvalidDataException(key);
    }

    internal static bool IsHttps(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 &&
        uri.IsWellFormedOriginalString() && !url.StartsWith("https://@", StringComparison.OrdinalIgnoreCase);

    private static BackdropMediaKind ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains("..") || Path.IsPathRooted(name) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(name, @"[\x00-\x1f<>:""/\\|?*]|\A(?i:con|prn|aux|nul|com[1-9]|lpt[1-9]) *\."))
            throw new InvalidDataException("文件名无效");
        return BackdropLibrary.Kind(name) ?? throw new InvalidDataException("不支持此格式");
    }

    public static string FormatFileSize(long bytes) =>
        bytes < 1024 ? bytes.ToString(CultureInfo.InvariantCulture) + " B" :
        bytes < 1048576 ? (bytes / 1024d).ToString("0.#", CultureInfo.InvariantCulture) + " KB" :
        (bytes / 1048576d).ToString("0.#", CultureInfo.InvariantCulture) + " MB";

    internal static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();

    private static string Alternate(OnlineBackdropItem item)
    {
        ValidateName(item.FileName);
        if (!Regex.IsMatch(item.Id, IdPattern)) throw new InvalidDataException("图库 ID 无效");
        return Path.GetFileNameWithoutExtension(item.FileName) + "-" + item.Id + Path.GetExtension(item.FileName);
    }

    private static bool Matches(string directory, string name, OnlineBackdropItem item)
    {
        if (BackdropLibrary.ResolveSafeFile(directory, name) is not string path) return false;
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length != item.Size) return false;
            using var hash = SHA256.Create();
            return Hex(hash.ComputeHash(file)).Equals(item.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static string? FindInstalledFileName(string backgroundsDirectory, OnlineBackdropItem item)
    {
        string alternate = Alternate(item);
        if (Matches(backgroundsDirectory, item.FileName, item)) return item.FileName;
        return Matches(backgroundsDirectory, alternate, item) ? alternate : null;
    }

    public static string ResolveDownloadTargetFileName(string backgroundsDirectory, OnlineBackdropItem item)
    {
        string alternate = Alternate(item);
        string path = Path.Combine(backgroundsDirectory, item.FileName);
        return (!File.Exists(path) && !Directory.Exists(path)) || Matches(backgroundsDirectory, item.FileName, item)
            ? item.FileName : alternate;
    }
}
