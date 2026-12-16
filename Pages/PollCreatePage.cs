using TurfTime2.Helpers;
using TurfTime2.Services;

namespace TurfTime2;

/// <summary>New poll (specs/polls.md): team sheet (Admins) or Yes/No poll, optional note, optional deadline.</summary>
public sealed class PollCreatePage : ContentPage
{
    private readonly string _teamId;
    private readonly bool _isAdmin;
    private string _kind;
    private readonly Button _sheetKind;
    private readonly Button _generalKind;
    private readonly Entry _question;
    private readonly Editor _note;
    private readonly Switch _maybe;
    private readonly View _maybeRow;
    private readonly VerticalStackLayout _sheetSection;
    private readonly Label _rosterLabel;
    private readonly List<Entry> _guests = new();
    private readonly Switch _deadlineOn;
    private readonly DatePicker _date;
    private readonly TimePicker _time;
    private readonly View _deadlineRow;
    private readonly Button _create;
    private readonly Label _error;
    private List<(int SlotId, string Name, string PlayerId, bool Borrowed)> _players = new();
    private bool _rosterLoaded;

    public PollCreatePage(string teamId, bool isAdmin)
    {
        _teamId = teamId;
        _isAdmin = isAdmin;
        _kind = isAdmin ? PollKinds.TeamSheet : PollKinds.General;
        Title = "New poll";
        this.SetPv(BackgroundColorProperty, PitchVolt.Background);
        ToolbarItems.Add(new ToolbarItem("Cancel", null, async () => await Navigation.PopModalAsync()));

        var root = new VerticalStackLayout { Spacing = 12, Padding = new Thickness(16) };

        _sheetKind = KindButton("Team sheet", PollKinds.TeamSheet);
        _generalKind = KindButton("Yes / No poll", PollKinds.General);
        var kinds = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 8 };
        kinds.Add(_sheetKind, 0, 0);
        kinds.Add(_generalKind, 1, 0);
        if (isAdmin) root.Add(kinds);

        root.Add(PollUi.Overline("QUESTION"));
        _question = new Entry { Placeholder = "e.g. Who is coming to training on Tuesday?", MaxLength = PollLogic.QuestionMax, FontSize = 15 };
        _question.SetPv(Entry.TextColorProperty, PitchVolt.Text);
        root.Add(PollUi.Card(_question));

        root.Add(PollUi.Overline("NOTE (OPTIONAL)"));
        _note = new Editor { Placeholder = "Time, place, what to bring…", MaxLength = PollLogic.NoteMax, AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 60, FontSize = 14 };
        _note.SetPv(Editor.TextColorProperty, PitchVolt.Text);
        root.Add(PollUi.Card(_note));

        _maybe = new Switch { IsToggled = false };
        _maybeRow = SwitchRow("Include Maybe", _maybe);
        root.Add(_maybeRow);

        _sheetSection = new VerticalStackLayout { Spacing = 8 };
        _rosterLabel = PollUi.Caption("Loading team sheet…");
        _sheetSection.Add(PollUi.Overline("TEAM SHEET"));
        _sheetSection.Add(_rosterLabel);
        _sheetSection.Add(PollUi.Caption("Everyone answers Yes, No or Maybe for each player. Add up to 4 guests (e.g. a friend visiting):"));
        for (var i = 0; i < PollLogic.GuestMax; i++)
        {
            var e = new Entry { Placeholder = $"Guest {i + 1} (optional)", MaxLength = 40, FontSize = 14 };
            e.SetPv(Entry.TextColorProperty, PitchVolt.Text);
            _guests.Add(e);
            _sheetSection.Add(PollUi.Card(e));
        }
        root.Add(_sheetSection);

        _deadlineOn = new Switch { IsToggled = false };
        root.Add(SwitchRow("Close automatically at a deadline", _deadlineOn));
        var tomorrow = DateTime.Today.AddDays(1);
        _date = new DatePicker { Date = tomorrow, MinimumDate = DateTime.Today, MaximumDate = DateTime.Today.AddDays(365) };
        _time = new TimePicker { Time = new TimeSpan(18, 0, 0) };
        var dl = new HorizontalStackLayout { Spacing = 12 };
        dl.Add(_date);
        dl.Add(_time);
        _deadlineRow = dl;
        _deadlineRow.IsVisible = false;
        _deadlineOn.Toggled += (_, e) => _deadlineRow.IsVisible = e.Value;
        root.Add(_deadlineRow);
        root.Add(PollUi.Caption("You (and team Admins) can close the poll any time. Results show names as people answer."));

        _error = PollUi.Caption("", PitchVolt.Danger);
        _error.IsVisible = false;
        root.Add(_error);

        _create = new Button { Text = "Create poll", FontFamily = "InterSemiBold", FontSize = 16, CornerRadius = 22, HeightRequest = 48 };
        _create.SetPv(BackgroundColorProperty, PitchVolt.Primary);
        _create.SetPv(Button.TextColorProperty, PitchVolt.OnPrimary);
        _create.Clicked += async (_, _) => await CreateAsync();
        root.Add(_create);

