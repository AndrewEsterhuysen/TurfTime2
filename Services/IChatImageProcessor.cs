namespace TurfTime2.Services;

/// <summary>One resized chat photo ready to upload.</summary>
public sealed class ChatImagePayload
{
    public required byte[] FullJpeg { get; init; }
    public required byte[] ThumbJpeg { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
}

/// <summary>Shrink a picked or captured photo on the device. Strips EXIF/location by re-encoding.</summary>
public interface IChatImageProcessor
{
    Task<ChatImagePayload> ProcessAsync(Stream source, CancellationToken cancellationToken = default);
}
