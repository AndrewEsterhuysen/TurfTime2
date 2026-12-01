using System.Text.Json;
using TurfTime2.Helpers;
using TurfTime2.Services;

int fails = 0;
void Check(bool c, string m)
{
    Console.WriteLine((c ? "PASS " : "FAIL ") + m);
    if (!c) fails++;
}

// --- Sizer ---
var square = ChatImageSizer.Fit(2000, 2000, 1600);
Check(square.Width == 1600 && square.Height == 1600, $"square 2000 -> 1600,1600 got {square.Width},{square.Height}");

var landscape = ChatImageSizer.FitFull(4000, 2250);
Check(landscape.Width == 1600 && landscape.Height == 900, $"landscape 4000x2250 -> 1600x900 got {landscape.Width}x{landscape.Height}");

var portrait = ChatImageSizer.FitFull(1080, 1920);
Check(portrait.Width == 900 && portrait.Height == 1600, $"portrait 1080x1920 -> 900x1600 got {portrait.Width}x{portrait.Height}");

var small = ChatImageSizer.FitFull(800, 600);
Check(small.Width == 800 && small.Height == 600, "does not upscale a small image");

var thumb = ChatImageSizer.FitThumb(1600, 900);
Check(thumb.Width == 320 && thumb.Height == 180, $"thumb of 1600x900 -> 320x180 got {thumb.Width}x{thumb.Height}");

var alreadyThumb = ChatImageSizer.FitThumb(200, 100);
Check(alreadyThumb.Width == 200 && alreadyThumb.Height == 100, "thumb does not upscale");

Check(ChatImageSizer.FullObjectPath("teamA", "uid_abc") == "teams/teamA/chat/uid_abc/full.jpg", "full path");
Check(ChatImageSizer.ThumbObjectPath("teamA", "uid_abc") == "teams/teamA/chat/uid_abc/thumb.jpg", "thumb path");

var uid = "abcXYZ123";
var mid = ChatImageSizer.NewMessageId(uid);
Check(ChatImageSizer.IsOwnedMessageId(uid, mid), "new message id is owned by uid");
Check(!ChatImageSizer.IsOwnedMessageId(uid, "other_abc"), "foreign uid is not owner");
Check(!ChatImageSizer.IsOwnedMessageId(uid, uid), "uid alone is not a message id");
Check(!ChatImageSizer.IsOwnedMessageId("", mid), "empty uid is not owner");

bool threw = false;
try { ChatImageSizer.Fit(0, 10, 100); } catch (ArgumentOutOfRangeException) { threw = true; }
Check(threw, "Fit rejects non-positive dimensions");

// --- Keep / skip rule (ChatService empty-text-with-image) ---
Check(ChatMessageParser.ShouldKeep(false, "hello", false), "keep ordinary text");
Check(ChatMessageParser.ShouldKeep(false, "", true), "keep image-only (empty caption)");
Check(ChatMessageParser.ShouldKeep(false, "   ", true), "keep image with whitespace caption");
Check(!ChatMessageParser.ShouldKeep(false, "", false), "skip empty text without image");
Check(!ChatMessageParser.ShouldKeep(false, "   ", false), "skip whitespace without image");
Check(ChatMessageParser.ShouldKeep(true, "", false), "keep soft-deleted even if empty");
Check(ChatMessageParser.ShouldKeep(true, "", true), "keep soft-deleted image");
Check(ChatMessageParser.HasImageFields("teams/t/chat/u_x/full.jpg", "teams/t/chat/u_x/thumb.jpg"), "has image fields");
Check(!ChatMessageParser.HasImageFields(null, null), "no image fields");
Check(ChatMessageParser.HasImageFields("path", null), "imagePath alone counts");

// --- REST field mapping / model round trip ---
var fields = ChatMessageParser.BuildCreateFields(
    text: "",
    userId: uid,
    senderName: "Alex",
    timestamp: DateTimeOffset.Parse("2026-12-01T05:00:00.000Z"),
    imagePath: "teams/teamA/chat/abcXYZ123_deadbeef/full.jpg",
    thumbPath: "teams/teamA/chat/abcXYZ123_deadbeef/thumb.jpg",
    imageWidth: 1600,
    imageHeight: 900);

Check(fields.ContainsKey("imagePath") && fields.ContainsKey("thumbPath"), "create fields include image paths");
Check(fields.ContainsKey("imageWidth") && fields.ContainsKey("imageHeight"), "create fields include dimensions");
Check(((Dictionary<string, object>)fields["text"])["stringValue"] is string t && t == "", "empty caption serializes as empty string");
Check(((Dictionary<string, object>)fields["imageWidth"])["integerValue"] is string w && w == "1600", "width is integerValue string");

var restDoc = JsonSerializer.Serialize(new
{
    name = "projects/turf-timer/databases/(default)/documents/teams/teamA/messages/abcXYZ123_deadbeef",
    fields
});
var parsed = ChatMessageParser.FromRestDocumentJson(restDoc, uid);
Check(parsed.Id == "abcXYZ123_deadbeef", "parses document id");
Check(parsed.IsMine, "author is mine");
Check(parsed.HasImage, "parsed message has image");
Check(parsed.Text == "", "empty caption round-trips");
Check(parsed.ImagePath == "teams/teamA/chat/abcXYZ123_deadbeef/full.jpg", "imagePath round-trips");
Check(parsed.ThumbPath == "teams/teamA/chat/abcXYZ123_deadbeef/thumb.jpg", "thumbPath round-trips");
Check(parsed.ImageWidth == 1600 && parsed.ImageHeight == 900, "dimensions round-trip");
Check(parsed.PreviewText == "Photo", "image-only preview text is Photo");
Check(ChatMessageParser.ShouldKeep(parsed.IsDeleted, parsed.Text, parsed.HasImage), "keep parsed image-only message");

var captioned = ChatMessageParser.BuildCreateFields(
    "Nice goal", uid, "Alex", DateTimeOffset.UtcNow,
    imagePath: "teams/teamA/chat/abcXYZ123_x/full.jpg",
    thumbPath: "teams/teamA/chat/abcXYZ123_x/thumb.jpg",
    imageWidth: 800, imageHeight: 600);
var captionedJson = JsonSerializer.Serialize(new
{
    name = "projects/p/databases/(default)/documents/teams/teamA/messages/abcXYZ123_x",
    fields = captioned
});
var parsedCap = ChatMessageParser.FromRestDocumentJson(captionedJson, "someone-else");
Check(!parsedCap.IsMine, "other user is not mine");
Check(parsedCap.Text == "Nice goal" && parsedCap.PreviewText == "Nice goal", "caption used as preview");
Check(parsedCap.HasImage, "captioned photo still HasImage");

var textOnly = ChatMessageParser.BuildCreateFields("hello", uid, "Alex", DateTimeOffset.UtcNow);
Check(!textOnly.ContainsKey("imagePath"), "text-only create has no image fields");
var textJson = JsonSerializer.Serialize(new
{
    name = "projects/p/databases/(default)/documents/teams/teamA/messages/m1",
    fields = textOnly
});
var parsedText = ChatMessageParser.FromRestDocumentJson(textJson, uid);
Check(!parsedText.HasImage && parsedText.Text == "hello" && parsedText.PreviewText == "hello", "text-only parse");

var deleted = new ChatMessage { IsDeleted = true, Text = "x", ImagePath = "p" };
Check(deleted.PreviewText == "Deleted message", "deleted preview");

Console.WriteLine(fails == 0 ? "ALL PASS" : $"{fails} FAILED");
return fails;
