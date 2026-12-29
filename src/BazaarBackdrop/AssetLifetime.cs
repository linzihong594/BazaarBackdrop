using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace BazaarBackdrop;

internal sealed class AssetLifetime : IDisposable
{
    private readonly HashSet<Object> _assets = new();

    public T Track<T>(T asset) where T : Object
    {
        asset.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        _assets.Add(asset);
        return asset;
    }

    public void Release(Object? asset)
    {
        if (asset is null || !_assets.Remove(asset) || !asset) return;
        if (asset is RenderTexture rt) rt.Release();
        Object.Destroy(asset);
    }

    public void ReleaseAll()
    {
        foreach (var asset in new List<Object>(_assets)) Release(asset);
    }

    public long EstimatedGpuBytes
    {
        get
        {
            long total = 0;
            foreach (var asset in _assets)
            {
                if (!asset) continue;
                if (asset is RenderTexture rt)
                {
                    long raw = rt.width * (long)rt.height * 4L;
                    total += rt.useMipMap ? raw * 4L / 3L : raw;
                }
                else if (asset is Texture2D tex)
                {
                    double bpp = tex.format switch
                    {
                        TextureFormat.RGBA32 or TextureFormat.ARGB32 or TextureFormat.BGRA32 => 4.0,
                        TextureFormat.RGB24 => 3.0,
                        TextureFormat.RGB565 or TextureFormat.RGBA4444 or TextureFormat.ARGB4444 => 2.0,
                        TextureFormat.Alpha8 or TextureFormat.R8 => 1.0,
                        TextureFormat.DXT1 or TextureFormat.DXT1Crunched => 0.5,
                        TextureFormat.DXT5 or TextureFormat.DXT5Crunched or TextureFormat.BC7 => 1.0,
                        _ => 4.0
                    };
                    long raw = (long)Math.Round(tex.width * (double)tex.height * bpp);
                    total += tex.mipmapCount > 1 ? raw * 4L / 3L : raw;
                }
            }
            return total;
        }
    }

    public void Dispose() => ReleaseAll();
}
