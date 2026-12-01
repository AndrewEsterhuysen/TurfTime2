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

    public static string CameraErrorMessage(Exception ex)
    {
        var detail = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
        return $"Could not take a photo. {detail}";
    }
}
