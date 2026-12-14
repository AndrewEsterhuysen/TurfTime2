namespace TurfTime2.Services;


/// <summary>Local upload status for a photo that has not yet (or failed to) land in Storage.</summary>
public enum ChatUploadState
{
	None = 0,
	Sending = 1,
	Failed = 2
}

/// <summary>Chat message DTO for native UI (no WebView).</summary>
public sealed class ChatMessage
{
	public string Id { get; set; } = "";
	public string Text { get; set; } = "";
	public string UserId { get; set; } = "";
	public string SenderName { get; set; } = "";
	public DateTimeOffset? Timestamp { get; set; }
	public bool IsMine { get; set; }

	/// <summary>emoji → userIds who reacted with that emoji.</summary>
	public Dictionary<string, List<string>> Reactions { get; set; } = new(StringComparer.Ordinal);

	public string? ReplyToMessageId { get; set; }
	public string? ReplyToText { get; set; }
	public string? ReplyToSenderName { get; set; }

	public bool IsDeleted { get; set; }
	public DateTimeOffset? DeletedAt { get; set; }

	public bool IsPinned { get; set; }
	public DateTimeOffset? PinnedAt { get; set; }
	public string? PinnedBy { get; set; }

	/// <summary>
	/// Message kind. Empty for normal chat; <see cref="Helpers.ChatMessageParser.ClubAnnouncementKind"/>
	/// for a club announcement posted by the club Owner / a Club Admin (AI phase 2).
	/// </summary>
	public string Kind { get; set; } = "";

	/// <summary>Club name carried on a club announcement.</summary>
	public string? ClubName { get; set; }

	public bool IsClubAnnouncement => Helpers.ChatMessageParser.IsClubAnnouncement(Kind);

	// Broadcast card (kind "broadcast"; docs/chat-broadcasts.md). Older app versions ignore these and show Text.
	public string? BroadcastId { get; set; }
	public string? SenderType { get; set; }
	public string? Title { get; set; }
	public string? Body { get; set; }
	public string? Link { get; set; }
	public string? LinkLabel { get; set; }
	public DateTimeOffset? ExpiresAt { get; set; }
	public bool Sponsored { get; set; }

	public bool IsBroadcast => Helpers.ChatBroadcasts.IsBroadcast(Kind);

	/// <summary>"Club announcement · Cape Crusaders" (empty for normal messages).</summary>
	public string AnnouncementLabel => IsClubAnnouncement ? Helpers.ChatMessageParser.AnnouncementLabel(ClubName) : "";

	/// <summary>Firebase Storage path teams/{teamId}/chat/{messageId}/full.jpg.</summary>
	public string? ImagePath { get; set; }

	/// <summary>Firebase Storage path teams/{teamId}/chat/{messageId}/thumb.jpg.</summary>
	public string? ThumbPath { get; set; }

	public int ImageWidth { get; set; }
	public int ImageHeight { get; set; }

	/// <summary>Local-only upload state for optimistic photo sends.</summary>
	public ChatUploadState UploadState { get; set; }

	/// <summary>Local preview (path or JPEG bytes) shown while uploading or after a failed send.</summary>
	public string? LocalPreviewPath { get; set; }
	public byte[]? LocalPreviewBytes { get; set; }
	public byte[]? PendingFullJpeg { get; set; }
	public byte[]? PendingThumbJpeg { get; set; }

	public bool HasImage =>
		!string.IsNullOrWhiteSpace(ImagePath)
		|| !string.IsNullOrWhiteSpace(ThumbPath)
		|| LocalPreviewBytes is { Length: > 0 }
		|| !string.IsNullOrWhiteSpace(LocalPreviewPath);

	/// <summary>Caption, or "Photo" when the message is image-only. Used for replies and the pinned bar.</summary>
	public string PreviewText =>
		IsDeleted
			? "Deleted message"
			: (!string.IsNullOrWhiteSpace(Text) ? Text : (HasImage ? "Photo" : ""));

	/// <summary>Local-device wall time for display (sent/received).</summary>
	public string LocalTimeText =>
		Timestamp?.ToLocalTime().ToString("t") ?? "";

	public bool HasReply =>
		!string.IsNullOrWhiteSpace(ReplyToMessageId)
		|| !string.IsNullOrWhiteSpace(ReplyToText);

	public IEnumerable<(string Emoji, int Count, bool Mine)> ReactionSummaries(string myUid)
	{
		foreach (var kv in Reactions.OrderBy(k => k.Key, StringComparer.Ordinal))
		{
			var uids = kv.Value ?? [];
			if (uids.Count == 0) continue;
			yield return (kv.Key, uids.Count,
				uids.Any(u => string.Equals(u, myUid, StringComparison.Ordinal)));
		}
	}
}

/// <summary>Optional fields when sending a message.</summary>
public sealed class ChatSendOptions
{
	public string? ReplyToMessageId { get; init; }
	public string? ReplyToText { get; init; }
	public string? ReplyToSenderName { get; init; }
}

/// <summary>
/// Team chat over Plugin.Firebase Firestore. Pages depend on this interface only.
/// </summary>
public interface IChatService
{
	/// <summary>Start listening to recent messages for a shared team. Returns IDisposable to stop.</summary>
	Task<IDisposable?> SubscribeAsync(string teamId, Action<IReadOnlyList<ChatMessage>> onMessages, Action<Exception>? onError = null);

	Task SendAsync(string teamId, string text, string senderDisplayName, ChatSendOptions? options = null);

	/// <summary>
	/// Upload a resized photo then create the message. <paramref name="messageId"/> must be
	/// <c>{uid}_{guid}</c> (see <see cref="Helpers.ChatImageSizer.NewMessageId"/>). Caption may be empty.
	/// </summary>
	Task SendImageAsync(
		string teamId,
		string messageId,
		ChatImagePayload image,
		string? caption,
		string senderDisplayName,
		ChatSendOptions? options = null);

	/// <summary>Toggle current user's reaction on a message. Pass the same emoji again to remove.</summary>
	Task ToggleReactionAsync(string teamId, string messageId, string emoji);

	/// <summary>Soft-delete for everyone (author or team admin).</summary>
	Task DeleteForEveryoneAsync(string teamId, string messageId);

	/// <summary>Admin/coach pin or unpin a message.</summary>
	Task SetPinnedAsync(string teamId, string messageId, bool pinned);

	Task UpdateDisplayNameAsync(string teamId, string displayName);

	/// <summary>Writes the device FCM token onto the current user's member document.</summary>
	Task<bool> RegisterFcmTokenAsync(string teamId, string fcmToken);

	Task<IReadOnlyDictionary<string, string>> LoadMemberDisplayNamesAsync(string teamId);
}

/// <summary>Curated reaction set (happy/sad/hot/cold/fire/frozen/ack/thumbs/ok and more).</summary>
public static class ChatReactions
{
	public static readonly string[] All =
	[
		"👍", // thumbs up
		"👎", // thumbs down
		"❤️", // love
		"😂", // happy / laugh
		"😊", // smile
		"😢", // sad
		"😔", // down
		"😮", // surprised
		"🔥", // on fire
		"❄️", // frozen / ice
		"🥵", // hot
		"🥶", // cold face
		"✅", // acknowledge / done
		"👌", // ok
		"🤝", // agree
		"🙏", // thanks
		"👏", // clap
		"💪", // strong
		"🎉", // celebrate
		"👀", // seen
		"💯", // 100
		"⚠️"  // attention
	];
}
