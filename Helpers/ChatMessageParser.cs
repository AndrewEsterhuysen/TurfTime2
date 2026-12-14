using System.Globalization;
using System.Text.Json;
using TurfTime2.Services;

namespace TurfTime2.Helpers;

/// <summary>
/// Chat message keep/skip rules and Firestore REST field mapping.
/// Kept free of Plugin.Firebase so unit tests can include this file.
/// </summary>
public static class ChatMessageParser
{
    /// <summary>
    /// Soft-deleted messages stay so the UI can show a placeholder.
    /// Image-only messages (empty caption) must not be skipped.
    /// </summary>
    /// <summary>Firestore <c>kind</c> of a club announcement (rules: club Owner / Club Admin create only).</summary>
    public const string ClubAnnouncementKind = "club_announcement";

    public static bool IsClubAnnouncement(string? kind)
        => string.Equals(kind?.Trim(), ClubAnnouncementKind, StringComparison.Ordinal);

    /// <summary>Label shown above a club announcement: "Club announcement · {club}".</summary>
    public static string AnnouncementLabel(string? clubName)
    {
        var club = (clubName ?? "").Trim();
        return club.Length == 0 ? "Club announcement" : $"Club announcement · {club}";
    }

    public static bool ShouldKeep(bool isDeleted, string? text, bool hasImage)
        => isDeleted || !string.IsNullOrWhiteSpace(text) || hasImage;

    public static bool HasImageFields(string? imagePath, string? thumbPath)
        => !string.IsNullOrWhiteSpace(imagePath) || !string.IsNullOrWhiteSpace(thumbPath);

    public static Dictionary<string, object> StringField(string value)
        => new() { ["stringValue"] = value ?? "" };

    public static Dictionary<string, object> IntField(int value)
        => new() { ["integerValue"] = value.ToString(CultureInfo.InvariantCulture) };

    public static Dictionary<string, object> TimestampField(DateTimeOffset timestamp)
    {
        var ts = timestamp.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        return new Dictionary<string, object> { ["timestampValue"] = ts };
    }

    public static void AddImageFields(Dictionary<string, object> fields, string imagePath, string thumbPath, int width, int height)
    {
        fields["imagePath"] = StringField(imagePath);
        fields["thumbPath"] = StringField(thumbPath);
        if (width > 0)
            fields["imageWidth"] = IntField(width);
        if (height > 0)
            fields["imageHeight"] = IntField(height);
    }

    public static ChatMessage FromRestFields(
        string id, JsonElement fields, string uid, bool isDeleted, string text, string userId)
    {
        var imagePath = NullIfEmpty(ReadRestString(fields, "imagePath"));
        var thumbPath = NullIfEmpty(ReadRestString(fields, "thumbPath"));
        return new ChatMessage
        {
            Id = id,
            Text = text,
            UserId = userId,
            SenderName = ReadRestString(fields, "senderName"),
            Timestamp = ReadRestTimestamp(fields, "timestamp"),
            IsMine = string.Equals(userId, uid, StringComparison.Ordinal),
            Reactions = ReadRestReactions(fields),
            ReplyToMessageId = NullIfEmpty(ReadRestString(fields, "replyToMessageId")),
            ReplyToText = NullIfEmpty(ReadRestString(fields, "replyToText")),
            ReplyToSenderName = NullIfEmpty(ReadRestString(fields, "replyToSenderName")),
            IsDeleted = isDeleted,
            DeletedAt = ReadRestTimestamp(fields, "deletedAt"),
            IsPinned = ReadRestBool(fields, "isPinned"),
            PinnedAt = ReadRestTimestamp(fields, "pinnedAt"),
            PinnedBy = NullIfEmpty(ReadRestString(fields, "pinnedBy")),
            ImagePath = imagePath,
            ThumbPath = thumbPath,
            ImageWidth = ReadRestInt(fields, "imageWidth"),
            ImageHeight = ReadRestInt(fields, "imageHeight"),
            Kind = ReadRestString(fields, "kind"),
            ClubName = NullIfEmpty(ReadRestString(fields, "clubName")),
            BroadcastId = NullIfEmpty(ReadRestString(fields, "broadcastId")),
            SenderType = NullIfEmpty(ReadRestString(fields, "senderType")),
            Title = NullIfEmpty(ReadRestString(fields, "title")),
            Body = NullIfEmpty(ReadRestString(fields, "body")),
            Link = NullIfEmpty(ReadRestString(fields, "link")),
            LinkLabel = NullIfEmpty(ReadRestString(fields, "linkLabel")),
            ExpiresAt = ReadRestTimestamp(fields, "expiresAt"),
            Sponsored = ReadRestBool(fields, "sponsored")
        };
    }

