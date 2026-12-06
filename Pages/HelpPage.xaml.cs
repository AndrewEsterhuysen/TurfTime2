namespace TurfTime2;

public partial class HelpPage : ContentPage, Helpers.ICollapseOnTabNavigation
{
    public HelpPage()
    {
        InitializeComponent();

        helpWebView.Navigating += OnHelpNavigating;
        helpWebView.Source = new HtmlWebViewSource
        {
            Html = GetHelpHtml()
        };

        // Pitch & Volt: re-render the help HTML in the matching light/dark palette when the theme changes.
        if (Application.Current is not null)
            Application.Current.RequestedThemeChanged += (_, _) =>
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    helpWebView.Source = new HtmlWebViewSource { Html = GetHelpHtml() };
                    DetailsPage.ApplyPageTeamTitle(this, "Help", null);
                });
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Same nav-bar title treatment as the other pages (standard text colour, not the
        // Shell default accent). Help is not team-specific, so no team name is appended.
        DetailsPage.ApplyPageTeamTitle(this, "Help", null);
        // Reaching Help by any route (tab bar, deep link, back) starts with every topic closed.
        CollapseExpandersOnTabNavigation();
    }

    /// <summary>Closes every open topic and returns to the top of the page.</summary>
    public void CollapseExpandersOnTabNavigation()
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            try
            {
                await helpWebView.EvaluateJavaScriptAsync(Helpers.HelpHtml.CollapseAllScript);
            }
            catch (Exception ex)
            {
                // Page not loaded yet: the HTML is generated with every topic closed anyway.
                System.Diagnostics.Debug.WriteLine($"[Help] collapse: {ex.Message}");
            }
        });
    }

    private string GetBuildDateTime()
    {
        try
        {
            var version = AppInfo.Current.VersionString;
            var buildNumber = AppInfo.Current.BuildString;

#if WINDOWS
            version = "1.0.3";
            return $"v{version} (Build {buildNumber}) | unknown | unknown";
#elif ANDROID || IOS || MACCATALYST
            var gitCommit = BuildInfo.GitCommit;
            var buildTime = BuildInfo.BuildTime;
            return $"v{version} (Build {buildNumber}) | {gitCommit} | {buildTime}";
#else
            return $"v{version} (Build {buildNumber}) | unknown | unknown";
#endif
        }
        catch
        {
            return "v1.0.0 (Build 2) | unknown";
        }
    }

    private string GetHelpHtml()
        => Helpers.HelpHtml.Build(Application.Current?.RequestedTheme == AppTheme.Dark, GetBuildDateTime());

    /// <summary>
    /// Opens mailto and http(s) links (the Privacy Policy) in the system browser / mail app
    /// so the Help WebView is not replaced by that page.
    /// </summary>
    private static async void OnHelpNavigating(object? sender, WebNavigatingEventArgs e)
    {
        if (!Uri.TryCreate(e.Url, UriKind.Absolute, out var uri))
            return;
        if (uri.Scheme is not ("http" or "https" or "mailto"))
            return;

        e.Cancel = true;
        try
        {
            await Launcher.OpenAsync(uri);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Help] open link: {ex.Message}");
        }
    }
}
