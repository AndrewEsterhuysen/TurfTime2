using TurfTime2.Helpers;

namespace TurfTime2.Services;

/// <summary>
/// Platform JPEG resize for chat photos. Re-encoding strips EXIF and location.
/// No extra image package — uses UIKit / Android Bitmap so the app does not grow.
/// </summary>
public sealed class ChatImageProcessor : IChatImageProcessor
{
    public Task<ChatImagePayload> ProcessAsync(Stream source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Task.Run(() => Process(source, cancellationToken), cancellationToken);
    }

    private static ChatImagePayload Process(Stream source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var ms = new MemoryStream();
        source.CopyTo(ms);
        var original = ms.ToArray();
        if (original.Length == 0)
            throw new InvalidOperationException("The selected photo was empty.");

#if IOS || MACCATALYST
        return ProcessApple(original);
#elif ANDROID
        return ProcessAndroid(original);
#else
        throw new PlatformNotSupportedException("Chat photo resize is only implemented on iOS and Android.");
#endif
    }

#if IOS || MACCATALYST
    private static ChatImagePayload ProcessApple(byte[] original)
    {
        using var data = Foundation.NSData.FromArray(original);
        using var src = UIKit.UIImage.LoadFromData(data)
            ?? throw new InvalidOperationException("Could not read the selected photo.");

        // Draw into a new context so orientation is baked in and EXIF is dropped.
        var fullSize = ChatImageSizer.FitFull((int)Math.Round(src.Size.Width), (int)Math.Round(src.Size.Height));
        using var fullImage = DrawScaled(src, fullSize.Width, fullSize.Height);
        var fullJpeg = EncodeJpeg(fullImage, ChatImageSizer.JpegQuality);

        var quality = ChatImageSizer.JpegQuality;
        while (fullJpeg.Length > ChatImageSizer.TargetMaxBytes && quality > 50)
        {
            quality -= 10;
            fullJpeg = EncodeJpeg(fullImage, quality);
        }

        if (fullJpeg.Length > ChatImageSizer.HardMaxBytes)
        {
            var tighter = ChatImageSizer.Fit(fullSize.Width, fullSize.Height, 1200);
            using var smaller = DrawScaled(src, tighter.Width, tighter.Height);
            fullJpeg = EncodeJpeg(smaller, 60);
            if (fullJpeg.Length > ChatImageSizer.HardMaxBytes)
                throw new InvalidOperationException("Photo is still too large after compression.");
            var thumbSize = ChatImageSizer.FitThumb(tighter.Width, tighter.Height);
            using var thumbImage = DrawScaled(src, thumbSize.Width, thumbSize.Height);
            var thumbJpeg = EncodeJpeg(thumbImage, 70);
            return new ChatImagePayload
            {
                FullJpeg = fullJpeg,
                ThumbJpeg = thumbJpeg,
                Width = tighter.Width,
                Height = tighter.Height
            };
        }

        var thumb = ChatImageSizer.FitThumb(fullSize.Width, fullSize.Height);
        using var thumbImg = DrawScaled(src, thumb.Width, thumb.Height);
        var thumbBytes = EncodeJpeg(thumbImg, 70);
        return new ChatImagePayload
        {
            FullJpeg = fullJpeg,
            ThumbJpeg = thumbBytes,
            Width = fullSize.Width,
            Height = fullSize.Height
        };
    }

    private static UIKit.UIImage DrawScaled(UIKit.UIImage src, int width, int height)
    {
        var size = new CoreGraphics.CGSize(width, height);
        var format = new UIKit.UIGraphicsImageRendererFormat
        {
            Opaque = true,
            Scale = 1f
        };
        var renderer = new UIKit.UIGraphicsImageRenderer(size, format);
        return renderer.CreateImage(_ =>
            src.Draw(new CoreGraphics.CGRect(0, 0, width, height)));
    }

