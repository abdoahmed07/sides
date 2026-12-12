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

/** A sign standing on its own in the text (a pause mark, ۞), which isn't one of the words recited. */
export const isMark = (piece: string): boolean => /^[ۖ-ٰۭ࣓-ࣿؐ-ؚ۞۩]+$/.test(piece);

/** Each piece of an ayah's text → the word it is, counted from 0 (a sign goes with the word before it, ۞ with the first). */
export function wordsOfPieces(text: string): number[] {
  let word = -1;
  return piecesOf(text).map((piece) => (isMark(piece) ? Math.max(0, word) : ++word));
}

/** ۞ comes before the ayah it marks; the other signs come after a word. */
const BEFORE = "۞";

/**
 * A line's items as they sit on it: a sign stays by its word (۞ by the word after it, the others by the
 * word before it), so it never stands alone with room around it.
 */
export function groupsOf(items: MushafItem[]): MushafItem[][] {
  const out: MushafItem[][] = [];
  let open = false;
  for (const it of items) {
    const sign = "text" in it && isMark(it.text);
    const last = out[out.length - 1];
    if (last && (open || (sign && it.text !== BEFORE && !("end" in last[last.length - 1])))) last.push(it);
    else out.push([it]);
    open = sign && it.text === BEFORE;
  }
  return out;
}

/** Letters that join the letter after them, and the ones that join the letter before them (all but hamza). */
const JOINS_NEXT = /[بتثجحخسشصضطظعغفقكلمنهيئىـ]/;
const JOINS_BACK = /[آأؤإئابةتثجحخدذرزسشصضطظعغـفقكلمنهوىيٱ]/;
const MARK = /[ؐ-ًؚ-ٰٟۖ-ۭ]/;

/**
 * Where a kashida (ـ, a longer stroke joining two letters) best goes in a word, or -1 if it can't take one:
 * after a seen or sad, or else before the last letter, as in print. Never inside lam-alef or Allah's name,
 * nor in a word of two letters, nor in the letters some surahs open with (الٓمٓ: a madd on a letter that
 * isn't alef, waw or ya), which are read one by one.
 */
export function kashidaAt(word: string): number {
  if (/ل\p{M}*ل\p{M}*ه/u.test(word) || /[بتثجحخدذرزسشصضطظعغفقكلمنهة]\u0653/.test(word)) return -1;
  if ([...word].filter((c) => !MARK.test(c)).length < 3) return -1;
  let at = -1;
  let best = 0;
  for (let i = 0; i < word.length; i++) {
    if (!JOINS_NEXT.test(word[i])) continue;
    let j = i + 1;
    while (j < word.length && MARK.test(word[j])) j++;
    if (j === word.length || !JOINS_BACK.test(word[j]) || (word[i] === "ل" && /[آأإاٱ]/.test(word[j]))) continue;
    let k = j + 1;
    while (k < word.length && MARK.test(word[k])) k++;
    const score = /[سشصض]/.test(word[i]) ? 3 : k === word.length && !/[رز]/.test(word[j]) ? 2 : 1;
    if (score >= best) [at, best] = [j, score];
  }
  return at;
}

/** A word with n kashidas, where it best takes them. */
export function stretch(word: string, n: number): string {
  const at = n > 0 ? kashidaAt(word) : -1;
  return at < 0 ? word : word.slice(0, at) + "ـ".repeat(n) + word.slice(at);
}

/** No word gets more kashidas than this: past it, the rest of the room goes between the words. */
const MOST_KASHIDAS = 3;

/**
 * How many kashidas each word of a line gets so they take up `room` (as much as fits, never more): one
 * each in turn, longest words first. `width` measures a word as drawn. Also the room still left.
 */
export function kashidas(words: string[], room: number, width: (word: string) => number): { counts: number[]; left: number } {
  const n = words.map(() => 0);
  const now = words.map((w) => width(w));
  const order = words.flatMap((w, i) => (kashidaAt(w) < 0 ? [] : [i])).sort((a, b) => words[b].length - words[a].length);
  for (let round = 0; round < MOST_KASHIDAS; round++)
    for (const i of order) {
      const w = width(stretch(words[i], n[i] + 1));
      if (w - now[i] > room) continue;
      room -= w - now[i];
      now[i] = w;
      n[i]++;
    }
  return { counts: n, left: room };
}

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
