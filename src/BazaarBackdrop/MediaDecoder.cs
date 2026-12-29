using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace BazaarBackdrop;

internal static class MediaDecoder
{
    public static Task<byte[]> ReadBytesAsync(string path, CancellationToken ct) => Task.Run(() =>
    {
        ct.ThrowIfCancellationRequested();
        var bytes = File.ReadAllBytes(path);
        ct.ThrowIfCancellationRequested();
        return bytes;
    }, ct);

    public static Texture2D? LoadImageTexture(byte[] bytes, string name, bool isWebP, AssetLifetime lifetime)
    {
        Texture2D? tex = null;
        try
        {
            int w = 2, h = 2;
            if (isWebP)
            {
                if (Application.platform != RuntimePlatform.WindowsPlayer)
                    throw new PlatformNotSupportedException("WebP 需要 Windows WIC 编解码器");
                bytes = DecodeWebP(bytes, out w, out h);
            }
            tex = lifetime.Track(new Texture2D(w, h, TextureFormat.RGBA32, false));
            tex.name = name;
            tex.wrapMode = TextureWrapMode.Clamp;
            if (isWebP)
            {
                tex.LoadRawTextureData(bytes);
                tex.Apply(false, true);
            }
            else if (!ImageConversion.LoadImage(tex, bytes, markNonReadable: true))
                throw new InvalidDataException("图片解码失败");
            return tex;
        }
        catch (Exception e)
        {
            lifetime.Release(tex);
            Plugin.Warn($"{name}: {(isWebP ? "请检查 Windows WebP 图像扩展或文件格式。" : "")}{e.Message}");
            return null;
        }
    }

    public static Texture2D? CreateThumbnailTexture(byte[] bytes, bool isWebP, int maxW, int maxH,
        string name, AssetLifetime lifetime)
    {
        using var scratch = new AssetLifetime();
        var source = LoadImageTexture(bytes, name, isWebP, scratch);
        if (source == null) return null;
        var previous = RenderTexture.active;
        RenderTexture? temp = null;
        Texture2D? thumb = null;
        try
        {
            float factor = Mathf.Min(1, Mathf.Min((float)maxW / source.width, (float)maxH / source.height));
            int w = Mathf.Max(1, Mathf.RoundToInt(source.width * factor));
            int h = Mathf.Max(1, Mathf.RoundToInt(source.height * factor));
            temp = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            Graphics.Blit(source, temp);
            RenderTexture.active = temp;
            thumb = lifetime.Track(new Texture2D(w, h, TextureFormat.RGBA32, false));
            thumb.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            thumb.Apply(false, true);
            return thumb;
        }
        catch (Exception e)
        {
            lifetime.Release(thumb);
            Plugin.Warn(e.Message);
            return null;
        }
        finally
        {
            RenderTexture.active = previous;
            if (temp != null) RenderTexture.ReleaseTemporary(temp);
        }
    }

    // Raw COM pointers keep IWICStream's pinned input alive through the last Release.
    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint context, ref Guid iid, out IntPtr obj);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint mode);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();

    private delegate int Create(IntPtr self, out IntPtr result);
    private delegate int InitMemory(IntPtr self, IntPtr data, int size);
    private delegate int Decoder(IntPtr self, IntPtr stream, IntPtr vendor, int options, out IntPtr result);
    private delegate int Frame(IntPtr self, int index, out IntPtr frame);
    private delegate int ConvertFormat(IntPtr self, IntPtr frame, ref Guid format, int dither,
        IntPtr palette, double alpha, int type);
    private delegate int Size(IntPtr self, out int width, out int height);
    private delegate int Pixels(IntPtr self, IntPtr rect, int stride, int length, IntPtr buffer);

    private static T Slot<T>(IntPtr self, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(self), index * IntPtr.Size));

    private static byte[] DecodeWebP(byte[] input, out int w, out int h)
    {
        Guid cls = new("CACAF262-9370-4615-A13B-9F5539DA4C0A");
        Guid iid = new("EC5EC8A9-C395-4314-9C77-54D7A935FF70");
        Guid rgba = new("F5C7AD2D-6A8D-43DD-A7A8-A29935261AE9");
        IntPtr factory = default, stream = default, decoder = default, frame = default, converter = default;
        GCHandle src = default, dst = default;
        int init = CoInitializeEx(IntPtr.Zero, 2);
        static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
        if (init != unchecked((int)0x80010106)) Check(init); // Existing MTA is usable.
        try
        {
            src = GCHandle.Alloc(input, GCHandleType.Pinned);
            Check(CoCreateInstance(ref cls, IntPtr.Zero, 1, ref iid, out factory));
            Check(Slot<Create>(factory, 14)(factory, out stream)); // CreateStream
            Check(Slot<InitMemory>(stream, 16)(stream, src.AddrOfPinnedObject(), input.Length));
            Check(Slot<Decoder>(factory, 4)(factory, stream, IntPtr.Zero, 0, out decoder));
            Check(Slot<Frame>(decoder, 13)(decoder, 0, out frame));
            Check(Slot<Create>(factory, 10)(factory, out converter)); // CreateFormatConverter
            Check(Slot<ConvertFormat>(converter, 8)(converter, frame, ref rgba, 0, IntPtr.Zero, 0, 0));
            Check(Slot<Size>(converter, 3)(converter, out w, out h));
            if (w <= 0 || h <= 0 || Math.Max(w, h) > SystemInfo.maxTextureSize)
                throw new InvalidDataException("WebP 尺寸超出设备限制");
            int stride = checked(w * 4);
            byte[] data = new byte[checked(stride * h)];
            dst = GCHandle.Alloc(data, GCHandleType.Pinned);
            Check(Slot<Pixels>(converter, 7)(converter, IntPtr.Zero, stride, data.Length, dst.AddrOfPinnedObject()));
            var row = new byte[stride];
            for (int y = 0; y < h / 2; y++)
            {
                int top = y * stride, bottom = (h - 1 - y) * stride;
                Buffer.BlockCopy(data, top, row, 0, stride);
                Buffer.BlockCopy(data, bottom, data, top, stride);
                Buffer.BlockCopy(row, 0, data, bottom, stride);
            }
            return data;
        }
        finally
        {
            foreach (var ptr in new[] { converter, frame, decoder, stream, factory })
                if (ptr != IntPtr.Zero) Marshal.Release(ptr);
            if (dst.IsAllocated) dst.Free();
            if (src.IsAllocated) src.Free();
            if (init >= 0) CoUninitialize();
        }
    }
}
