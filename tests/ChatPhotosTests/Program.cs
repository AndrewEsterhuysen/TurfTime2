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

// Storage URLs: path slashes must be %2F. Uploads/metadata use ?name=;
// downloads use the official /o/{encodedPath}?alt=media form.
var objectPath = "teams/zz-test-under-10-green-zz-test-lambton-l-zcitv2/chat/uid_guid/thumb.jpg";
var encoded = FirebaseStorageUrls.EncodeObjectPath(objectPath);
Check(encoded.Contains("%2F", StringComparison.Ordinal), "object path encodes slashes as %2F");
Check(!encoded.Contains('/'), "encoded object path has no raw slash");
var download = FirebaseStorageUrls.BuildDownloadUrl(objectPath);
Check(download.Contains($"/o/{encoded}?alt=media", StringComparison.Ordinal),
    "download URL is /o/{encoded}?alt=media");
Check(!download.Contains("/o?name=", StringComparison.Ordinal), "download URL does not use the upload name query");
Check(!download.Contains("/o/teams/", StringComparison.Ordinal), "download URL does not put raw slashes in the path");
var requestUri = FirebaseStorageUrls.CreateRequestUri(download);
Check(requestUri.OriginalString.Contains("%2F", StringComparison.Ordinal)
      && requestUri.AbsoluteUri.Contains("%2F", StringComparison.Ordinal),
    "request URI keeps encoded slashes");
Check(FirebaseStorageUrls.IsJpeg([0xFF, 0xD8, 0xFF, 0xE0]), "JPEG magic is recognized");
Check(!FirebaseStorageUrls.IsJpeg("{}"u8.ToArray()), "JSON is not treated as JPEG");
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

// Sender preview must land in the download cache, keyed by thumbPath, using the
// uploaded thumb JPEG. A missing or non-JPEG LocalPreviewPath must not be treated
// as a displayed image (that skipped the receiver download path on TestFlight 84).
var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46 };
var cache = new MemoryThumbCache();
var thumbPath = "teams/t/chat/uid_mid/thumb.jpg";
var sender = new ChatMessage
{
    Id = "uid_mid",
    ThumbPath = thumbPath,
    ImagePath = "teams/t/chat/uid_mid/full.jpg",
    LocalPreviewBytes = jpeg
};
var cached = ChatPhotoUi.EnsureThumbCache(cache, sender);
Check(cached is not null && FirebaseStorageUrls.IsJpegFile(cached), "sender thumb JPEG is written to a cache file");
Check(cache.GetExistingPath(thumbPath) == cached, "cache file is keyed by thumbPath");
Check(sender.LocalPreviewPath == cached, "LocalPreviewPath points at the thumbPath cache file");
Check(!ChatPhotoUi.ShouldDownloadThumb(cached), "valid cache file does not need a download");

var stale = Path.Combine(cache.Root, "gone.jpg");
var incoming = new ChatMessage
{
    Id = "uid_mid",
    ThumbPath = thumbPath,
    ImagePath = sender.ImagePath
};
ChatPhotoUi.PreserveLocalPreview([sender], [incoming]);
incoming.LocalPreviewPath = stale;
var afterMerge = ChatPhotoUi.EnsureThumbCache(cache, incoming);
Check(afterMerge is not null && FirebaseStorageUrls.IsJpegFile(afterMerge),
    "after the server snapshot, thumb bytes are rewritten into the thumbPath cache");
Check(ChatPhotoUi.ShouldDownloadThumb(stale), "a missing preview path must fall back to download");

var notJpeg = Path.Combine(cache.Root, "nope.jpg");
File.WriteAllText(notJpeg, "this is not a jpeg");
var bad = new ChatMessage { Id = "other", ThumbPath = "teams/t/chat/other/thumb.jpg", LocalPreviewPath = notJpeg };
Check(ChatPhotoUi.EnsureThumbCache(cache, bad) is null, "a non-JPEG preview file is rejected");
Check(ChatPhotoUi.ShouldDownloadThumb(notJpeg), "a non-JPEG preview must fall back to download");
Check(FirebaseStorageUrls.IsJpegFile(null) is false, "IsJpegFile rejects a missing path");

