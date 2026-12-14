namespace TurfTime2.Helpers;

/// <summary>Preferences-backed broadcast state (device local; no network).</summary>
public sealed class PreferencesBroadcastStore : IBroadcastStore
{
    public string? Get(string key) => Preferences.Get(key, "") is { Length: > 0 } v ? v : null;
    public void Set(string key, string value) => Preferences.Set(key, value);
}
