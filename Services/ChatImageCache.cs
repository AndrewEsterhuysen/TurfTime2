using TurfTime2.Helpers;
using System.Security.Cryptography;
using System.Text;

namespace TurfTime2.Services;

public sealed class ChatImageCache : IChatImageCache
{
    private readonly IFirebaseStorageService _storage;
    private readonly SemaphoreSlim _gate = new(4, 4);

    public ChatImageCache(IFirebaseStorageService storage)
    {
        _storage = storage;
    }

    public async Task<string?> GetLocalPathAsync(string? objectPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(objectPath))
            return null;

        var dest = CachePath(objectPath);
        if (FirebaseStorageUrls.IsJpegFile(dest))
        {
            FirebaseStorageService.ChatPhotoTrace($"cache hit {objectPath} path={dest} size={new FileInfo(dest).Length}");
            return dest;
        }
        EvictIfInvalid(dest, objectPath);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (FirebaseStorageUrls.IsJpegFile(dest))
                return dest;
            EvictIfInvalid(dest, objectPath);

            var bytes = await _storage.DownloadAsync(objectPath, cancellationToken).ConfigureAwait(false);
            FirebaseStorageService.ChatPhotoTrace(
                $"cache download {objectPath} bytes={bytes?.Length ?? 0} dest={dest}");
            if (bytes is null || bytes.Length == 0 || !FirebaseStorageUrls.IsJpeg(bytes))
                return null;

            var dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var tmp = dest + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(tmp, dest, overwrite: true);
            FirebaseStorageService.ChatPhotoTrace(
                $"cache wrote {dest} exists={File.Exists(dest)} size={new FileInfo(dest).Length}");
            return dest;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatImageCache] {objectPath}: {ex.Message}");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public string? GetExistingPath(string? objectPath)
    {
        if (string.IsNullOrWhiteSpace(objectPath))
            return null;
        var dest = CachePath(objectPath);
        return FirebaseStorageUrls.IsJpegFile(dest) ? dest : null;
    }

    public string Put(string objectPath, byte[] jpeg)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectPath);
        if (jpeg is null || jpeg.Length == 0 || !FirebaseStorageUrls.IsJpeg(jpeg))
            throw new ArgumentException("JPEG data is empty or not a JPEG.", nameof(jpeg));

        var dest = CachePath(objectPath);
        var dir = Path.GetDirectoryName(dest);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        var tmp = dest + ".tmp";
        File.WriteAllBytes(tmp, jpeg);
        File.Move(tmp, dest, overwrite: true);
        return dest;
    }

    private static void EvictIfInvalid(string dest, string objectPath)
    {
        if (!File.Exists(dest))
            return;
        try
        {
            File.Delete(dest);
            FirebaseStorageService.ChatPhotoTrace($"cache evicted invalid {objectPath} path={dest}");
        }
        catch (Exception ex)
        {
            FirebaseStorageService.ChatPhotoTrace($"cache evict failed {objectPath}: {ex.Message}");
        }
    }

    public static string CachePath(string objectPath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(objectPath)))
            .ToLowerInvariant();
        var root = Path.Combine(FileSystem.CacheDirectory, "chat-images");
        return Path.Combine(root, hash + ".jpg");
    }
}