// Chat action menu: only a still 500 ms hold opens it. A scroll (>10 pt)
// or an early lift must not.
Check(ChatBubbleGestures.HoldDurationMs == 500, "long-press hold is 500 ms");
Check(ChatBubbleGestures.MovementCancelPt == 10, "long-press movement slop is 10 pt");
Check(ChatBubbleGestures.Evaluate(499, fingerStillDown: true, movedPastThreshold: false) == ChatBubbleGestures.Outcome.InProgress,
    "499 ms still hold is not yet a long press");
Check(ChatBubbleGestures.Evaluate(500, fingerStillDown: true, movedPastThreshold: false) == ChatBubbleGestures.Outcome.Menu,
    "500 ms still hold opens the menu");
Check(ChatBubbleGestures.Evaluate(800, fingerStillDown: true, movedPastThreshold: false) == ChatBubbleGestures.Outcome.Menu,
    "a longer still hold still opens the menu");
Check(ChatBubbleGestures.Evaluate(200, fingerStillDown: false, movedPastThreshold: false) == ChatBubbleGestures.Outcome.Cancelled,
    "lifting early does not open the menu");
Check(ChatBubbleGestures.Evaluate(800, fingerStillDown: false, movedPastThreshold: false) == ChatBubbleGestures.Outcome.Cancelled,
    "a lift is never what opens the menu");
Check(ChatBubbleGestures.Evaluate(600, fingerStillDown: true, movedPastThreshold: true) == ChatBubbleGestures.Outcome.Cancelled,
    "movement past the slop cancels even after 500 ms");
Check(!ChatBubbleGestures.MovementCancels(0, 0, 6, 8), "10 pt exactly is still inside the slop");
Check(ChatBubbleGestures.MovementCancels(0, 0, 8, 8), "a diagonal of ~11.3 pt cancels");
Check(!ChatBubbleGestures.MovementCancels(0, 0, 10, 0), "10 pt horizontal is still inside the slop");
Check(ChatBubbleGestures.MovementCancels(0, 0, 10.1, 0), "more than 10 pt cancels");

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


// The chat photo Grid must not start hidden. The Border already controls
// visibility; IsVisible=false on the Grid left a reserved empty square and
// no picture on TestFlight 81-83, even when the JPEG was cached on disk.
var chatSrc = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "Pages", "ChatPage.xaml.cs"));
if (!File.Exists(chatSrc))
    chatSrc = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "Pages", "ChatPage.xaml.cs"));
Check(File.Exists(chatSrc), "ChatPage.xaml.cs is next to the project");
if (File.Exists(chatSrc))
{
    var src = File.ReadAllText(chatSrc);
    var idx = src.IndexOf("var imageHost = new Grid", StringComparison.Ordinal);
    Check(idx >= 0, "ChatPage creates imageHost grid");
    if (idx >= 0)
    {
        var snippet = src.Substring(idx, Math.Min(280, src.Length - idx));
        Check(!snippet.Contains("IsVisible = false", StringComparison.Ordinal),
            "imageHost grid does not start hidden");
    }
    Check(!src.Contains("new PointerGestureRecognizer()", StringComparison.Ordinal),
        "chat bubbles do not open the menu on PointerGesture release");
    Check(src.Contains("ChatLongPressEffect.Attach", StringComparison.Ordinal),
        "chat bubbles attach the native long-press effect");
}

