using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Video;
using Object = UnityEngine.Object;

namespace BazaarBackdrop;

internal sealed class VideoThumbnailer(Transform parent, AssetLifetime lifetime)
{
    private const int Width = 320, Height = 180;
    private VideoPlayer? _player;
    private RenderTexture? _target;
    private Action<Texture2D?>? _complete;
    private string? _cache;
    private float _deadline;
    private int _generation;

    private static string CachePath(string path)
    {
        var file = new FileInfo(path);
        var key = FormattableString.Invariant($"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}");
        using var sha = SHA256.Create();
        var hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "").ToLowerInvariant();
        return Path.Combine(Path.GetTempPath(), "BazaarBackdrop-thumbs", hash + ".jpg");
    }

    internal async void Capture(string path, CancellationToken token, Action<Texture2D?> complete)
    {
        Cancel();
        int generation = _generation;
        _complete = complete;
        try
        {
            _cache = CachePath(path);
            if (File.Exists(_cache))
            {
                var bytes = await MediaDecoder.ReadBytesAsync(_cache, token);
                if (generation != _generation || token.IsCancellationRequested) return;
                var cached = MediaDecoder.CreateThumbnailTexture(bytes, false, Width, Height, path, lifetime);
                if (cached != null) { Finish(cached); return; }
            }
        }
        catch (Exception e)
        {
            if (generation != _generation || token.IsCancellationRequested) return;
            Plugin.Warn(e.Message);
        }

        try
        {
            if (_player == null)
            {
                var child = new GameObject("BBD_Thumbnailer") { hideFlags = HideFlags.HideInHierarchy };
                child.SetActive(false);
                child.transform.SetParent(parent, false);
                _player = child.AddComponent<VideoPlayer>();
                _player.playOnAwake = false;
                _player.isLooping = false;
                _player.audioOutputMode = VideoAudioOutputMode.None;
                _player.renderMode = VideoRenderMode.RenderTexture;
                _player.skipOnDrop = true;
                _player.sendFrameReadyEvents = true;
                _player.aspectRatio = VideoAspectRatio.FitOutside;
                _player.source = VideoSource.Url;
            }
            _deadline = Time.realtimeSinceStartup + 4f;
            _target = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32)
                { useMipMap = false, autoGenerateMips = false };
            if (!_target.Create()) throw new InvalidOperationException("无法创建视频预览纹理");
            _player.gameObject.SetActive(true);
            _player.targetTexture = _target;
            _player.url = new Uri(path).AbsoluteUri;
            _player.prepareCompleted += Prepared;
            _player.frameReady += Frame;
            _player.errorReceived += Error;
            _player.Prepare();
        }
        catch (Exception e) { Fail(e.Message); }
    }

    internal void Tick()
    {
        if (_target != null && Time.realtimeSinceStartup >= _deadline) Fail("视频预览超时");
    }

    private void Prepared(VideoPlayer player)
    {
        if (_target == null || !player.isPrepared) return;
        try { player.Play(); }
        catch (Exception e) { Fail(e.Message); }
    }

    private void Error(VideoPlayer player, string message) => Fail(message);

    private void Fail(string message)
    {
        Plugin.Warn(message);
        Finish(null);
    }

    private void Frame(VideoPlayer player, long index)
    {
        if (_target == null || !player.isPrepared || index < 0 || (index == 0 && player.frameCount != 1)) return;
        byte[] bytes;
        try { bytes = ReadFrame(_target); }
        catch (Exception e) { Fail(e.Message); return; }
        if (_cache is string cache) _ = Task.Run(() => Save(cache, bytes));
        Finish(MediaDecoder.LoadImageTexture(bytes, "BBD_VideoFrame", false, lifetime));
    }

    private static byte[] ReadFrame(RenderTexture target)
    {
        Texture2D? temp = null;
        var previous = RenderTexture.active;
        try
        {
            RenderTexture.active = target;
            temp = new Texture2D(Width, Height, TextureFormat.RGB24, false);
            temp.ReadPixels(new Rect(0, 0, Width, Height), 0, 0, false);
            temp.Apply(false, false);
            return ImageConversion.EncodeToJPG(temp, 82);
        }
        finally
        {
            RenderTexture.active = previous;
            if (temp != null) Object.Destroy(temp);
        }
    }

    private static void Save(string path, byte[] bytes)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temp, bytes);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        catch (Exception) { /* Cache writes are optional, including on read-only systems. */ }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception) { /* Best effort. */ }
        }
    }

    private void Finish(Texture2D? texture)
    {
        var complete = _complete;
        Cancel();
        complete?.Invoke(texture);
    }

    internal void Cancel()
    {
        _generation++;
        _complete = null;
        _cache = null;
        if (_player != null && _player.gameObject.activeSelf)
        {
            _player.prepareCompleted -= Prepared;
            _player.frameReady -= Frame;
            _player.errorReceived -= Error;
            _player.Stop();
            _player.targetTexture = null;
            _player.url = "";
            _player.gameObject.SetActive(false);
        }
        if (_target != null)
        {
            _target.Release();
            Object.Destroy(_target);
            _target = null;
        }
    }
}
