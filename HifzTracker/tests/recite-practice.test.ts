import { describe, expect, it } from "vitest";
import text from "../data/quran-text.json";
import { ayahWords } from "../src/recite/match";
import { drillFor, type Wrong } from "../src/recite/practice";
import { q } from "./helpers";

const quran = text as unknown as string[];
const through = ([a, b]: [number, number]) => Array.from({ length: b - a + 1 }, (_, k) => a + k);
const baqarah = (n: number) => q.indexOf(2, n);
const mine = [...through([baqarah(1), baqarah(218)]), ...through([q.pageRange(582)[0], q.pageRange(604)[1]])];
const wrong = (ayah: number, word = 5, ...mixed: number[]): Wrong => ({ ayah, word, mixed });
const drill = (w: Wrong[], have = mine) => drillFor(q, w, new Set(have), (a) => ayahWords(quran[a]).length);
/** Ayahs of Al-Baqarah as "120–122, 144–145". */
const label = (ayahs: number[]) =>
  ayahs.reduce<number[][]>((out, a) => (out.at(-1)?.at(-1) === a - 1 ? out.at(-1)!.push(a) : out.push([a]), out), []).map((r) => `${q.ayahOf[r[0]]}–${q.ayahOf[r.at(-1)!]}`).join(", ");

describe("practising what you got wrong", () => {
  it("has you hear an ayah and the one you mixed it up with, then recite both places, with the ayahs around them", () => {
    const { hear, recite, given } = drill([wrong(baqarah(120), 23, baqarah(145))]);
    expect(hear).toEqual([baqarah(120), baqarah(145)]);
    expect(label(recite)).toBe("120–123, 144–145");
    expect([...given]).toEqual([[baqarah(120), 3], [baqarah(144), 3]]);
  });

  it("is never an ayah on its own, and about half a page, on one page", () => {
    for (const a of mine) {
      const { recite } = drill([wrong(a)]);
      expect(recite).toContain(a);
      expect(recite.every((b, k) => b === recite[0] + k && q.pageOf[b] === q.pageOf[a] && q.surahOf[b] === q.surahOf[a])).toBe(true);
      const rest = through(q.pageRange(q.pageOf[a])).filter((b) => q.surahOf[b] === q.surahOf[a] && mine.includes(b));
      // All of the surah on that page, or at least half a page with the ayahs before and after it.
      if (recite.length < rest.length) expect(q.linesOf(recite)).toBeGreaterThanOrEqual(7);
      for (const b of [a - 1, a + 1]) expect(recite.includes(b)).toBe(rest.includes(b));
    }
  });

  it("takes mistakes on the same page together, and the page before one you go on into first", () => {
    expect(label(drill([wrong(baqarah(120), 23, baqarah(145)), wrong(baqarah(124), 1, baqarah(49))]).recite)).toBe("120–125, 144–145, 49–53");
    // 2:93 ends page 14 and 2:94 begins page 15: you recite right on, so no words are given there.
    const { recite, given } = drill([wrong(baqarah(94), 16, baqarah(93))]);
    expect(label(recite)).toBe("91–97");
    expect([...given.keys()]).toEqual([baqarah(91)]);
  });

  it("only asks what you know", () => {
    expect(label(drill([wrong(baqarah(120), 23, baqarah(145))], [baqarah(120), baqarah(121), baqarah(145)]).recite)).toBe("120–121, 145–145");
    // Known on both sides of one you don't know: two places.
    const { recite, given } = drill([wrong(baqarah(120)), wrong(baqarah(123))], [120, 121, 123, 124].map(baqarah));
    expect(label(recite)).toBe("120–121, 123–124");
    expect(given.size).toBe(2);
  });

  it("keeps two surahs on a page apart", () => {
    const { recite, given } = drill([wrong(q.indexOf(114, 1), 3, q.indexOf(112, 1))]);
    expect(recite).toEqual([...through(q.surahRange(114)), ...through(q.surahRange(112))]);
    expect([...given]).toEqual([[q.indexOf(114, 1), 3], [q.indexOf(112, 1), 3]]);
    // Al-Falaq goes right before An-Nas.
    const next = drill([wrong(q.indexOf(114, 1), 3, q.indexOf(113, 1))]);
    expect(next.recite).toEqual([...through(q.surahRange(113)), ...through(q.surahRange(114))]);
    expect([...next.given.keys()]).toEqual([q.indexOf(113, 1)]);
  });

  it("doesn't give away a word you missed", () => {
    expect([0, 1, 2, 7].map((word) => drill([wrong(baqarah(120), word)]).given.get(baqarah(120)))).toEqual([0, 1, 2, 3]);
    const short = q.indexOf(103, 1); // وَٱلْعَصْرِ
    expect(drill([wrong(short, 0)], [short]).given.get(short)).toBe(0);
    expect(drill([wrong(short + 1, 0)], [short, short + 1]).given.get(short)).toBe(1);
  });
});
