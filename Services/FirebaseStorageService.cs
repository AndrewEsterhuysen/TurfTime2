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

        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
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

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await Http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            FirestoreUsageMeter.RecordRest("GET", url, 0);
            return null;
        }

        var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        FirestoreUsageMeter.RecordRest("GET", url, bytes.Length);

        if (!resp.IsSuccessStatusCode)
        {
            var text = System.Text.Encoding.UTF8.GetString(bytes);
            throw new InvalidOperationException(
                $"Storage download {(int)resp.StatusCode}: {TrimBody(text)}");
        }

        return bytes;
    }

    private async Task<bool> ObjectExistsAsync(
        string objectPath, string idToken, CancellationToken cancellationToken)
    {
        var url = FirebaseStorageUrls.BuildMetadataUrl(objectPath);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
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
