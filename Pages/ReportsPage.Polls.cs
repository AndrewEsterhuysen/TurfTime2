using TurfTime2.Helpers;
using TurfTime2.Services;

namespace TurfTime2;

/// <summary>
/// Reports → Polls (specs/polls.md): the season log (calendar year) in the match report's layout, with the same
/// View / HTML email / Report attachment buttons. Shared teams only; all members can read it.
/// </summary>
public partial class ReportsPage
{
    private bool _pollMode;
    private string _pollReportId = "";
    private PollSeasonDoc? _season;
    private List<string> _seasonOptions = new();
    private bool _pollPickersLoading;

    private static IPollService? PollSvc => Application.Current?.Handler?.MauiContext?.Services?.GetService<IPollService>();

    private void UpdateReportKindSwitch()
    {
        var shared = IsSharedTeam() && !TeamOnlineAccessCache.IsPaused(Preferences.Get("team_id", ""));
        ReportKindSwitch.IsVisible = shared;
        if (!shared && _pollMode) SetPollMode(false);
        StyleKindButtons();
    }

    private void StyleKindButtons()
    {
        foreach (var (b, sel) in new[] { (MatchesKindButton, !_pollMode), (PollsKindButton, _pollMode) })
        {
            b.SetPv(BackgroundColorProperty, sel ? PitchVolt.Primary : PitchVolt.Surface);
            b.SetPv(Button.TextColorProperty, sel ? PitchVolt.OnPrimary : PitchVolt.Text);
            b.SetPv(Button.BorderColorProperty, sel ? PitchVolt.Primary : PitchVolt.Outline);
        }
    }

    private void OnMatchesKindClicked(object? sender, EventArgs e) => SetPollMode(false);

    private void OnPollsKindClicked(object? sender, EventArgs e) => SetPollMode(true);

    private void SetPollMode(bool polls)
    {
        if (_pollMode == polls) return;
        _pollMode = polls;
        StyleKindButtons();
        GamePickerCard.IsVisible = !polls;
        PollPickerCard.IsVisible = polls;
        NominationsButton.IsVisible = false;
        currentHtmlReport = "";
        currentSavedReportPath = "";
        DetailsPage.ApplyPageTeamTitle(this, polls ? "Poll Reports" : "Match Reports");
        if (polls)
        {
            ReportWebView.Source = new HtmlWebViewSource { Html = PollReportHtml.Empty(TeamName(), "Choose a season and a poll.") };
            PopulateSeasons();
        }
        else
        {
            // Back to matches: re-run the existing selection so the match report shows again.
            OnGameSessionSelected(GameSessionPicker, EventArgs.Empty);
        }
    }

    private static string TeamName() => Preferences.Get("team_name", "");

    private static TimeZoneInfo? Sydney()
    {
        foreach (var id in new[] { "Australia/Sydney", "AUS Eastern Standard Time" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); } catch { /* try next */ }
        }
        return null;
    }

    private void PopulateSeasons()
    {
        var current = int.Parse(PollLogic.SeasonOf(DateTimeOffset.UtcNow, Sydney()));
        _seasonOptions = Enumerable.Range(0, Math.Max(1, current - 2026 + 1)).Select(i => (current - i).ToString()).ToList();
        _pollPickersLoading = true;
        PollSeasonPicker.ItemsSource = _seasonOptions.Select(s => "Season " + s).ToList();
        PollSeasonPicker.SelectedIndex = -1;
        _pollPickersLoading = false;
        PollSeasonPicker.SelectedIndex = 0;
    }

    private async void OnPollSeasonSelected(object? sender, EventArgs e)
    {
        if (_pollPickersLoading) return;
        var idx = PollSeasonPicker.SelectedIndex;
        if (idx < 0 || idx >= _seasonOptions.Count) return;
        var season = _seasonOptions[idx];
        var teamId = Preferences.Get("team_id", "");
        StatusLabel.Text = "Loading polls...";
        StatusLabel.IsVisible = true;
        _season = PollSvc is { } svc ? await svc.LoadSeasonAsync(teamId, season) : null;
        StatusLabel.IsVisible = false;
        if (!_pollMode) return;

        _pollPickersLoading = true;
        if (_season is null)
        {
            PollEntryPicker.ItemsSource = new List<string>();
            _pollPickersLoading = false;
            ShowPollHtml(PollReportHtml.Empty(TeamName(), "Couldn't load the poll log. Check your connection and try again."), "");
            return;
        }
        var items = new List<string> { $"All polls in {season} ({_season.Entries.Count})" };
        items.AddRange(_season.Entries.Select(x => (x.ClosedAt is { } c ? c.ToLocalTime().ToString("d MMM") + " · " : "") + x.Question));
        PollEntryPicker.ItemsSource = items;
        PollEntryPicker.SelectedIndex = -1;
        _pollPickersLoading = false;
        PollEntryPicker.SelectedIndex = 0;
    }

    private void OnPollEntrySelected(object? sender, EventArgs e)
    {
        if (_pollPickersLoading || _season is null) return;
        var idx = PollEntryPicker.SelectedIndex;
        if (idx < 0) return;
        if (idx == 0)
        {
            ShowPollHtml(_season.Entries.Count == 0
                ? PollReportHtml.Empty(TeamName(), $"No closed polls in {_season.Season} yet.")
                : PollReportHtml.ForSeason(_season.Season, _season.Entries, TeamName()), "season" + _season.Season);
            return;
        }
        if (idx - 1 >= _season.Entries.Count) return;
        var entry = _season.Entries[idx - 1];
        ShowPollHtml(PollReportHtml.ForPoll(entry, TeamName()), entry.PollId);
    }

    private void ShowPollHtml(string html, string id)
    {
        currentHtmlReport = html;
        currentSavedReportPath = "";
        _pollReportId = id;
        ReportWebView.Source = new HtmlWebViewSource { Html = html };
    }
}