        Content = new ScrollView { Content = root };
        ApplyKind();
    }

    private Button KindButton(string text, string kind)
    {
        var b = new Button { Text = text, FontFamily = "InterSemiBold", FontSize = 14, CornerRadius = 18, HeightRequest = 40, BorderWidth = 1 };
        b.Clicked += (_, _) =>
        {
            _kind = kind;
            ApplyKind();
        };
        return b;
    }

    private static View SwitchRow(string text, Switch sw)
    {
        var g = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        var l = PollUi.Strong(text, 14);
        l.VerticalOptions = LayoutOptions.Center;
        g.Add(l, 0, 0);
        g.Add(sw, 1, 0);
        return g;
    }

    private void ApplyKind()
    {
        foreach (var (b, k) in new[] { (_sheetKind, PollKinds.TeamSheet), (_generalKind, PollKinds.General) })
        {
            var sel = _kind == k;
            b.SetPv(BackgroundColorProperty, sel ? PitchVolt.Primary : PitchVolt.Surface);
            b.SetPv(Button.TextColorProperty, sel ? PitchVolt.OnPrimary : PitchVolt.Text);
            b.SetPv(Button.BorderColorProperty, sel ? PitchVolt.Primary : PitchVolt.Outline);
        }
        var sheet = _kind == PollKinds.TeamSheet;
        _sheetSection.IsVisible = sheet;
        _maybeRow.IsVisible = !sheet;
        if (sheet && !_rosterLoaded) _ = LoadRosterAsync();
    }

    private static IServiceProvider? Services => Application.Current?.Handler?.MauiContext?.Services;

    private async Task LoadRosterAsync()
    {
        _rosterLoaded = true;
        try
        {
            var roster = Services?.GetService<ICloudRosterService>();
            var snap = roster is null ? null : await roster.LoadAsync(_teamId, preferCloud: true);
            _players = (snap?.Players ?? new List<Models.PlayerSnapshot>())
                .Select(p => (p.SlotId, p.Name ?? "", p.PlayerId ?? "", p.Borrowed)).ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[PollCreate] roster: {ex.Message}");
            _rosterLoaded = false;
        }
        var list = PollLogic.BuildRoster(_players, null);
        MainThread.BeginInvokeOnMainThread(() =>
        {
            _rosterLabel.Text = list.Count == 0
                ? (_rosterLoaded ? "No players on the team sheet yet. Add players in Details first." : "Couldn't load the team sheet. Check your connection.")
                : $"{list.Count} players: " + string.Join(", ", list.Select(p => p.Name));
        });
    }

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.IsVisible = true;
    }

    private async Task CreateAsync()
    {
        _error.IsVisible = false;
        var svc = Services?.GetService<IPollService>();
        if (svc is null) { ShowError("Polls aren't available right now."); return; }

        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? closesAt = null;
        if (_deadlineOn.IsToggled)
        {
            // Works whether the .NET MAUI pickers expose nullable or plain values.
            object? dv = _date.Date;
            object? tv = _time.Time;
            var day = dv is DateTime dd ? dd.Date : DateTime.Today;
            var tod = tv is TimeSpan ts ? ts : TimeSpan.Zero;
            var local = day + tod;
            closesAt = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local)).ToUniversalTime();
        }
        var roster = _kind == PollKinds.TeamSheet ? PollLogic.BuildRoster(_players, _guests.Select(g => g.Text ?? "")) : new List<PollRosterEntry>();
        var err = PollLogic.ValidateCreate(_kind, _question.Text, _note.Text, closesAt, now, roster.Count);
        if (err is not null) { ShowError(err); return; }

        var uid = await svc.CurrentUidAsync();
        if (string.IsNullOrEmpty(uid)) { ShowError("Not signed in."); return; }
        var name = UserDisplayName.Get();
        if (string.IsNullOrWhiteSpace(name)) name = "Teammate";

        var poll = new Poll
        {
            Id = PollLogic.NewPollId(),
            TeamId = _teamId,
            Kind = _kind,
            Question = (_question.Text ?? "").Trim(),
            Note = (_note.Text ?? "").Trim(),
            Options = _kind == PollKinds.TeamSheet ? [.. PollLogic.SheetOptions] : (_maybe.IsToggled ? ["yes", "no", "maybe"] : ["yes", "no"]),
            CreatedByUid = uid,
            CreatedByName = name.Trim(),
            ClosesAt = closesAt,
            Roster = roster,
        };
        _create.IsEnabled = false;
        _create.Text = "Creating…";
        var res = await svc.CreateAsync(poll, name.Trim());
        _create.IsEnabled = true;
        _create.Text = "Create poll";
        if (!res.Ok) { ShowError(res.Error ?? "Couldn't create the poll."); return; }
        new PollDeviceState(new PreferencesBroadcastStore()).Track(_teamId, poll.Id);
        await Navigation.PopModalAsync();
    }
}