// --- Team group switching: stale loads/snapshots must be ignored ---
{
    var guard = new ChatSwitchGuard();
    var slot = new ChatSubscriptionSlot(guard);

    var a = guard.Begin();
    Check(guard.IsCurrent(a), "first session is current");
    var b = guard.Begin();
    Check(!guard.IsCurrent(a) && guard.IsCurrent(b), "starting B makes A stale");
    guard.Invalidate();
    Check(!guard.IsCurrent(b), "Invalidate makes the open session stale");

    var s1 = new CountingDisposable();
    var t1 = guard.Begin();
    Check(slot.Attach(t1, s1) && s1.Disposed == 0, "current subscription is kept");
    var s2 = new CountingDisposable();
    var t2 = guard.Begin();
    Check(slot.Attach(t2, s2) && s1.Disposed == 1 && s2.Disposed == 0,
        "newer subscription replaces and disposes the older one");

    // Rapid taps A -> B -> C: A and B finish subscribing after C started.
    var sa = new CountingDisposable();
    var sb = new CountingDisposable();
    var sc = new CountingDisposable();
    var ta = guard.Begin();
    guard.Invalidate();
    var tb = guard.Begin();
    guard.Invalidate();
    var tc = guard.Begin();
    Check(!slot.Attach(ta, sa) && sa.Disposed == 1, "late subscription from tap A is disposed, not kept");
    Check(!slot.Attach(tb, sb) && sb.Disposed == 1, "late subscription from tap B is disposed, not kept");
    Check(slot.Attach(tc, sc) && sc.Disposed == 0 && s2.Disposed == 1, "only tap C's subscription stays live");

    slot.Clear();
    Check(sc.Disposed == 1, "Clear disposes the live subscription");
    var late = new CountingDisposable();
    Check(!slot.Attach(guard.Begin() - 1, late) && late.Disposed == 1, "subscription arriving after page left is disposed");
    Check(slot.Attach(guard.Begin(), null), "null subscription for the current session is accepted");
}

if (File.Exists(chatSrc))
{
    var src = File.ReadAllText(chatSrc);
    Check(src.Contains("_chatSwitch.IsCurrent(token)", StringComparison.Ordinal),
        "ChatPage drops stale chat loads/snapshots after a team switch");
    Check(src.Contains("_subscription.Attach(token, subscription)", StringComparison.Ordinal),
        "ChatPage attaches the subscription through the stale-safe slot");
    Check(src.Contains("SafeApply(", StringComparison.Ordinal),
        "chat cell binding cannot throw out of cellForItemAtIndexPath");
}

// --- Chat long-press effect must be registered (TestFlight 87/88 crash) ---
{
    var mauiSrc = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(chatSrc)!, "..", "MauiProgram.cs"));
    Check(File.Exists(mauiSrc), "MauiProgram.cs is next to the project");
    if (File.Exists(mauiSrc))
    {
        var m = File.ReadAllText(mauiSrc);
        Check(m.Contains(".ConfigureEffects(", StringComparison.Ordinal),
            "MauiProgram registers effects (EffectsFactory service exists)");
        Check(m.Contains("effects.Add<Helpers.ChatLongPressEffect, TurfTime2.Platforms.iOS.ChatLongPressPlatformEffect>()", StringComparison.Ordinal),
            "iOS chat long-press effect is registered");
        Check(m.Contains("effects.Add<Helpers.ChatLongPressEffect, TurfTime2.ChatLongPressPlatformEffect>()", StringComparison.Ordinal),
            "Android chat long-press effect is registered");
        var effSrc = File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(mauiSrc)!, "Helpers", "ChatLongPressEffect.cs")));
        Check(!effSrc.Contains(": base(EffectId)", StringComparison.Ordinal),
            "ChatLongPressEffect uses the type-mapped constructor, not the legacy effect id");
        Check(m.Contains("MarshalManagedException", StringComparison.Ordinal) && m.Contains("SaveCrash(", StringComparison.Ordinal),
            "UIKit-marshalled managed exceptions are saved for the next launch");
    }
}

