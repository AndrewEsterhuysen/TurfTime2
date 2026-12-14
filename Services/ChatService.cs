using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Plugin.Firebase.Firestore;
using TurfTime2.Helpers;

namespace TurfTime2.Services;

/// <summary>
/// Team chat. Writes/reads use authenticated Firestore REST as primary
/// (Plugin.Firebase SetDataAsync often "succeeds" with empty documents on device —
/// same class of bug as roster). Snapshot listener is a change signal; empty SDK
/// Data falls back to REST.
/// </summary>
public sealed class ChatService : IChatService
{
    private const string FirebaseProjectId = "turf-timer";
    private static readonly HttpClient RestHttp = new();

    private readonly IFirebaseAuthService _auth;
    private readonly IFirebaseFirestore _db;
    private readonly IFirebaseStorageService _storage;

    public ChatService(IFirebaseAuthService auth, IFirebaseFirestore db, IFirebaseStorageService storage)
    {
        _auth = auth;
        _db = db;
        _storage = storage;
    }

    private static async Task<HttpResponseMessage> SendTrackedAsync(HttpRequestMessage req)
    {
        var method = req.Method.Method;
        var url = req.RequestUri?.ToString();
        var resp = await RestHttp.SendAsync(req).ConfigureAwait(false);
        var len = resp.Content?.Headers?.ContentLength;
        FirestoreUsageMeter.RecordRest(
            method,
            url,
            len is long l and >= 0 and <= int.MaxValue ? (int)l : null);
        return resp;
    }

    public async Task<IDisposable?> SubscribeAsync(
        string teamId,
        Action<IReadOnlyList<ChatMessage>> onMessages,
        Action<Exception>? onError = null)
    {
        if (string.IsNullOrWhiteSpace(teamId) || teamId.StartsWith("local_", StringComparison.Ordinal))
            return null;
        // Paywall: a paused team works locally; don't open a chat listener the rules would refuse.
        if (TeamOnlineAccessCache.IsPaused(teamId))
            return null;

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
        {
            onError?.Invoke(new InvalidOperationException("Not signed in to Firebase"));
            return null;
        }

        // Initial REST load so the UI is correct even if the SDK listener Data is empty.
        try
        {
            var initial = await LoadMessagesViaRestAsync(teamId, uid).ConfigureAwait(false);
            onMessages(initial);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatService] Initial REST load: {ex.Message}");
        }

