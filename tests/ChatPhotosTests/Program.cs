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

// Storage URLs: path slashes must be %2F and live in the query string, not the path.
var objectPath = "teams/zz-test-under-10-green-zz-test-lambton-l-zcitv2/chat/uid_guid/thumb.jpg";
var encoded = FirebaseStorageUrls.EncodeObjectPath(objectPath);
Check(encoded.Contains("%2F", StringComparison.Ordinal), "object path encodes slashes as %2F");
Check(!encoded.Contains('/'), "encoded object path has no raw slash");
var download = FirebaseStorageUrls.BuildDownloadUrl(objectPath);
Check(download.Contains("/o?name=", StringComparison.Ordinal) && download.Contains("alt=media", StringComparison.Ordinal),
    "download URL uses name query + alt=media");
Check(!download.Contains("/o/teams/", StringComparison.Ordinal), "download URL does not put slashes in the path");
var upload = FirebaseStorageUrls.BuildUploadUrl(objectPath);
Check(upload.Contains("/o?name=", StringComparison.Ordinal) && upload.Contains(encoded, StringComparison.Ordinal),
    "upload URL uses name query with encoded path");
Check(FirebaseStorageUrls.IfGenerationMatchHeader == "x-goog-if-generation-match",
    "no-overwrite header is x-goog-if-generation-match");
var meta = FirebaseStorageUrls.BuildMetadataUrl(objectPath);
Check(meta.Contains("/o?name=", StringComparison.Ordinal) && !meta.Contains("alt=media", StringComparison.Ordinal),
    "metadata URL uses name query without alt=media");

// Listener merge must keep the sender's local preview after the server doc arrives.
var local = new ChatMessage
{
    Id = "K7PG_preview",
    ImagePath = "teams/t/chat/K7PG_preview/full.jpg",
    ThumbPath = "teams/t/chat/K7PG_preview/thumb.jpg",
    LocalPreviewPath = "/tmp/preview.jpg",
    LocalPreviewBytes = [0xFF, 0xD8],
    PendingThumbJpeg = [0x01],
    UploadState = ChatUploadState.None
};
var fromServer = new ChatMessage
{
    Id = "K7PG_preview",
    ImagePath = local.ImagePath,
    ThumbPath = local.ThumbPath,
    Text = ""
};
ChatPhotoUi.PreserveLocalPreview([local], [fromServer]);
Check(fromServer.LocalPreviewPath == "/tmp/preview.jpg", "merge keeps LocalPreviewPath");
Check(fromServer.LocalPreviewBytes is { Length: 2 }, "merge keeps LocalPreviewBytes");
Check(fromServer.PendingThumbJpeg is { Length: 1 }, "merge keeps pending thumb");
var other = new ChatMessage { Id = "someone-else" };
ChatPhotoUi.PreserveLocalPreview([local], [other]);
Check(other.LocalPreviewPath is null, "merge does not copy preview onto a different message");

var cameraMsg = ChatPhotoUi.CameraErrorMessage(new InvalidOperationException("NSPhotoLibraryAddUsageDescription is required."));
Check(cameraMsg.StartsWith("Could not take a photo.", StringComparison.Ordinal)
      && cameraMsg.Contains("NSPhotoLibraryAddUsageDescription", StringComparison.Ordinal),
    "camera popup includes the exception message");

// Bundled icon font must contain the camera (U+E412) and library (U+E413) glyphs.
var fontPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Resources", "Fonts", "MaterialSymbolsRounded.ttf"));
if (!File.Exists(fontPath))
    fontPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "Resources", "Fonts", "MaterialSymbolsRounded.ttf"));
if (!File.Exists(fontPath))
    fontPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "..", "..", "Resources", "Fonts", "MaterialSymbolsRounded.ttf"));
