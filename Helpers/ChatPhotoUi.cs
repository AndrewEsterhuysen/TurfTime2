using TurfTime2.Services;

namespace TurfTime2.Helpers;

/// <summary>
/// Helpers for chat photo bubbles: merge local previews into server snapshots,
/// and format camera errors for the user.
/// </summary>
public static class ChatPhotoUi
{
    /// <summary>
    /// Copies local-only preview and in-flight upload fields from a previous
    /// snapshot onto the server-provided message with the same id.
    /// </summary>
    public static void PreserveLocalPreview(IReadOnlyList<ChatMessage> previous, IEnumerable<ChatMessage> incoming)
    {
        if (previous is null || previous.Count == 0)
            return;

        var byId = new Dictionary<string, ChatMessage>(StringComparer.Ordinal);
        foreach (var msg in previous)
        {
            if (string.IsNullOrEmpty(msg.Id) || byId.ContainsKey(msg.Id))
                continue;
            byId[msg.Id] = msg;
        }

        foreach (var msg in incoming)
        {
            if (string.IsNullOrEmpty(msg.Id) || !byId.TryGetValue(msg.Id, out var local))
                continue;

            if (msg.LocalPreviewBytes is not { Length: > 0 } && local.LocalPreviewBytes is { Length: > 0 })
                msg.LocalPreviewBytes = local.LocalPreviewBytes;
            if (string.IsNullOrWhiteSpace(msg.LocalPreviewPath)
                && !string.IsNullOrWhiteSpace(local.LocalPreviewPath))
                msg.LocalPreviewPath = local.LocalPreviewPath;
            if (msg.PendingFullJpeg is null)
                msg.PendingFullJpeg = local.PendingFullJpeg;
            if (msg.PendingThumbJpeg is null)
                msg.PendingThumbJpeg = local.PendingThumbJpeg;
        }
    }

    /// <summary>
    /// Writes the sender's uploaded thumb JPEG into the same cache file the
    /// download path uses (keyed by <see cref="ChatMessage.ThumbPath"/>).
    /// Returns that path when it is a valid JPEG; otherwise null so the
    /// caller can fall back to downloading the thumb like a receiver.
    /// </summary>
    public static string? EnsureThumbCache(IChatImageCache? cache, ChatMessage msg)
    {
        if (msg is null)
            return null;

        if (cache is not null && !string.IsNullOrWhiteSpace(msg.ThumbPath)
            && msg.LocalPreviewBytes is { Length: > 0 }
            && FirebaseStorageUrls.IsJpeg(msg.LocalPreviewBytes))
        {
            var path = cache.Put(msg.ThumbPath, msg.LocalPreviewBytes);
            msg.LocalPreviewPath = path;
            if (FirebaseStorageUrls.IsJpegFile(path))
                return path;
        }

        if (cache is not null)
        {
            var existing = cache.GetExistingPath(msg.ThumbPath);
            if (FirebaseStorageUrls.IsJpegFile(existing))
            {
                msg.LocalPreviewPath = existing;
                return existing;
            }
        }

        var previewPath = msg.LocalPreviewPath;
        if (FirebaseStorageUrls.IsJpegFile(previewPath))
        {
            if (cache is not null && !string.IsNullOrWhiteSpace(msg.ThumbPath))
            {
                var bytes = File.ReadAllBytes(previewPath);
                if (FirebaseStorageUrls.IsJpeg(bytes))
                {
                    var path = cache.Put(msg.ThumbPath, bytes);
                    msg.LocalPreviewPath = path;
                    if (FirebaseStorageUrls.IsJpegFile(path))
                        return path;
                }
            }
            return previewPath;
        }

        return null;
    }

    /// <summary>
    /// True when there is no valid local thumb JPEG, so the bubble must
    /// download it the same way a receiver does.
    /// </summary>
    public static bool ShouldDownloadThumb(string? localPath)
        => !FirebaseStorageUrls.IsJpegFile(localPath);

    public static string CameraErrorMessage(Exception ex)
    {
        var detail = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
        return $"Could not take a photo. {detail}";
    }
}
