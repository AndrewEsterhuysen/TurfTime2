using TurfTime2.Helpers;
using TurfTime2.Services;

namespace TurfTime2;

/// <summary>
/// Chat poll cards (specs/polls.md). Poll pointer messages (kind "poll") arrive through the chat listener; the card
/// listens to at most 3 polls, only while Chat is visible. Team-sheet cards show this device's remembered players
/// collapsed and the whole team sheet expanded; general polls show Yes/No(/Maybe) buttons.
/// </summary>
public partial class ChatPage
{
	private const int MaxWatchedPolls = 3;
	private readonly PollDeviceState _pollState = new(new PreferencesBroadcastStore());
	private readonly Dictionary<string, IDisposable?> _pollWatches = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Poll> _polls = new(StringComparer.Ordinal);
	private bool _pollCardsSizeHooked;
	private readonly HashSet<string> _expandedPolls = new(StringComparer.Ordinal);
	private readonly HashSet<string> _pollFallbackClosing = new(StringComparer.Ordinal);
	private List<string> _pollOrder = new();
	private string _pollTeamId = string.Empty;
	private IPollService? _pollSvc;

	private IPollService? PollSvc
	{
		get
		{
			if (_pollSvc is not null) return _pollSvc;
			var services = Handler?.MauiContext?.Services ?? Application.Current?.Handler?.MauiContext?.Services;
			_pollSvc = services?.GetService<IPollService>();
			return _pollSvc;
		}
	}

	/// <summary>Team admin, or club admin with full control of this team (the rules' pollAdmin).</summary>
	private static bool IsPollAdmin(string teamId)
	{
		if (IsCurrentUserAdmin(teamId)) return true;
		var role = Preferences.Get($"{teamId}_role", string.Empty);
		if (string.IsNullOrEmpty(role) && string.Equals(teamId, Preferences.Get("team_id", string.Empty), StringComparison.Ordinal))
			role = Preferences.Get("user_role", string.Empty);
		return string.Equals(role, "clubadmin", StringComparison.OrdinalIgnoreCase)
			&& string.Equals(Preferences.Get($"{teamId}_club_access", ""), "full", StringComparison.Ordinal);
	}

	private static bool CanCreatePoll(string teamId)
		=> !string.IsNullOrEmpty(teamId) && !teamId.StartsWith("local_", StringComparison.Ordinal)
		   && !TeamOnlineAccessCache.IsPaused(teamId)
		   && (IsPollAdmin(teamId) || TeamPollOptions.MembersCanCreate(teamId));

	private void UpdatePollButton()
	{
		PollButton.IsVisible = CanCreatePoll(_teamId);
		var team = _teamId;
		if (!string.IsNullOrEmpty(team) && !team.StartsWith("local_", StringComparison.Ordinal) && !IsPollAdmin(team))
		{
			// Members: the switch lives in team settings; refresh the cache quietly, then show the button if allowed.
			_ = Task.Run(async () =>
			{
				await TeamPollOptions.RefreshAsync(team);
				MainThread.BeginInvokeOnMainThread(() =>
				{
					if (string.Equals(team, _teamId, StringComparison.Ordinal)) PollButton.IsVisible = CanCreatePoll(team);
				});
			});
		}
	}

	private async void OnNewPollClicked(object? sender, EventArgs e)
	{
		var team = _teamId;
		if (!CanCreatePoll(team)) return;
		_returningFromModal = true;
		await Navigation.PushModalAsync(new NavigationPage(new PollCreatePage(team, IsPollAdmin(team))));
	}

	private void StopPollWatches(bool clear)
	{
		foreach (var w in _pollWatches.Values)
		{
			try { w?.Dispose(); } catch { /* ignore */ }
		}
		_pollWatches.Clear();
		if (clear)
		{
			_polls.Clear();
			_pollOrder.Clear();
			_expandedPolls.Clear();
			PollCardsHost.Children.Clear();
			PollCardsScroll.IsVisible = false;
			_hiddenPollIds.Clear();
			HiddenPollsBar.IsVisible = false;
		}
	}

	private readonly List<string> _hiddenPollIds = new();

	/// <summary>
	/// Slim bar for polls hidden on this device. Uses the poll pointer messages Chat already loaded and the local
	/// hidden list, so hidden polls are never listened to (no extra reads). Polls hidden in earlier builds
	/// (poll_hidden_<teamId>) show up here too.
	/// </summary>
	private void UpdateHiddenPollsBar(string team, List<(string PollId, DateTimeOffset? At)> pointers)
	{
		_hiddenPollIds.Clear();
		var newestFirst = pointers.OrderByDescending(p => p.At ?? DateTimeOffset.MinValue).Select(p => p.PollId);
		_hiddenPollIds.AddRange(_pollState.HiddenPollsInChat(team, newestFirst));
		var n = _hiddenPollIds.Count;
		HiddenPollsLabel.Text = n == 1 ? "\U0001F4CA 1 hidden poll" : $"\U0001F4CA {n} hidden polls";
		HiddenPollsBar.IsVisible = n > 0;
	}

