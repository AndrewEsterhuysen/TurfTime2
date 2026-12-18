using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Microsoft.Maui.Controls.Shapes;
using TurfTime2.Helpers;
using TurfTime2.Services;
#if IOS
using Foundation;
using UIKit;
#endif

namespace TurfTime2;

public partial class ChatPage : ContentPage
{
	private ObservableCollection<object> _listItems = new();
	private readonly List<ChatMessage> _messages = new();
	private readonly Dictionary<string, string> _memberNames = new(StringComparer.Ordinal);
	private IChatService? _chat;
	private IFirebaseAuthService? _auth;
	private IChatImageProcessor? _processor;
	private IChatImageCache? _cache;
	private bool _suppressImageTap;
	private long _lastMenuOpenTicks;
	private readonly ChatSwitchGuard _chatSwitch = new();
	private readonly ChatSubscriptionSlot _subscription;
	private string _teamId = string.Empty;
	private string _myUid = string.Empty;
	private int _fcmRegisterInFlight;
	private bool _tabBarHiddenForInput;
	private bool _isAdmin;
	private ChatMessage? _replyTo;
	private ChatMessage? _pinned;
	private readonly BroadcastState _broadcastState = new(new PreferencesBroadcastStore());
	private ChatBroadcast? _broadcast;
	private int _rebuildGeneration;
	/// <summary>True while a modal pushed from Chat (e.g. reaction picker) is open; its dismissal re-fires OnAppearing.</summary>
	private bool _returningFromModal;

#if IOS
	private NSObject? _keyboardFrameObserver;
#endif

	public ChatPage()
	{
		_subscription = new ChatSubscriptionSlot(_chatSwitch);
		InitializeComponent();
		ChatBackground.Drawable = new ChatPitchBackground();
		if (Application.Current is not null)
			Application.Current.RequestedThemeChanged += (_, _) =>
				MainThread.BeginInvokeOnMainThread(() => ChatBackground.Invalidate());
		RootGrid.SizeChanged += (_, _) => UpdatePollCardsMaxHeight();
		InputBar.SizeChanged += (_, _) => UpdatePollCardsMaxHeight();
		MessagesList.ItemsSource = _listItems;
		MessagesList.ItemTemplate = new ChatItemTemplateSelector
		{
			DayTemplate = new DataTemplate(CreateDayHeaderView),
			MessageTemplate = new DataTemplate(CreateMessageView)
		};
	}

	protected override async void OnAppearing()
	{
		base.OnAppearing();
		// Always restore bottom tabs (Android often never fires Unfocused after keyboard hide).
		RestoreChatChrome();
		ResolveServices();
		ApplyThemeToInputBar();
		SubscribeKeyboardAvoidance();
		ChatBadgeHelper.Changed -= OnChatBadgeChanged;
		ChatBadgeHelper.Changed += OnChatBadgeChanged;

		var onlineIds = GetOnlineTeamIds();
		var returningFromModal = _returningFromModal;
		_returningFromModal = false;
		_teamId = ResolveChatTeamId(onlineIds, preferLastChat: returningFromModal);
		ApplyChatTitle();
		RebuildTeamChatStrip(onlineIds);
		_isAdmin = IsCurrentUserAdmin(_teamId);
		UnpinButton.IsVisible = _isAdmin;
		UpdatePollButton();

		// Clear unread for the conversation being viewed only (not other teams).
		ChatBadgeHelper.SetChatVisible(true, _teamId);

		if (string.IsNullOrEmpty(_teamId) || _teamId.StartsWith("local_"))
		{
			_messages.Clear();
			UpdateBroadcastCard();
			StopPollWatches(clear: true);
			ReplaceListItems(
			[
				new ChatDayHeader { Label = "Info" },
				new ChatMessage
				{
					Text = "Chat is available for online (cloud) teams. Join or create an online team to start chatting.",
					SenderName = "Turf Timer",
					IsMine = false,
					Timestamp = DateTimeOffset.Now
				}
			]);
			InputBar.IsVisible = false;
			TeamChatStripScroll.IsVisible = onlineIds.Count > 0;
			return;
		}

		InputBar.IsVisible = true;
		if (!string.IsNullOrEmpty(_teamId))
			Preferences.Set(ChatBadgeHelper.ChatSelectedTeamIdKey, _teamId);

		await EnsureDisplayNameForSharedTeamAsync();
		await StartChatAsync();
		_ = RegisterFcmTokenAsync();
		RefreshTeamChatStripSelection();
	}

	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		ChatBadgeHelper.Changed -= OnChatBadgeChanged;
		ChatBadgeHelper.SetChatVisible(false, null);
		if (!string.IsNullOrEmpty(_teamId))
			ChatBadgeHelper.MarkRead(_teamId);

