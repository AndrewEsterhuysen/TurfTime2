using System.Text.Json;
using TurfTime2.Helpers;
using TurfTime2.Services;

int fails = 0;
void Check(bool c, string m)
{
    Console.WriteLine((c ? "PASS " : "FAIL ") + m);
    if (!c) fails++;
}

var now = new DateTimeOffset(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
ChatMessage Card(string id, string title = "Hello", int sentMinutesAgo = 5, int? expiresInDays = 10, string? link = null, bool deleted = false, string kind = "broadcast")
    => new()
    {
        Id = "bc_" + id, Kind = kind, BroadcastId = id, Title = title, Body = "Body", Link = link, SenderType = "developer",
        Timestamp = now.AddMinutes(-sentMinutesAgo), ExpiresAt = expiresInDays is { } d ? now.AddDays(d) : null, IsDeleted = deleted,
        Text = "fallback text", SenderName = "TurfTimer", UserId = "turftimer"
    };

// --- REST mapping of a server-written broadcast message ---
var json = """
{"name":"projects/p/databases/(default)/documents/teams/t1/messages/bc_news1","fields":{
 "text":{"stringValue":"fallback"},"userId":{"stringValue":"turftimer"},"senderName":{"stringValue":"TurfTimer"},
 "timestamp":{"timestampValue":"2027-03-01T08:55:00.000Z"},"kind":{"stringValue":"broadcast"},
 "senderType":{"stringValue":"developer"},"broadcastId":{"stringValue":"news1"},"title":{"stringValue":"Free trial"},
 "body":{"stringValue":"Details"},"link":{"stringValue":"https://turftimer.example/n"},"linkLabel":{"stringValue":"Read"},
 "expiresAt":{"timestampValue":"2027-03-11T09:00:00Z"},"sponsored":{"booleanValue":false},"notify":{"booleanValue":true}}}
""";
var parsed = ChatMessageParser.FromRestDocumentJson(json, "someone");
Check(parsed.IsBroadcast && parsed.BroadcastId == "news1" && parsed.Title == "Free trial" && parsed.Body == "Details", "REST: broadcast fields parsed");
Check(parsed.Link == "https://turftimer.example/n" && parsed.LinkLabel == "Read" && parsed.ExpiresAt == now.AddDays(10), "REST: link, label and expiry parsed");
Check(!parsed.IsMine && parsed.Text == "fallback", "REST: not mine, keeps fallback text");
var plain = ChatMessageParser.FromRestDocumentJson("""{"name":"x/m1","fields":{"text":{"stringValue":"hi"},"userId":{"stringValue":"u"}}}""", "u");
Check(!plain.IsBroadcast && plain.BroadcastId is null && plain.ExpiresAt is null && ChatBroadcasts.FromMessage(plain) is null, "REST: a plain message is not a broadcast");

// --- FromMessage ---
var b = ChatBroadcasts.FromMessage(Card("a", link: "https://x.com/p"))!;
Check(b.Id == "a" && b.Title == "Hello" && b.Label == "TurfTimer" && b.HasLink && b.LinkText == "Open", "card: id, title, label TurfTimer, link, default link text");
Check(ChatBroadcasts.FromMessage(Card("a", deleted: true)) is null, "a hidden (deleted) broadcast is not shown");
Check(ChatBroadcasts.FromMessage(Card("a", title: " ")) is null, "no title: not a card");
Check(ChatBroadcasts.FromMessage(Card("a", kind: "club_announcement")) is null, "club announcement is not a broadcast card");
var noId = Card("a"); noId.BroadcastId = null;
Check(ChatBroadcasts.FromMessage(noId) is null, "no broadcast id: not a card");

// --- links: https only ---
Check(ChatBroadcasts.SafeLink("https://turftimer.example/a?b=1") == "https://turftimer.example/a?b=1", "https link allowed");
Check(ChatBroadcasts.SafeLink("http://x.com") is null, "http link refused");
Check(ChatBroadcasts.SafeLink("javascript:alert(1)") is null, "javascript: refused");
Check(ChatBroadcasts.SafeLink("tel:123") is null && ChatBroadcasts.SafeLink("mailto:a@b.c") is null, "tel/mailto refused");
Check(ChatBroadcasts.SafeLink("https://user:pw@x.com") is null, "credentials in link refused");
Check(ChatBroadcasts.SafeLink("  ") is null && ChatBroadcasts.SafeLink(null) is null && ChatBroadcasts.SafeLink("not a url") is null, "empty / junk link refused");
Check(!ChatBroadcasts.FromMessage(Card("a", link: "http://x.com"))!.HasLink, "a card with an unsafe link shows no link button");

// --- labels (ads later) ---
Check(ChatBroadcasts.LabelFor("developer", false, null) == "TurfTimer", "label: developer");
Check(ChatBroadcasts.LabelFor("advertiser", false, null) == "Sponsored" && ChatBroadcasts.LabelFor("developer", true, null) == "Sponsored", "label: sponsored");
Check(ChatBroadcasts.LabelFor("club", false, "Cape Crusaders") == "Club announcement · Cape Crusaders", "label: club");

// --- expiry and closing ---
Func<string, bool> none = _ => false;
Check(ChatBroadcasts.Pick(new[] { Card("a") }, now, none)?.Id == "a", "active card is picked");
Check(ChatBroadcasts.Pick(new[] { Card("a", expiresInDays: -1) }, now, none) is null, "expired card is not shown");
Check(ChatBroadcasts.Pick(new[] { Card("a", expiresInDays: null) }, now, none)?.Id == "a", "no expiry = still shown");
Check(ChatBroadcasts.Pick(new[] { Card("a") }, now, id => id == "a") is null, "closed card is not shown");
Check(ChatBroadcasts.Pick(new[] { Card("old", sentMinutesAgo: 600), Card("new", sentMinutesAgo: 1) }, now, none)?.Id == "new", "newest card wins");
Check(ChatBroadcasts.Pick(new[] { Card("old", sentMinutesAgo: 600), Card("new", sentMinutesAgo: 1) }, now, id => id == "new")?.Id == "old", "after closing the newest, the older active card shows");
Check(ChatBroadcasts.Pick(Array.Empty<ChatMessage>(), now, none) is null, "no messages: no card");

// --- device state (closing is per team) ---
var store = new MemStore();
var st = new BroadcastState(store);
Check(!st.IsClosed("t1", "a"), "state: not closed at first");
st.Close("t1", "a"); st.Close("t1", "a");
Check(st.IsClosed("t1", "a") && !st.IsClosed("t1", "b"), "state: close is remembered per broadcast");
Check(!st.IsClosed("t2", "a"), "state: closing in one team does not close it in another team");
Check(new BroadcastState(store).IsClosed("t1", "a") && !new BroadcastState(store).IsClosed("t2", "a"), "state: per-team close survives a new instance (app restart)");
st.Close("t2", "a");
Check(st.IsClosed("t2", "a") && st.IsClosed("t1", "a"), "state: the same card can then be closed in the other team");
st.Close("", "z"); st.Close("t3", "");
Check(!st.IsClosed("", "z") && !st.IsClosed("t3", ""), "state: empty team or id is ignored");
for (int i = 0; i < 150; i++) st.Close("t1", "id" + i);
Check(st.IsClosed("t1", "id149") && !st.IsClosed("t1", "a") && JsonSerializer.Deserialize<List<string>>(store.D["chat_broadcast_closed_team_t1"])!.Count == ChatBroadcasts.MaxClosedIds, "state: each team keeps only the newest " + ChatBroadcasts.MaxClosedIds + " closed ids");
Check(st.IsClosed("t2", "a"), "state: trimming one team's list leaves other teams alone");
store.D["chat_broadcast_closed_team_t9"] = "not json";
Check(!new BroadcastState(store).IsClosed("t9", "x"), "state: corrupt data is ignored");

// --- migration: build 95 stored dismissals per device; those no longer count ---
var old = new MemStore();
old.D["chat_broadcast_closed"] = JsonSerializer.Serialize(new List<string> { "a" });
var so = new BroadcastState(old);
Check(!so.IsClosed("t1", "a") && so.Resolve("t1", new[] { Card("a") }, now)?.Id == "a" && so.Resolve("t2", new[] { Card("a") }, now)?.Id == "a", "migration: a card closed on build 95 (device-wide) shows again in every team");

// --- Resolve: pinned card from loaded messages, remembered when it scrolls out of the 100 loaded ---
var s2 = new BroadcastState(new MemStore());
var shown = s2.Resolve("t1", new[] { Card("a", link: "https://x.com") }, now);
Check(shown?.Id == "a", "resolve: card from loaded messages");
var later = s2.Resolve("t1", Array.Empty<ChatMessage>(), now.AddHours(1));
Check(later?.Id == "a" && later.Link == "https://x.com", "resolve: remembered card still shows when it is no longer in the loaded messages");
Check(s2.Resolve("t2", Array.Empty<ChatMessage>(), now) is null, "resolve: another team has no card");
Check(s2.Resolve("t1", Array.Empty<ChatMessage>(), now.AddDays(11)) is null, "resolve: remembered card stops at its expiry");

// --- Andrew's case: the same broadcast reaches several teams; closing it in one keeps it in the others ---
var s3 = new BroadcastState(new MemStore());
var msgs = new[] { Card("news") };
Check(s3.Resolve("teamA", msgs, now)?.Id == "news" && s3.Resolve("teamB", msgs, now)?.Id == "news" && s3.Resolve("teamC", msgs, now)?.Id == "news", "per-team: card shows in all three teams");
s3.Close("teamA", "news");
Check(s3.Resolve("teamA", msgs, now) is null && s3.Resolve("teamA", Array.Empty<ChatMessage>(), now) is null, "per-team: closed in team A -> hidden in team A (loaded and remembered copy)");
Check(s3.Resolve("teamB", msgs, now)?.Id == "news" && s3.Resolve("teamC", msgs, now)?.Id == "news", "per-team: still shown in team B and team C");
Check(s3.Resolve("teamB", Array.Empty<ChatMessage>(), now)?.Id == "news", "per-team: remembered copy in team B still shown");
s3.Close("teamB", "news");
Check(s3.Resolve("teamB", msgs, now) is null && s3.Resolve("teamC", msgs, now)?.Id == "news", "per-team: closing in team B hides it there only");
s3.Close("teamC", "news");
Check(s3.Resolve("teamC", msgs, now) is null, "per-team: closing in the last team hides it there");
Check(new BroadcastState(new MemStore()) is not null && s3.Resolve("teamD", msgs, now)?.Id == "news", "per-team: a team that never closed it still shows it");

var s4 = new BroadcastState(new MemStore());
s4.Close("t1", "a");
Check(s4.Resolve("t1", new[] { Card("a") }, now) is null && s4.Resolve("t2", new[] { Card("a") }, now)?.Id == "a", "resolve: after close in t1 it is hidden in t1 but shown in t2");
Check(s4.Resolve("t1", new[] { Card("a"), Card("b", sentMinutesAgo: 1) }, now)?.Id == "b", "resolve: a newer card shows after an older one was closed");
s4.Close("t1", "b");
Check(s4.Resolve("t2", new[] { Card("a"), Card("b", sentMinutesAgo: 1) }, now)?.Id == "b", "resolve: closing b in t1 does not hide b in t2");

Console.WriteLine(fails == 0 ? "ALL PASS" : $"{fails} FAILED");
return fails == 0 ? 0 : 1;

class MemStore : IBroadcastStore
{
    public Dictionary<string, string> D = new();
    public string? Get(string key) => D.TryGetValue(key, out var v) ? v : null;
    public void Set(string key, string value) => D[key] = value;
}

