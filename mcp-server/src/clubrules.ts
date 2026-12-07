/**
 * Pure ports of the app's club player helpers, so the AI follows the same rules as the app:
 *   Helpers/ClubPlayerNames.cs  (Normalize, BuildNameKey, CleanDisplay, IsExactDuplicate)
 *   Helpers/ClubAgeGroups.cs    (AgeOn1Jan, AgeGroupFor, MaxAgeOn1Jan, IsEligible(ToAssign), IneligibilityReason)
 * plus a "possible duplicate" check from docs/club-players-spec.md §7.3 (close spellings, swapped
 * first/last names, nickname + same surname with the same or an adjacent birth year).
 */
export const MAX_NAME = 80;
export const MAX_PREFERRED = 40;
export const OPEN = "Open";
export const STANDARD_LABELS = ["U6", "U7", "U8", "U9", "U10", "U11", "U12", "U13", "U14", "U15", "U16", "U17", "U18", OPEN];
export const TEAM_COUNT_WARNING_AT = 3;

/** ClubPlayerNames.Normalize: trim, strip accents, collapse whitespace, lower case. */
export function normalizeName(v: string | null | undefined): string {
  if (!v || !v.trim()) return "";
  const noMarks = v.normalize("NFD").replace(/\p{Mn}/gu, "");
  return noMarks.split(/\s+/).filter(Boolean).join(" ").toLowerCase().normalize("NFC");
}

/** ClubPlayerNames.BuildNameKey: "sam lee" or "sam lee sammy". */
export function buildNameKey(name: string, preferred?: string | null): string {
  const n = normalizeName(name), p = normalizeName(preferred);
  return p && p !== n ? `${n} ${p}` : n;
}

/** ClubPlayerNames.CleanDisplay: collapse whitespace, cap the length. Also drops control characters. */
export function cleanDisplay(v: string | null | undefined, max = MAX_NAME): string {
  if (!v || !v.trim()) return "";
  const c = v.replace(/[\u0000-\u001f\u007f]/g, " ").split(/\s+/).filter(Boolean).join(" ");
  return c.length > max ? c.slice(0, max).trimEnd() : c;
}

/** ClubPlayerNames.IsExactDuplicate. */
export function isExactDuplicate(newName: string, existingName?: string | null, existingPreferred?: string | null): boolean {
  const n = normalizeName(newName);
  if (!n) return false;
  return n === normalizeName(existingName) || n === normalizeName(existingPreferred);
}

function editDistance(a: string, b: string): number {
  if (Math.abs(a.length - b.length) > 2) return 3;
  const prev = Array.from({ length: b.length + 1 }, (_, i) => i);
  for (let i = 1; i <= a.length; i++) {
    let diag = prev[0]; prev[0] = i;
    for (let j = 1; j <= b.length; j++) {
      const tmp = prev[j];
      prev[j] = Math.min(prev[j] + 1, prev[j - 1] + 1, diag + (a[i - 1] === b[j - 1] ? 0 : 1));
      diag = tmp;
    }
  }
  return prev[b.length];
}

/**
 * §7.3 "possible duplicate" (not exact): one or two letters different ("Sam Lea"), first/last swapped
 * ("Lee Sam"), or same surname with a first name that starts the other ("Sam" / "Samuel") and a birth
 * year the same or one apart. Returns the reason, or null.
 */
export function possibleDuplicateReason(newName: string, newYear: number | null, existingName: string, existingYear: number | null): string | null {
  const a = normalizeName(newName), b = normalizeName(existingName);
  if (!a || !b || a === b) return null;
  const aw = a.split(" "), bw = b.split(" ");
  if (a.length >= 5 && editDistance(a, b) <= 2) return "similar spelling";
  if (aw.length > 1 && bw.length > 1 && [...aw].sort().join(" ") === [...bw].sort().join(" ")) return "same names in a different order";
  const sameSurname = aw.length > 1 && bw.length > 1 && aw[aw.length - 1] === bw[bw.length - 1];
  const nearYear = newYear != null && existingYear != null && Math.abs(newYear - existingYear) <= 1;
  if (sameSurname && nearYear && (aw[0].startsWith(bw[0]) || bw[0].startsWith(aw[0])) && Math.min(aw[0].length, bw[0].length) >= 2)
    return "same surname, similar first name and birth year";
  return null;
}

export interface Dob { year: number; month: number; day: number; iso: string; }

/** ClubAgeGroups.TryParseDateOfBirth: strict YYYY-MM-DD, a real date. */
export function parseDob(v: string | null | undefined): Dob | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(String(v ?? "").trim());
  if (!m) return null;
  const [y, mo, d] = [+m[1], +m[2], +m[3]];
  const dt = new Date(Date.UTC(y, mo - 1, d));
  if (dt.getUTCFullYear() !== y || dt.getUTCMonth() !== mo - 1 || dt.getUTCDate() !== d) return null;
  return { year: y, month: mo, day: d, iso: `${m[1]}-${m[2]}-${m[3]}` };
}

/** Today in Australia/Sydney as YYYY-MM-DD (the app uses the phone's local date). */
export function todayIso(now = new Date()): string {
  return new Intl.DateTimeFormat("en-CA", { timeZone: "Australia/Sydney", year: "numeric", month: "2-digit", day: "2-digit" }).format(now);
}
/** ClubAgeGroups.CurrentSeason (the calendar year, Sydney time). */
export const currentSeason = (now = new Date()) => Number(todayIso(now).slice(0, 4));

/** ClubAgeGroups.AgeOn1Jan: born on 1 January counts as already that age. */
export function ageOn1Jan(dob: Dob, season: number): number {
  return season - dob.year - (dob.month === 1 && dob.day === 1 ? 0 : 1);
}
/** ClubAgeGroups.AgeGroupFor: "U{age+1}". */
export const ageGroupFor = (dob: Dob, season: number) => `U${ageOn1Jan(dob, season) + 1}`;

export function canonicalAgeGroup(v: string | null | undefined): string | null {
  const g = String(v ?? "").trim().toLowerCase();
  return STANDARD_LABELS.find(l => l.toLowerCase() === g) ?? null;
}
/** ClubAgeGroups.MaxAgeOn1Jan: "U10" -> 9; Open / unknown -> null. */
export function maxAgeOn1Jan(ageGroup: string | null | undefined): number | null {
  const m = /^u(\d{1,2})$/i.exec(String(ageGroup ?? "").trim());
  return m ? Number(m[1]) - 1 : null;
}

/** ClubAgeGroups.IneligibilityReason (null = eligible). Play up, never down; Open has no limit. */
export function ineligibilityReason(dob: Dob, ageGroup: string | null | undefined, season: number): string | null {
  const label = canonicalAgeGroup(ageGroup);
  if (!label) return "This team does not have an age group yet.";
  if (label === OPEN) return null;
  const age = ageOn1Jan(dob, season), max = maxAgeOn1Jan(label)!;
  return age <= max ? null : `age ${age} on 1 Jan ${season} — too old for ${label}`;
}

/** ClubPlayerNames.Matches: every word typed must start a word in the key. Empty query matches all. */
export function matchesSearch(nameKey: string, query: string | null | undefined): boolean {
  const q = normalizeName(query);
  if (!q) return true;
  const words = (nameKey ?? "").split(" ").filter(Boolean);
  return q.split(" ").every(term => words.some(w => w.startsWith(term)));
}
