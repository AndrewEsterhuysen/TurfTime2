using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Maui.Controls;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Plugin.Firebase.Firestore;
using TurfTime2.Helpers;
using TurfTime2.Services;

namespace TurfTime2.WinUI;

/// <summary>
/// Windows only. While the app is running (even minimised) this polls the newest chat message of each online team
/// (1 read per team per tick) and raises a native toast for new messages from other people. Clicking the toast brings
/// the app to the front and opens that team's chat. A per-team "last seen" marker is stored in Preferences so a restart
/// never toasts old messages. It never touches the chat page's own query/listener.
/// </summary>
internal static class WindowsChatNotifier
{
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(20);
    private const string SeenPrefix = "winchat_seen_";
    private const string ToastGroup = "chat";

    private static bool _started;
    private static volatile bool _focused = true;
    private static Microsoft.Maui.Controls.Window? _window;
    private static string? _pendingLaunchTeam;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
    private const string Aumid = "AndrewEsterhuysen.TurfTimer.Windows";
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

    public static void Start(Microsoft.Maui.Controls.Window window)
    {
        if (_started) return;
        _started = true;
        _window = window;
        window.Activated += (_, _) => _focused = true;
        window.Deactivated += (_, _) => _focused = false;

        try
        {
            // Unpackaged app: toasts are dropped unless the AUMID has a display name (and icon) in HKCU.
            SetCurrentProcessExplicitAppUserModelID(Aumid);
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + Aumid))
            {
                key.SetValue("DisplayName", "TurfTimer");
                var icon = Path.Combine(AppContext.BaseDirectory, "appiconLargeTile.scale-200.png");
                if (File.Exists(icon)) key.SetValue("IconUri", icon);
            }
            AppNotificationManager.Default.NotificationInvoked += OnInvoked;
            AppNotificationManager.Default.Register();
            Log("registered, setting=" + AppNotificationManager.Default.Setting);
        }
        catch (Exception ex)
        {
            Log("register failed: " + ex.Message);
            return; // no toasts, the rest of the app is unaffected
        }

        // App was started by clicking a toast while it was closed.
        try
        {
            var act = AppInstance.GetCurrent().GetActivatedEventArgs();
            if (act.Kind == ExtendedActivationKind.AppNotification && act.Data is AppNotificationActivatedEventArgs a
                && a.Arguments.TryGetValue("teamId", out var t) && !string.IsNullOrWhiteSpace(t))
            {
                _pendingLaunchTeam = t;
                Log("launched from toast team=" + t);
                _ = Task.Run(async () => { await Task.Delay(1500); Activate(t); });
            }
        }
        catch (Exception ex) { Log("activation args: " + ex.Message); }

        ChatBadgeHelper.Changed += OnBadgeChanged;
        _ = Task.Run(PollLoopAsync);
    }

    private static void OnBadgeChanged()
    {
        // The user is reading a team's chat: take its toast out of the Action Center.
        var team = ChatBadgeHelper.IsChatVisible ? ChatBadgeHelper.VisibleChatTeamId : null;
        if (string.IsNullOrEmpty(team)) return;
        try { _ = AppNotificationManager.Default.RemoveByTagAndGroupAsync(team, ToastGroup); } catch { /* ignore */ }
    }

    private static async Task PollLoopAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        using var timer = new PeriodicTimer(PollEvery);
        do
        {
            try { await PollOnceAsync(); }
            catch (Exception ex) { Log("poll: " + ex.Message); }
        }
        while (await timer.WaitForNextTickAsync());
    }

    private static List<string> OnlineTeamIds()
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<string>>(Preferences.Get("team_id_list", "[]")) ?? [];
            return list
                .Where(id => !string.IsNullOrWhiteSpace(id) && !id.StartsWith("local_", StringComparison.Ordinal))
                .Where(id => !string.Equals(Preferences.Get($"{id}_role", string.Empty), "clubadmin", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
        catch { return []; }
    }

    private static async Task PollOnceAsync()
    {
        var services = IPlatformApplication.Current?.Services;
        var db = services?.GetService<IFirebaseFirestore>();
        var auth = services?.GetService<IFirebaseAuthService>();
        if (db is null || auth is null) return;
        var teams = OnlineTeamIds();
        if (teams.Count == 0) return;
        var uid = await auth.EnsureSignedInAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(uid)) return;

        foreach (var teamId in teams)
        {
            try { await CheckTeamAsync(db, uid, teamId); }
            catch (Exception ex) { Log($"team {teamId}: {ex.Message}"); } // e.g. not a team member (rules): skip quietly
        }
    }

    private static async Task CheckTeamAsync(IFirebaseFirestore db, string uid, string teamId)
    {
        // Newest message only: one read per team per tick.
        var snap = await db.GetCollection($"teams/{teamId}/messages")
            .OrderBy("timestamp", descending: true)
            .LimitedTo(1)
            .GetDocumentsAsync<Dictionary<string, object>>().ConfigureAwait(false);
        var doc = snap?.Documents?.FirstOrDefault();
        var data = doc?.Data;
        if (doc is null || data is null || data.Count == 0) return;

        var ts = ReadTs(data, "timestamp");
        if (ts is null) return;
        var id = doc.Reference?.Id ?? string.Empty;
        var current = $"{ts.Value.UtcTicks}|{id}";

        var seen = Preferences.Get(SeenPrefix + teamId, string.Empty);
        if (seen == current) return;
        Preferences.Set(SeenPrefix + teamId, current);
        if (string.IsNullOrEmpty(seen)) return; // first sight of this team: baseline only, never toast history

        var seenTicks = long.TryParse(seen.Split('|')[0], out var st) ? st : 0;
        if (ts.Value.UtcTicks < seenTicks) return; // an older message won the race: not new

        var sender = Str(data, "userId");
        var deleted = data.TryGetValue("isDeleted", out var d) && d is bool b && b;
        if (deleted || string.Equals(sender, uid, StringComparison.Ordinal)) return;

        var chatOpenForTeam = ChatBadgeHelper.IsChatVisible
            && string.Equals(ChatBadgeHelper.VisibleChatTeamId, teamId, StringComparison.Ordinal);
        if (chatOpenForTeam && _focused) return; // user is looking at it (the 4 s chat poll shows it)

        // Unread count on the Chat tab (no-op when that team's chat is open).
        ChatBadgeHelper.IncrementFromPush(teamId);

        var team = Preferences.Get($"{teamId}_name", string.Empty);
        if (string.IsNullOrWhiteSpace(team)) team = Preferences.Get($"{teamId}_team_name", string.Empty);
        if (string.IsNullOrWhiteSpace(team)) team = "Team chat";
        var name = Str(data, "senderName");
        if (string.IsNullOrWhiteSpace(name)) name = "Someone";
        var text = Str(data, "text").Replace('\n', ' ').Trim();
        if (text.Length > 120) text = text[..117] + "…";
        Show(teamId, team, $"{name}: {text}");
    }

    private static void Show(string teamId, string team, string body)
    {
        try
        {
            var n = new AppNotificationBuilder()
                .AddArgument("action", "openChat")
                .AddArgument("teamId", teamId)
                .AddText(team)
                .AddText(body)
                .SetAudioEvent(AppNotificationSoundEvent.Default)
                .BuildNotification();
            n.Tag = teamId;
            n.Group = ToastGroup;
            AppNotificationManager.Default.Show(n);
            Log($"toast shown team={teamId} id={n.Id} setting={AppNotificationManager.Default.Setting}");
            _ = Task.Run(async () =>
            {
                try { var all = await AppNotificationManager.Default.GetAllAsync(); Log($"action center holds {all.Count} toast(s)"); }
                catch (Exception ex) { Log("GetAll: " + ex.Message); }
            });
        }
        catch (Exception ex) { Log("show failed: " + ex.Message); }
    }

    private static void OnInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args)
    {
        try
        {
            args.Arguments.TryGetValue("teamId", out var teamId);
            Log($"toast clicked team={teamId}");
            Activate(teamId);
        }
        catch (Exception ex) { Log("click: " + ex.Message); }
    }

    private static void Activate(string? teamId)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                if (_window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window w)
                {
                    var h = WinRT.Interop.WindowNative.GetWindowHandle(w);
                    if (IsIconic(h)) ShowWindow(h, 9 /* SW_RESTORE */);
                    keybd_event(0x12, 0, 0, UIntPtr.Zero);      // Alt tap lets SetForegroundWindow through
                    keybd_event(0x12, 0, 2, UIntPtr.Zero);
                    SetForegroundWindow(h);
                    w.Activate();
                }
            }
            catch (Exception ex) { Log("bring to front: " + ex.Message); }

            if (string.IsNullOrWhiteSpace(teamId)) return;
            if (ChatBadgeHelper.IsChatVisible
                && string.Equals(ChatBadgeHelper.VisibleChatTeamId, teamId, StringComparison.Ordinal))
                return; // already showing that chat
            ChatNavigation.OpenChat(teamId);
        });
    }

    private static string Str(IDictionary<string, object> d, string key)
        => d.TryGetValue(key, out var v) && v is not null ? v.ToString() ?? "" : "";

    private static DateTimeOffset? ReadTs(IDictionary<string, object> d, string key)
    {
        if (!d.TryGetValue(key, out var v) || v is null) return null;
        return v switch
        {
            DateTimeOffset o => o.ToUniversalTime(),
            DateTime t => new DateTimeOffset(t.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(t, DateTimeKind.Utc) : t.ToUniversalTime()),
            string s when DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var p) => p.ToUniversalTime(),
            _ => null
        };
    }

    private static void Log(string msg)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TurfTimer");
            Directory.CreateDirectory(dir);
            var f = Path.Combine(dir, "windows-notify.log");
            if (File.Exists(f) && new FileInfo(f).Length > 200_000) File.Delete(f);
            File.AppendAllText(f, $"{DateTime.Now:O} {msg}\n");
        }
        catch { /* ignore */ }
    }
}
