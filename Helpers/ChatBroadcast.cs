using System.Text.Json;
using TurfTime2.Services;

namespace TurfTime2.Helpers;

/// <summary>
/// A broadcast card pinned at the top of Chat (developer now; club and advertiser later, see docs/chat-broadcasts.md).
/// It arrives as a chat message (kind "broadcast") through the chat listener the app already has open,
/// so showing it costs no extra Firestore reads. Free of MAUI/Firebase types so tests can include this file.
/// </summary>
public sealed class ChatBroadcast
{
    public string Id { get; set; } = "";
    public string SenderType { get; set; } = "developer";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string Link { get; set; } = "";
    public string LinkLabel { get; set; } = "";
    public DateTimeOffset? ExpiresAt { get; set; }
    public bool Sponsored { get; set; }
    public string ClubName { get; set; } = "";
    public DateTimeOffset? SentAt { get; set; }

    public bool HasLink => ChatBroadcasts.SafeLink(Link) is not null;
    public string LinkText => string.IsNullOrWhiteSpace(LinkLabel) ? "Open" : LinkLabel.Trim();
    public string Label => ChatBroadcasts.LabelFor(SenderType, Sponsored, ClubName);
}

public static class ChatBroadcasts
{
    public const string Kind = "broadcast";
    /// <summary>Remember at most this many closed broadcast ids on the device.</summary>
    public const int MaxClosedIds = 100;

    public static bool IsBroadcast(string? kind) => string.Equals(kind?.Trim(), Kind, StringComparison.Ordinal);

    /// <summary>Only https links open (a card can never launch another app scheme).</summary>
    public static string? SafeLink(string? link)
    {
        var s = (link ?? "").Trim();
        if (s.Length == 0 || s.Length > 500) return null;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) return null;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return null;
        return uri.AbsoluteUri;
    }

    /// <summary>"TurfTimer", "Club announcement · Cape Crusaders" or "Sponsored".</summary>
    public static string LabelFor(string? senderType, bool sponsored, string? clubName)
    {
        if (sponsored || string.Equals(senderType, "advertiser", StringComparison.Ordinal)) return "Sponsored";
        if (string.Equals(senderType, "club", StringComparison.Ordinal)) return ChatMessageParser.AnnouncementLabel(clubName);
        return "TurfTimer";
    }

    /// <summary>The card for a chat message, or null if it is not a (usable) broadcast.</summary>
    public static ChatBroadcast? FromMessage(ChatMessage m)
    {
        if (!IsBroadcast(m.Kind) || m.IsDeleted) return null;
        var id = (m.BroadcastId ?? "").Trim();
        var title = (m.Title ?? "").Trim();
        if (id.Length == 0 || title.Length == 0) return null;
        return new ChatBroadcast
        {
            Id = id,
            SenderType = string.IsNullOrWhiteSpace(m.SenderType) ? "developer" : m.SenderType!.Trim(),
            Title = title,
            Body = (m.Body ?? "").Trim(),
            Link = (m.Link ?? "").Trim(),
            LinkLabel = (m.LinkLabel ?? "").Trim(),
            ExpiresAt = m.ExpiresAt,
            Sponsored = m.Sponsored,
            ClubName = (m.ClubName ?? "").Trim(),
            SentAt = m.Timestamp
        };
    }

    /// <summary>A card is shown until it expires (no expiry = no time limit) or the user closes it.</summary>
    public static bool IsActive(ChatBroadcast b, DateTimeOffset now, Func<string, bool> isClosed)
        => !(b.ExpiresAt is { } exp && exp <= now) && !isClosed(b.Id);

    /// <summary>The newest active, not-closed broadcast among already-loaded messages (null if none).</summary>
    public static ChatBroadcast? Pick(IEnumerable<ChatMessage> messages, DateTimeOffset now, Func<string, bool> isClosed)
    {
        ChatBroadcast? best = null;
        foreach (var m in messages)
        {
            var b = FromMessage(m);
            if (b is null || !IsActive(b, now, isClosed)) continue;
            if (best is null || (b.SentAt ?? DateTimeOffset.MinValue) >= (best.SentAt ?? DateTimeOffset.MinValue)) best = b;
        }
        return best;
    }
}

/// <summary>Key/value storage for broadcast state (Preferences in the app, a dictionary in tests).</summary>
public interface IBroadcastStore
{
    string? Get(string key);
    void Set(string key, string value);
}

/// <summary>
/// Device-local broadcast state: which cards the user closed IN WHICH TEAM, and the last active card per team
/// (so a card that scrolled out of the 100 loaded messages, or arrives before the chat loads, still shows
/// until closed or expired). Closing (X or link tap) hides the card only in that team's chat; it stays in the
/// other team chats until closed there. Local only: no Firestore reads or writes.
/// Build 95 stored dismissals per device (one list for all teams); those old entries are ignored, so a card
/// closed in build 95 shows again until it is closed in each team (or expires).
/// </summary>
public sealed class BroadcastState
{
    /// <summary>Per-team closed ids: key = ClosedTeamPrefix + teamId. (Build 95 used the unsuffixed "chat_broadcast_closed".)</summary>
    private const string ClosedTeamPrefix = "chat_broadcast_closed_team_";
    private const string CachePrefix = "chat_broadcast_card_";
    private readonly IBroadcastStore _store;

    public BroadcastState(IBroadcastStore store) => _store = store;

    private List<string> ClosedIds(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return new List<string>();
        var raw = _store.Get(ClosedTeamPrefix + teamId);
        if (string.IsNullOrWhiteSpace(raw)) return new List<string>();
        try { return JsonSerializer.Deserialize<List<string>>(raw) ?? new List<string>(); }
        catch (JsonException) { return new List<string>(); }
    }

    public bool IsClosed(string teamId, string broadcastId) => ClosedIds(teamId).Contains(broadcastId, StringComparer.Ordinal);

    /// <summary>Remember that the user closed this card in this team only.</summary>
    public void Close(string teamId, string broadcastId)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(broadcastId)) return;
        var ids = ClosedIds(teamId);
        if (ids.Contains(broadcastId, StringComparer.Ordinal)) return;
        ids.Add(broadcastId);
        if (ids.Count > ChatBroadcasts.MaxClosedIds) ids.RemoveRange(0, ids.Count - ChatBroadcasts.MaxClosedIds);
        _store.Set(ClosedTeamPrefix + teamId, JsonSerializer.Serialize(ids));
    }

    public void Cache(string teamId, ChatBroadcast b)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return;
        _store.Set(CachePrefix + teamId, JsonSerializer.Serialize(b));
    }

    public ChatBroadcast? Cached(string teamId)
    {
        if (string.IsNullOrWhiteSpace(teamId)) return null;
        var raw = _store.Get(CachePrefix + teamId);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try { return JsonSerializer.Deserialize<ChatBroadcast>(raw); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// What to pin for this team: the newest active card in the loaded messages (and remember it), else the
    /// remembered card if it is still active. "Closed" means closed in this team.
    /// </summary>
    public ChatBroadcast? Resolve(string teamId, IEnumerable<ChatMessage> messages, DateTimeOffset now)
    {
        bool ClosedHere(string id) => IsClosed(teamId, id);
        var fresh = ChatBroadcasts.Pick(messages, now, ClosedHere);
        if (fresh is not null)
        {
            Cache(teamId, fresh);
            return fresh;
        }
        var cached = Cached(teamId);
        return cached is not null && ChatBroadcasts.IsActive(cached, now, ClosedHere) ? cached : null;
    }
}
