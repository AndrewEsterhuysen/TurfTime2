namespace TurfTime2.Services;

/// <summary>
/// Firebase Storage over the REST API, authenticated with the user's ID token.
/// No native Storage SDK — keeps the app size down.
/// </summary>
public interface IFirebaseStorageService
{
    Task UploadAsync(
        string objectPath,
        byte[] data,
        string contentType,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);

    Task<byte[]?> DownloadAsync(
        string objectPath,
        CancellationToken cancellationToken = default);
}
