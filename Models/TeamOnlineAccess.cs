using System.Globalization;

namespace TurfTime2.Models;

/// <summary>
/// Paywall phase 1 (Dec 2026): online access for one online team, from server-only fields on
/// teams/{teamId}/metadata/info (trialEndsAt, paidUntil, accessUntil). Local teams are always free
/// and never have these. accessUntil exists only while the server's paywall switch is on, so a team
/// is only ever "paused" when enforcement is on. Pure logic, no MAUI types (unit-tested).
/// </summary>
public sealed record TeamOnlineAccess(
    DateTimeOffset? TrialEndsAtUtc,
    DateTimeOffset? PaidUntilUtc,
    DateTimeOffset? AccessUntilUtc,
    bool Announced = false)
{
    /// <summary>Admins get a heads-up this many days before online access ends.</summary>
    public const int HeadsUpDays = 30;

    public const string PausedMessage =
        "Online features for this team are paused because its online access has ended. " +
        "The team still works on this phone in local mode, and everything comes back once a team admin renews online access.";

    public static readonly TeamOnlineAccess None = new(null, null, null);

    /// <summary>True when the server is enforcing the paywall for this team.</summary>
    public bool IsEnforced => AccessUntilUtc.HasValue;

    public bool IsPaused(DateTimeOffset nowUtc) => AccessUntilUtc is { } a && a <= nowUtc;

    /// <summary>Later of trial end and paid-until, or null when neither is known.</summary>
    public DateTimeOffset? EntitledUntilUtc =>
        TrialEndsAtUtc is null ? PaidUntilUtc
        : PaidUntilUtc is null ? TrialEndsAtUtc
        : (TrialEndsAtUtc > PaidUntilUtc ? TrialEndsAtUtc : PaidUntilUtc);

    /// <summary>Small note for team admins (null = show nothing).</summary>
    public string? AdminNote(DateTimeOffset nowUtc, TimeSpan? displayOffset = null)
    {
        if (IsPaused(nowUtc)) return PausedMessage;
        // Hidden until the server flags the paywall as announced (config/paywall.announced).
        if (!Announced) return null;
        if (PaidUntilUtc is { } paid && paid > nowUtc && (TrialEndsAtUtc is null || paid >= TrialEndsAtUtc))
            return $"Online access until {FormatDate(paid, displayOffset)}";
        if (TrialEndsAtUtc is { } trial && trial > nowUtc)
            return $"Free trial until {FormatDate(trial, displayOffset)}";
        return null;
    }

    /// <summary>Heads-up for admins when enforced access ends within <see cref="HeadsUpDays"/>.</summary>
    public string? AdminHeadsUp(DateTimeOffset nowUtc, TimeSpan? displayOffset = null)
    {
        if (!Announced || AccessUntilUtc is not { } end || end <= nowUtc) return null;
        var days = (int)Math.Ceiling((end - nowUtc).TotalDays);
        if (days > HeadsUpDays) return null;
        var when = days <= 1 ? "tomorrow" : $"in {days} days";
        return $"Online access ends {when} ({FormatDate(end, displayOffset)}). " +
               "After that the team keeps working on each phone in local mode until online access is renewed.";
    }

    /// <summary>Members see nothing unless the team is paused.</summary>
    public string? MemberNote(DateTimeOffset nowUtc) => IsPaused(nowUtc) ? PausedMessage : null;

    public static string FormatDate(DateTimeOffset value, TimeSpan? displayOffset = null)
    {
        var local = displayOffset is { } off ? value.ToOffset(off) : value.ToLocalTime();
        return local.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary>Round-trip text for Preferences ("" = not set).</summary>
    public static string ToStored(DateTimeOffset? value) =>
        value is { } v ? v.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) : "";

    public static DateTimeOffset? ParseStored(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var v)
            ? v
            : null;
}

/// <summary>A pending invite from a club to a standalone team (server-written, team metadata clubInvite).</summary>
public sealed record TeamClubInvite(string ClubId, string ClubName, DateTimeOffset? ExpiresAtUtc)
{
    public bool IsOpen(DateTimeOffset nowUtc) =>
        !string.IsNullOrWhiteSpace(ClubId) && ExpiresAtUtc is { } e && e > nowUtc;
}