    /// <summary>Build a REST document JSON object (the "fields" map) for a create.</summary>
    public static Dictionary<string, object> BuildCreateFields(
        string text,
        string userId,
        string senderName,
        DateTimeOffset timestamp,
        string? replyToMessageId = null,
        string? replyToText = null,
        string? replyToSenderName = null,
        string? imagePath = null,
        string? thumbPath = null,
        int imageWidth = 0,
        int imageHeight = 0)
    {
        var fields = new Dictionary<string, object>
        {
            ["text"] = StringField(text ?? ""),
            ["userId"] = StringField(userId),
            ["senderName"] = StringField(senderName),
            ["timestamp"] = TimestampField(timestamp)
        };
        if (!string.IsNullOrWhiteSpace(replyToMessageId))
            fields["replyToMessageId"] = StringField(replyToMessageId);
        if (!string.IsNullOrWhiteSpace(replyToText))
            fields["replyToText"] = StringField(Truncate(replyToText, 120));
        if (!string.IsNullOrWhiteSpace(replyToSenderName))
            fields["replyToSenderName"] = StringField(Truncate(replyToSenderName, 40));
        if (HasImageFields(imagePath, thumbPath))
            AddImageFields(fields, imagePath ?? "", thumbPath ?? "", imageWidth, imageHeight);
        return fields;
    }

    public static ChatMessage FromRestDocumentJson(string json, string uid)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("fields", out var fields))
            throw new InvalidOperationException("REST document missing fields");
        var name = root.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
        var id = name.Contains('/') ? name[(name.LastIndexOf('/') + 1)..] : name;
        var isDeleted = ReadRestBool(fields, "isDeleted");
        var text = ReadRestString(fields, "text");
        var userId = ReadRestString(fields, "userId");
        return FromRestFields(id, fields, uid, isDeleted, text, userId);
    }

    public static string? NullIfEmpty(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s;

    public static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max];

    public static string ReadRestString(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var f)) return "";
        if (f.TryGetProperty("stringValue", out var sv))
            return sv.GetString() ?? "";
        return "";
    }

    public static int ReadRestInt(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var f)) return 0;
        if (f.TryGetProperty("integerValue", out var iv))
        {
            if (iv.ValueKind == JsonValueKind.Number && iv.TryGetInt32(out var n))
                return n;
            if (int.TryParse(iv.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p))
                return p;
        }
        if (f.TryGetProperty("doubleValue", out var dv) && dv.TryGetDouble(out var d))
            return (int)d;
        return 0;
    }

    public static bool ReadRestBool(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var f)) return false;
        return f.TryGetProperty("booleanValue", out var b) && b.GetBoolean();
    }

    public static DateTimeOffset? ReadRestTimestamp(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var f)) return null;
        if (f.TryGetProperty("timestampValue", out var tv)
            && DateTimeOffset.TryParse(tv.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var dto))
            return dto.ToUniversalTime();
        return null;
    }

    public static Dictionary<string, List<string>> ReadRestReactions(JsonElement fields)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (!fields.TryGetProperty("reactions", out var reactionsField)) return result;
        if (!reactionsField.TryGetProperty("mapValue", out var mapValue)) return result;
        if (!mapValue.TryGetProperty("fields", out var mapFields)) return result;
        foreach (var emoji in mapFields.EnumerateObject())
        {
            var uids = new List<string>();
            if (emoji.Value.TryGetProperty("arrayValue", out var arr)
                && arr.TryGetProperty("values", out var values))
            {
                foreach (var item in values.EnumerateArray())
                {
                    if (item.TryGetProperty("stringValue", out var sv))
                    {
                        var uid = sv.GetString();
                        if (!string.IsNullOrEmpty(uid))
                            uids.Add(uid);
                    }
                }
            }
            if (uids.Count > 0)
                result[emoji.Name] = uids;
        }
        return result;
    }
}
