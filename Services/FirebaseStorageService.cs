using System.Net;
using System.Net.Http.Headers;
using TurfTime2.Helpers;

namespace TurfTime2.Services;

/// <summary>
/// Firebase Storage REST (firebasestorage.googleapis.com) using the signed-in user's ID token.
/// </summary>
public sealed class FirebaseStorageService : IFirebaseStorageService
{
    // Default bucket named in GoogleService-Info.plist / google-services.json.
    public const string Bucket = FirebaseStorageUrls.Bucket;
    public const string IfGenerationMatchHeader = FirebaseStorageUrls.IfGenerationMatchHeader;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly IFirebaseAuthService _auth;

    public FirebaseStorageService(IFirebaseAuthService auth)
    {
        _auth = auth;
    }

    public static string EncodeObjectPath(string objectPath) => FirebaseStorageUrls.EncodeObjectPath(objectPath);
    public static string BuildUploadUrl(string objectPath) => FirebaseStorageUrls.BuildUploadUrl(objectPath);
    public static string BuildDownloadUrl(string objectPath) => FirebaseStorageUrls.BuildDownloadUrl(objectPath);

    public async Task UploadAsync(
        string objectPath,
        byte[] data,
        string contentType,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(objectPath))
            throw new ArgumentException("Object path is required.", nameof(objectPath));
        if (data is null || data.Length == 0)
            throw new ArgumentException("Upload data is empty.", nameof(data));
        if (data.Length > ChatImageSizer.HardMaxBytes)
            throw new InvalidOperationException($"Image is too large to upload ({data.Length} bytes).");

        var idToken = await GetIdTokenAsync().ConfigureAwait(false);

        // The Firebase v0 REST API ignores x-goog-if-generation-match, so the
        // real no-overwrite guard is a metadata GET first. If the object already
        // exists (e.g. a retry after a partial send), skip rather than replace.
        if (await ObjectExistsAsync(objectPath, idToken, cancellationToken).ConfigureAwait(false))
        {
            System.Diagnostics.Debug.WriteLine($"[Storage] skip existing {objectPath}");
            progress?.Report(1);
            return;
        }

        var url = FirebaseStorageUrls.BuildUploadUrl(objectPath);

        progress?.Report(0);
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue(
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);

        using var req = new HttpRequestMessage(HttpMethod.Post, FirebaseStorageUrls.CreateRequestUri(url)) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);
        // Only create; do not replace an existing object at this path.
        req.Headers.TryAddWithoutValidation(IfGenerationMatchHeader, "0");

        using var resp = await Http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        FirestoreUsageMeter.RecordRest("POST", url, body?.Length);

        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException(
                "Firebase Storage is not provisioned yet, so photos cannot be uploaded.");
        }

        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Storage upload {(int)resp.StatusCode}: {TrimBody(body)}");
        }

        progress?.Report(1);
        System.Diagnostics.Debug.WriteLine(
            $"[Storage] ✅ uploaded {objectPath} ({data.Length} bytes)");
    }

    public async Task<byte[]?> DownloadAsync(
        string objectPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(objectPath))
            return null;

        var idToken = await GetIdTokenAsync().ConfigureAwait(false);
        var url = FirebaseStorageUrls.BuildDownloadUrl(objectPath);
        try
        {
            var bytes = await DownloadBytesAsync(url, idToken, objectPath, cancellationToken).ConfigureAwait(false);
            if (FirebaseStorageUrls.IsJpeg(bytes))
                return bytes;
        }
        catch (Exception ex)
        {
            ChatPhotoTrace($"official download failed for {objectPath}: {ex.Message}");
        }

        // If the path form was unescaped on device (404 / non-image), try the
        // query form as a last resort. Never cache a non-JPEG body.
        var fallback = FirebaseStorageUrls.BuildUploadUrl(objectPath) + "&alt=media";
        ChatPhotoTrace($"retrying download with name query for {objectPath}");
        var retry = await DownloadBytesAsync(fallback, idToken, objectPath, cancellationToken).ConfigureAwait(false);
        if (FirebaseStorageUrls.IsJpeg(retry))
            return retry;

        ChatPhotoTrace($"download not jpeg for {objectPath}, giving up");
        return null;
    }

    private async Task<byte[]?> DownloadBytesAsync(
        string url, string idToken, string objectPath, CancellationToken cancellationToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, FirebaseStorageUrls.CreateRequestUri(url));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await Http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        var contentType = resp.Content.Headers.ContentType?.ToString() ?? "";
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            FirestoreUsageMeter.RecordRest("GET", url, 0);
            ChatPhotoTrace($"download 404 {objectPath} url={url}");
            return null;
        }

        var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        FirestoreUsageMeter.RecordRest("GET", url, bytes.Length);
        var magic = bytes.Length >= 4
            ? Convert.ToHexString(bytes.AsSpan(0, 4))
            : Convert.ToHexString(bytes);
        ChatPhotoTrace(
            $"download {(int)resp.StatusCode} {objectPath} type={contentType} bytes={bytes.Length} magic={magic} url={url}");

        if (!resp.IsSuccessStatusCode)
        {
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            throw new InvalidOperationException(
                $"Storage download {(int)resp.StatusCode}: {TrimBody(text)}");
        }

        if (!FirebaseStorageUrls.IsJpeg(bytes))
        {
            var preview = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 180));
            ChatPhotoTrace($"download body is not jpeg: {preview}");
            return null;
        }

        return bytes;
    }

    internal static void ChatPhotoTrace(string message)
    {
        var line = "[ChatPhoto] " + message;
        System.Diagnostics.Debug.WriteLine(line);
        Console.WriteLine(line);
    }

    private async Task<bool> ObjectExistsAsync(
        string objectPath, string idToken, CancellationToken cancellationToken)
    {
        var url = FirebaseStorageUrls.BuildMetadataUrl(objectPath);
        using var req = new HttpRequestMessage(HttpMethod.Get, FirebaseStorageUrls.CreateRequestUri(url));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);
        using var resp = await Http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        FirestoreUsageMeter.RecordRest("GET", url, 0);
        return resp.IsSuccessStatusCode;
    }

    private async Task<string> GetIdTokenAsync()
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            throw new InvalidOperationException("No Firebase id token");
        return idToken;
    }

    private static string TrimBody(string? body)
    {
        if (string.IsNullOrEmpty(body)) return "";
        return body.Length <= 240 ? body : body[..240];
    }
}
