using System;
using System.Collections.Generic;
using System.IO;

namespace BazaarBackdrop.Core;

public enum BackdropMediaKind { Image, WebP, Video }

public sealed record BackdropItem(string FileName, string FullPath, BackdropMediaKind Kind,
    long SizeBytes, DateTime LastWriteUtc);

public static class BackdropLibrary
{
    public static string DisplayName(string fileName, int maxLength = 24)
    {
        var name = Path.GetFileNameWithoutExtension(fileName).Trim();
        if (maxLength < 4 || name.Length <= maxLength) return name;
        int end = maxLength - 1;
        if (char.IsHighSurrogate(name[end - 1])) end--;
        return name.Substring(0, end) + "…";
    }

    internal static BackdropMediaKind? Kind(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" or ".jpg" or ".jpeg" => BackdropMediaKind.Image,
        ".webp" => BackdropMediaKind.WebP,
        ".mp4" => BackdropMediaKind.Video,
        _ => null
    };

    public static string? ResolveSafeFile(string backgroundsDirectory, string relativeFileName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(relativeFileName) || relativeFileName.Contains("..") ||
                relativeFileName.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0 ||
                Path.IsPathRooted(relativeFileName) || Kind(relativeFileName) == null) return null;

            var root = new DirectoryInfo(backgroundsDirectory);
            if (!root.Exists || (root.Attributes & FileAttributes.ReparsePoint) != 0) return null;
            var file = new FileInfo(Path.Combine(root.FullName, relativeFileName));
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                Path.GetRelativePath(root.FullName, file.FullName) != relativeFileName) return null;
            using var stream = file.OpenRead();
            return file.FullName;
        }
        catch (Exception) { return null; }
    }

    public static IReadOnlyList<BackdropItem> Scan(string backgroundsDirectory)
    {
        var items = new List<BackdropItem>();
        try
        {
            if ((File.GetAttributes(backgroundsDirectory) & FileAttributes.ReparsePoint) != 0) return items;
            foreach (string path in Directory.EnumerateFiles(backgroundsDirectory))
            {
                try
                {
                    var file = new FileInfo(path);
                    if (ResolveSafeFile(backgroundsDirectory, file.Name) is string safe)
                        items.Add(new(file.Name, safe, Kind(file.Name)!.Value, file.Length, file.LastWriteTimeUtc));
                }
                catch (Exception) { /* Removed or locked during enumeration. */ }
            }
        }
        catch (Exception) { /* Folder unavailable. */ }
        items.Sort((a, b) => NaturalCompare(a.FileName, b.FileName));
        return items;
    }

    private static int NaturalCompare(string a, string b)
    {
        static bool Digit(char c) => c >= '0' && c <= '9';
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (Digit(a[i]) && Digit(b[j]))
            {
                int startA = i, startB = j;
                while (i < a.Length && Digit(a[i])) i++;
                while (j < b.Length && Digit(b[j])) j++;
                while (startA < i && a[startA] == '0') startA++;
                while (startB < j && b[startB] == '0') startB++;
                int length = (i - startA).CompareTo(j - startB);
                if (length != 0) return length;
                int number = string.CompareOrdinal(a, startA, b, startB, i - startA);
                if (number != 0) return number;
            }
            else
            {
                int diff = char.ToUpperInvariant(a[i++]).CompareTo(char.ToUpperInvariant(b[j++]));
                if (diff != 0) return diff;
            }
        }
        int rest = (a.Length - i).CompareTo(b.Length - j);
        return rest != 0 ? rest : string.CompareOrdinal(a, b);
    }
}
