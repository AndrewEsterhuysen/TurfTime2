namespace TurfTime2.Helpers;

/// <summary>
/// Pure sizing math for chat photo compression. Long-edge fit, no I/O.
/// </summary>
public static class ChatImageSizer
{
    public const int FullLongEdge = 1600;
    public const int ThumbLongEdge = 320;
    public const int JpegQuality = 80;
    public const int TargetMaxBytes = 400_000;
    public const int HardMaxBytes = 2 * 1024 * 1024;

    public readonly record struct Size(int Width, int Height);

    /// <summary>
    /// Scale so the longer edge is at most <paramref name="maxLongEdge"/>, never upscale.
    /// </summary>
    public static Size Fit(int width, int height, int maxLongEdge)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Width and height must be positive.");
        if (maxLongEdge <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxLongEdge));

        var longEdge = Math.Max(width, height);
        if (longEdge <= maxLongEdge)
            return new Size(width, height);

        var scale = maxLongEdge / (double)longEdge;
        var w = Math.Max(1, (int)Math.Round(width * scale));
        var h = Math.Max(1, (int)Math.Round(height * scale));
        return new Size(w, h);
    }

    public static Size FitFull(int width, int height) => Fit(width, height, FullLongEdge);

    public static Size FitThumb(int width, int height) => Fit(width, height, ThumbLongEdge);

    /// <summary>
    /// Storage object paths: teams/{teamId}/chat/{messageId}/full.jpg and thumb.jpg.
    /// messageId must start with the author's uid so Storage rules can enforce ownership.
    /// </summary>
    public static string FullObjectPath(string teamId, string messageId)
        => $"teams/{teamId}/chat/{messageId}/full.jpg";

    public static string ThumbObjectPath(string teamId, string messageId)
        => $"teams/{teamId}/chat/{messageId}/thumb.jpg";

    public static string NewMessageId(string uid)
        => $"{uid}_{Guid.NewGuid():N}";

    public static bool IsOwnedMessageId(string uid, string messageId)
        => !string.IsNullOrEmpty(uid)
           && messageId.Length > uid.Length + 1
           && messageId.StartsWith(uid, StringComparison.Ordinal)
           && messageId[uid.Length] == '_';
}
