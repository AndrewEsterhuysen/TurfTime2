using TurfTime2.Helpers;
using TurfTime2.Services;

namespace TurfTime2;

/// <summary>
/// Live poll results with names (specs/polls.md). Listens to the poll only while visible. The creator and team
/// Admins can close/reopen, remind (once an hour), change the deadline and delete. Anyone can email the results.
/// </summary>
public sealed class PollResultsPage : ContentPage
{
    private readonly string _teamId;
    private readonly string _pollId;
    private readonly bool _isAdmin;
    private readonly IReadOnlyDictionary<string, string> _memberNames;
    private readonly VerticalStackLayout _root = new() { Spacing = 10, Padding = new Thickness(16) };
    private IDisposable? _watch;
    private Poll? _poll;
    private string _uid = "";
    private bool _deadlineEditor;

    public PollResultsPage(string teamId, string pollId, bool isAdmin, IReadOnlyDictionary<string, string>? memberNames)
    {
        _teamId = teamId;
        _pollId = pollId;
        _isAdmin = isAdmin;
        _memberNames = memberNames is null ? new Dictionary<string, string>() : new Dictionary<string, string>(memberNames);
        Title = "Poll results";
        this.SetPv(BackgroundColorProperty, PitchVolt.Background);
        ToolbarItems.Add(new ToolbarItem("Done", null, async () => await Navigation.PopModalAsync()));
        _root.Add(PollUi.Caption("Loading…"));
        Content = new ScrollView { Content = _root };
    }

    private static IPollService? Svc => Application.Current?.Handler?.MauiContext?.Services?.GetService<IPollService>();

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        var svc = Svc;
        if (svc is null) return;
        _uid = await svc.CurrentUidAsync() ?? "";
        _watch?.Dispose();
        _watch = await svc.WatchAsync(_teamId, _pollId, p => MainThread.BeginInvokeOnMainThread(() =>
        {
            _poll = p;
            Render();
        }));
        if (_watch is null)
        {
            try { _poll = await svc.LoadAsync(_teamId, _pollId); } catch { /* offline */ }
            Render();
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        try { _watch?.Dispose(); } catch { /* ignore */ }
        _watch = null;
    }

    private int? MemberCount => _memberNames.Count > 0 ? _memberNames.Count : null;