// --- Crash log file ---
{
    var dir = Path.Combine(Path.GetTempPath(), "crashlog-test-" + Guid.NewGuid().ToString("N"));
    Exception boom;
    try { throw new InvalidOperationException("No service for type 'EffectsFactory' has been registered."); }
    catch (Exception e) { boom = e; }
    var text = CrashLog.Format(boom, "MarshalManagedException", new DateTimeOffset(2026, 12, 2, 22, 17, 48, TimeSpan.FromHours(11)), "3.9.1 (89)");
    Check(text.Contains("Source: MarshalManagedException") && text.Contains("Version: 3.9.1 (89)") && text.Contains("2026-12-02 22:17:48 +11:00"),
        "crash text has source, version and local time");
    Check(CrashLog.Summary(text).StartsWith("System.InvalidOperationException: No service for type 'EffectsFactory'", StringComparison.Ordinal),
        "summary is the exception type and message: " + CrashLog.Summary(text));
    Check(CrashLog.ReadAndClear(dir) is null, "no crash file -> null");
    CrashLog.Write(dir, text);
    Check(CrashLog.ReadAndClear(dir) == text, "crash text round-trips through the file");
    Check(CrashLog.ReadAndClear(dir) is null, "crash text is shown only once");
    var big = CrashLog.Format(new Exception(new string('x', 20000)), "AppDomain", DateTimeOffset.Now);
    Check(big.Length <= CrashLog.MaxLength + 20, "crash text is capped");
    Check(CrashLog.Summary(CrashLog.Format(null, "AppDomain", DateTimeOffset.Now)) == "(no exception object)", "null exception summary");
    try { Directory.Delete(dir, true); } catch { }
}

// --- Club announcements (AI phase 2): kind + clubName parsed, label shown ---
{
    var annJson = """
    {"name":"projects/p/databases/(default)/documents/teams/t/messages/a1","fields":{
      "text":{"stringValue":"No games this weekend"},"userId":{"stringValue":"cadm"},"senderName":{"stringValue":"Cass"},
      "timestamp":{"timestampValue":"2026-12-07T01:00:00Z"},"kind":{"stringValue":"club_announcement"},"clubId":{"stringValue":"c1"},"clubName":{"stringValue":"Cape Crusaders"}}}
    """;
    var ann = ChatMessageParser.FromRestDocumentJson(annJson, "parent");
    Check(ann.IsClubAnnouncement, "club announcement kind is parsed");
    Check(ann.AnnouncementLabel == "Club announcement · Cape Crusaders", $"announcement label, got '{ann.AnnouncementLabel}'");
    Check(ann.SenderName == "Cass" && !ann.IsMine && ann.Text == "No games this weekend", "announcement keeps sender and text");
    var plainJson = """
    {"name":"projects/p/databases/(default)/documents/teams/t/messages/m1","fields":{
      "text":{"stringValue":"hi"},"userId":{"stringValue":"parent"},"senderName":{"stringValue":"P"},"timestamp":{"timestampValue":"2026-12-07T01:00:00Z"}}}
    """;
    var plain = ChatMessageParser.FromRestDocumentJson(plainJson, "parent");
    Check(!plain.IsClubAnnouncement && plain.AnnouncementLabel == "" && plain.Kind == "", "ordinary message has no announcement label");
    Check(ChatMessageParser.AnnouncementLabel(null) == "Club announcement", "label without a club name");
    Check(!ChatMessageParser.IsClubAnnouncement("chat") && ChatMessageParser.IsClubAnnouncement(" club_announcement "), "kind check");
    var created = ChatMessageParser.BuildCreateFields("hi", "u", "U", DateTimeOffset.UtcNow);
    Check(!created.ContainsKey("kind"), "app chat never writes kind (members can't post announcements)");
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

sealed class MemoryThumbCache : IChatImageCache
{
    public readonly string Root = Path.Combine(Path.GetTempPath(), "chatphoto-test-" + Guid.NewGuid().ToString("N"));

    private string Dest(string objectPath)
        => Path.Combine(Root, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(objectPath))).ToLowerInvariant() + ".jpg");

    public string Put(string objectPath, byte[] jpeg)
    {
        Directory.CreateDirectory(Root);
        var dest = Dest(objectPath);
        File.WriteAllBytes(dest, jpeg);
        return dest;
    }

    public string? GetExistingPath(string? objectPath)
    {
        if (string.IsNullOrWhiteSpace(objectPath))
            return null;
        var dest = Dest(objectPath);
        return FirebaseStorageUrls.IsJpegFile(dest) ? dest : null;
    }

    public Task<string?> GetLocalPathAsync(string? objectPath, CancellationToken cancellationToken = default)
        => Task.FromResult(GetExistingPath(objectPath));
}

sealed class CountingDisposable : IDisposable
{
    public int Disposed;
    public void Dispose() => Disposed++;
}