        try
        {
            // Latest 100 in timestamp order. LimitedTo(100) on an ascending
            // query was the oldest 100, so new messages vanished after 100.
            var query = _db.GetCollection($"teams/{teamId}/messages")
                .OrderBy("timestamp", descending: false)
                .LimitedToLast(100);

            FirestoreUsageMeter.SetFlag("watchingChat", true);
            var registration = query.AddSnapshotListener<Dictionary<string, object>>(
                snapshot =>
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            FirestoreUsageMeter.RecordListener("Chat");
                            var list = ParseSdkSnapshot(snapshot, uid);
                            // Empty docs or empty-field docs → REST is source of truth.
                            // Image-only messages have empty text and must not trigger this fallback.
                            var docCount = snapshot?.Documents?.Count() ?? 0;
                            var needsRest = list.Count == 0
                                || (docCount > 0 && list.All(m => string.IsNullOrWhiteSpace(m.Text) && !m.HasImage));

                            if (needsRest)
                            {
                                System.Diagnostics.Debug.WriteLine(
                                    $"[ChatService] Listener empty/partial Data — REST refresh team={teamId}");
                                FirestoreUsageMeter.Increment("ChatWatchRestFallback");
                                list = await LoadMessagesViaRestAsync(teamId, uid).ConfigureAwait(false);
                            }

                            onMessages(list);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[ChatService] Subscribe callback: {ex.GetType().Name}: {ex.Message}");
                            onError?.Invoke(ex);
                        }
                    });
                },
                ex =>
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[ChatService] Subscribe error: {ex.Message}");
                    FirestoreUsageMeter.RecordListenerError("Chat");
                    onError?.Invoke(ex);
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            FirestoreUsageMeter.Increment("ChatWatchRestFallback");
                            var list = await LoadMessagesViaRestAsync(teamId, uid).ConfigureAwait(false);
                            onMessages(list);
                        }
                        catch { /* ignore */ }
                    });
                });
            return new ChatWatchHandle(registration);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatService] Subscribe: {ex.Message}");
            onError?.Invoke(ex);
            return null;
        }
    }

    private sealed class ChatWatchHandle : IDisposable
    {
        private IDisposable? _inner;
        public ChatWatchHandle(IDisposable? inner) => _inner = inner;
        public void Dispose()
        {
            try { _inner?.Dispose(); } catch { /* ignore */ }
            _inner = null;
            FirestoreUsageMeter.SetFlag("watchingChat", false);
        }
    }

    public async Task SendAsync(string teamId, string text, string senderDisplayName, ChatSendOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(text))
            return;

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            throw new InvalidOperationException("Not signed in");

        var body = text.Length > 500 ? text[..500] : text;
        var sender = string.IsNullOrWhiteSpace(senderDisplayName)
            ? "Someone"
            : senderDisplayName.Trim();
        if (sender.Length > 40) sender = sender[..40];

        var now = DateTimeOffset.UtcNow;

        // PRIMARY: REST. SDK SetDataAsync often reports success while writing zero fields
        // (verified on Android: "SDK send OK" then empty docs → UI shows "Teammate").
        try
        {
            await SendViaRestAsync(teamId, uid, body, sender, now, options).ConfigureAwait(false);
            System.Diagnostics.Debug.WriteLine(
                $"[ChatService] ✅ REST send OK team={teamId} uid={uid[..Math.Min(8, uid.Length)]}…");
            return;
        }
        catch (Exception restEx)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ChatService] REST send failed, trying SDK: {restEx.GetType().Name}: {restEx.Message}");
        }

        try
        {
            var collection = _db.GetCollection($"teams/{teamId}/messages");
            var doc = collection.CreateDocument();
            var payload = new Dictionary<object, object>
            {
                ["text"] = body,
                ["userId"] = uid,
                ["senderName"] = sender,
                ["timestamp"] = now
            };
            if (options is not null)
            {
                if (!string.IsNullOrWhiteSpace(options.ReplyToMessageId))
                    payload["replyToMessageId"] = options.ReplyToMessageId!;
                if (!string.IsNullOrWhiteSpace(options.ReplyToText))
                    payload["replyToText"] = Truncate(options.ReplyToText!, 120);
                if (!string.IsNullOrWhiteSpace(options.ReplyToSenderName))
                    payload["replyToSenderName"] = Truncate(options.ReplyToSenderName!, 40);
            }
            await doc.SetDataAsync(payload).ConfigureAwait(false);
            System.Diagnostics.Debug.WriteLine(
                $"[ChatService] ✅ SDK send OK team={teamId} (fallback)");
        }
        catch (Exception sdkEx)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ChatService] ❌ SDK send failed: {sdkEx.GetType().Name}: {sdkEx.Message}");
            throw new InvalidOperationException(
                $"Could not send chat message: {sdkEx.Message}", sdkEx);
        }
    }

    public async Task SendImageAsync(
        string teamId,
        string messageId,
        ChatImagePayload image,
        string? caption,
        string senderDisplayName,
        ChatSendOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(messageId) || image is null)
            return;

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            throw new InvalidOperationException("Not signed in");
        if (!ChatImageSizer.IsOwnedMessageId(uid, messageId))
            throw new InvalidOperationException("Chat photo message id must start with the sender uid.");

        var body = string.IsNullOrWhiteSpace(caption) ? "" : (caption.Length > 500 ? caption[..500] : caption);
        var sender = string.IsNullOrWhiteSpace(senderDisplayName)
            ? "Someone"
            : senderDisplayName.Trim();
        if (sender.Length > 40) sender = sender[..40];

        var imagePath = ChatImageSizer.FullObjectPath(teamId, messageId);
        var thumbPath = ChatImageSizer.ThumbObjectPath(teamId, messageId);

        await _storage.UploadAsync(thumbPath, image.ThumbJpeg, "image/jpeg").ConfigureAwait(false);
        await _storage.UploadAsync(imagePath, image.FullJpeg, "image/jpeg").ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        await SendViaRestAsync(
            teamId, uid, body, sender, now, options,
            documentId: messageId,
            imagePath: imagePath,
            thumbPath: thumbPath,
            imageWidth: image.Width,
            imageHeight: image.Height).ConfigureAwait(false);

        System.Diagnostics.Debug.WriteLine(
            $"[ChatService] ✅ image send OK team={teamId} msg={messageId}");
    }

    public async Task ToggleReactionAsync(string teamId, string messageId, string emoji)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(messageId)
            || string.IsNullOrWhiteSpace(emoji))
            return;

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            throw new InvalidOperationException("Not signed in");

        var reactions = await LoadReactionsViaRestAsync(teamId, messageId).ConfigureAwait(false);
        var hadThis = reactions.TryGetValue(emoji, out var existing)
            && existing.Any(u => string.Equals(u, uid, StringComparison.Ordinal));

        // One reaction per user: remove uid from every emoji bucket.
        foreach (var key in reactions.Keys.ToList())
        {
            reactions[key] = reactions[key]
                .Where(u => !string.Equals(u, uid, StringComparison.Ordinal))
                .ToList();
            if (reactions[key].Count == 0)
                reactions.Remove(key);
        }

        // Toggle: if they did not already have this emoji, add it; else leave removed.
        if (!hadThis)
        {
            if (!reactions.TryGetValue(emoji, out var list))
            {
                list = [];
                reactions[emoji] = list;
            }
            list.Add(uid);
        }

        await PatchMessageViaRestAsync(teamId, messageId, new Dictionary<string, object>
        {
            ["reactions"] = ReactionsToRestField(reactions)
        }).ConfigureAwait(false);

        System.Diagnostics.Debug.WriteLine(
            $"[ChatService] ✅ Reaction toggle emoji={emoji} hadThis={hadThis} msg={messageId}");
    }

    public async Task DeleteForEveryoneAsync(string teamId, string messageId)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(messageId))
            return;

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            throw new InvalidOperationException("Not signed in");

        var ts = DateTimeOffset.UtcNow.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        await PatchMessageViaRestAsync(teamId, messageId, new Dictionary<string, object>
        {
            ["isDeleted"] = new Dictionary<string, object> { ["booleanValue"] = true },
            ["deletedAt"] = new Dictionary<string, object> { ["timestampValue"] = ts }
        }).ConfigureAwait(false);

        System.Diagnostics.Debug.WriteLine($"[ChatService] ✅ Soft-deleted msg={messageId}");
    }

    public async Task SetPinnedAsync(string teamId, string messageId, bool pinned)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(messageId))
            return;

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
            throw new InvalidOperationException("Not signed in");

        var fields = new Dictionary<string, object>
        {
            ["isPinned"] = new Dictionary<string, object> { ["booleanValue"] = pinned }
        };

        if (pinned)
        {
            var ts = DateTimeOffset.UtcNow.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
            fields["pinnedAt"] = new Dictionary<string, object> { ["timestampValue"] = ts };
            fields["pinnedBy"] = new Dictionary<string, object> { ["stringValue"] = uid };
        }
        else
        {
            // Clear pin metadata with empty values (rules allow only these three fields).
            fields["pinnedAt"] = new Dictionary<string, object> { ["timestampValue"] = "1970-01-01T00:00:00.000Z" };
            fields["pinnedBy"] = new Dictionary<string, object> { ["stringValue"] = "" };
        }

        await PatchMessageViaRestAsync(teamId, messageId, fields).ConfigureAwait(false);
        System.Diagnostics.Debug.WriteLine($"[ChatService] ✅ Pin={pinned} msg={messageId}");
    }

    private async Task SendViaRestAsync(
        string teamId,
        string uid,
        string text,
        string senderName,
        DateTimeOffset timestamp,
        ChatSendOptions? options,
        string? documentId = null,
        string? imagePath = null,
        string? thumbPath = null,
        int imageWidth = 0,
        int imageHeight = 0)
    {
        var idToken = await GetIdTokenAsync().ConfigureAwait(false);
        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/messages";
        if (!string.IsNullOrWhiteSpace(documentId))
            url += $"?documentId={Uri.EscapeDataString(documentId)}";

        var fields = ChatMessageParser.BuildCreateFields(
            text, uid, senderName, timestamp,
            options?.ReplyToMessageId,
            options?.ReplyToText,
            options?.ReplyToSenderName,
            imagePath, thumbPath, imageWidth, imageHeight);

        var json = JsonSerializer.Serialize(new { fields });
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var respBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"REST chat {(int)resp.StatusCode}: {respBody[..Math.Min(240, respBody.Length)]}");
        }

        if (!respBody.Contains("\"text\"", StringComparison.Ordinal))
        {
            using var doc = JsonDocument.Parse(respBody);
            if (!doc.RootElement.TryGetProperty("fields", out var f)
                || !f.TryGetProperty("text", out var t)
                || !t.TryGetProperty("stringValue", out _))
            {
                throw new InvalidOperationException("REST chat response missing text field");
            }
        }
    }

    private async Task PatchMessageViaRestAsync(
        string teamId,
        string messageId,
        Dictionary<string, object> fields)
    {
        var idToken = await GetIdTokenAsync().ConfigureAwait(false);
        var fieldPaths = string.Join("&",
            fields.Keys.Select(k => $"updateMask.fieldPaths={Uri.EscapeDataString(k)}"));
        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/messages/{Uri.EscapeDataString(messageId)}?{fieldPaths}";

        var json = JsonSerializer.Serialize(new { fields });
        using var req = new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"REST message patch {(int)resp.StatusCode}: {body[..Math.Min(240, body.Length)]}");
        }
    }

    private async Task<Dictionary<string, List<string>>> LoadReactionsViaRestAsync(
        string teamId, string messageId)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        try
        {
            var idToken = await GetIdTokenAsync().ConfigureAwait(false);
            var url =
                $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/messages/{Uri.EscapeDataString(messageId)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);
            using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return result;
            var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("fields", out var fields)) return result;
            return ReadRestReactions(fields);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatService] LoadReactions: {ex.Message}");
            return result;
        }
    }

    private async Task<List<ChatMessage>> LoadMessagesViaRestAsync(string teamId, string uid)
    {
        var idToken = await GetIdTokenAsync().ConfigureAwait(false);
        // Newest 100 first; Parse sorts ascending so the UI stays chronological.
        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/messages?pageSize=100&orderBy=timestamp%20desc";

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            return [];
        if (!resp.IsSuccessStatusCode)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ChatService] REST list {(int)resp.StatusCode}: {body[..Math.Min(160, body.Length)]}");
            return [];
        }

        var list = new List<ChatMessage>();
        using var json = JsonDocument.Parse(body);
        if (!json.RootElement.TryGetProperty("documents", out var documents))
            return list;

        foreach (var doc in documents.EnumerateArray())
        {
            if (!doc.TryGetProperty("fields", out var fields)) continue;
            var isDeleted = ChatMessageParser.ReadRestBool(fields, "isDeleted");
            var text = ChatMessageParser.ReadRestString(fields, "text");
            var imagePath = ChatMessageParser.NullIfEmpty(ChatMessageParser.ReadRestString(fields, "imagePath"));
            var thumbPath = ChatMessageParser.NullIfEmpty(ChatMessageParser.ReadRestString(fields, "thumbPath"));
            // Keep soft-deleted messages so UI can show a placeholder.
            if (!ChatMessageParser.ShouldKeep(isDeleted, text, ChatMessageParser.HasImageFields(imagePath, thumbPath)))
                continue;

            var userId = ChatMessageParser.ReadRestString(fields, "userId");
            var name = doc.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var id = name.Contains('/') ? name[(name.LastIndexOf('/') + 1)..] : name;

            list.Add(ChatMessageParser.FromRestFields(id, fields, uid, isDeleted, text, userId));
        }

        list.Sort((a, b) => Nullable.Compare(a.Timestamp, b.Timestamp));
        System.Diagnostics.Debug.WriteLine(
            $"[ChatService] REST list team={teamId} count={list.Count}");
        return list;
    }

    private static List<ChatMessage> ParseSdkSnapshot(object? snapshot, string uid)
    {
        var list = new List<ChatMessage>();
        if (snapshot is null) return list;

        try
        {
            dynamic snap = snapshot;
            var documents = snap.Documents as System.Collections.IEnumerable;
            if (documents is null) return list;

            foreach (var raw in documents)
            {
                if (raw is null) continue;
                dynamic doc = raw;
                IDictionary<string, object>? data = null;
                try { data = doc.Data as IDictionary<string, object>; }
                catch { /* ignore */ }
                if (data is null || data.Count == 0) continue;

                var isDeleted = ReadBool(data, "isDeleted");
                var text = ReadString(data, "text");
                var imagePath = ChatMessageParser.NullIfEmpty(ReadString(data, "imagePath"));
                var thumbPath = ChatMessageParser.NullIfEmpty(ReadString(data, "thumbPath"));
                if (!ChatMessageParser.ShouldKeep(isDeleted, text, ChatMessageParser.HasImageFields(imagePath, thumbPath)))
                    continue;

                var userId = ReadString(data, "userId");
                string id = "";
                try { id = doc.Reference?.Id as string ?? ""; }
                catch { /* ignore */ }

                list.Add(new ChatMessage
                {
                    Id = id,
                    Text = text,
                    UserId = userId,
                    SenderName = ReadString(data, "senderName"),
                    Timestamp = ReadTimestamp(data, "timestamp"),
                    IsMine = string.Equals(userId, uid, StringComparison.Ordinal),
                    Reactions = ReadSdkReactions(data),
                    ReplyToMessageId = NullIfEmpty(ReadString(data, "replyToMessageId")),
                    ReplyToText = NullIfEmpty(ReadString(data, "replyToText")),
                    ReplyToSenderName = NullIfEmpty(ReadString(data, "replyToSenderName")),
                    IsDeleted = isDeleted,
                    DeletedAt = ReadTimestamp(data, "deletedAt"),
                    IsPinned = ReadBool(data, "isPinned"),
                    PinnedAt = ReadTimestamp(data, "pinnedAt"),
                    PinnedBy = NullIfEmpty(ReadString(data, "pinnedBy")),
                    ImagePath = imagePath,
                    ThumbPath = thumbPath,
                    ImageWidth = ReadInt(data, "imageWidth"),
                    ImageHeight = ReadInt(data, "imageHeight"),
                    Kind = ReadString(data, "kind"),
                    ClubName = NullIfEmpty(ReadString(data, "clubName")),
                    BroadcastId = NullIfEmpty(ReadString(data, "broadcastId")),
                    SenderType = NullIfEmpty(ReadString(data, "senderType")),
                    Title = NullIfEmpty(ReadString(data, "title")),
                    Body = NullIfEmpty(ReadString(data, "body")),
                    Link = NullIfEmpty(ReadString(data, "link")),
                    LinkLabel = NullIfEmpty(ReadString(data, "linkLabel")),
                    ExpiresAt = ReadTimestamp(data, "expiresAt"),
                    Sponsored = ReadBool(data, "sponsored")
                });
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatService] ParseSdkSnapshot: {ex.Message}");
        }

        list.Sort((a, b) => Nullable.Compare(a.Timestamp, b.Timestamp));
        return list;
    }

    private static object ReactionsToRestField(Dictionary<string, List<string>> reactions)
    {
        var mapFields = new Dictionary<string, object>();
        foreach (var kv in reactions)
        {
            if (kv.Value is null || kv.Value.Count == 0) continue;
            var values = kv.Value.Select(u => (object)new Dictionary<string, object>
            {
                ["stringValue"] = u
            }).ToList();
            mapFields[kv.Key] = new Dictionary<string, object>
            {
                ["arrayValue"] = new Dictionary<string, object> { ["values"] = values }
            };
        }
        return new Dictionary<string, object> { ["mapValue"] = new Dictionary<string, object> { ["fields"] = mapFields } };
    }

    private static Dictionary<string, List<string>> ReadRestReactions(JsonElement fields)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (!fields.TryGetProperty("reactions", out var reactionsField)) return result;
        if (!reactionsField.TryGetProperty("mapValue", out var mapValue)) return result;
        if (!mapValue.TryGetProperty("fields", out var mapFields)) return result;

        foreach (var prop in mapFields.EnumerateObject())
        {
            var list = new List<string>();
            if (prop.Value.TryGetProperty("arrayValue", out var av)
                && av.TryGetProperty("values", out var values))
            {
                foreach (var item in values.EnumerateArray())
                {
                    if (item.TryGetProperty("stringValue", out var sv))
                    {
                        var s = sv.GetString();
                        if (!string.IsNullOrEmpty(s)) list.Add(s);
                    }
                }
            }
            if (list.Count > 0)
                result[prop.Name] = list;
        }
        return result;
    }

    private static Dictionary<string, List<string>> ReadSdkReactions(IDictionary<string, object> data)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (!data.TryGetValue("reactions", out var raw) || raw is null) return result;

        try
        {
            if (raw is IDictionary<string, object> map)
            {
                foreach (var kv in map)
                {
                    var list = new List<string>();
                    if (kv.Value is System.Collections.IEnumerable seq and not string)
                    {
                        foreach (var item in seq)
                        {
                            var s = item?.ToString();
                            if (!string.IsNullOrEmpty(s)) list.Add(s);
                        }
                    }
                    if (list.Count > 0)
                        result[kv.Key] = list;
                }
            }
        }
        catch { /* ignore */ }

        return result;
    }

    private static bool ReadRestBool(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var f)) return false;
        if (f.TryGetProperty("booleanValue", out var bv))
            return bv.GetBoolean();
        return false;
    }

    private static int ReadInt(IDictionary<string, object>? d, string key)
    {
        if (d is null || !d.TryGetValue(key, out var v) || v is null)
            return 0;
        return v switch
        {
            int i => i,
            long l => l > int.MaxValue ? int.MaxValue : (int)l,
            short s => s,
            string str when int.TryParse(str, out var p) => p,
            _ => int.TryParse(v.ToString(), out var n) ? n : 0
        };
    }

    private static bool ReadBool(IDictionary<string, object>? d, string key)
    {
        if (d is null || !d.TryGetValue(key, out var v) || v is null) return false;
        return v switch
        {
            bool b => b,
            string s when bool.TryParse(s, out var p) => p,
            _ => false
        };
    }

    private static string? NullIfEmpty(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s;

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max];

    public async Task UpdateDisplayNameAsync(string teamId, string displayName)
    {
        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null || string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(displayName))
            return;

        var name = displayName.Trim();
        if (name.Length > 40) name = name[..40];

        try
        {
            await PatchMemberViaRestAsync(teamId, uid, new Dictionary<string, object>
            {
                ["displayName"] = new Dictionary<string, object> { ["stringValue"] = name }
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ChatService] UpdateDisplayName REST failed, SDK: {ex.Message}");
            try
            {
                var doc = _db.GetDocument($"teams/{teamId}/members/{uid}");
                await doc.SetDataAsync(
                    new Dictionary<object, object> { ["displayName"] = name },
                    SetOptions.Merge()).ConfigureAwait(false);
            }
            catch (Exception sdkEx)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[ChatService] UpdateDisplayName SDK failed: {sdkEx.Message}");
            }
        }
    }

    public async Task<bool> RegisterFcmTokenAsync(string teamId, string fcmToken)
    {
        if (string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(fcmToken)
            || teamId.StartsWith("local_", StringComparison.Ordinal))
            return false;

        var uid = await _auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (uid is null)
        {
            System.Diagnostics.Debug.WriteLine("[ChatService] RegisterFcmToken: not signed in");
            return false;
        }

        // Avoid FieldValue.ArrayUnion — native HashMap conversion fails on Android:
        // "Couldn't put object of type Plugin.Firebase.Firestore.FieldValue into HashMap"
        try
        {
            var tokens = await LoadFcmTokensViaRestAsync(teamId, uid).ConfigureAwait(false);
            if (!tokens.Contains(fcmToken, StringComparer.Ordinal))
                tokens.Add(fcmToken);

            // Cap stored tokens (old reinstalls can accumulate junk).
            if (tokens.Count > 10)
                tokens = tokens.Skip(tokens.Count - 10).ToList();

            var arrayValues = tokens.Select(t => (object)new Dictionary<string, object>
            {
                ["stringValue"] = t
            }).ToList();

            await PatchMemberViaRestAsync(teamId, uid, new Dictionary<string, object>
            {
                ["fcmTokens"] = new Dictionary<string, object>
                {
                    ["arrayValue"] = new Dictionary<string, object>
                    {
                        ["values"] = arrayValues
                    }
                },
                ["tokenUpdatedAt"] = new Dictionary<string, object>
                {
                    ["stringValue"] = DateTimeOffset.UtcNow.ToString("o")
                }
            }).ConfigureAwait(false);

            System.Diagnostics.Debug.WriteLine(
                $"[ChatService] ✅ FCM token registered via REST uid={uid[..Math.Min(8, uid.Length)]}… " +
                $"team={teamId} tokens={tokens.Count} latest={fcmToken[..Math.Min(16, fcmToken.Length)]}…");
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"[ChatService] RegisterFcmToken FAILED team={teamId}: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private async Task<List<string>> LoadFcmTokensViaRestAsync(string teamId, string uid)
    {
        var list = new List<string>();
        try
        {
            var idToken = await GetIdTokenAsync().ConfigureAwait(false);
            var url =
                $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/members/{Uri.EscapeDataString(uid)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);
            using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return list;
            var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            using var json = JsonDocument.Parse(body);
            if (!json.RootElement.TryGetProperty("fields", out var fields)) return list;
            if (!fields.TryGetProperty("fcmTokens", out var ft)) return list;
            if (!ft.TryGetProperty("arrayValue", out var av)) return list;
            if (!av.TryGetProperty("values", out var values)) return list;
            foreach (var item in values.EnumerateArray())
            {
                if (item.TryGetProperty("stringValue", out var sv))
                {
                    var s = sv.GetString();
                    if (!string.IsNullOrEmpty(s)) list.Add(s);
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatService] LoadFcmTokens: {ex.Message}");
        }
        return list;
    }

    public async Task<IReadOnlyDictionary<string, string>> LoadMemberDisplayNamesAsync(string teamId)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(teamId)) return map;

        if (await _auth.EnsureSignedInAsync().ConfigureAwait(false) is null)
            return map;

        try
        {
            var snap = await _db.GetCollection($"teams/{teamId}/members")
                .GetDocumentsAsync<Dictionary<string, object>>()
                .ConfigureAwait(false);

            if (snap?.Documents == null) return map;

            foreach (var doc in snap.Documents)
            {
                var id = doc.Reference?.Id;
                if (string.IsNullOrEmpty(id) || doc.Data is null) continue;
                var name = ReadString(doc.Data, "displayName");
                if (!string.IsNullOrWhiteSpace(name))
                    map[id] = name.Trim();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ChatService] LoadMemberDisplayNames: {ex.Message}");
        }

        return map;
    }

    private async Task PatchMemberViaRestAsync(
        string teamId,
        string uid,
        Dictionary<string, object> fields)
    {
        var idToken = await GetIdTokenAsync().ConfigureAwait(false);
        var fieldPaths = string.Join("&",
            fields.Keys.Select(k => $"updateMask.fieldPaths={Uri.EscapeDataString(k)}"));
        var url =
            $"https://firestore.googleapis.com/v1/projects/{FirebaseProjectId}/databases/(default)/documents/teams/{Uri.EscapeDataString(teamId)}/members/{Uri.EscapeDataString(uid)}?{fieldPaths}";

        var json = JsonSerializer.Serialize(new { fields });
        using var req = new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", idToken);

        using var resp = await SendTrackedAsync(req).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"REST member patch {(int)resp.StatusCode}: {body[..Math.Min(200, body.Length)]}");
        }
    }

    private async Task<string> GetIdTokenAsync()
    {
        var idToken = await _auth.GetIdTokenAsync(forceRefresh: false).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            idToken = await _auth.GetIdTokenAsync(forceRefresh: true).ConfigureAwait(false);
        if (string.IsNullOrEmpty(idToken))
            throw new InvalidOperationException("No Firebase id token");
        return idToken;
    }

    private static string ReadString(IDictionary<string, object>? d, string key)
    {
        if (d is null) return "";
        if (d.TryGetValue(key, out var v) && v != null)
            return v.ToString() ?? "";
        return "";
    }

    private static DateTimeOffset? ReadTimestamp(IDictionary<string, object>? d, string key)
    {
        if (d is null || !d.TryGetValue(key, out var v) || v is null)
            return null;

        switch (v)
        {
            case DateTimeOffset dto:
                return dto.ToUniversalTime();
            case DateTime dt:
                return new DateTimeOffset(
                    dt.Kind == DateTimeKind.Unspecified
                        ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
                        : dt.ToUniversalTime());
            case string s when DateTimeOffset.TryParse(s,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var p):
                return p.ToUniversalTime();
        }

        try
        {
            var t = v.GetType();
            foreach (var name in new[] { "ToDateTimeOffset", "ToDateTime", "ToDate" })
            {
                var m = t.GetMethod(name, Type.EmptyTypes);
                if (m is null) continue;
                var result = m.Invoke(v, null);
                switch (result)
                {
                    case DateTimeOffset dto:
                        return dto.ToUniversalTime();
                    case DateTime dt:
                        return new DateTimeOffset(
                            dt.Kind == DateTimeKind.Unspecified
                                ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
                                : dt.ToUniversalTime());
                }
            }

            var secProp = t.GetProperty("Seconds") ?? t.GetProperty("seconds");
            if (secProp?.GetValue(v) is long secL)
                return DateTimeOffset.FromUnixTimeSeconds(secL);
            if (secProp?.GetValue(v) is int secI)
                return DateTimeOffset.FromUnixTimeSeconds(secI);
        }
        catch { /* ignore */ }

        return null;
    }

    private static string ReadRestString(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var f)) return "";
        if (f.TryGetProperty("stringValue", out var sv))
            return sv.GetString() ?? "";
        return "";
    }

    private static DateTimeOffset? ReadRestTimestamp(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var f)) return null;
        if (f.TryGetProperty("timestampValue", out var tv)
            && DateTimeOffset.TryParse(tv.GetString(),
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind,
                out var dto))
            return dto.ToUniversalTime();
        return null;
    }
}
