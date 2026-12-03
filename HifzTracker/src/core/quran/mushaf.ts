/**
 * A Madinah Mushaf page line by line, as printed: which words are on each of its 15 lines (8 on the first
 * two pages), and the lines that hold a surah's name or its basmala. From data/quran-lines.json (see
 * scripts/fetch-lines.ts), which says how many pieces of each ayah's text are on each line.
 */
import type { QuranIndex } from "./index";

/** A piece of an ayah's text (a word, or a sign such as a pause mark), or the ayah's number at its end. */
export type MushafItem =
  | { ayah: number; piece: number; text: string }
  | { ayah: number; end: true };

export type MushafLine =
  | { kind: "text"; items: MushafItem[] }
  | { kind: "surah"; surah: number }
  | { kind: "basmala" }
  | { kind: "blank" };

/** Per ayah: [startLine, pieces on that line, on the next, …] (a last 0: its number wraps to the next line). */
export type LinesData = number[][];

/** The pieces of an ayah's text, as the line data counts them. */
export const piecesOf = (text: string): string[] => text.split(/\s+/).filter(Boolean);

/** Lines on a page: the first two pages have 8. */
export const linesOn = (page: number): number => (page <= 2 ? 8 : 15);

export function pageLines(q: QuranIndex, text: string[], lines: LinesData, page: number): MushafLine[] {
  const out: MushafLine[] = Array.from({ length: linesOn(page) }, () => ({ kind: "blank" }));
  const [first, last] = q.pageRange(page);
  if (first < 0) return out;
  for (let a = first; a <= last; a++) {
    const row = lines[a];
    const pieces = piecesOf(text[a]);
    let k = 0;
    for (let j = 1; j < row.length; j++) {
      const at = row[0] + j - 2;
      let line = out[at];
      if (!line || line.kind !== "text") line = out[at] = { kind: "text", items: [] };
      for (let c = 0; c < row[j]; c++, k++) line.items.push({ ayah: a, piece: k, text: pieces[k] });
      if (j === row.length - 1) line.items.push({ ayah: a, end: true });
    }
  }

  // A surah's name and basmala sit on the lines just before its first ayah: on this page, or (when the
  // surah starts at the top of the next page) at the foot of this one. At-Tawbah has no basmala; Al-Fatiha's
  // basmala is its first ayah.
  const starts = [page, page + 1].flatMap((p) => {
    const [f, l] = p <= 604 ? q.pageRange(p) : [-1, -2];
    const s: { p: number; ayah: number }[] = [];
    for (let a = f; a >= 0 && a <= l; a++) if (q.ayahOf[a] === 1) s.push({ p, ayah: a });
    return s;
  });
  for (const { p, ayah } of starts) {
    const surah = q.surahOf[ayah];
    const before: MushafLine[] = surah === 1 || surah === 9 ? [{ kind: "surah", surah }] : [{ kind: "basmala" }, { kind: "surah", surah }];
    let at = { p, line: lines[ayah][0] };
    for (const l of before) {
      at = at.line > 1 ? { p: at.p, line: at.line - 1 } : { p: at.p - 1, line: linesOn(at.p - 1) };
      if (at.p === page && out[at.line - 1]?.kind === "blank") out[at.line - 1] = l;
    }
  }
  return out;
}
