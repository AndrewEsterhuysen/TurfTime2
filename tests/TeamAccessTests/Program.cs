using TurfTime2.Models;

int fails = 0;
void Check(bool c, string m) { Console.WriteLine((c ? "PASS " : "FAIL ") + m); if (!c) fails++; }

var aest = TimeSpan.FromHours(11);
TeamOnlineAccess A(DateTimeOffset? t, DateTimeOffset? p, DateTimeOffset? a, bool announced = true) => new(t, p, a, announced);
var now = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
DateTimeOffset D(int days) => now.AddDays(days);

// No fields (local team / functions not deployed): nothing shown, never paused
var none = TeamOnlineAccess.None;
Check(none.AdminNote(now) is null && none.MemberNote(now) is null && none.AdminHeadsUp(now) is null && !none.IsPaused(now),
    "no entitlement fields: no notes, not paused");

// Trial, switch off
var trial = A(D(200), null, null);
Check(trial.AdminNote(now, aest) == "Free trial until 17 Sep 2027", "trial note shows trial end date");
Check(trial.MemberNote(now) is null, "members see nothing during trial");
Check(trial.AdminHeadsUp(now) is null, "no heads-up when enforcement is off");
Check(!trial.IsEnforced, "switch off: not enforced");

// Expired trial with switch off: no note, not paused
var expiredOff = A(D(-5), null, null);
Check(expiredOff.AdminNote(now) is null && !expiredOff.IsPaused(now) && expiredOff.MemberNote(now) is null,
    "expired trial with switch off: nothing shown, not paused");

// Paid
var paid = A(D(10), D(400), D(400));
Check(paid.AdminNote(now, aest) == "Online access until 4 Apr 2028", "paid note shows paid-until date");
Check(paid.EntitledUntilUtc == D(400), "entitled until = later of trial and paid");
Check(paid.AdminHeadsUp(now) is null, "no heads-up far from expiry");

// Paid in the past, trial still running: trial note
var oldPaid = A(D(50), D(-1), D(50));
Check(oldPaid.AdminNote(now, aest)!.StartsWith("Free trial until"), "old paidUntil ignored while trial runs");

// Heads-up near expiry (enforced)
var soon = A(D(20), null, D(20));
var hu = soon.AdminHeadsUp(now, aest);
Check(hu is not null && hu.Contains("in 20 days") && hu.Contains("21 Mar 2027"), "heads-up within 30 days: " + hu);
Check(A(D(1), null, D(1)).AdminHeadsUp(now)!.Contains("tomorrow"), "heads-up says tomorrow at 1 day");
Check(A(D(31), null, D(31)).AdminHeadsUp(now) is null, "no heads-up at 31 days");

// Paused
var paused = A(D(-1), null, D(-1));
Check(paused.IsPaused(now), "accessUntil passed: paused");
Check(paused.MemberNote(now) == TeamOnlineAccess.PausedMessage, "members see the paused message");
Check(paused.AdminNote(now) == TeamOnlineAccess.PausedMessage, "admins see the paused message");
Check(paused.AdminHeadsUp(now) is null, "no heads-up once paused");
Check(A(D(-1), null, now).IsPaused(now), "paused exactly at accessUntil (rules use accessUntil > now)");

// Stored round-trip
var stored = TeamOnlineAccess.ToStored(new DateTimeOffset(2027, 1, 15, 10, 30, 0, aest));
Check(TeamOnlineAccess.ParseStored(stored) == new DateTimeOffset(2027, 1, 14, 23, 30, 0, TimeSpan.Zero), "stored date round-trips in UTC");
Check(TeamOnlineAccess.ToStored(null) == "" && TeamOnlineAccess.ParseStored("") is null && TeamOnlineAccess.ParseStored("junk") is null,
    "empty / junk stored values read as not set");
Check(TeamOnlineAccess.ParseStored("2027-01-15T00:00:00Z") == new DateTimeOffset(2027, 1, 15, 0, 0, 0, TimeSpan.Zero), "Firestore REST timestamp parses");

// Announce flag: trial note and heads-up hidden until the server announces the paywall
var hidden = A(D(20), null, D(20), announced: false);
Check(hidden.AdminNote(now) is null && hidden.AdminHeadsUp(now) is null && hidden.MemberNote(now) is null,
    "not announced: no trial note, no heads-up, no member note");
Check(A(D(-1), null, D(-1), announced: false).AdminNote(now) == TeamOnlineAccess.PausedMessage
      && A(D(-1), null, D(-1), announced: false).MemberNote(now) == TeamOnlineAccess.PausedMessage,
    "not announced but actually paused: paused message still shows");
Check(A(D(200), null, null, announced: true).AdminNote(now, aest) == "Free trial until 17 Sep 2027", "announced: trial note shows");

// Club invite
Check(new TeamClubInvite("c1", "FC", D(3)).IsOpen(now), "open invite");
Check(!new TeamClubInvite("c1", "FC", D(-1)).IsOpen(now) && !new TeamClubInvite("", "FC", D(3)).IsOpen(now) && !new TeamClubInvite("c1", "FC", null).IsOpen(now),
    "expired / empty / undated invites are not open");

Console.WriteLine(fails == 0 ? "All team access tests passed" : $"{fails} team access test(s) FAILED");
return fails == 0 ? 0 : 1;
