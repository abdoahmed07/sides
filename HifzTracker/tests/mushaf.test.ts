import { describe, expect, it } from "vitest";
import textJson from "../data/quran-text.json";
import linesJson from "../data/quran-lines.json";
import { groupsOf, isMark, kashidaAt, kashidas, linesOn, pageLines, piecesOf, stretch, wordsOfPieces, type MushafItem } from "../src/core/quran/mushaf";
import { ayahWords } from "../src/recite/match";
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

  it("keeps each sign by its word: ۞ by the word after it, the others by the word before", () => {
    for (let p = 1; p <= 604; p++)
      for (const l of pageLines(q, text, lines, p)) {
        if (l.kind !== "text") continue;
        const groups = groupsOf(l.items);
        expect(groups.flat()).toEqual(l.items);
        for (const g of groups) {
          if ("end" in g[0]) expect(g).toHaveLength(1);
          else expect(g.filter((it) => "text" in it && !isMark(it.text))).toHaveLength(1);
        }
      }
    const [first, ...rest] = groupsOf(pageLines(q, text, lines, 2).flatMap((l) => (l.kind === "text" ? l.items : [])));
    expect(first.map((it) => ("text" in it ? it.text : "end"))).toEqual(["الٓمٓ"]);
    expect(rest.find((g) => g.length > 1)?.map((it) => ("text" in it ? it.text : ""))).toEqual(["رَيْبَ", "ۛ"]);
  });

  it("says which word each piece is: a sign goes with its word", () => {
    expect(wordsOfPieces(text[8])).toEqual([0, 1, 2, 3, 3, 4, 4, 5, 6]); // 2:2, with ۛ after رَيْبَ and فِيهِ
    expect(wordsOfPieces(text[32]).slice(0, 3)).toEqual([0, 0, 1]); // 2:26 starts with ۞
    for (const t of text) expect(wordsOfPieces(t).at(-1)).toBe(ayahWords(t).length - 1);
  });
});

describe("kashidas", () => {
  it("stretches a word after a seen or sad, else before its last letter, never inside lam-alef or Allah's name", () => {
    expect(stretch("بِسْمِ", 1)).toBe("بِسْـمِ");
    expect(stretch("خَلِيفَةً", 2)).toBe("خَلِيفَــةً");
    expect(stretch("قَالَ", 1)).toBe("قَـالَ");
    expect(kashidaAt("لَا")).toBe(-1);
    expect(kashidaAt("ٱللَّهِ")).toBe(-1);
    expect(kashidaAt("دَارِ")).toBe(-1);
    expect(kashidaAt("فِى")).toBe(-1);
    // The opening letters of a surah stay as they are; a madd on alef, waw or ya doesn't stop a word.
    for (const w of ["الٓمٓ", "الٓمٓصٓ", "الٓر", "كٓهيعٓصٓ", "طسٓمٓ", "حمٓ", "عٓسٓقٓ"]) expect(kashidaAt(w)).toBe(-1);
    for (const w of ["قَالُوٓا۟", "ٱلسَّمَآءِ", "إِنِّىٓ", "ٱلْمَلَـٰٓئِكَةِ"]) expect(kashidaAt(w)).toBeGreaterThan(-1);
    expect(stretch("بِسْمِ", 0)).toBe("بِسْمِ");
  });

  it("gives the longest words one each in turn, as many as fit the room and no more than three", () => {
    const width = (w: string) => w.length; // a kashida is one wide here
    expect(kashidas(["بِسْمِ", "خَلِيفَةً", "لَا"], 5, width)).toEqual({ counts: [2, 3, 0], left: 0 });
    expect(kashidas(["بِسْمِ", "خَلِيفَةً", "لَا"], 100, width)).toEqual({ counts: [3, 3, 0], left: 94 });
    expect(kashidas(["بِسْمِ", "خَلِيفَةً"], 0, width)).toEqual({ counts: [0, 0], left: 0 });
  });
});