Check(File.Exists(fontPath), "MaterialSymbolsRounded.ttf is next to the project");
if (File.Exists(fontPath))
{
    var cmap = ReadTtfBmpCmap(fontPath);
    Check(cmap.Contains(0xE412), "icon font contains U+E412 photo_camera");
    Check(cmap.Contains(0xE413), "icon font contains U+E413 photo_library");

// Guard against a self-recursive wrapper like
// BuildUploadUrl(string objectPath) => BuildUploadUrl(objectPath);
// which overflowed the stack on TestFlight 82 as soon as a photo upload began.
var serviceSrc = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "Services", "FirebaseStorageService.cs"));
if (!File.Exists(serviceSrc))
    serviceSrc = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Services", "FirebaseStorageService.cs"));
Check(File.Exists(serviceSrc), "FirebaseStorageService.cs is next to the project");
if (File.Exists(serviceSrc))
{
    var src = File.ReadAllText(serviceSrc);
    Check(!src.Contains("string BuildUploadUrl(string objectPath) => BuildUploadUrl(objectPath)", StringComparison.Ordinal),
        "BuildUploadUrl does not recurse on itself");
    Check(!src.Contains("string BuildDownloadUrl(string objectPath) => BuildDownloadUrl(objectPath)", StringComparison.Ordinal),
        "BuildDownloadUrl does not recurse on itself");
    Check(src.Contains("FirebaseStorageUrls.BuildUploadUrl", StringComparison.Ordinal)
          && src.Contains("FirebaseStorageUrls.BuildDownloadUrl", StringComparison.Ordinal),
        "upload and download URLs go through FirebaseStorageUrls");
}
}


Console.WriteLine(fails == 0 ? "ALL PASS" : $"{fails} FAILED");
return fails;

static HashSet<int> ReadTtfBmpCmap(string path)
{
    using var fs = File.OpenRead(path);
    using var br = new BinaryReader(fs);
    uint ReadU32() { var b = br.ReadBytes(4); if (BitConverter.IsLittleEndian) Array.Reverse(b); return BitConverter.ToUInt32(b, 0); }
    ushort ReadU16() { var b = br.ReadBytes(2); if (BitConverter.IsLittleEndian) Array.Reverse(b); return BitConverter.ToUInt16(b, 0); }
    fs.Position = 4;
    var numTables = ReadU16();
    fs.Position = 12;
    uint cmapOffset = 0;
    for (var i = 0; i < numTables; i++)
    {
        var tag = System.Text.Encoding.ASCII.GetString(br.ReadBytes(4));
        br.ReadUInt32(); // checksum
        var off = ReadU32();
        br.ReadUInt32(); // length
        if (tag == "cmap") cmapOffset = off;
    }
    var cps = new HashSet<int>();
    if (cmapOffset == 0) return cps;
    fs.Position = cmapOffset;
    ReadU16();
    var numSub = ReadU16();
    uint fmt4 = 0;
    for (var i = 0; i < numSub; i++)
    {
        var plat = ReadU16();
        var enc = ReadU16();
        var off = ReadU32();
        if ((plat == 3 && enc == 1) || (plat == 0 && fmt4 == 0))
            fmt4 = cmapOffset + off;
    }
    if (fmt4 == 0) return cps;
    fs.Position = fmt4;
    var format = ReadU16();
    if (format != 4) return cps;
    ReadU16(); ReadU16();
    var segCountX2 = ReadU16();
    var segCount = segCountX2 / 2;
    ReadU16(); ReadU16(); ReadU16();
    var endCodes = new ushort[segCount];
    for (var i = 0; i < segCount; i++) endCodes[i] = ReadU16();
    ReadU16();
    var startCodes = new ushort[segCount];
    for (var i = 0; i < segCount; i++) startCodes[i] = ReadU16();
    var idDeltas = new ushort[segCount];
    for (var i = 0; i < segCount; i++) idDeltas[i] = ReadU16();
    var idRangeOffsets = new ushort[segCount];
    var rangeOffPos = fs.Position;
    for (var i = 0; i < segCount; i++) idRangeOffsets[i] = ReadU16();
    for (var i = 0; i < segCount; i++)
    {
        for (int cp = startCodes[i]; cp <= endCodes[i]; cp++)
            cps.Add(cp);
    }
    return cps;
}
