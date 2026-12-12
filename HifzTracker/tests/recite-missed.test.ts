import { describe, expect, it } from "vitest";
import { afterReciting, type Missed, type Went } from "../src/recite/missed";

describe("remembering the words you missed", () => {
  const [yesterday, today] = ["2026-12-11", "2026-12-12"];
  const recite = (before: Missed, went: Record<string, Went>, now = before) => afterReciting(now, before, Object.entries(went), today);

  it("marks them until you say them right on another day", () => {
    expect(recite({}, { "9:0": "right", "9:1": "missed", "9:2": "unsure" })).toEqual({ "9:1": today });
    expect(recite({ "9:1": yesterday }, { "9:1": "right" })).toEqual({});
    // Right after the mistake it proves little, and a word you didn't get to stays as it was.
    expect(recite({ "9:1": today }, { "9:1": "right" })).toEqual({ "9:1": today });
    expect(recite({ "9:1": yesterday }, { "9:1": "unsure" })).toEqual({ "9:1": yesterday });
    expect(recite({ "9:1": yesterday }, { "9:1": "missed" })).toEqual({ "9:1": today });
  });

  it("goes by what you correct in the result, from how things were before", () => {
    const before = { "9:1": yesterday };
    const after = recite(before, { "9:1": "missed", "9:2": "missed" });
    expect(after).toEqual({ "9:1": today, "9:2": today });
    // Both were right after all.
    expect(recite(before, { "9:1": "right", "9:2": "right" }, after)).toEqual({});
  });

  it("leaves the words of other ayahs alone", () => {
    expect(recite({ "50:3": yesterday }, { "9:1": "missed" })).toEqual({ "50:3": yesterday, "9:1": today });
  });
});
