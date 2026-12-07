/** Ports of Helpers/ClubPlayerNames.cs and Helpers/ClubAgeGroups.cs (same cases as tests/ClubPlayersTests). */
import { test } from "node:test";
import assert from "node:assert/strict";
import * as R from "../src/clubrules.js";

test("age on 1 January: born on 1 Jan counts as already that age; U-group is age + 1", () => {
  const d = (s: string) => R.parseDob(s)!;
  assert.equal(R.ageOn1Jan(d("2017-01-01"), 2027), 10);
  assert.equal(R.ageOn1Jan(d("2017-01-02"), 2027), 9);
  assert.equal(R.ageOn1Jan(d("2016-12-31"), 2027), 10);
  assert.equal(R.ageGroupFor(d("2017-01-02"), 2027), "U10");
  assert.equal(R.ageGroupFor(d("2017-01-01"), 2027), "U11");
});

test("eligibility: play up yes, play down no; Open has no limit; unknown age group refused", () => {
  const d = R.parseDob("2017-06-01")!; // age 9 on 1 Jan 2027
  assert.equal(R.ineligibilityReason(d, "U10", 2027), null);
  assert.equal(R.ineligibilityReason(d, "u12", 2027), null);
  assert.equal(R.ineligibilityReason(d, "U9", 2027), "age 9 on 1 Jan 2027 — too old for U9");
  assert.equal(R.ineligibilityReason(d, "Open", 2027), null);
  assert.equal(R.ineligibilityReason(d, "", 2027), "This team does not have an age group yet.");
  assert.equal(R.ineligibilityReason(d, "U5", 2027), "This team does not have an age group yet.");
  assert.equal(R.maxAgeOn1Jan("U10"), 9); assert.equal(R.maxAgeOn1Jan("Open"), null);
  assert.equal(R.canonicalAgeGroup(" open "), "Open"); assert.equal(R.canonicalAgeGroup("u18"), "U18");
});

test("dates of birth: strict YYYY-MM-DD real dates only", () => {
  assert.deepEqual(R.parseDob("2018-02-28"), { year: 2018, month: 2, day: 28, iso: "2018-02-28" });
  for (const bad of ["2018-02-30", "2018-2-3", "03/04/2018", "", "2018-13-01", "abcd-ef-gh"]) assert.equal(R.parseDob(bad), null, bad);
  assert.match(R.todayIso(new Date("2026-12-31T14:00:00Z")), /^2027-01-01$/, "Sydney date");
});

test("names: normalise (accents, case, spaces), nameKey, clean display, the app's exact-duplicate guard", () => {
  assert.equal(R.normalizeName("  Zoë   O'Brien "), "zoe o'brien");
  assert.equal(R.buildNameKey("Sam Lee", "Sammy"), "sam lee sammy");
  assert.equal(R.buildNameKey("Sam Lee", "sam  lee"), "sam lee");
  assert.equal(R.cleanDisplay("  Sam \t Lee "), "Sam Lee");
  assert.equal(R.cleanDisplay("x".repeat(100)).length, 80);
  assert.equal(R.isExactDuplicate("sam lee", "Sam Lee", null), true);
  assert.equal(R.isExactDuplicate("Sammy", "Sam Lee", "Sammy"), true);
  assert.equal(R.isExactDuplicate("Sam Lea", "Sam Lee", null), false);
  assert.equal(R.matchesSearch("sam lee sammy", "sa le"), true);
  assert.equal(R.matchesSearch("sam lee", "am"), false);
});

test("possible duplicates (§7.3): close spelling, swapped names, nickname + same surname and near birth year", () => {
  assert.equal(R.possibleDuplicateReason("Sam Lea", 2018, "Sam Lee", 2018), "similar spelling");
  assert.equal(R.possibleDuplicateReason("Lee Sam", 2018, "Sam Lee", 2018), "same names in a different order");
  assert.equal(R.possibleDuplicateReason("Samuel Lee", 2017, "Sam Lee", 2018), "same surname, similar first name and birth year");
  assert.equal(R.possibleDuplicateReason("Samuel Lee", 2014, "Sam Lee", 2018), null);
  assert.equal(R.possibleDuplicateReason("Ava Jones", 2018, "Sam Lee", 2018), null);
  assert.equal(R.possibleDuplicateReason("Sam Lee", 2018, "Sam Lee", 2018), null, "exact is handled by the app's guard");
});
