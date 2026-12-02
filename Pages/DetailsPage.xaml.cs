using TurfTime2.Helpers;
using TurfTime2.Services;

namespace TurfTime2;

public partial class DetailsPage : ContentPage
{
    private const string TeamNameKey = "team_name";
    private const string PageLabel = "Details";

    public DetailsPage()
    {
        InitializeComponent();
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        ApplyPageTeamTitle(this, PageLabel);
        // Local teams: only Reports is shown, so the tab stays consistent
        // without exposing shared-team options (Location, Kit, Duties, Nominations).
        // Shared teams: unchanged — only Nominations is hidden when the switch is off.
        var shared = DetailsCloudSync.IsSharedTeam();
        LocationCard.IsVisible = shared;
        KitCard.IsVisible = shared;
        DutiesCard.IsVisible = shared;
        // Do not wait for the nominations settings GET before showing Club Players —
        // a stall on that call used to leave the tile hidden for up to the HTTP timeout.
        NominationsCard.IsVisible = shared && TeamNominationsOptions.ShowDetailsTile();
        _ = RefreshNominationsCardAsync();
        ClubTeamClubSync.CurrentTeamClubChanged -= OnCurrentTeamClubChanged;
        ClubTeamClubSync.CurrentTeamClubChanged += OnCurrentTeamClubChanged;
        await RefreshClubPlayersCardAsync(shared);
    }

    protected override void OnDisappearing()
    {
        ClubTeamClubSync.CurrentTeamClubChanged -= OnCurrentTeamClubChanged;
        base.OnDisappearing();
    }

