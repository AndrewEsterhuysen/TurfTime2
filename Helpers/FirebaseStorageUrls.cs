namespace TurfTime2.Helpers;

/// <summary>Firebase Storage REST URLs and upload preconditions for chat photos.</summary>
public static class FirebaseStorageUrls
{
    public const string Bucket = "turf-timer.firebasestorage.app";

    /// <summary>GCS precondition: only create the object if it does not already exist.</summary>
    public const string IfGenerationMatchHeader = "x-goog-if-generation-match";

    public static string EncodeObjectPath(string objectPath)
        => Uri.EscapeDataString(objectPath);

    /// <summary>
    /// The object name is a query parameter so %2F is not decoded back into
    /// slashes by the iOS URL stack. This form is for upload and metadata only.
    /// </summary>
    public static string BuildUploadUrl(string objectPath)
        => $"https://firebasestorage.googleapis.com/v0/b/{Bucket}/o?name={EncodeObjectPath(objectPath)}";

    /// <summary>
    /// Official media download: GET /v0/b/{bucket}/o/{urlEncodedPath}?alt=media.
    /// The ?name= form is upload/metadata only and must not be used to fetch bytes.
    /// </summary>
    public static string BuildDownloadUrl(string objectPath)
        => $"https://firebasestorage.googleapis.com/v0/b/{Bucket}/o/{EncodeObjectPath(objectPath)}?alt=media";

    public static string BuildMetadataUrl(string objectPath)
        => $"https://firebasestorage.googleapis.com/v0/b/{Bucket}/o?name={EncodeObjectPath(objectPath)}";

    /// <summary>
    /// Build a request URI that keeps %2F in the path so System.Uri and the
    /// iOS URL stack do not turn encoded slashes back into path segments.
    /// </summary>
    public static Uri CreateRequestUri(string url)
        => new(url, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });

    public static bool IsJpeg(ReadOnlySpan<byte> bytes)
        => bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xD8;
}
