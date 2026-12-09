using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Caching.Memory;
using FileMode = System.IO.FileMode;

namespace Reloaded.Mod.Launcher.Lib.Utility;

/// <summary>Frozen, size-bounded previews. The budget estimates retained pixel storage, not total process memory.</summary>
internal sealed class PreviewImageCache : IDisposable
{
    internal static readonly PreviewImageCache Shared = new();
    private readonly MemoryCache _cache;
    private readonly ConcurrentDictionary<Key, Lazy<BitmapSource>> _pending = new();
    private readonly record struct Key(string Path, long Stamp, long Length, int Edge, string? Hash);

    internal PreviewImageCache(long pixelBudget = 32 * 1024 * 1024) =>
        _cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = pixelBudget });

    internal BitmapSource GetFile(string path, int edge = 512)
    {
        var file = new FileInfo(Path.GetFullPath(path));
        return Get(new Key(file.FullName, file.LastWriteTimeUtc.Ticks, file.Length, edge, null), () =>
        {
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Decode(stream, edge);
        });
    }

    internal BitmapSource GetFileIcon(string path, Func<BitmapSource> extract)
    {
        var file = new FileInfo(Path.GetFullPath(path));
        return Get(new Key(file.FullName, file.LastWriteTimeUtc.Ticks, file.Length, 0, null), extract);
    }

    internal BitmapSource GetBytes(Uri uri, byte[] data, int edge = 1024, Func<BitmapSource>? decode = null) =>
        Get(new Key(uri.AbsoluteUri, 0, data.LongLength, edge, Convert.ToHexString(SHA256.HashData(data))), () =>
        {
            if (decode != null) return decode();
            using var stream = new MemoryStream(data, false);
            return Decode(stream, edge);
        });

    private BitmapSource Get(Key key, Func<BitmapSource> load)
    {
        if (_cache.TryGetValue(key, out BitmapSource? cached)) return cached!;
        return _pending.GetOrAdd(key, _ => new Lazy<BitmapSource>(() =>
        {
            try
            {
                var bitmap = load();
                if (!bitmap.IsFrozen) bitmap.Freeze();
                var bytes = (long)bitmap.PixelWidth * bitmap.PixelHeight * Math.Max(1, (bitmap.Format.BitsPerPixel + 7) / 8);
                if (bitmap is BitmapImage { StreamSource: MemoryStream memory } && memory.TryGetBuffer(out var buffer))
                    bytes += buffer.Array!.LongLength;
                else if (key.Hash != null) bytes += key.Length; // Conservatively account for non-exposed compressed buffers.
                _cache.Set(key, bitmap, new MemoryCacheEntryOptions { Size = bytes, SlidingExpiration = TimeSpan.FromMinutes(10) });
                return bitmap;
            }
            finally { _pending.TryRemove(key, out var ignored); }
        })).Value;
    }

    internal static BitmapImage Decode(Stream stream, int edge)
    {
        if (edge <= 0) throw new ArgumentOutOfRangeException(nameof(edge));
        var position = stream.Position;
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        stream.Position = position;
        var bitmap = new BitmapImage();
        bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        if (frame.PixelWidth >= frame.PixelHeight) bitmap.DecodePixelWidth = Math.Min(edge, frame.PixelWidth);
        else bitmap.DecodePixelHeight = Math.Min(edge, frame.PixelHeight);
        bitmap.EndInit(); bitmap.Freeze();
        return bitmap;
    }

    public void Dispose() => _cache.Dispose();
}
