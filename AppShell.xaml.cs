using TurfTime2.Helpers;

namespace TurfTime2
{
    public partial class AppShell : Shell
    {
        private const string TEAM_MODE_KEY = "team_mode";
        private const string TEAM_ID_KEY = "team_id";
        private bool _forcingTabRoot;

        public static readonly string TeamDetailsRoute = "//SettingsPage/settings/teamdetails";

        public AppShell()
        {
            InitializeComponent();

            // Register routes for navigation from Settings page
            Routing.RegisterRoute("settings/teamdetails", typeof(TeamDetailsPage));
            Routing.RegisterRoute("settings/timers", typeof(TimersSettingsPage));
            Routing.RegisterRoute("settings/options", typeof(OptionsPage));
            Routing.RegisterRoute("settings/aiconnect", typeof(AiConnectPage));
            Routing.RegisterRoute("settings/clubadmin", typeof(ClubAdminPage));

            // Register routes for navigation from Details page
            Routing.RegisterRoute("details/location", typeof(SetupPage));
            Routing.RegisterRoute("details/kit", typeof(KitPage));
            Routing.RegisterRoute("details/duties", typeof(DutiesPage));
            Routing.RegisterRoute("details/nominations", typeof(NominationsPage));
            Routing.RegisterRoute("details/reports", typeof(ReportsPage));
            Routing.RegisterRoute("details/clubplayers", typeof(ClubPlayersPage));
            Routing.RegisterRoute("details/clubplayerstats", typeof(ClubPlayerStatsPage));
            Routing.RegisterRoute("game/changeplayer", typeof(ChangePlayerPage));
            Routing.RegisterRoute("details/comingsoon", typeof(ComingSoonPage));

            // Handle navigation to clear stacks when switching to Settings / Details tabs
            this.Navigated += OnShellNavigated;

            if (DesktopMode.IsWindows)
            {
                // Setup client: game play stays on the phone. Team chat is available (Chat tab shows for online team members).
                GameTab.IsVisible = false;
                SettingsTab.Title = "Setup";
                DetailsTab.Title = "Team details";
                try
                {
                    // Setup first: Setup | Team details | Chat | Help
                    if (SettingsTab.Parent is ShellSection sec && sec.Parent is ShellItem item && item.Items.IndexOf(sec) > 0)
                    {
                        item.Items.Remove(sec);
                        item.Items.Insert(0, sec);
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[AppShell] reorder: {ex.Message}"); }
            }

            ChatBadgeHelper.Changed += OnChatBadgeChanged;
            UpdateChatTabBadge();
        }

        protected override void OnAppearing()
        {
            base.OnAppearing();

            // Update menu state when shell appears
            UpdateMenuItemAvailability();
            UpdateChatTabBadge();

            System.Diagnostics.Debug.WriteLine("[AppShell] OnAppearing - Menu state updated");
        }

        private void OnChatBadgeChanged()
        {
            MainThread.BeginInvokeOnMainThread(UpdateChatTabBadge);
        }

        private void UpdateChatTabBadge()
        {
            try
            {
                if (ChatTab is not null)
                {
                    ChatTab.Title = ChatBadgeHelper.ChatTabTitle;
                    // WinUI's navigation bar reads the section/item title, which doesn't follow the content's title.
                    if (DesktopMode.IsWindows)
                    {
                        if (ChatTab.Parent is ShellSection section)
                        {
                            section.Title = ChatBadgeHelper.ChatTabTitle;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppShell] Chat badge: {ex.Message}");
            }
        }

        // Public method to refresh menu - called from TeamDetailsPage
        public void RefreshMenu()
        {
            UpdateMenuItemAvailability();
            // Team switch often goes through here — restart schedule watch for the new team.
            _ = App.EnsureMatchScheduleSyncAsync();
        }

        private static bool HasOnlineTeamMembership()
        {
            try
            {
                var json = Preferences.Get("team_id_list", "[]");
                var list = System.Text.Json.JsonSerializer.Deserialize<List<string>>(json) ?? [];
                if (list.Any(id => !string.IsNullOrWhiteSpace(id)
                                   && !id.StartsWith("local_", StringComparison.Ordinal)))
                    return true;
            }
            catch { /* ignore */ }

            var mode = Preferences.Get(TEAM_MODE_KEY, "local");
            var teamId = Preferences.Get(TEAM_ID_KEY, string.Empty);
            return string.Equals(mode, "shared", StringComparison.OrdinalIgnoreCase)
                   && !string.IsNullOrEmpty(teamId)
                   && !teamId.StartsWith("local_", StringComparison.Ordinal);
        }

        private void UpdateMenuItemAvailability()
        {
            var teamMode = Preferences.Get(TEAM_MODE_KEY, "local");
            var teamId = Preferences.Get(TEAM_ID_KEY, string.Empty);
            bool hasTeam = !string.IsNullOrEmpty(teamId);
            bool isLocal = teamMode == "local";

            System.Diagnostics.Debug.WriteLine($"[AppShell] ========================================");
            System.Diagnostics.Debug.WriteLine($"[AppShell] UpdateMenuItemAvailability called");
            System.Diagnostics.Debug.WriteLine($"[AppShell] Team Mode: '{teamMode}'");
            System.Diagnostics.Debug.WriteLine($"[AppShell] Team ID: '{teamId}'");
            System.Diagnostics.Debug.WriteLine($"[AppShell] Has Team: {hasTeam}");
            System.Diagnostics.Debug.WriteLine($"[AppShell] Is Local: {isLocal}");
            System.Diagnostics.Debug.WriteLine($"[AppShell] Items.Count: {Items.Count}");

            // Details is shown for any selected team. Local teams see only Reports
            // on that tab; shared teams keep the full Details options.
            // Chat is available whenever the user has any online team membership
            // (multi-team Chat strip), even if Game is currently on a local team.
            var hasOnlineMembership = HasOnlineTeamMembership();
            ChatTab.IsVisible = hasOnlineMembership;
            DetailsTab.IsVisible = hasTeam || !isLocal;

            GameTab.IsEnabled = hasTeam;
            if (DesktopMode.IsWindows) GameTab.IsVisible = false;

            if (Items.FirstOrDefault() is TabBar tabBar)
            {
                System.Diagnostics.Debug.WriteLine($"[AppShell] ✓ TabBar found with {tabBar.Items.Count} items");

                // List all tabs for debugging
                for (int i = 0; i < tabBar.Items.Count; i++)
                {
                    var item = tabBar.Items[i];
                    System.Diagnostics.Debug.WriteLine($"[AppShell]   Tab {i}: Route='{item.Route}', Title='{item.Title}', IsEnabled={item.IsEnabled}");
                }

                System.Diagnostics.Debug.WriteLine($"[AppShell] Game tab set to: {(hasTeam ? "ENABLED" : "DISABLED")}");
            }
            else
            {
                System.Diagnostics.Debug.WriteLine($"[AppShell] ❌ TabBar NOT FOUND in Items");
                System.Diagnostics.Debug.WriteLine($"[AppShell]    First item type: {Items.FirstOrDefault()?.GetType().Name ?? "NULL"}");
            }
            System.Diagnostics.Debug.WriteLine($"[AppShell] ========================================");
        }

        private async void OnShellNavigated(object sender, ShellNavigatedEventArgs e)
        {
            if (_forcingTabRoot)
            {
                return;
            }

            var currentRoute = e.Current.Location.ToString();
            bool switchedTabs =
                e.Source == ShellNavigationSource.ShellItemChanged ||
                e.Source == ShellNavigationSource.ShellSectionChanged ||
                e.Source == ShellNavigationSource.ShellContentChanged;

            // Always land on root when switching back to a hub tab that has subpages.
            if (switchedTabs)
            {
                bool settingsSelected = currentRoute.Contains("SettingsPage", StringComparison.OrdinalIgnoreCase);
                bool isSettingsSubpage = currentRoute.Contains("settings/", StringComparison.OrdinalIgnoreCase);
                if (settingsSelected && isSettingsSubpage)
                {
                    await ForceTabRootAsync("//SettingsPage");
                    return;
                }

                bool detailsSelected = currentRoute.Contains("DetailsPage", StringComparison.OrdinalIgnoreCase);
                bool isDetailsSubpage = currentRoute.Contains("details/", StringComparison.OrdinalIgnoreCase);
                if (detailsSelected && isDetailsSubpage)
                {
                    await ForceTabRootAsync("//DetailsPage");
                }
            }
        }

        private async Task ForceTabRootAsync(string absoluteRoute)
        {
            try
            {
                _forcingTabRoot = true;
                // Windows: let the tab switch finish first; GoToAsync during it throws "Pending Navigations still processing".
                if (DesktopMode.IsWindows) await Task.Delay(350);
                await Shell.Current.GoToAsync(absoluteRoute);
            }
            catch (InvalidOperationException ex) when (DesktopMode.IsWindows)
            {
                // Windows: a quick tab click while another navigation is still settling throws
                // "Pending Navigations still processing" from an async-void handler, which would crash the app.
                System.Diagnostics.Debug.WriteLine($"[AppShell] ForceTabRoot retry: {ex.Message}");
                try
                {
                    await Task.Delay(400);
                    await Shell.Current.GoToAsync(absoluteRoute);
                }
                catch (Exception ex2) { System.Diagnostics.Debug.WriteLine($"[AppShell] ForceTabRoot gave up: {ex2.Message}"); }
            }
            finally
            {
                _forcingTabRoot = false;
            }
        }
    }
}