	private void OnShowHiddenPollsClicked(object? sender, EventArgs e) => ShowHiddenPolls();

	private void OnShowHiddenPollsTapped(object? sender, TappedEventArgs e) => ShowHiddenPolls();

	private void ShowHiddenPolls()
	{
		if (_hiddenPollIds.Count == 0 || string.IsNullOrEmpty(_pollTeamId)) return;
		_pollState.UnhideAll(_pollTeamId, _hiddenPollIds.ToList());
		_hiddenPollIds.Clear();
		HiddenPollsBar.IsVisible = false;
		// The cards come back and resume watching; a deleted or long-closed poll is dropped by OnPollUpdate.
		UpdatePollCards();
	}

	/// <summary>Called from RebuildList: decide which polls to watch from the loaded messages and redraw the cards.</summary>
	private void UpdatePollCards()
	{
		var team = _teamId;
		if (string.IsNullOrEmpty(team) || team.StartsWith("local_", StringComparison.Ordinal) || TeamOnlineAccessCache.IsPaused(team))
		{
			StopPollWatches(clear: true);
			return;
		}
		if (!string.Equals(team, _pollTeamId, StringComparison.Ordinal))
		{
			StopPollWatches(clear: true);
			_pollTeamId = team;
		}

		var pointers = _messages
			.Where(m => PollKinds.IsPollMessage(m.Kind) && !m.IsDeleted)
			.Select(m => (PollId: PollLogic.PollIdFromAnyMessageId(m.Id) ?? "", At: m.Timestamp))
			.ToList();
		_pollOrder = _pollState.PollsToWatch(team, pointers, MaxWatchedPolls);
		UpdateHiddenPollsBar(team, pointers);

		foreach (var id in _pollWatches.Keys.Where(id => !_pollOrder.Contains(id)).ToList())
		{
			try { _pollWatches[id]?.Dispose(); } catch { /* ignore */ }
			_pollWatches.Remove(id);
			_polls.Remove(id);
		}
		foreach (var id in _pollOrder.Where(id => !_pollWatches.ContainsKey(id)).ToList())
		{
			_pollWatches[id] = null; // reserve
			_ = StartPollWatchAsync(team, id);
		}
		RenderPollCards();
	}

	private async Task StartPollWatchAsync(string team, string pollId)
	{
		var svc = PollSvc;
		if (svc is null) return;
		var watch = await svc.WatchAsync(team, pollId, poll => MainThread.BeginInvokeOnMainThread(() => OnPollUpdate(team, pollId, poll)));
		if (!string.Equals(team, _teamId, StringComparison.Ordinal) || !_pollWatches.ContainsKey(pollId))
		{
			watch?.Dispose();
			return;
		}
		_pollWatches[pollId] = watch;
	}

	private void OnPollUpdate(string team, string pollId, Poll? poll)
	{
		if (!string.Equals(team, _teamId, StringComparison.Ordinal) || !_pollWatches.ContainsKey(pollId)) return;
		var now = DateTimeOffset.UtcNow;
		if (poll is null || PollLogic.IsExpired(poll, now))
		{
			// Deleted, or closed for over 7 days: forget it so another poll can take the slot.
			_pollState.Forget(team, pollId);
			_polls.Remove(pollId);
			try { _pollWatches[pollId]?.Dispose(); } catch { /* ignore */ }
			_pollWatches.Remove(pollId);
			RenderPollCards();
			return;
		}
		_polls[pollId] = poll;
		if (PollLogic.NeedsFallbackClose(poll, now) && PollLogic.CanManage(poll, _myUid, IsPollAdmin(team)) && _pollFallbackClosing.Add(pollId))
		{
			// The deadline task should have closed it; the creator/admin's app closes it as a fallback.
			_ = PollSvc?.CloseAsync(team, pollId, "deadline");
		}
		RenderPollCards();
	}

