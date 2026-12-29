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

    public void Dispose() => ReleaseAll();
}
