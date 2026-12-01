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
    /// slashes by the iOS URL stack.
    /// </summary>
    public static string BuildUploadUrl(string objectPath)
        => $"https://firebasestorage.googleapis.com/v0/b/{Bucket}/o?name={EncodeObjectPath(objectPath)}";

    public static string BuildDownloadUrl(string objectPath)
        => $"https://firebasestorage.googleapis.com/v0/b/{Bucket}/o?name={EncodeObjectPath(objectPath)}&alt=media";

    public static string BuildMetadataUrl(string objectPath)
        => $"https://firebasestorage.googleapis.com/v0/b/{Bucket}/o?name={EncodeObjectPath(objectPath)}";
}
