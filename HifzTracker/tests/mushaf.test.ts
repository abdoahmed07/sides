import { describe, expect, it } from "vitest";
import textJson from "../data/quran-text.json";
import linesJson from "../data/quran-lines.json";
import { linesOn, pageLines, piecesOf, type MushafItem } from "../src/core/quran/mushaf";
import { q } from "./helpers";

const text = textJson as string[];
const lines = linesJson as number[][];
const words = (items: MushafItem[]) => items.filter((i) => !("end" in i));

describe("mushaf pages", () => {
  it("fills every line of every page, with each piece of text once", () => {
    let pieces = 0;
    for (let p = 1; p <= 604; p++) {
      const page = pageLines(q, text, lines, p);
      expect(page).toHaveLength(linesOn(p));
      expect(page.filter((l) => l.kind === "blank")).toEqual([]);
      for (const l of page) if (l.kind === "text") pieces += words(l.items).length;
    }
    expect(pieces).toBe(text.reduce((n, t) => n + piecesOf(t).length, 0));
  });

  it("puts the surah's name and basmala before it, at the foot of the page before when it starts at the top", () => {
    const first = pageLines(q, text, lines, 1);
    expect(first[0]).toEqual({ kind: "surah", surah: 1 });
    expect(first[1].kind).toBe("text");
    const second = pageLines(q, text, lines, 2);
    expect(second.slice(0, 2)).toEqual([{ kind: "surah", surah: 2 }, { kind: "basmala" }]);
    // An-Nisa starts on line 2 of page 77: its name ends page 76, its basmala starts 77.
    expect(pageLines(q, text, lines, 76)[14]).toEqual({ kind: "surah", surah: 4 });
    expect(pageLines(q, text, lines, 77)[0]).toEqual({ kind: "basmala" });
    // At-Tawbah: a name and no basmala.
    const tawbah = q.pageOf[q.surahRange(9)[0]];
    expect(pageLines(q, text, lines, tawbah).filter((l) => l.kind === "basmala")).toEqual([]);
  });

  it("ends each ayah with its number, on the next line when it wraps", () => {
    const page = pageLines(q, text, lines, 3);
    const ends = page.flatMap((l) => (l.kind === "text" ? l.items.filter((i) => "end" in i) : []));
    const [a, b] = q.pageRange(3);
    expect(ends.map((e) => e.ayah)).toEqual(Array.from({ length: b - a + 1 }, (_, k) => a + k));
  });
});
