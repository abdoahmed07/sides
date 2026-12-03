import { describe, expect, it } from "vitest";
import text from "../data/quran-text.json";
import { AYAHS, ayahFor, collectedCount, finishedDates, nextStreakMark } from "../src/lib/encourage";
import { q } from "./helpers";

const day = (date: string, ...done: boolean[]) => ({ date, items: done.map((d) => ({ done: d })) });

describe("the reward for finishing a day", () => {
  it("counts only days where everything on the list was done, in order", () => {
    const logs = [day("2026-12-03", true, true), day("2026-12-01", true), day("2026-12-02", true, false), day("2026-12-04")];
    expect(finishedDates(logs)).toEqual(["2026-12-01", "2026-12-03"]);
  });

  it("earns the collection's ayahs in turn, then comes round again", () => {
    expect(ayahFor(1)).toBe(AYAHS[0]);
    expect(ayahFor(AYAHS.length)).toBe(AYAHS[AYAHS.length - 1]);
    expect(ayahFor(AYAHS.length + 1)).toBe(AYAHS[0]);
    expect(collectedCount(3)).toBe(3);
    expect(collectedCount(AYAHS.length + 5)).toBe(AYAHS.length);
  });

  it("has real ayahs, each once", () => {
    const quran = text as unknown as string[];
    for (const a of AYAHS) expect(quran[q.indexOf(a.surah, a.ayah)], `${a.surah}:${a.ayah}`).toBeTruthy();
    expect(new Set(AYAHS.map((a) => `${a.surah}:${a.ayah}`)).size).toBe(AYAHS.length);
  });

  it("points to the next streak worth celebrating", () => {
    expect(nextStreakMark(1)).toBe(3);
    expect(nextStreakMark(3)).toBe(7);
    expect(nextStreakMark(40)).toBe(50);
    expect(nextStreakMark(5000)).toBeNull();
  });
});
