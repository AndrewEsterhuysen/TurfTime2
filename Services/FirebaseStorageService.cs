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
    // Not provisioned yet — uploads will 404 until Andrew enables Storage.
    public const string Bucket = "turf-timer.firebasestorage.app";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly IFirebaseAuthService _auth;

    public FirebaseStorageService(IFirebaseAuthService auth)
    {
        _auth = auth;
    }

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
        var url =
            $"https://firebasestorage.googleapis.com/v0/b/{Bucket}/o?name={Uri.EscapeDataString(objectPath)}";

        progress?.Report(0);
        using var content = new ByteArrayContent(data);
        content.Headers.ContentType = new MediaTypeHeaderValue(
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);

        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);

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
        var encoded = Uri.EscapeDataString(objectPath);
        var url = $"https://firebasestorage.googleapis.com/v0/b/{Bucket}/o/{encoded}?alt=media";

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
            throw new InvalidOperationException(
                $"Storage download {(int)resp.StatusCode}: {TrimBody(System.Text.Encoding.UTF8.GetString(bytes))}");
        }

        return bytes;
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