		UnsubscribeKeyboardAvoidance();
		RestoreChatChrome();
		// Drop in-flight loads and snapshots so nothing touches the list while the page is hidden.
		_chatSwitch.Invalidate();
		_subscription.Clear();
		// Poll listeners only while Chat is visible.
		StopPollWatches(clear: false);
	}

	private void OnChatBadgeChanged()
		=> MainThread.BeginInvokeOnMainThread(RefreshTeamChatStripSelection);

	private static List<string> GetOnlineTeamIds()
	{
		try
		{
			var json = Preferences.Get("team_id_list", "[]");
			var list = System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? [];
			var ids = list
				.Where(id => !string.IsNullOrWhiteSpace(id) && !id.StartsWith("local_", StringComparison.Ordinal))
				// Chat is team-members only: skip club teams opened as a club admin (item 8).
				.Where(id => !string.Equals(Preferences.Get($"{id}_role", string.Empty), "clubadmin", StringComparison.OrdinalIgnoreCase))
				.Distinct(StringComparer.Ordinal)
				.ToList();

			// Settings > Team Selection (Team Admin) team goes first; others keep their order.
			var adminTeam = GetTeamAdminSelectedOnlineTeamId();
			var idx = string.IsNullOrEmpty(adminTeam) ? -1 : ids.IndexOf(adminTeam);
			if (idx > 0)
			{
				ids.RemoveAt(idx);
				ids.Insert(0, adminTeam);
			}
			return ids;
		}
		catch
		{
			return [];
		}
	}

	/// <summary>
	/// Team currently selected in Settings > Team Selection (shown in Team Admin Panel),
	/// when it is an online team. Empty for local teams or no selection.
	/// </summary>
	private static string GetTeamAdminSelectedOnlineTeamId()
	{
		var current = Preferences.Get("team_id", string.Empty);
		var mode = Preferences.Get("team_mode", string.Empty);
		if (string.Equals(mode, "shared", StringComparison.OrdinalIgnoreCase)
		    && !string.IsNullOrEmpty(current)
		    && !current.StartsWith("local_", StringComparison.Ordinal))
			return current;
		return string.Empty;
	}

	/// <summary>
	/// Notification / deep-link request first (one-shot); then the Settings Team Selection team;
	/// then last chat team; then first in list. When returning from a Chat modal, keep the last chat.
	/// Does not change Game/Details selection.
	/// </summary>
	private static string ResolveChatTeamId(IReadOnlyList<string> onlineIds, bool preferLastChat = false)
	{
		var requested = Preferences.Get(ChatBadgeHelper.ChatOpenRequestTeamIdKey, string.Empty);
		if (!string.IsNullOrEmpty(requested))
			Preferences.Remove(ChatBadgeHelper.ChatOpenRequestTeamIdKey);

		if (onlineIds.Count == 0)
			return string.Empty;

		if (!string.IsNullOrEmpty(requested)
		    && onlineIds.Contains(requested, StringComparer.Ordinal))
			return requested;

		var lastChat = Preferences.Get(ChatBadgeHelper.ChatSelectedTeamIdKey, string.Empty);
		var lastChatValid = !string.IsNullOrEmpty(lastChat)
		    && onlineIds.Contains(lastChat, StringComparer.Ordinal);
		if (preferLastChat && lastChatValid)
			return lastChat;

		var adminTeam = GetTeamAdminSelectedOnlineTeamId();
		if (!string.IsNullOrEmpty(adminTeam)
		    && onlineIds.Contains(adminTeam, StringComparer.Ordinal))
			return adminTeam;

		if (lastChatValid)
			return lastChat;

		return onlineIds[0];
	}

	private static bool IsCurrentUserAdmin(string teamId)
	{
		if (string.IsNullOrEmpty(teamId)) return false;
		var role = Preferences.Get($"{teamId}_role", string.Empty);
		if (string.IsNullOrEmpty(role))
			role = Preferences.Get($"user_role_{teamId}", string.Empty);
		// Fall back to app-wide role only when chatting the Game-selected team.
		if (string.IsNullOrEmpty(role)
		    && string.Equals(teamId, Preferences.Get("team_id", string.Empty), StringComparison.Ordinal))
			role = Preferences.Get("user_role", string.Empty);
		return string.Equals(role, "admin", StringComparison.OrdinalIgnoreCase);
	}

	private void RebuildTeamChatStrip(IReadOnlyList<string> onlineIds)
	{
		TeamChatStrip.Children.Clear();
		if (onlineIds.Count == 0)
		{
			TeamChatStripScroll.IsVisible = false;
			return;
		}

		TeamChatStripScroll.IsVisible = true;
		for (var i = 0; i < onlineIds.Count; i++)
		{
			var id = onlineIds[i];
			var name = Preferences.Get($"{id}_name", id);
			if (string.IsNullOrWhiteSpace(name)) name = id;
			var shortName = name.Length <= 5 ? name : name[..5];
			var label = $"{i + 1}.{shortName}";
			var hasUnread = ChatBadgeHelper.HasUnread(id);
			var selected = string.Equals(id, _teamId, StringComparison.Ordinal);

			var chip = new Border
			{
				StrokeThickness = selected ? 2 : 1,
				Padding = new Thickness(12, 8),
				MinimumWidthRequest = 56
			};
			chip.StrokeShape = new RoundRectangle { CornerRadius = 18 };
			chip.SetPv(Border.StrokeProperty, selected ? PitchVolt.Primary : PitchVolt.Outline);
			chip.SetPv(VisualElement.BackgroundColorProperty, selected ? PitchVolt.Primary : PitchVolt.Surface);

			var text = hasUnread ? $"{label} ●" : label;
			var lbl = new Label
			{
				Text = text,
				FontSize = 13,
				FontFamily = selected ? "InterSemiBold" : "Inter",
				VerticalOptions = LayoutOptions.Center,
				HorizontalOptions = LayoutOptions.Center
			};
			lbl.SetPv(Label.TextColorProperty, selected ? PitchVolt.OnPrimary : PitchVolt.Text);
			if (hasUnread && !selected)
				lbl.SetPv(Label.TextColorProperty, PitchVolt.Danger);

			chip.Content = lbl;
			var capturedId = id;
			var tap = new TapGestureRecognizer();
			tap.Tapped += async (_, _) => await OnTeamChatIdentifierTappedAsync(capturedId);
			chip.GestureRecognizers.Add(tap);
			TeamChatStrip.Children.Add(chip);
		}
	}

	/// <summary>
	/// Title shows the team whose chat is open (the strip selection), not the app-wide Game/Details team.
	/// </summary>
	private void ApplyChatTitle()
	{
		var name = string.Empty;
		if (!string.IsNullOrEmpty(_teamId) && !_teamId.StartsWith("local_", StringComparison.Ordinal))
		{
			name = Preferences.Get($"{_teamId}_name", string.Empty);
			if (string.IsNullOrWhiteSpace(name))
				name = Preferences.Get($"{_teamId}_team_name", string.Empty);
		}
		DetailsPage.ApplyPageTeamTitle(this, "Chat", name);
	}

	private void RefreshTeamChatStripSelection()
		=> RebuildTeamChatStrip(GetOnlineTeamIds());

	private async Task OnTeamChatIdentifierTappedAsync(string teamId)
	{
		if (string.IsNullOrEmpty(teamId)
		    || string.Equals(teamId, _teamId, StringComparison.Ordinal))
			return;

		// Invalidate the previous team's load/snapshots first so a late callback
		// cannot repopulate the list we are about to clear.
		_chatSwitch.Invalidate();
		_subscription.Clear();
		_teamId = teamId;
		Preferences.Set(ChatBadgeHelper.ChatSelectedTeamIdKey, teamId);
		ApplyChatTitle();
		_isAdmin = IsCurrentUserAdmin(_teamId);
		UnpinButton.IsVisible = _isAdmin;
		UpdatePollButton();
		ChatBadgeHelper.SetChatVisible(true, _teamId);
		RefreshTeamChatStripSelection();
		_messages.Clear();
		ReplaceListItems([]);
		UpdateBroadcastCard();
		StopPollWatches(clear: true);
		InputBar.IsVisible = true;
		await StartChatAsync();
	}

	private void ResolveServices()
	{
		var services = Handler?.MauiContext?.Services
			?? Application.Current?.Handler?.MauiContext?.Services;
		_chat ??= services?.GetService<IChatService>();
		_auth ??= services?.GetService<IFirebaseAuthService>();
		_processor ??= services?.GetService<IChatImageProcessor>();
		_cache ??= services?.GetService<IChatImageCache>();
	}

	private async Task StartChatAsync()
	{
		// Each start owns a session token; a newer tap/start invalidates this one.
		var token = _chatSwitch.Begin();
		var teamId = _teamId;
		if (_chat is null)
		{
			ResolveServices();
			if (_chat is null)
			{
				System.Diagnostics.Debug.WriteLine("[Chat] IChatService not registered");
				return;
			}
		}

		try
		{
			if (_auth is not null)
				_myUid = await _auth.EnsureSignedInAsync() ?? string.Empty;
			if (string.IsNullOrEmpty(_myUid))
				_myUid = Preferences.Get("user_id", string.Empty);

			var names = await _chat.LoadMemberDisplayNamesAsync(teamId);
			if (!_chatSwitch.IsCurrent(token))
				return;
			_memberNames.Clear();
			foreach (var kv in names)
				_memberNames[kv.Key] = kv.Value;
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] member names: {ex.Message}");
		}

		if (!_chatSwitch.IsCurrent(token))
			return;

		var subscription = await _chat.SubscribeAsync(
			teamId,
			msgs => MainThread.BeginInvokeOnMainThread(() =>
			{
				// Snapshot from a team the user has already switched away from.
				if (!_chatSwitch.IsCurrent(token))
					return;

				var previous = _messages.ToList();
				var pending = previous
					.Where(m => m.UploadState is ChatUploadState.Sending or ChatUploadState.Failed)
					.ToList();
				ChatPhotoUi.PreserveLocalPreview(previous, msgs);
				_messages.Clear();
				foreach (var m in msgs)
				{
					var display = m.IsMine
						? "You"
						: (string.IsNullOrWhiteSpace(m.SenderName) ? "Teammate" : m.SenderName);
					m.SenderName = display;
					_messages.Add(m);
				}

				foreach (var local in pending)
				{
					if (_messages.Any(m => string.Equals(m.Id, local.Id, StringComparison.Ordinal)))
						continue;
					_messages.Add(local);
				}
								_messages.Sort((a, b) => Nullable.Compare(a.Timestamp, b.Timestamp));

				RebuildList();
				ChatBadgeHelper.UpdateFromMessages(teamId, _messages);
				ScrollMessagesToEnd(animate: false);
			}),
			ex => System.Diagnostics.Debug.WriteLine($"[Chat] listen error: {ex.Message}"));

		// Keeps this subscription only if no newer switch happened while subscribing.
		if (!_subscription.Attach(token, subscription))
			return;

		var name = UserDisplayName.Get();
		if (!string.IsNullOrWhiteSpace(name) && _chat is not null)
			await _chat.UpdateDisplayNameAsync(teamId, name);
	}

	private void RebuildList()
	{
		// Prefer most recently pinned
		_pinned = _messages
			.Where(m => m.IsPinned && !m.IsDeleted)
			.OrderByDescending(m => m.PinnedAt ?? DateTimeOffset.MinValue)
			.FirstOrDefault();
		UpdatePinnedBar();
		UpdateBroadcastCard();
		UpdatePollCards();

		// Build a complete snapshot, then swap ItemsSource atomically.
		// CollectionView.Clear() mid-layout was causing iOS:
		// "invalid index path ... data source counts: [(0:0)]" and a broken Chat list.
		var next = new List<object>(_messages.Count + 8);
		DateTime? lastDay = null;
		foreach (var m in _messages)
		{
			// Broadcasts show as the pinned card above the list, not as a chat bubble.
			if (m.IsBroadcast && !string.IsNullOrWhiteSpace(m.Title))
				continue;
			// Polls show as cards above the list; their pointer and reminder messages are not bubbles
			// (reminders still push and count as unread).
			if (PollKinds.IsPollMessage(m.Kind))
				continue;

			var localDay = m.Timestamp?.ToLocalTime().Date;
			if (localDay is { } day && day != lastDay)
			{
				next.Add(new ChatDayHeader { Label = FormatDayHeader(day) });
				lastDay = day;
			}

			next.Add(m);
		}

		ReplaceListItems(next);
	}

	/// <summary>
	/// Replace the chat list without intermediate empty-state layout passes.
	/// </summary>
	private void ReplaceListItems(IReadOnlyList<object> items)
	{
		if (!MainThread.IsMainThread)
		{
			var copy = items.ToList();
			MainThread.BeginInvokeOnMainThread(() => ReplaceListItems(copy));
			return;
		}

		var gen = Interlocked.Increment(ref _rebuildGeneration);
		var source = new ObservableCollection<object>(items);
		_listItems = source;

		// Detach first so UICollectionView does not reconcile Clear→Add on a live source.
		MessagesList.ItemsSource = null;
		MessagesList.ItemsSource = source;

		// Drop stale ScrollTo from an older rebuild generation.
		_ = gen;
	}

	private static string FormatDayHeader(DateTime localDay)
	{
		var today = DateTime.Today;
		if (localDay == today) return "Today";
		if (localDay == today.AddDays(-1)) return "Yesterday";
		if (localDay.Year == today.Year)
			return localDay.ToString("dddd, MMM d");
		return localDay.ToString("MMM d, yyyy");
	}

	/// <summary>
	/// Pin the newest active broadcast for this team above the messages. It comes from messages the chat
	/// listener already loaded (or the copy remembered on this device), so it costs no extra reads.
	/// </summary>
	private void UpdateBroadcastCard()
	{
		_broadcast = string.IsNullOrEmpty(_teamId) || _teamId.StartsWith("local_", StringComparison.Ordinal)
			? null
			: _broadcastState.Resolve(_teamId, _messages, DateTimeOffset.UtcNow);

		if (_broadcast is null)
		{
			BroadcastCard.IsVisible = false;
			return;
		}

		BroadcastLabel.Text = _broadcast.Label.ToUpperInvariant();
		BroadcastTitle.Text = _broadcast.Title;
		BroadcastBody.Text = _broadcast.Body;
		BroadcastBody.IsVisible = !string.IsNullOrWhiteSpace(_broadcast.Body);
		BroadcastLinkButton.Text = _broadcast.LinkText;
		BroadcastLinkButton.IsVisible = _broadcast.HasLink;
		BroadcastCard.IsVisible = true;
	}

	private void OnBroadcastCloseClicked(object? sender, EventArgs e)
	{
		if (_broadcast is null) return;
		_broadcastState.Close(_teamId, _broadcast.Id);
		UpdateBroadcastCard();
	}

	private async void OnBroadcastLinkClicked(object? sender, EventArgs e)
	{
		var card = _broadcast;
		var url = ChatBroadcasts.SafeLink(card?.Link);
		if (card is null || url is null) return;

		// Tapping the link also dismisses the card (it stays only until closed or tapped).
		_broadcastState.Close(_teamId, card.Id);
		UpdateBroadcastCard();
		try
		{
			await Launcher.OpenAsync(new Uri(url));
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] broadcast link: {ex.Message}");
		}
	}

	private void UpdatePinnedBar()
	{
		if (_pinned is null || _pinned.IsDeleted)
		{
			PinnedBar.IsVisible = false;
			return;
		}

		PinnedBar.IsVisible = true;
		var who = string.IsNullOrWhiteSpace(_pinned.SenderName) ? "Message" : _pinned.SenderName;
		PinnedTextLabel.Text = $"{who}: {_pinned.PreviewText}";
		UnpinButton.IsVisible = _isAdmin;
	}

	private View CreateDayHeaderView()
	{
		try
		{
			return BuildDayHeaderView();
		}
		catch (Exception ex)
		{
			// An exception escaping a CollectionView template factory aborts the app on iOS.
			System.Diagnostics.Debug.WriteLine($"[Chat] day header template: {ex}");
			return new Label { HeightRequest = 1 };
		}
	}

	private View BuildDayHeaderView()
	{
		var label = new Label
		{
			FontSize = 11,
			FontFamily = "InterSemiBold",
			CharacterSpacing = 0.5,
			HorizontalOptions = LayoutOptions.Center,
			HorizontalTextAlignment = TextAlignment.Center,
			Margin = new Thickness(0, 16, 0, 8)
		};
		label.SetPv(Label.TextColorProperty, PitchVolt.TextSecondary);
		label.SetBinding(Label.TextProperty, nameof(ChatDayHeader.Label));
		return label;
	}

	private View CreateMessageView()
	{
		try
		{
			return BuildMessageView();
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] message template: {ex}");
			return new Label { HeightRequest = 1 };
		}
	}

	private View BuildMessageView()
	{
		// Built once per template instance; bind to ChatMessage.
		var root = new VerticalStackLayout { Spacing = 2, Padding = new Thickness(4) };

		var nameLabel = new Label { FontSize = 11, FontFamily = "InterSemiBold" };
		nameLabel.SetPv(Label.TextColorProperty, PitchVolt.TextSecondary);
		nameLabel.SetBinding(Label.TextProperty, nameof(ChatMessage.SenderName));
		nameLabel.SetBinding(Label.IsVisibleProperty, new Binding(nameof(ChatMessage.IsMine), converter: new InvertBoolConverter()));

		// Club announcement label (club Owner / Club Admin post to several team chats; AI phase 2).
		var announceLabel = new Label { FontSize = 11, FontFamily = "InterSemiBold", IsVisible = false };
		announceLabel.SetPv(Label.TextColorProperty, PitchVolt.Primary);
		announceLabel.SetBinding(Label.TextProperty, nameof(ChatMessage.AnnouncementLabel));
		announceLabel.SetBinding(Label.IsVisibleProperty, nameof(ChatMessage.IsClubAnnouncement));

		var replyQuote = new Border
		{
			StrokeThickness = 0,
			Padding = new Thickness(8, 4),
			Margin = new Thickness(0, 0, 0, 4)
		};
		replyQuote.SetPv(VisualElement.BackgroundColorProperty, PitchVolt.Background);
		replyQuote.StrokeShape = new RoundRectangle { CornerRadius = 8 };
		var replyStack = new VerticalStackLayout { Spacing = 1 };
		var replyName = new Label { FontSize = 11, FontFamily = "InterSemiBold" };
		replyName.SetPv(Label.TextColorProperty, PitchVolt.Primary);
		var replyText = new Label { FontSize = 13, FontFamily = "Inter", LineBreakMode = LineBreakMode.TailTruncation, MaxLines = 2 };
		replyText.SetPv(Label.TextColorProperty, PitchVolt.TextSecondary);
		replyStack.Children.Add(replyName);
		replyStack.Children.Add(replyText);
		replyQuote.Content = replyStack;

		// Visibility is controlled by imageBorder. This Grid must stay visible;
		// hiding it (TestFlight 81-83) reserved a blank square and never showed
		// the photo, even when the JPEG was already cached on disk.
		var imageHost = new Grid
		{
			HeightRequest = 180
		};
		var placeholder = new BoxView();
		placeholder.SetPv(BoxView.ColorProperty, PitchVolt.Outline);
		var photo = new Image
		{
			Aspect = Aspect.AspectFill,
			HorizontalOptions = LayoutOptions.Fill,
			VerticalOptions = LayoutOptions.Fill
		};
		var spinner = new ActivityIndicator
		{
			IsRunning = false,
			IsVisible = false,
			HorizontalOptions = LayoutOptions.Center,
			VerticalOptions = LayoutOptions.Center
		};
		spinner.SetPv(ActivityIndicator.ColorProperty, PitchVolt.Primary);
		var statusLabel = new Label
		{
			IsVisible = false,
			FontSize = 12,
			FontFamily = "Inter",
			HorizontalOptions = LayoutOptions.Center,
			VerticalOptions = LayoutOptions.End,
			Margin = new Thickness(0, 0, 0, 8)
		};
		statusLabel.SetPv(Label.TextColorProperty, PitchVolt.Text);
		var retryButton = new Button
		{
			Text = "Retry",
			IsVisible = false,
			FontSize = 13,
			FontFamily = "InterSemiBold",
			WidthRequest = 88,
			HeightRequest = 36,
			CornerRadius = 18,
			Padding = 0,
			HorizontalOptions = LayoutOptions.Center,
			VerticalOptions = LayoutOptions.Center
		};
		retryButton.SetPv(VisualElement.BackgroundColorProperty, PitchVolt.Primary);
		retryButton.SetPv(Button.TextColorProperty, PitchVolt.OnPrimary);
		imageHost.Add(placeholder);
		imageHost.Add(photo);
		imageHost.Add(spinner);
		imageHost.Add(statusLabel);
		imageHost.Add(retryButton);
		var imageBorder = new Border
		{
			StrokeThickness = 0,
			Padding = 0,
			IsVisible = false,
			Margin = new Thickness(0, 0, 0, 4),
			Content = imageHost
		};
		imageBorder.StrokeShape = new RoundRectangle { CornerRadius = 12 };

		// If Bind ran before the iOS handler was attached, re-run the deferred
		// thumb load once the Image has a platform view.
		photo.HandlerChanged += (_, _) =>
		{
			if (photo.Handler is null)
				return;
			if (imageBorder.BindingContext is not ChatMessage attached || !attached.HasImage)
				return;
			_ = LoadChatThumbAsync(imageBorder, photo, spinner, attached.Id, attached.ThumbPath);
		};

		var textLabel = new Label { FontSize = 15, FontFamily = "Inter", LineBreakMode = LineBreakMode.WordWrap };

		var timeLabel = new Label
		{
			FontSize = 11,
			FontFamily = "Inter",
			HorizontalOptions = LayoutOptions.End
		};
		timeLabel.SetPv(Label.TextColorProperty, PitchVolt.TextSecondary);
		timeLabel.SetBinding(Label.TextProperty, nameof(ChatMessage.LocalTimeText));

		var pinBadge = new Label
		{
			Text = PitchVolt.IconPin,
			FontFamily = PitchVolt.IconFont,
			FontSize = 13,
			VerticalOptions = LayoutOptions.Center,
			IsVisible = false
		};
		pinBadge.SetPv(Label.TextColorProperty, PitchVolt.WarningText);

		var metaRow = new Grid { ColumnDefinitions = new ColumnDefinitionCollection { new(), new(GridLength.Auto) } };
		metaRow.Add(pinBadge, 0);
		metaRow.Add(timeLabel, 1);

		var bubbleStack = new VerticalStackLayout { Spacing = 2 };
		bubbleStack.Children.Add(announceLabel);
		bubbleStack.Children.Add(nameLabel);
		bubbleStack.Children.Add(replyQuote);
		bubbleStack.Children.Add(imageBorder);
		bubbleStack.Children.Add(textLabel);
		bubbleStack.Children.Add(metaRow);

		var border = new Border
		{
			Padding = new Thickness(12, 8),
			StrokeThickness = 0,
			Content = bubbleStack,
			MaximumWidthRequest = 320
		};
		border.StrokeShape = new RoundRectangle { CornerRadius = 16 };

		var reactionsRow = new HorizontalStackLayout
		{
			Spacing = 4,
			Margin = new Thickness(4, 2, 4, 0)
		};

		var column = new VerticalStackLayout { Spacing = 0, Children = { border, reactionsRow } };
		root.Children.Add(column);

		// Action menu: native long-press only (still ~500 ms hold, cancelled
		// if the finger moves more than 10 pt or lifts early). A short tap or
		// a CollectionView scroll must not open the menu. Attach to the bubble
		// and the photo so a press on the image is also recognized.
		ChatLongPressEffect.Attach(border, OnBubbleLongPressed);
		ChatLongPressEffect.Attach(photo, OnBubbleLongPressed);

		// CollectionView sets BindingContext after the template factory returns.
		// This runs inside UICollectionView cellForItemAtIndexPath. A managed exception
		// that escapes it is rethrown as an Objective-C exception and aborts the app
		// (TestFlight 87 crash), so a bad message must never throw out of here.
		void SafeApply(ChatMessage msg)
		{
			try
			{
				ApplyMessageVisuals(msg, border, textLabel, replyQuote, replyName, replyText, pinBadge, reactionsRow, column,
					imageBorder, photo, spinner, statusLabel, retryButton);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"[Chat] bind message {msg.Id}: {ex}");
			}
		}

		root.BindingContextChanged += (_, _) =>
		{
			if (root.BindingContext is not ChatMessage msg)
				return;

			SafeApply(msg);
		};

		if (root.BindingContext is ChatMessage already)
			SafeApply(already);

		return root;
	}

	private void ApplyMessageVisuals(
		ChatMessage msg,
		Border border,
		Label textLabel,
		Border replyQuote,
		Label replyName,
		Label replyText,
		Label pinBadge,
		HorizontalStackLayout reactionsRow,
		VerticalStackLayout column,
		Border imageBorder,
		Image photo,
		ActivityIndicator spinner,
		Label statusLabel,
		Button retryButton)
	{
		// Mine = primary container; others = surface with outline.
		border.SetPv(VisualElement.BackgroundColorProperty, msg.IsMine ? PitchVolt.PrimaryContainer : PitchVolt.Surface);
		border.StrokeThickness = msg.IsClubAnnouncement ? 1.5 : msg.IsMine ? 0 : 1;
		border.SetPv(Border.StrokeProperty, msg.IsClubAnnouncement ? PitchVolt.Primary : PitchVolt.Outline);
		column.HorizontalOptions = msg.IsMine ? LayoutOptions.End : LayoutOptions.Start;
		reactionsRow.HorizontalOptions = msg.IsMine ? LayoutOptions.End : LayoutOptions.Start;

		pinBadge.IsVisible = msg.IsPinned && !msg.IsDeleted;

		if (msg.IsDeleted)
		{
			textLabel.Text = "This message was deleted";
			textLabel.IsVisible = true;
			textLabel.FontAttributes = FontAttributes.Italic;
			textLabel.SetPv(Label.TextColorProperty, PitchVolt.TextSecondary);
			textLabel.FormattedText = null;
			imageBorder.IsVisible = false;
			photo.Source = null;
			replyQuote.IsVisible = false;
			reactionsRow.Children.Clear();
			reactionsRow.IsVisible = false;
			return;
		}

		textLabel.FontAttributes = FontAttributes.None;
		textLabel.SetPv(Label.TextColorProperty, PitchVolt.Text);
		if (string.IsNullOrWhiteSpace(msg.Text))
		{
			textLabel.FormattedText = null;
			textLabel.Text = "";
			textLabel.IsVisible = false;
		}
		else
		{
			textLabel.IsVisible = true;
			textLabel.FormattedText = BuildMentionFormatted(msg.Text);
			if (textLabel.FormattedText is null)
				textLabel.Text = msg.Text;
		}

		BindChatImage(msg, imageBorder, photo, spinner, statusLabel, retryButton);

		if (msg.HasReply)
		{
			replyQuote.IsVisible = true;
			replyName.Text = string.IsNullOrWhiteSpace(msg.ReplyToSenderName) ? "Reply" : msg.ReplyToSenderName;
			replyText.Text = msg.ReplyToText ?? "";
		}
		else
		{
			replyQuote.IsVisible = false;
		}

		// Reaction chips
		reactionsRow.Children.Clear();
		var any = false;
		foreach (var (emoji, count, mine) in msg.ReactionSummaries(_myUid))
		{
			any = true;
			var chip = new Border
			{
				StrokeThickness = mine ? 1.5 : 1,
				Padding = new Thickness(8, 4),
				Content = CreateReactionChipLabel($"{emoji} {count}")
			};
			chip.SetPv(Border.StrokeProperty, mine ? PitchVolt.Primary : PitchVolt.Outline);
			chip.SetPv(VisualElement.BackgroundColorProperty, mine ? PitchVolt.PrimaryContainer : PitchVolt.Surface);
			chip.StrokeShape = new RoundRectangle { CornerRadius = 12 };

			var capturedEmoji = emoji;
			var tap = new TapGestureRecognizer();
			tap.Tapped += async (_, _) => await OnReactionChipTappedAsync(msg, capturedEmoji);
			chip.GestureRecognizers.Add(tap);

			reactionsRow.Children.Add(chip);
		}
		reactionsRow.IsVisible = any;
	}

	private static Label CreateReactionChipLabel(string text)
	{
		var label = new Label { Text = text, FontSize = 13, FontFamily = "Inter" };
		label.SetPv(Label.TextColorProperty, PitchVolt.Text);
		return label;
	}

	private FormattedString? BuildMentionFormatted(string? text)
	{
		if (string.IsNullOrEmpty(text) || !text.Contains('@'))
			return null;

		// Prefer longer display names first so "@Coach Sam" wins over "@Coach"
		var names = _memberNames.Values
			.Where(n => !string.IsNullOrWhiteSpace(n))
			.Select(n => n.Trim())
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.OrderByDescending(n => n.Length)
			.ToList();

		var myName = UserDisplayName.Get();
		if (!string.IsNullOrWhiteSpace(myName))
			names.Insert(0, myName.Trim());

		if (names.Count == 0)
			return null;

		var pattern = string.Join("|", names.Select(Regex.Escape));
		var rx = new Regex(@"@(" + pattern + @")\b", RegexOptions.IgnoreCase);
		if (!rx.IsMatch(text))
			return null;

		var fs = new FormattedString();
		var last = 0;
		foreach (Match m in rx.Matches(text))
		{
			if (m.Index > last)
			{
				fs.Spans.Add(new Span { Text = text[last..m.Index], TextColor = PitchVolt.Text.Current, FontFamily = "Inter", FontSize = 15 });
			}
			fs.Spans.Add(new Span
			{
				Text = m.Value,
				TextColor = PitchVolt.Primary.Current,
				FontFamily = "InterSemiBold",
				FontSize = 15
			});
			last = m.Index + m.Length;
		}
		if (last < text.Length)
			fs.Spans.Add(new Span { Text = text[last..], TextColor = PitchVolt.Text.Current, FontFamily = "Inter", FontSize = 15 });

		return fs;
	}

	private void OnBubbleLongPressed(object? sender, EventArgs e)
	{
		var element = (sender as ChatLongPressEffect)?.Element
			?? (sender as Element);
		var msg = MessageFromElement(element);
		if (msg is null || msg.IsDeleted || msg.UploadState is ChatUploadState.Sending or ChatUploadState.Failed)
			return;

		var now = DateTime.UtcNow.Ticks;
		if (now - _lastMenuOpenTicks < TimeSpan.TicksPerMillisecond * 300)
			return;
		_lastMenuOpenTicks = now;

		_suppressImageTap = true;
		try
		{
			HapticFeedback.Default.Perform(HapticFeedbackType.LongPress);
		}
		catch
		{
			/* optional */
		}
		_ = OpenMessageActionsAsync(msg);
	}

	private async Task OpenMessageActionsAsync(ChatMessage msg)
	{
		try
		{
			await ShowMessageActionsAsync(msg);
		}
		finally
		{
			// Keep suppressing a photo tap that may fire when the finger lifts
			// after the long-press is recognized.
			await Task.Delay(300);
			_suppressImageTap = false;
		}
	}

	private static ChatMessage? MessageFromElement(Element? element)
	{
		while (element is not null)
		{
			if (element.BindingContext is ChatMessage msg)
				return msg;
			element = element.Parent;
		}
		return null;
	}

	private async Task ShowReactionPickerAsync(ChatMessage msg)
	{
		if (msg.IsDeleted || _chat is null) return;

		// Present as action sheet of emojis in chunks + cancel
		// MAUI DisplayActionSheet has a practical limit — use a simple modal page grid instead.
		var page = new ContentPage { Title = "React" };
		var grid = new FlexLayout
		{
			Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap,
			JustifyContent = Microsoft.Maui.Layouts.FlexJustify.SpaceEvenly,
			Padding = 12
		};

		foreach (var emoji in ChatReactions.All)
		{
			var e = emoji;
			var btn = new Button
			{
				Text = e,
				FontSize = 28,
				WidthRequest = 56,
				HeightRequest = 56,
				CornerRadius = 28,
				Padding = 0,
				Margin = 4
			};
			btn.SetPv(VisualElement.BackgroundColorProperty, PitchVolt.Background);
			btn.Clicked += async (_, _) =>
			{
				await page.Navigation.PopModalAsync();
				await ApplyReactionAsync(msg, e);
			};
			grid.Children.Add(btn);
		}

		var cancel = new Button { Text = "Cancel", Margin = new Thickness(16), CornerRadius = 24, MinimumHeightRequest = 48, FontFamily = "InterSemiBold", BorderWidth = 1 };
		cancel.SetPv(VisualElement.BackgroundColorProperty, PitchVolt.Surface);
		cancel.SetPv(Button.TextColorProperty, PitchVolt.Text);
		cancel.SetPv(Button.BorderColorProperty, PitchVolt.Outline);
		page.SetPv(VisualElement.BackgroundColorProperty, PitchVolt.Surface);
		cancel.Clicked += async (_, _) => await page.Navigation.PopModalAsync();

		page.Content = new ScrollView
		{
			Content = new VerticalStackLayout
			{
				Children =
				{
					new Label
					{
						Text = "Choose a reaction",
						FontAttributes = FontAttributes.Bold,
						Margin = new Thickness(12, 16, 12, 8),
						HorizontalTextAlignment = TextAlignment.Center
					},
					grid,
					cancel
				}
			}
		};

		_returningFromModal = true;
		await Navigation.PushModalAsync(new NavigationPage(page));
	}

	private async Task ShowMessageActionsAsync(ChatMessage msg)
	{
		if (msg.IsDeleted) return;

		var options = new List<string> { "React", "Reply" };
		if (_isAdmin)
			options.Add(msg.IsPinned ? "Unpin" : "Pin");
		if (msg.IsMine || _isAdmin)
			options.Add("Delete for everyone");

		var choice = await DisplayActionSheet(
			"Message",
			"Cancel",
			null,
			options.ToArray());

		if (string.IsNullOrEmpty(choice) || choice == "Cancel") return;

		switch (choice)
		{
			case "React":
				await ShowReactionPickerAsync(msg);
				break;
			case "Reply":
				BeginReply(msg);
				break;
			case "Pin":
				await SetPinAsync(msg, true);
				break;
			case "Unpin":
				await SetPinAsync(msg, false);
				break;
			case "Delete for everyone":
				await DeleteMessageAsync(msg);
				break;
		}
	}

	private async Task OnReactionChipTappedAsync(ChatMessage msg, string emoji)
	{
		// Tap chip → list of who reacted; optional toggle for me.
		if (_chat is null) return;

		var uids = msg.Reactions.TryGetValue(emoji, out var list) ? list : [];
		var names = uids.Select(ResolveName).ToList();
		var body = names.Count == 0 ? "No one yet." : string.Join("\n", names);

		var toggleMine = await DisplayAlert(
			$"{emoji}  {uids.Count}",
			body,
			"Toggle mine",
			"Close");

		if (toggleMine)
			await ApplyReactionAsync(msg, emoji);
	}

	private async Task ApplyReactionAsync(ChatMessage msg, string emoji)
	{
		if (_chat is null || string.IsNullOrEmpty(msg.Id)) return;
		try
		{
			HapticFeedback.Default.Perform(HapticFeedbackType.Click);
		}
		catch { /* optional */ }

		// Optimistic local toggle
		OptimisticToggleReaction(msg, emoji);
		RebuildList();

		try
		{
			await _chat.ToggleReactionAsync(_teamId, msg.Id, emoji);
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] reaction failed: {ex.Message}");
			await DisplayAlert("Chat", "Could not update reaction.", "OK");
		}
	}

	private void OptimisticToggleReaction(ChatMessage msg, string emoji)
	{
		var uid = _myUid;
		if (string.IsNullOrEmpty(uid)) return;

		var hadThis = msg.Reactions.TryGetValue(emoji, out var existing)
			&& existing.Any(u => string.Equals(u, uid, StringComparison.Ordinal));

		foreach (var key in msg.Reactions.Keys.ToList())
		{
			msg.Reactions[key] = msg.Reactions[key]
				.Where(u => !string.Equals(u, uid, StringComparison.Ordinal))
				.ToList();
			if (msg.Reactions[key].Count == 0)
				msg.Reactions.Remove(key);
		}

		if (!hadThis)
		{
			if (!msg.Reactions.TryGetValue(emoji, out var list))
			{
				list = [];
				msg.Reactions[emoji] = list;
			}
			list.Add(uid);
		}
	}

	private string ResolveName(string uid)
	{
		if (string.Equals(uid, _myUid, StringComparison.Ordinal))
			return "You";
		if (_memberNames.TryGetValue(uid, out var n) && !string.IsNullOrWhiteSpace(n))
			return n;
		return "Teammate";
	}

	private void BeginReply(ChatMessage msg)
	{
		_replyTo = msg;
		ReplyBar.IsVisible = true;
		ReplyBarName.Text = msg.IsMine ? "You" : msg.SenderName;
		ReplyBarText.Text = msg.IsDeleted ? "Deleted message" : msg.Text;
		MessageEntry.Focus();
	}

	private void OnCancelReplyClicked(object? sender, EventArgs e)
	{
		_replyTo = null;
		ReplyBar.IsVisible = false;
	}

	private async Task SetPinAsync(ChatMessage msg, bool pinned)
	{
		if (_chat is null || !_isAdmin) return;
		try
		{
			await _chat.SetPinnedAsync(_teamId, msg.Id, pinned);
			msg.IsPinned = pinned;
			RebuildList();
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] pin: {ex.Message}");
			await DisplayAlert("Chat", "Could not update pin. Admins only.", "OK");
		}
	}

	private async void OnUnpinClicked(object? sender, EventArgs e)
	{
		if (_pinned is not null)
			await SetPinAsync(_pinned, false);
	}

	private async Task DeleteMessageAsync(ChatMessage msg)
	{
		if (_chat is null) return;
		var ok = await DisplayAlert(
			"Delete for everyone?",
			"This removes the message for all team members.",
			"Delete",
			"Cancel");
		if (!ok) return;

		try
		{
			await _chat.DeleteForEveryoneAsync(_teamId, msg.Id);
			msg.IsDeleted = true;
			RebuildList();
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] delete: {ex.Message}");
			await DisplayAlert("Chat", "Could not delete message.", "OK");
		}
	}

	private async Task EnsureDisplayNameForSharedTeamAsync()
	{
		if (!string.IsNullOrWhiteSpace(UserDisplayName.Get()))
			return;

		var entered = await DisplayPromptAsync(
			"Your name in Chat",
			"Teammates need a name to see who is messaging. Enter a display name:",
			accept: "Save",
			cancel: "Later",
			placeholder: "e.g. Alex or Coach Sam",
			maxLength: UserDisplayName.MaxLength,
			keyboard: Keyboard.Text);

		if (!UserDisplayName.TryValidate(entered, out var displayName, out _))
			return;

		UserDisplayName.Set(displayName);
		if (_chat is not null)
			await _chat.UpdateDisplayNameAsync(_teamId, displayName);
	}

	private async Task RegisterFcmTokenAsync()
	{
		if (Interlocked.CompareExchange(ref _fcmRegisterInFlight, 1, 0) != 0)
			return;
		try
		{
			await FcmService.Instance.EnsureRegisteredForAllOnlineTeamsAsync();
			var token = await FcmService.Instance.GetTokenAsync();
			System.Diagnostics.Debug.WriteLine(
				string.IsNullOrEmpty(token)
					? "[Chat] ❌ FCM still has no token after EnsureRegistered"
					: $"[Chat] ✅ FCM ready token={token[..Math.Min(16, token.Length)]}…");
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] RegisterFcmToken: {ex.Message}");
		}
		finally
		{
			Interlocked.Exchange(ref _fcmRegisterInFlight, 0);
		}
	}

	private void BindChatImage(
		ChatMessage msg,
		Border imageBorder,
		Image photo,
		ActivityIndicator spinner,
		Label statusLabel,
		Button retryButton)
	{
		retryButton.Clicked -= OnImageRetryClicked;
		if (!msg.HasImage)
		{
			imageBorder.IsVisible = false;
			if (imageBorder.Content is VisualElement hostOff)
				hostOff.IsVisible = false;
			photo.Source = null;
			spinner.IsVisible = false;
			spinner.IsRunning = false;
			statusLabel.IsVisible = false;
			retryButton.IsVisible = false;
			retryButton.BindingContext = null;
			return;
		}

		imageBorder.BindingContext = msg;
		imageBorder.IsVisible = true;
		if (imageBorder.Content is VisualElement host)
			host.IsVisible = true;
		var height = 180.0;
		if (msg.ImageWidth > 0 && msg.ImageHeight > 0)
			height = Math.Clamp(220.0 * msg.ImageHeight / msg.ImageWidth, 80, 280);
		imageBorder.HeightRequest = height;
		imageBorder.WidthRequest = 220;

		var sending = msg.UploadState == ChatUploadState.Sending;
		var failed = msg.UploadState == ChatUploadState.Failed;
		spinner.IsVisible = sending;
		spinner.IsRunning = sending;
		statusLabel.IsVisible = sending || failed;
		statusLabel.Text = failed ? "Couldn't send photo" : (sending ? "Sending…" : "");
		retryButton.IsVisible = failed;
		retryButton.BindingContext = failed ? msg : null;
		if (failed)
			retryButton.Clicked += OnImageRetryClicked;

		// Write the uploaded thumb JPEG into the download cache (keyed by
		// thumbPath). Do not assign ImageSource here: a synchronous FromFile
		// in BindingContextChanged stays blank in an iOS CollectionView, and
		// skipping the async load meant the sender never fell back to a download
		// (TestFlight 84). Use the same deferred path as the receiver.
		string? previewFile = null;
		try
		{
			previewFile = ChatPhotoUi.EnsureThumbCache(_cache, msg);
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] Preview file: {ex.Message}");
		}
		var previewInfo = string.IsNullOrEmpty(previewFile)
			? "none"
			: $"valid={FirebaseStorageUrls.IsJpegFile(previewFile)} size={(File.Exists(previewFile) ? new FileInfo(previewFile).Length : 0)} path={previewFile}";
		var hostVisible = imageBorder.Content is VisualElement hv && hv.IsVisible;
		FirebaseStorageService.ChatPhotoTrace(
			$"bind {msg.Id} hasImage={msg.HasImage} borderVis={imageBorder.IsVisible} hostVis={hostVisible} preview={previewInfo} thumb={msg.ThumbPath}");

		photo.GestureRecognizers.Clear();
		if (!sending && !failed)
		{
			var tap = new TapGestureRecognizer();
			tap.Tapped += async (_, _) =>
			{
				if (_suppressImageTap)
					return;
				await OpenImageViewerAsync(msg);
			};
			photo.GestureRecognizers.Add(tap);
		}

		if (_cache is not null)
		{
			if (ChatPhotoUi.ShouldDownloadThumb(previewFile) || sending)
			{
				spinner.IsVisible = true;
				spinner.IsRunning = true;
			}
			_ = LoadChatThumbAsync(imageBorder, photo, spinner, msg.Id, msg.ThumbPath);
		}
	}

	private async Task LoadChatThumbAsync(
		Border imageBorder, Image photo, ActivityIndicator spinner, string messageId, string? thumbPath)
	{
		if (_cache is null || string.IsNullOrWhiteSpace(thumbPath))
			return;

		string? local = null;
		if (imageBorder.BindingContext is ChatMessage currentBind)
			local = ChatPhotoUi.EnsureThumbCache(_cache, currentBind);

		if (ChatPhotoUi.ShouldDownloadThumb(local))
			local = await _cache.GetLocalPathAsync(thumbPath);

		await MainThread.InvokeOnMainThreadAsync(async () =>
		{
			// Yield so a CollectionView cell's Image handler can attach first.
			await Task.Yield();
			if (imageBorder.BindingContext is ChatMessage current
			    && current.Id == messageId
			    && FirebaseStorageUrls.IsJpegFile(local))
			{
				photo.Source = null;
				photo.Source = ImageSource.FromFile(local);
				FirebaseStorageService.ChatPhotoTrace(
					$"assigned thumb {messageId} exists={File.Exists(local)} size={(File.Exists(local) ? new FileInfo(local!).Length : 0)} path={local}");
			}
			else
			{
				FirebaseStorageService.ChatPhotoTrace(
					$"skip assign {messageId} local={local} valid={FirebaseStorageUrls.IsJpegFile(local)}");
			}
			if (imageBorder.BindingContext is ChatMessage still
			    && still.UploadState != ChatUploadState.Sending)
			{
				spinner.IsVisible = false;
				spinner.IsRunning = false;
			}
		});
	}

	private async Task OpenImageViewerAsync(ChatMessage msg)
	{
		if (_cache is null || !msg.HasImage)
			return;
		_returningFromModal = true;
		await Navigation.PushModalAsync(new ChatImageViewerPage(msg, _cache));
	}

	private async void OnImageRetryClicked(object? sender, EventArgs e)
	{
		if (sender is not Button btn || btn.BindingContext is not ChatMessage msg)
			return;
		try
		{
			await RetryImageSendAsync(msg);
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] Retry image: {ex.Message}");
			await DisplayAlert("Chat", ImageSendErrorMessage(ex), "OK");
		}
	}

	/// <summary>+ menu: Take photo, Choose photos, and New poll when this user may create polls.</summary>
	private async void OnAttachClicked(object? sender, EventArgs e)
	{
		const string takePhoto = "Take photo";
		const string choosePhotos = "Choose photos";
		const string newPoll = "New poll";
		var buttons = CanCreatePoll(_teamId)
			? new[] { takePhoto, choosePhotos, newPoll }
			: new[] { takePhoto, choosePhotos };
		string choice;
		try
		{
			choice = await DisplayActionSheetAsync(null, "Cancel", null, buttons);
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] + menu: {ex.Message}");
			return;
		}
		// The existing handlers keep their own guards (no chat service, local team).
		switch (choice)
		{
			case takePhoto: OnCameraClicked(sender, e); break;
			case choosePhotos: OnGalleryClicked(sender, e); break;
			case newPoll: OnNewPollClicked(sender, e); break;
		}
	}

	private async void OnCameraClicked(object? sender, EventArgs e)
	{
		if (_chat is null || string.IsNullOrEmpty(_teamId) || _teamId.StartsWith("local_"))
			return;

		try
		{
			await MainThread.InvokeOnMainThreadAsync(TakeChatPhotoAsync);
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] Camera: {ex.GetType().FullName}: {ex.Message}");
			await DisplayAlert("Camera", ChatPhotoUi.CameraErrorMessage(ex), "OK");
		}
	}

	private async Task TakeChatPhotoAsync()
	{
		if (!MediaPicker.Default.IsCaptureSupported)
		{
			await DisplayAlert("Camera", "This device cannot take a photo.", "OK");
			return;
		}
		if (!await EnsureChatCameraPermissionAsync())
			return;

		var photo = await MediaPicker.Default.CapturePhotoAsync();
		if (photo is null)
			return;
		await SendPickedPhotosAsync([photo]);
	}


	private async void OnGalleryClicked(object? sender, EventArgs e)
	{
		if (_chat is null || string.IsNullOrEmpty(_teamId) || _teamId.StartsWith("local_"))
			return;

		try
		{
			List<FileResult> files;
			try
			{
				var many = await MediaPicker.Default.PickPhotosAsync();
				files = many?.ToList() ?? [];
			}
			catch (NotImplementedException)
			{
				var one = await MediaPicker.Default.PickPhotoAsync();
				files = one is null ? [] : [one];
			}

			if (files.Count == 0)
				return;
			await SendPickedPhotosAsync(files);
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] Gallery: {ex.Message}");
			await DisplayAlert("Photos", "Could not open the photo library.", "OK");
		}
	}

	private async Task<bool> EnsureChatCameraPermissionAsync()
	{
		var status = await Permissions.CheckStatusAsync<Permissions.Camera>();
		if (status != PermissionStatus.Granted)
			status = await Permissions.RequestAsync<Permissions.Camera>();
		if (status == PermissionStatus.Granted)
			return true;
		await DisplayAlert("Camera", "Camera access is needed to take a photo for chat.", "OK");
		return false;
	}

	private async Task<string?> EnsureChatDisplayNameAsync()
	{
		if (_chat is null)
			return null;
		var displayName = UserDisplayName.Get();
		if (!string.IsNullOrWhiteSpace(displayName))
			return displayName;

		var entered = await DisplayPromptAsync(
			"Your name in Chat",
			"Enter a display name so teammates know who sent this message:",
			accept: "Send",
			cancel: "Cancel",
			placeholder: "e.g. Alex or Coach Sam",
			maxLength: UserDisplayName.MaxLength,
			keyboard: Keyboard.Text);

		if (!UserDisplayName.TryValidate(entered, out displayName, out var error))
		{
			if (!string.IsNullOrWhiteSpace(entered))
				await DisplayAlert("Display Name", error ?? "Please enter a valid name.", "OK");
			return null;
		}

		UserDisplayName.Set(displayName);
		await _chat.UpdateDisplayNameAsync(_teamId, displayName);
		return displayName;
	}

	private ChatSendOptions? BuildReplyOptions(string displayName)
	{
		if (_replyTo is null)
			return null;
		return new ChatSendOptions
		{
			ReplyToMessageId = _replyTo.Id,
			ReplyToText = _replyTo.IsDeleted ? "Deleted message" : Truncate(_replyTo.PreviewText, 120),
			ReplyToSenderName = _replyTo.IsMine ? displayName : _replyTo.SenderName
		};
	}

	private async Task SendPickedPhotosAsync(IReadOnlyList<FileResult> files)
	{
		if (_chat is null || _processor is null)
		{
			await DisplayAlert("Photos", "Photo sending is not available right now.", "OK");
			return;
		}

		var displayName = await EnsureChatDisplayNameAsync();
		if (string.IsNullOrWhiteSpace(displayName))
			return;

		var caption = MessageEntry.Text?.Trim();
		if (string.IsNullOrWhiteSpace(caption))
			caption = null;
		MessageEntry.Text = string.Empty;

		var options = BuildReplyOptions(displayName);
		_replyTo = null;
		ReplyBar.IsVisible = false;

		var taken = files.Where(f => f is not null).Take(10).ToList();
		for (var i = 0; i < taken.Count; i++)
		{
			try
			{
				await using var stream = await taken[i].OpenReadAsync();
				var payload = await _processor.ProcessAsync(stream);
				await EnqueueImageSendAsync(payload, i == 0 ? caption : null, displayName, options);
			}
			catch (Exception ex)
			{
				System.Diagnostics.Debug.WriteLine($"[Chat] Process photo: {ex.Message}");
				await DisplayAlert("Photos", "Could not prepare that photo.", "OK");
			}
		}
	}

	private async Task EnqueueImageSendAsync(
		ChatImagePayload payload, string? caption, string displayName, ChatSendOptions? options)
	{
		if (_chat is null)
			return;

		var messageId = ChatImageSizer.NewMessageId(_myUid);
		var optimistic = new ChatMessage
		{
			Id = messageId,
			Text = caption ?? "",
			UserId = _myUid,
			SenderName = "You",
			Timestamp = DateTimeOffset.Now,
			IsMine = true,
			ReplyToMessageId = options?.ReplyToMessageId,
			ReplyToText = options?.ReplyToText,
			ReplyToSenderName = options?.ReplyToSenderName,
			ImagePath = ChatImageSizer.FullObjectPath(_teamId, messageId),
			ThumbPath = ChatImageSizer.ThumbObjectPath(_teamId, messageId),
			ImageWidth = payload.Width,
			ImageHeight = payload.Height,
			UploadState = ChatUploadState.Sending,
			LocalPreviewBytes = payload.ThumbJpeg,
			PendingFullJpeg = payload.FullJpeg,
			PendingThumbJpeg = payload.ThumbJpeg
		};
		try
		{
			if (_cache is not null && !string.IsNullOrWhiteSpace(optimistic.ThumbPath))
				optimistic.LocalPreviewPath = _cache.Put(optimistic.ThumbPath, payload.ThumbJpeg);
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] Cache preview: {ex.Message}");
		}
		_messages.Add(optimistic);
		RebuildList();
		ScrollMessagesToEnd(animate: true);

		try
		{
			await CompleteImageSendAsync(optimistic, displayName, options);
		}
		catch (Exception ex)
		{
			optimistic.UploadState = ChatUploadState.Failed;
			RebuildList();
			System.Diagnostics.Debug.WriteLine($"[Chat] Enqueue image: {ex.GetType().FullName}: {ex.Message}");
			await DisplayAlert("Chat", ImageSendErrorMessage(ex), "OK");
		}
	}

	private async Task CompleteImageSendAsync(ChatMessage msg, string displayName, ChatSendOptions? options)
	{
		if (_chat is null || msg.PendingFullJpeg is null || msg.PendingThumbJpeg is null)
			return;

		msg.UploadState = ChatUploadState.Sending;
		RebuildList();

		try
		{
			var payload = new ChatImagePayload
			{
				FullJpeg = msg.PendingFullJpeg,
				ThumbJpeg = msg.PendingThumbJpeg,
				Width = msg.ImageWidth,
				Height = msg.ImageHeight
			};
			await _chat.SendImageAsync(_teamId, msg.Id, payload, msg.Text, displayName, options);
			msg.UploadState = ChatUploadState.None;
			msg.PendingFullJpeg = null;
			msg.PendingThumbJpeg = null;
			RebuildList();
			_ = RegisterFcmTokenAsync();
		}
		catch (Exception ex)
		{
			msg.UploadState = ChatUploadState.Failed;
			RebuildList();
			System.Diagnostics.Debug.WriteLine($"[Chat] Image send failed: {ex.GetType().FullName}: {ex.Message}");
			await DisplayAlert("Chat", ImageSendErrorMessage(ex), "OK");
		}
	}

	private async Task RetryImageSendAsync(ChatMessage msg)
	{
		var displayName = await EnsureChatDisplayNameAsync();
		if (string.IsNullOrWhiteSpace(displayName))
			return;
		var options = new ChatSendOptions
		{
			ReplyToMessageId = msg.ReplyToMessageId,
			ReplyToText = msg.ReplyToText,
			ReplyToSenderName = msg.ReplyToSenderName
		};
		await CompleteImageSendAsync(msg, displayName, options);
	}

	private static string ImageSendErrorMessage(Exception ex)
	{
		if (ex.Message.Contains("not provisioned", StringComparison.OrdinalIgnoreCase))
			return "Photos cannot be sent yet. Firebase Storage still needs to be turned on for this project.";
		return "Could not send the photo. Check your connection and try again.";
	}

	private async void OnSendClicked(object? sender, EventArgs e)
	{
		var message = MessageEntry.Text?.Trim();
		if (string.IsNullOrWhiteSpace(message) || _chat is null)
			return;

		var displayName = await EnsureChatDisplayNameAsync();
		if (string.IsNullOrWhiteSpace(displayName))
			return;

		var options = BuildReplyOptions(displayName);

		var optimisticId = $"local-{Guid.NewGuid():N}";
		var optimistic = new ChatMessage
		{
			Id = optimisticId,
			Text = message,
			UserId = _myUid,
			SenderName = "You",
			Timestamp = DateTimeOffset.Now,
			IsMine = true,
			ReplyToMessageId = options?.ReplyToMessageId,
			ReplyToText = options?.ReplyToText,
			ReplyToSenderName = options?.ReplyToSenderName
		};
		_messages.Add(optimistic);
		RebuildList();
		MessageEntry.Text = string.Empty;
		_replyTo = null;
		ReplyBar.IsVisible = false;
		ScrollMessagesToEnd(animate: true);

		try
		{
			await _chat.SendAsync(_teamId, message, displayName, options);
			_ = RegisterFcmTokenAsync();
		}
		catch (Exception ex)
		{
			var doomed = _messages.FirstOrDefault(m => m.Id == optimisticId);
			if (doomed is not null)
				_messages.Remove(doomed);
			RebuildList();
			MessageEntry.Text = message;

			System.Diagnostics.Debug.WriteLine(
				$"[Chat] Send failed: {ex.GetType().FullName}: {ex.Message}");
			await DisplayAlert("Chat", "Could not send message. Check your connection.", "OK");
		}
	}

	private static string Truncate(string s, int max) =>
		s.Length <= max ? s : s[..max];

	private void OnMessageEntryFocused(object? sender, FocusEventArgs e)
	{
		// Only hide the Shell tab bar on iOS (keyboard covers less if tabs go away).
		// On Android, Unfocused is unreliable when the soft keyboard dismisses, which left
		// users with no bottom navigation until they left Chat entirely.
#if IOS
		SetChatTabBarVisible(false);
#endif
	}

	private void OnMessageEntryUnfocused(object? sender, FocusEventArgs e)
	{
#if IOS
		SetChatTabBarVisible(true);
#endif
		RootGrid.Padding = default;
	}

	private void SetChatTabBarVisible(bool visible)
	{
		try
		{
			Shell.SetTabBarIsVisible(this, visible);
			_tabBarHiddenForInput = !visible;
		}
		catch (Exception ex)
		{
			System.Diagnostics.Debug.WriteLine($"[Chat] SetTabBarIsVisible({visible}): {ex.Message}");
		}
	}

	private void RestoreChatChrome()
	{
		RootGrid.Padding = default;
		// Force tabs visible on every restore (do not trust GetTabBarIsVisible alone on Android).
		SetChatTabBarVisible(true);
		_tabBarHiddenForInput = false;
	}

	private void ScrollMessagesToEnd(bool animate = true)
	{
		if (_listItems.Count == 0) return;
		var target = _listItems[^1];
		var gen = _rebuildGeneration;
		var delayMs = animate ? 80 : 40;

		// Let the new ItemsSource finish its first layout pass (esp. iOS CollectionView).
		_ = Task.Run(async () =>
		{
			await Task.Delay(delayMs).ConfigureAwait(false);
			await MainThread.InvokeOnMainThreadAsync(() =>
			{
				if (gen != _rebuildGeneration || _listItems.Count == 0)
					return;
				try
				{
					var item = _listItems.Contains(target) ? target : _listItems[^1];
					MessagesList.ScrollTo(item, position: ScrollToPosition.End, animate: animate);
				}
				catch (Exception ex)
				{
					System.Diagnostics.Debug.WriteLine($"[Chat] ScrollTo end: {ex.Message}");
				}
			});
		});
	}

	private void SubscribeKeyboardAvoidance()
	{
#if IOS
		if (_keyboardFrameObserver is not null)
			return;

		_keyboardFrameObserver = UIKeyboard.Notifications.ObserveWillChangeFrame((_, args) =>
		{
			var endFrame = args.FrameEnd;
			var screenHeight = UIScreen.MainScreen.Bounds.Height;
			var overlap = Math.Max(0, screenHeight - endFrame.Y);

			MainThread.BeginInvokeOnMainThread(() =>
			{
				if (!IsLoaded) return;

				RootGrid.Padding = overlap > 0.5
					? new Thickness(0, 0, 0, overlap)
					: default;

				UpdatePollCardsMaxHeight();

				if (overlap > 0.5)
					ScrollMessagesToEnd(animate: false);
			});
		});
#endif
	}

	private void UnsubscribeKeyboardAvoidance()
	{
#if IOS
		_keyboardFrameObserver?.Dispose();
		_keyboardFrameObserver = null;
#endif
	}

	private void ApplyThemeToInputBar()
	{
		// Pitch & Volt (ui-refresh): composer colours follow light/dark via tokens.
		// The legacy "AppTheme" preference ("classic"/"modern") is no longer written anywhere, so both paths use the same palette.
		InputBar.SetPv(VisualElement.BackgroundColorProperty, PitchVolt.Surface);
		SendButton.SetPv(VisualElement.BackgroundColorProperty, PitchVolt.Primary);
		SendButton.SetPv(Button.TextColorProperty, PitchVolt.OnPrimary);
		AttachButton.SetPv(Button.TextColorProperty, PitchVolt.TextSecondary);
		MessageEntry.SetPv(Editor.TextColorProperty, PitchVolt.Text);
		MessageEntry.SetPv(Editor.PlaceholderColorProperty, PitchVolt.TextSecondary);
		MessageEntry.BackgroundColor = Colors.Transparent;
	}

	private sealed class ChatDayHeader
	{
		public string Label { get; set; } = "";
	}

	private sealed class ChatItemTemplateSelector : DataTemplateSelector
	{
		public DataTemplate? DayTemplate { get; set; }
		public DataTemplate? MessageTemplate { get; set; }

		protected override DataTemplate OnSelectTemplate(object item, BindableObject container) =>
			item is ChatDayHeader
				? DayTemplate!
				: MessageTemplate!;
	}

	private sealed class InvertBoolConverter : IValueConverter
	{
		public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
			=> value is not true;
		public object? ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
			=> throw new NotSupportedException();
	}
}
