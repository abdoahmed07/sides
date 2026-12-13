import { describe, expect, it } from "vitest";
import text from "../data/quran-text.json";
import { ayahWords, fold } from "../src/recite/match";
import { pickSpot, spotsIn } from "../src/recite/spot";
import { q } from "./helpers";

const quran = text as unknown as string[];
const ayahs = ([a, b]: [number, number]) => Array.from({ length: b - a + 1 }, (_, k) => a + k);
const baqarah = (n: number) => q.surahRange(2)[0] + n - 1;
// Al-Fatihah, half of Al-Baqarah and the last nine pages.
const known = [...ayahs(q.surahRange(1)), ...ayahs([baqarah(1), baqarah(218)]), ...ayahs([q.pageRange(596)[0], q.pageRange(604)[1]])];
const spots = spotsIn(q, quran, known);
const opening = (a: number, n: number) => ayahWords(quran[a]).slice(0, n).map(fold).join(" ");

describe("a random spot to be tested on", () => {
  it("is in what you know, a few lines on from its first words", () => {
    expect(spots.length).toBeGreaterThan(150);
    for (const { ayahs: part, given } of spots) {
      expect(part.every((a, k) => known.includes(a) && a === part[0] + k)).toBe(true);
      expect(given).toBeLessThan(part.flatMap((a) => ayahWords(quran[a])).length);
      expect(q.linesOf(part)).toBeGreaterThanOrEqual(3);
    }
    // It stops at the end of a surah, unless that's too short: Al-Ma'un from its second ayah, and Al-Kawthar.
    const from = (surah: number, n: number) => spots.find((s) => s.ayahs[0] === q.surahRange(surah)[0] + n - 1)!.ayahs;
    expect(from(107, 2).at(-1)).toBe(q.surahRange(107)[1]);
    expect(from(108, 1).at(-1)).toBeGreaterThan(q.surahRange(108)[1]);
  });

  it("gives enough words to tell which ayah it is", () => {
    for (const { ayahs: [a], given } of spots) expect(known.filter((b) => opening(b, given) === opening(a, given))).toEqual([a]);
    const given = (n: number) => spots.find((s) => s.ayahs[0] === baqarah(n))?.given;
    expect(given(2)).toBe(3);
    expect(given(104)).toBeGreaterThan(3); // يا أيها الذين آمنوا لا…
    expect(given(47)).toBeUndefined(); // the same start as 2:122, for longer than is given
  });

  it("is on a page you haven't been asked yet, while there are any", () => {
    const pages = new Set(spots.map((s) => q.pageOf[s.ayahs[0]]));
    const asked = new Set<number>();
    for (let k = 0; k < pages.size; k++) {
      const page = q.pageOf[pickSpot(q, spots, asked)!.ayahs[0]];
      expect(asked.has(page)).toBe(false);
      asked.add(page);
    }
    expect(asked).toEqual(pages);
    expect(pickSpot(q, spots, asked)).not.toBeNull();
  });

  it("is a place you got wrong last time, about half the time", () => {
    const wrong = { [`${baqarah(120)}:7`]: "2026-12-10" };
    const isThere = (s: { ayahs: number[] }) => s.ayahs.includes(baqarah(120));
    // Every draw of 0 to 1, evenly spread, for the choice between the two.
    const picks = Array.from({ length: 100 }, (_, k) => {
      const draws = [k / 100, Math.random(), Math.random()];
      return pickSpot(q, spots, new Set(), wrong, () => draws.shift()!)!;
    });
    expect(picks.slice(0, 50).every(isThere)).toBe(true);
    expect(picks.slice(50).filter(isThere).length).toBeLessThan(10);
    // Not when the word you missed is given to you, nor on a page you've been asked already.
    const alone = spots.filter((s) => s.ayahs[0] === baqarah(120) || !isThere(s));
    const given = alone.find((s) => s.ayahs[0] === baqarah(120))!.given;
    const first = (word: number, asked: number[] = []) => {
      const draws = [0, 0, 0];
      return isThere(pickSpot(q, alone, new Set(asked), { [`${baqarah(120)}:${word}`]: "2026-12-10" }, () => draws.shift()!)!);
    };
    expect([first(given), first(given - 1), first(given, [q.pageOf[baqarah(120)]])]).toEqual([true, false, false]);
  });

  it("isn't there when you know nothing yet, and is a short one when you know little", () => {
    expect(pickSpot(q, spotsIn(q, quran, []), new Set())).toBeNull();
    const [a] = q.surahRange(112);
    expect(spotsIn(q, quran, [a]).map((s) => s.ayahs)).toEqual([[a]]);
  });
});