    private void Render()
    {
        _root.Children.Clear();
        var p = _poll;
        if (p is null)
        {
            _root.Add(PollUi.Strong("This poll is no longer available."));
            _root.Add(PollUi.Caption("It may have been deleted. Closed polls are kept in Reports → Polls."));
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var tally = PollLogic.Tally(p, p.IsTeamSheet ? null : MemberCount);
        _root.Add(PollUi.Overline(("📊 " + (p.IsTeamSheet ? "Team sheet" : "Poll") + " · " + PollLogic.StatusText(p, now)).ToUpperInvariant(), p.IsClosed ? PitchVolt.TextSecondary : PitchVolt.Primary));
        _root.Add(PollUi.Strong(p.Question, 18));
        if (!string.IsNullOrWhiteSpace(p.Note)) _root.Add(PollUi.Caption(p.Note, PitchVolt.Text));
        var asked = "Asked by " + (string.IsNullOrWhiteSpace(p.CreatedByName) ? "a teammate" : p.CreatedByName);
        if (p.CreatedAt is { } c) asked += " · " + PollLogic.FormatWhen(c, null);
        _root.Add(PollUi.Caption(asked));
        _root.Add(PollUi.Strong(PollLogic.Summary(p, tally), 14));

        foreach (var g in PollLogic.Groups(p))
        {
            if (g.Answer == "maybe" && !p.HasMaybe && !p.IsTeamSheet) continue;
            var stack = new VerticalStackLayout { Spacing = 4 };
            stack.Add(PollUi.Overline($"{g.Label.ToUpperInvariant()} ({g.Lines.Count})", g.Answer == "none" ? PitchVolt.TextSecondary : PollUi.AnswerColor(g.Answer)));
            if (g.Lines.Count == 0) stack.Add(PollUi.Caption("—"));
            foreach (var line in g.Lines)
            {
                var row = new VerticalStackLayout { Spacing = 0 };
                row.Add(PollUi.Strong(line.Name, 14));
                if (!string.IsNullOrWhiteSpace(line.Detail)) row.Add(PollUi.Caption(line.Detail));
                stack.Add(row);
            }
            _root.Add(PollUi.Card(stack));
        }

        if (!p.IsTeamSheet && _memberNames.Count > 0)
        {
            var notVoted = _memberNames.Where(kv => !p.Votes.ContainsKey(kv.Key)).Select(kv => string.IsNullOrWhiteSpace(kv.Value) ? "Teammate" : kv.Value).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            var stack = new VerticalStackLayout { Spacing = 4 };
            stack.Add(PollUi.Overline($"NOT VOTED ({notVoted.Count})", PitchVolt.TextSecondary));
            stack.Add(PollUi.Caption(notVoted.Count == 0 ? "Everyone has voted." : string.Join(", ", notVoted)));
            _root.Add(PollUi.Card(stack));
        }

        var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
        actions.Add(PollUi.TextButton("Email results", () => EmailAsync(p)));
        if (PollLogic.CanManage(p, _uid, _isAdmin))
        {
            if (!p.IsClosed)
            {
                if (PollLogic.CanRemind(p, now)) actions.Add(PollUi.TextButton("Remind everyone", () => RemindAsync(p)));
                actions.Add(PollUi.TextButton("Change deadline", () => { _deadlineEditor = !_deadlineEditor; Render(); return Task.CompletedTask; }));
                actions.Add(PollUi.TextButton("Close poll", () => CloseAsync(p), PitchVolt.Danger));
            }
            else
            {
                actions.Add(PollUi.TextButton("Reopen", () => ReopenAsync(p)));
            }
            actions.Add(PollUi.TextButton("Delete poll", () => DeleteAsync(p), PitchVolt.Danger));
        }
        _root.Add(actions);
        if (_deadlineEditor && !p.IsClosed) _root.Add(DeadlineEditor(p));
        if (p.IsClosed) _root.Add(PollUi.Caption("Closed polls are saved to the season log in Reports → Polls."));
    }

    private View DeadlineEditor(Poll p)
    {
        var local = (p.ClosesAt ?? DateTimeOffset.Now.AddDays(1)).ToLocalTime();
        var date = new DatePicker { Date = local.Date, MinimumDate = DateTime.Today, MaximumDate = DateTime.Today.AddDays(365) };
        var time = new TimePicker { Time = p.ClosesAt is null ? new TimeSpan(18, 0, 0) : local.TimeOfDay };
        var pickers = new HorizontalStackLayout { Spacing = 12 };
        pickers.Add(date);
        pickers.Add(time);
        var buttons = new HorizontalStackLayout { Spacing = 8 };
        buttons.Add(PollUi.TextButton("Save deadline", async () =>
        {
            object? dv = date.Date;
            object? tv = time.Time;
            var day = dv is DateTime dd ? dd.Date : DateTime.Today;
            var tod = tv is TimeSpan ts ? ts : TimeSpan.Zero;
            var at = new DateTimeOffset(DateTime.SpecifyKind(day + tod, DateTimeKind.Local)).ToUniversalTime();
            if (at <= DateTimeOffset.UtcNow.AddMinutes(1)) { await DisplayAlert("Deadline", "Pick a time in the future.", "OK"); return; }
            await Run(Svc?.SetDeadlineAsync(p.TeamId, p.Id, at));
            _deadlineEditor = false;
            Render();
        }));
        if (p.ClosesAt is not null)
            buttons.Add(PollUi.TextButton("Remove deadline", async () =>
            {
                await Run(Svc?.SetDeadlineAsync(p.TeamId, p.Id, null));
                _deadlineEditor = false;
                Render();
            }, PitchVolt.TextSecondary));
        var stack = new VerticalStackLayout { Spacing = 6 };
        stack.Add(PollUi.Overline("DEADLINE"));
        stack.Add(pickers);
        stack.Add(buttons);
        return PollUi.Card(stack);
    }

    private async Task Run(Task<PollWriteResult>? op)
    {
        if (op is null) return;
        var r = await op;
        if (!r.Ok) await DisplayAlert("Poll", r.Error ?? "Couldn't save.", "OK");
    }

    private static string MyName()
    {
        var n = UserDisplayName.Get();
        return string.IsNullOrWhiteSpace(n) ? "Teammate" : n.Trim();
    }

    private async Task CloseAsync(Poll p)
    {
        if (!await DisplayAlert("Close poll?", "No one can answer after it closes. The results go to the season log in Reports.", "Close poll", "Cancel")) return;
        await Run(Svc?.CloseAsync(p.TeamId, p.Id, "manual"));
    }

    private async Task ReopenAsync(Poll p)
    {
        var future = p.ClosesAt is { } d && d > DateTimeOffset.UtcNow.AddMinutes(1) ? d : (DateTimeOffset?)null;
        var msg = future is null ? "It will stay open until you close it (no deadline). Its season log entry updates when it closes again." : "It will close at its deadline. Its season log entry updates when it closes again.";
        if (!await DisplayAlert("Reopen poll?", msg, "Reopen", "Cancel")) return;
        await Run(Svc?.ReopenAsync(p.TeamId, p.Id, future));
    }

    private async Task RemindAsync(Poll p)
    {
        if (!await DisplayAlert("Send a reminder?", "Everyone in the team gets a notification asking them to answer.", "Send", "Cancel")) return;
        if (Svc is { } s) await Run(s.RemindAsync(p, MyName()));
    }

    private async Task DeleteAsync(Poll p)
    {
        var extra = p.IsClosed ? "Its results stay in the season log." : "If anyone has answered, the results so far are kept in the season log.";
        if (!await DisplayAlert("Delete poll?", "This removes the poll from Chat for everyone. " + extra, "Delete", "Cancel")) return;
        var s = Svc;
        if (s is null) return;
        var r = await s.DeleteAsync(p.TeamId, p.Id);
        if (!r.Ok) { await DisplayAlert("Poll", r.Error ?? "Couldn't delete.", "OK"); return; }
        new PollDeviceState(new PreferencesBroadcastStore()).Forget(p.TeamId, p.Id);
        await Navigation.PopModalAsync();
    }

    private async Task EmailAsync(Poll p)
    {
        try
        {
            var team = Preferences.Get($"{p.TeamId}_name", string.Empty);
            if (string.IsNullOrWhiteSpace(team)) team = Preferences.Get($"{p.TeamId}_team_name", string.Empty);
            var html = PollReportHtml.ForPoll(PollLogParser.FromPoll(p, p.IsTeamSheet ? null : MemberCount), team);
            await Email.ComposeAsync(new EmailMessage { Subject = PollReportHtml.EmailSubject, Body = html, BodyFormat = EmailBodyFormat.Html });
        }
        catch (Exception ex)
        {
            await DisplayAlert("Email", $"Could not compose email: {ex.Message}", "OK");
        }
    }
}
