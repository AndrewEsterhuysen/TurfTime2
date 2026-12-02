using TurfTime2.Helpers;
using TurfTime2.Services;

namespace TurfTime2;

/// <summary>Full-screen chat photo viewer. Starts with the thumbnail, then loads the full JPEG.</summary>
public sealed class ChatImageViewerPage : ContentPage
{
    public ChatImageViewerPage(ChatMessage message, IChatImageCache cache)
    {
        Title = "Photo";
        BackgroundColor = Colors.Black;
        Shell.SetNavBarIsVisible(this, false);

        var image = new Image
        {
            Aspect = Aspect.AspectFit,
            HorizontalOptions = LayoutOptions.Fill,
            VerticalOptions = LayoutOptions.Fill
        };

        var preview = ChatPhotoUi.EnsureThumbCache(cache, message);
        if (FirebaseStorageUrls.IsJpegFile(preview))
            image.Source = ImageSource.FromFile(preview);
        else if (message.LocalPreviewBytes is { Length: > 0 } && FirebaseStorageUrls.IsJpeg(message.LocalPreviewBytes))
            image.Source = ImageSource.FromStream(() => new MemoryStream(message.LocalPreviewBytes));

        var spinner = new ActivityIndicator
        {
            IsRunning = true,
            IsVisible = true,
            Color = Colors.White,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center
        };

        var close = new Button
        {
            Text = PitchVolt.IconClose,
            FontFamily = PitchVolt.IconFont,
            FontSize = 24,
            WidthRequest = 44,
            HeightRequest = 44,
            CornerRadius = 22,
            Padding = 0,
            BackgroundColor = Color.FromArgb("#66000000"),
            TextColor = Colors.White,
            HorizontalOptions = LayoutOptions.Start,
            VerticalOptions = LayoutOptions.Start,
            Margin = new Thickness(16, 48, 0, 0)
        };
        SemanticProperties.SetDescription(close, "Close");
        close.Clicked += async (_, _) => await Navigation.PopModalAsync();

        var grid = new Grid();
        grid.Add(image);
        grid.Add(spinner);
        grid.Add(close);
        Content = grid;

        var closeTap = new TapGestureRecognizer();
        closeTap.Tapped += async (_, _) => await Navigation.PopModalAsync();
        // Don't add to the image — only a close button, so users can inspect the photo.

        _ = LoadFullAsync(message, cache, image, spinner);
    }

    private static async Task LoadFullAsync(
        ChatMessage message, IChatImageCache cache, Image image, ActivityIndicator spinner)
    {
        try
        {
            var thumbPath = await cache.GetLocalPathAsync(message.ThumbPath).ConfigureAwait(false);
            if (FirebaseStorageUrls.IsJpegFile(thumbPath) && image.Source is null)
            {
                await MainThread.InvokeOnMainThreadAsync(() => image.Source = ImageSource.FromFile(thumbPath));
            }

            var fullPath = await cache.GetLocalPathAsync(message.ImagePath).ConfigureAwait(false);
            if (fullPath is not null)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    image.Source = ImageSource.FromFile(fullPath);
                    spinner.IsVisible = false;
                    spinner.IsRunning = false;
                });
                return;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatImageViewer] {ex.Message}");
        }

        await MainThread.InvokeOnMainThreadAsync(() =>
        {
            spinner.IsVisible = false;
            spinner.IsRunning = false;
        });
    }
}