    private static byte[] EncodeJpeg(UIKit.UIImage image, int qualityPercent)
    {
        var q = Math.Clamp(qualityPercent, 1, 100) / 100f;
        using var data = image.AsJPEG(q)
            ?? throw new InvalidOperationException("Could not encode the photo.");
        return data.ToArray();
    }
#endif

#if ANDROID
    private static ChatImagePayload ProcessAndroid(byte[] original)
    {
        var rotated = DecodeAndOrient(original);
        try
        {
            var fullSize = ChatImageSizer.FitFull(rotated.Width, rotated.Height);
            using var fullBmp = ScaleBitmap(rotated, fullSize.Width, fullSize.Height);
            var quality = ChatImageSizer.JpegQuality;
            var fullJpeg = EncodeJpeg(fullBmp, quality);
            while (fullJpeg.Length > ChatImageSizer.TargetMaxBytes && quality > 50)
            {
                quality -= 10;
                fullJpeg = EncodeJpeg(fullBmp, quality);
            }

            int outW = fullSize.Width, outH = fullSize.Height;
            if (fullJpeg.Length > ChatImageSizer.HardMaxBytes)
            {
                var tighter = ChatImageSizer.Fit(fullSize.Width, fullSize.Height, 1200);
                using var smaller = ScaleBitmap(rotated, tighter.Width, tighter.Height);
                fullJpeg = EncodeJpeg(smaller, 60);
                if (fullJpeg.Length > ChatImageSizer.HardMaxBytes)
                    throw new InvalidOperationException("Photo is still too large after compression.");
                outW = tighter.Width;
                outH = tighter.Height;
            }

            var thumb = ChatImageSizer.FitThumb(outW, outH);
            using var thumbBmp = ScaleBitmap(rotated, thumb.Width, thumb.Height);
            var thumbJpeg = EncodeJpeg(thumbBmp, 70);
            return new ChatImagePayload
            {
                FullJpeg = fullJpeg,
                ThumbJpeg = thumbJpeg,
                Width = outW,
                Height = outH
            };
        }
        finally
        {
            rotated.Recycle();
            rotated.Dispose();
        }
    }

    private static Android.Graphics.Bitmap DecodeAndOrient(byte[] original)
    {
        var bounds = new Android.Graphics.BitmapFactory.Options { InJustDecodeBounds = true };
        Android.Graphics.BitmapFactory.DecodeByteArray(original, 0, original.Length, bounds);
        if (bounds.OutWidth <= 0 || bounds.OutHeight <= 0)
            throw new InvalidOperationException("Could not read the selected photo.");

        // Sample down close to the full long edge so we do not decode a 12 MP bitmap whole.
        var sample = 1;
        var longEdge = Math.Max(bounds.OutWidth, bounds.OutHeight);
        while (longEdge / (sample * 2) >= ChatImageSizer.FullLongEdge)
            sample *= 2;

        var opts = new Android.Graphics.BitmapFactory.Options
        {
            InSampleSize = sample,
            InPreferredConfig = Android.Graphics.Bitmap.Config.Argb8888!
        };
        var bmp = Android.Graphics.BitmapFactory.DecodeByteArray(original, 0, original.Length, opts)
            ?? throw new InvalidOperationException("Could not decode the selected photo.");

        try
        {
            var degrees = ReadExifRotation(original);
            if (degrees == 0)
                return bmp;

            using var matrix = new Android.Graphics.Matrix();
            matrix.PostRotate(degrees);
            var rotated = Android.Graphics.Bitmap.CreateBitmap(bmp, 0, 0, bmp.Width, bmp.Height, matrix, true);
            if (!ReferenceEquals(rotated, bmp))
            {
                bmp.Recycle();
                bmp.Dispose();
            }
            return rotated;
        }
        catch
        {
            return bmp;
        }
    }

    private static int ReadExifRotation(byte[] original)
    {
        try
        {
            using var stream = new MemoryStream(original);
            var exif = new AndroidX.ExifInterface.Media.ExifInterface(stream);
            var orient = exif.GetAttributeInt(
                AndroidX.ExifInterface.Media.ExifInterface.TagOrientation,
                AndroidX.ExifInterface.Media.ExifInterface.OrientationNormal);
            return orient switch
            {
                AndroidX.ExifInterface.Media.ExifInterface.OrientationRotate90 => 90,
                AndroidX.ExifInterface.Media.ExifInterface.OrientationRotate180 => 180,
                AndroidX.ExifInterface.Media.ExifInterface.OrientationRotate270 => 270,
                _ => 0
            };
        }
        catch
        {
            return 0;
        }
    }

    private static Android.Graphics.Bitmap ScaleBitmap(Android.Graphics.Bitmap src, int width, int height)
    {
        if (src.Width == width && src.Height == height)
            return Android.Graphics.Bitmap.CreateBitmap(src);
        return Android.Graphics.Bitmap.CreateScaledBitmap(src, width, height, true);
    }

    private static byte[] EncodeJpeg(Android.Graphics.Bitmap bitmap, int quality)
    {
        using var ms = new MemoryStream();
        if (!bitmap.Compress(Android.Graphics.Bitmap.CompressFormat.Jpeg!, Math.Clamp(quality, 1, 100), ms))
            throw new InvalidOperationException("Could not encode the photo.");
        return ms.ToArray();
    }
#endif
}