	private void RenderPollCards()
	{
		var scrollY = PollCardsScroll.ScrollY;
		PollCardsHost.Children.Clear();
		var now = DateTimeOffset.UtcNow;
		foreach (var id in _pollOrder)
		{
			if (!_polls.TryGetValue(id, out var poll)) continue;
			if (!PollLogic.IsCardVisible(poll, now) || _pollState.IsHidden(_teamId, id)) continue;
			try { PollCardsHost.Children.Add(BuildPollCard(poll, now)); }
			catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Chat] poll card: {ex.Message}"); }
		}
		PollCardsScroll.IsVisible = PollCardsHost.Children.Count > 0;
		UpdatePollCardsMaxHeight();
		// Cards are rebuilt after every answer; keep the user's place in a long team sheet.
		if (scrollY > 0 && PollCardsScroll.IsVisible)
			Dispatcher.Dispatch(async () =>
			{
				try { await PollCardsScroll.ScrollToAsync(0, scrollY, false); } catch { /* ignore */ }
			});
	}

	private View BuildPollCard(Poll poll, DateTimeOffset now)
	{
		var expanded = _expandedPolls.Contains(poll.Id);
		var canAnswer = poll.AcceptsAnswers(now);
		var manage = PollLogic.CanManage(poll, _myUid, IsPollAdmin(_teamId));
		var tally = PollLogic.Tally(poll, poll.IsTeamSheet ? null : (_memberNames.Count > 0 ? _memberNames.Count : null));

		var stack = new VerticalStackLayout { Spacing = 4 };
		var header = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
		var titles = new VerticalStackLayout { Spacing = 2 };
		titles.Add(PollUi.Overline(("📊 Poll · " + PollLogic.StatusText(poll, now)).ToUpperInvariant(), poll.IsClosed ? PitchVolt.TextSecondary : PitchVolt.Primary));
		titles.Add(PollUi.Strong(poll.Question, 15, expanded ? 0 : 2));
		if (!string.IsNullOrWhiteSpace(poll.Note))
			titles.Add(PollUi.Caption(poll.Note, maxLines: expanded ? 0 : 1));
		titles.Add(PollUi.Caption(PollLogic.Summary(poll, tally)));
		header.Add(titles, 0, 0);
		var toggle = PollUi.TextButton(expanded ? "▴" : "▾", () =>
		{
			if (!_expandedPolls.Remove(poll.Id)) _expandedPolls.Add(poll.Id);
			RenderPollCards();
			return Task.CompletedTask;
		}, PitchVolt.TextSecondary);
		toggle.FontSize = 18;
		toggle.MinimumWidthRequest = 44;
		SemanticProperties.SetDescription(toggle, expanded ? "Show less" : "Show more");
		header.Add(toggle, 1, 0);
		stack.Add(header);

		if (poll.IsTeamSheet)
		{
			var remembered = _pollState.RememberedPlayers(_teamId);
			var rows = expanded
				? poll.Roster
				: poll.Roster.Where(r => remembered.Contains(r.Key)).OrderBy(r => remembered.ToList().IndexOf(r.Key)).ToList();
			if (!expanded && rows.Count == 0 && canAnswer)
				stack.Add(PollUi.Caption("Tap ▾ to answer for your player."));
			foreach (var r in rows)
			{
				var player = r;
				poll.Answers.TryGetValue(player.Key, out var current);
				stack.Add(PollUi.PlayerRow(player, current, canAnswer, ans => AnswerForPlayerAsync(poll, player, ans)));
			}
		}
		else
		{
			poll.Votes.TryGetValue(_myUid, out var mine);
			var buttons = new HorizontalStackLayout { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
			foreach (var opt in poll.Options)
			{
				var o = opt;
				buttons.Add(PollUi.AnswerButton(o, mine?.Answer == o, canAnswer, () => VoteAsync(poll, o, mine?.Answer == o)));
			}
			stack.Add(buttons);
			if (mine is not null && canAnswer)
				stack.Add(PollUi.Caption("Tap your answer again to remove it."));
		}

		var actions = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start };
		actions.Add(PollUi.TextButton("Results", () => OpenPollResultsAsync(poll)));
		if (expanded && manage && !poll.IsClosed)
		{
			if (PollLogic.CanRemind(poll, now))
				actions.Add(PollUi.TextButton("Remind", () => RemindPollAsync(poll)));
			actions.Add(PollUi.TextButton("Close poll", () => ClosePollAsync(poll), PitchVolt.Danger));
		}
		if (PollLogic.CanHide(poll, _myUid))
			actions.Add(PollUi.TextButton("Hide", () =>
			{
				_pollState.Hide(_teamId, poll.Id);
				RenderPollCards();
				return Task.CompletedTask;
			}, PitchVolt.TextSecondary));
		stack.Add(actions);

		var card = PollUi.Card(stack, PitchVolt.PrimaryContainer);
		card.Margin = new Thickness(8, 4, 8, 4);
		return card;
	}

	private static string MyPollName()
	{
		var n = UserDisplayName.Get();
		return string.IsNullOrWhiteSpace(n) ? "Teammate" : n.Trim();
	}

	private async Task AnswerForPlayerAsync(Poll poll, PollRosterEntry player, string answer)
	{
		var svc = PollSvc;
		if (svc is null) return;
		var res = await svc.AnswerAsync(poll.TeamId, poll.Id, player.Key, answer, MyPollName());
		if (!res.Ok)
		{
			await DisplayAlert("Poll", res.Error ?? "Couldn't save your answer.", "OK");
			return;
		}
		_pollState.RememberPlayer(poll.TeamId, player.Key);
		// Optimistic: the listener brings the server copy (with server time) right after.
		poll.Answers[player.Key] = new PollAnswer { Key = player.Key, Answer = answer, ByUid = _myUid, ByName = MyPollName(), At = DateTimeOffset.UtcNow };
		RenderPollCards();
	}

	private async Task VoteAsync(Poll poll, string answer, bool withdraw)
	{
		var svc = PollSvc;
		if (svc is null) return;
		var res = withdraw
			? await svc.WithdrawVoteAsync(poll.TeamId, poll.Id)
			: await svc.VoteAsync(poll.TeamId, poll.Id, answer, MyPollName());
		if (!res.Ok)
		{
			await DisplayAlert("Poll", res.Error ?? "Couldn't save your vote.", "OK");
			return;
		}
		if (withdraw) poll.Votes.Remove(_myUid);
		else poll.Votes[_myUid] = new PollVote { Uid = _myUid, Answer = answer, Name = MyPollName(), At = DateTimeOffset.UtcNow };
		RenderPollCards();
	}

	private async Task ClosePollAsync(Poll poll)
	{
		var ok = await DisplayAlert("Close poll?", "No one can answer after it closes. The results go to the season log in Reports. You can reopen it from Results.", "Close poll", "Cancel");
		if (!ok || PollSvc is null) return;
		var res = await PollSvc.CloseAsync(poll.TeamId, poll.Id, "manual");
		if (!res.Ok) await DisplayAlert("Poll", res.Error ?? "Couldn't close the poll.", "OK");
	}

	private async Task RemindPollAsync(Poll poll)
	{
		var ok = await DisplayAlert("Send a reminder?", "Everyone in the team gets a notification asking them to answer.", "Send", "Cancel");
		if (!ok || PollSvc is null) return;
		var res = await PollSvc.RemindAsync(poll, MyPollName());
		if (!res.Ok) await DisplayAlert("Poll", res.Error ?? "Couldn't send the reminder. Reminders can go out once an hour.", "OK");
	}

	private async Task OpenPollResultsAsync(Poll poll)
	{
		_returningFromModal = true;
		await Navigation.PushModalAsync(new NavigationPage(new PollResultsPage(poll.TeamId, poll.Id, IsPollAdmin(poll.TeamId), _memberNames)));
	}

	/// <summary>
	/// Row 0 of the Chat grid is Auto-sized and outside the message list, so tall poll cards (an expanded team
	/// sheet) used to push past the screen with nothing to scroll. Cap the poll cards area to the space left
	/// above the composer (keeping a peek of the messages) so it scrolls instead.
	/// </summary>
	private void UpdatePollCardsMaxHeight()
	{
		if (!PollCardsScroll.IsVisible) return;
		// Other bars in row 0 can appear or change size after the cards were drawn; re-measure then.
		if (!_pollCardsSizeHooked)
		{
			_pollCardsSizeHooked = true;
			foreach (var v in new View[] { BroadcastCard, HiddenPollsBar, PinnedBar, ReplyBar, TeamChatStripScroll })
				v.SizeChanged += (_, _) => UpdatePollCardsMaxHeight();
		}
		var h = RootGrid.Height - RootGrid.Padding.Top - RootGrid.Padding.Bottom;
		if (h <= 0) return;
		double Used(View v) => v.IsVisible ? v.Height + v.Margin.VerticalThickness : 0;
		var reserved = Used(BroadcastCard) + Used(HiddenPollsBar) + Used(PinnedBar) + Used(ReplyBar) + Used(InputBar) + Used(TeamChatStripScroll);
		const double messagePeek = 96;
		var max = h - reserved - messagePeek;
		// Before the bars are measured, fall back to a share of the page.
		if (InputBar.IsVisible && InputBar.Height <= 0) max = h * 0.55;
		max = Math.Max(max, Math.Min(160, h * 0.4));
		if (Math.Abs(PollCardsScroll.MaximumHeightRequest - max) > 0.5)
			PollCardsScroll.MaximumHeightRequest = max;
	}
}
