namespace TurfTime2;

public partial class HelpPage : ContentPage
{
    public HelpPage()
    {
        InitializeComponent();

        helpWebView.Source = new HtmlWebViewSource
        {
            Html = GetHelpHtml()
        };

        // Pitch & Volt: re-render the help HTML in the matching light/dark palette when the theme changes.
        if (Application.Current is not null)
            Application.Current.RequestedThemeChanged += (_, _) =>
                MainThread.BeginInvokeOnMainThread(() =>
                    helpWebView.Source = new HtmlWebViewSource { Html = GetHelpHtml() });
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
}