    private void OnCurrentTeamClubChanged(object? sender, EventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
            _ = RefreshClubPlayersCardAsync(DetailsCloudSync.IsSharedTeam()));
    }

    private async Task RefreshNominationsCardAsync()
    {
        try { await TeamNominationsOptions.RefreshAsync(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Details] Nominations setting: {ex.Message}"); }
        NominationsCard.IsVisible = DetailsCloudSync.IsSharedTeam() && TeamNominationsOptions.ShowDetailsTile();
    }

    /// <summary>
    /// Club players: club teams only, for club owners/admins and coaches (Admins of a club team).
    /// The page and the rules re-check access; this only decides whether to show the tile.
    /// </summary>
    private async Task RefreshClubPlayersCardAsync(bool shared)
    {
        if (!shared)
        {
            ClubPlayersCard.IsVisible = false;
            return;
        }

        ApplyClubPlayersCardFromPrefs(shared);

        var teamId = Preferences.Get("team_id", string.Empty);
        var hadClub = !string.IsNullOrWhiteSpace(ClubPlayersPage.CurrentClubId());
        try
        {
            // Await the backfill when club_id is missing so the tile can appear in place.
            // When it is already cached, refresh in the background; a change raises
            // CurrentTeamClubChanged and re-runs this method.
            if (hadClub)
                _ = ClubTeamClubSync.BackfillAsync(teamId);
            else
                await ClubTeamClubSync.BackfillAsync(teamId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Details] Club id backfill: {ex.Message}");
        }

        ApplyClubPlayersCardFromPrefs(shared);

        var clubId = ClubPlayersPage.CurrentClubId();
        if (string.IsNullOrWhiteSpace(clubId)) return;

        if (IsCurrentTeamAdmin()) return;

        try
        {
            var services = Application.Current?.Handler?.MauiContext?.Services
                           ?? Shell.Current?.Handler?.MauiContext?.Services;
            if (services?.GetService(typeof(Services.ICloudTeamService)) is not Services.ICloudTeamService teams) return;
            var role = (await teams.GetMyClubRoleAsync(clubId))?.Trim().ToLowerInvariant() ?? "";
            Preferences.Set($"club_role_{clubId}", role);
            if (string.Equals(ClubPlayersPage.CurrentClubId(), clubId, StringComparison.Ordinal))
                ApplyClubPlayersCardFromPrefs(DetailsCloudSync.IsSharedTeam());
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Details] Club role: {ex.Message}");
        }
    }

    private void ApplyClubPlayersCardFromPrefs(bool shared)
    {
        var clubId = ClubPlayersPage.CurrentClubId();
        var teamId = Preferences.Get("team_id", string.Empty);
        var perTeam = Preferences.Get($"user_role_{teamId}", string.Empty);
        if (string.IsNullOrWhiteSpace(perTeam))
            perTeam = Preferences.Get($"{teamId}_role", string.Empty);
        var global = Preferences.Get("user_role", "member");
        var cachedClubRole = string.IsNullOrWhiteSpace(clubId)
            ? ""
            : Preferences.Get($"club_role_{clubId}", string.Empty);
        ClubPlayersCard.IsVisible = ClubPlayersTile.ShouldShow(shared, clubId, perTeam, global, cachedClubRole);
    }

    private static bool IsCurrentTeamAdmin()
    {
        var teamId = Preferences.Get("team_id", string.Empty);
        var perTeam = Preferences.Get($"user_role_{teamId}", string.Empty);
        if (string.IsNullOrWhiteSpace(perTeam))
            perTeam = Preferences.Get($"{teamId}_role", string.Empty);
        return ClubPlayersTile.IsTeamAdmin(perTeam, Preferences.Get("user_role", "member"));
    }

    /// <summary>
    /// Sets nav title as "Page: TeamName" with the team name in italics.
    /// Plain <see cref="Page.Title"/> cannot mix fonts, so a Shell TitleView is used.
    /// </summary>
    internal static void ApplyPageTeamTitle(ContentPage page, string pageName)
        => ApplyPageTeamTitle(page, pageName, Preferences.Get(TeamNameKey, string.Empty));

    /// <summary>
    /// Same as <see cref="ApplyPageTeamTitle(ContentPage, string)"/> but with an explicit team name
    /// (e.g. Chat, whose selected team can differ from the app-wide Game/Details team).
    /// </summary>
    internal static void ApplyPageTeamTitle(ContentPage page, string pageName, string? teamName)
    {
        var name = teamName?.Trim();

        // Accessibility / platform fallback (single style)
        page.Title = string.IsNullOrEmpty(name) ? pageName : $"{pageName}: {name}";

        var titleColor = ResolveNavTitleColor();
        var label = new Label
        {
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
            HorizontalTextAlignment = TextAlignment.Center,
            LineBreakMode = LineBreakMode.TailTruncation,
            MaxLines = 1,
            FontSize = 17,
            TextColor = titleColor,
        };

        if (string.IsNullOrEmpty(name))
        {
            label.Text = pageName;
        }
        else
        {
            label.FormattedText = new FormattedString
            {
                Spans =
                {
                    new Span
                    {
                        Text = $"{pageName}: ",
                        FontSize = 17,
                        TextColor = titleColor,
                    },
                    new Span
                    {
                        Text = name,
                        FontSize = 17,
                        FontAttributes = FontAttributes.Italic,
                        TextColor = titleColor,
                    },
                }
            };
        }

        Shell.SetTitleView(page, label);
    }

    private static Color ResolveNavTitleColor()
    {
        var isDark = Application.Current?.RequestedTheme == AppTheme.Dark;
        return isDark ? Colors.White : Colors.Black;
    }

    private async void OnLocationTapped(object sender, EventArgs e)
    {
        await NavigateAsync("details/location", "Location");
    }

    private async void OnKitTapped(object sender, EventArgs e)
    {
        await NavigateAsync("details/kit", "Kit");
    }

    private async void OnDutiesTapped(object sender, EventArgs e)
    {
        await NavigateAsync("details/duties", "Duties");
    }

    private async void OnNominationsTapped(object sender, EventArgs e)
    {
        await NavigateAsync("details/nominations", "Nominations");
    }

    private async void OnReportsTapped(object sender, EventArgs e)
    {
        await NavigateAsync("details/reports", "Reports");
    }

    private async void OnClubPlayersTapped(object sender, EventArgs e)
    {
        await NavigateAsync("details/clubplayers", "Club players");
    }

    private async Task NavigateAsync(string route, string featureName)
    {
        try
        {
            await Shell.Current.GoToAsync(route);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Details] Navigation error ({featureName}): {ex.Message}");
            await DisplayAlert("Error", $"Could not open {featureName}.", "OK");
        }
    }
}
