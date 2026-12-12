/**
 * The memorization sequence: which ayahs the plan covers and in what order.
 *  - forward:  mushaf order (e.g. Al-Baqarah onwards).
 *  - backward: surahs in descending order, each surah read top to bottom
 *              (the traditional "Juz 30 backwards": An-Nas, Al-Falaq, ...).
 * The sequence is rotated to begin at the configured start ayah.
 */
import { LINES_PER_PAGE, type QuranIndex } from "../quran";
import type { MemorizedSelection, PlanConfig, Target } from "./schema";

export function targetIndices(target: Target, q: QuranIndex): number[] {
  const out = new Set<number>();
  const addRange = ([a, b]: [number, number]) => {
    for (let i = a; i <= b; i++) out.add(i);
  };
  switch (target.type) {
    case "quran":
      addRange([0, q.count - 1]);
      break;
    case "juz":
      target.juz.forEach((j) => addRange(q.juzRange(j)));
      break;
    case "surah":
      target.surahs.forEach((s) => addRange(q.surahRange(s)));
      break;
    case "pages":
      for (let p = target.from; p <= target.to; p++) addRange(q.pageRange(p));
      break;
  }
  return [...out].sort((a, b) => a - b);
}

export function selectionIndices(sel: MemorizedSelection, q: QuranIndex): number[] {
  switch (sel.type) {
    case "surah":
      return targetIndices({ type: "surah", surahs: sel.surahs }, q);
    case "juz":
      return targetIndices({ type: "juz", juz: sel.juz }, q);
    case "pages":
      return targetIndices({ type: "pages", from: sel.from, to: sel.to }, q);
    case "ayahs": {
      const a = q.indexOf(sel.surah, sel.from);
      const b = q.indexOf(sel.surah, sel.to);
      if (a < 0 || b < 0) return [];
      return Array.from({ length: b - a + 1 }, (_, k) => a + k);
    }
  }
}

function orderKey(direction: PlanConfig["direction"], q: QuranIndex, i: number): number {
  return direction === "forward" ? i : (115 - q.surahOf[i]) * 1000 + q.ayahOf[i];
}

export function buildSequence(config: Pick<PlanConfig, "target" | "direction" | "start">, q: QuranIndex): number[] {
  const ordered = targetIndices(config.target, q).sort(
    (a, b) => orderKey(config.direction, q, a) - orderKey(config.direction, q, b),
  );
  const startIdx = q.indexOf(config.start.surah, config.start.ayah);
  if (startIdx < 0 || ordered.length === 0) return ordered;
  const startKey = orderKey(config.direction, q, startIdx);
  let pos = ordered.findIndex((i) => orderKey(config.direction, q, i) >= startKey);
  if (pos < 0) pos = 0;
  return pos === 0 ? ordered : [...ordered.slice(pos), ...ordered.slice(0, pos)];
}

export type Portion = { indices: number[]; lines: number };

/** Going backwards, a short surah is taken whole when it's less than a third over the day's amount (see `takePortion`). */
const LITTLE_OVER = 4 / 3;

/**
 * Takes the next daily portion, starting at the first not-yet-memorized ayah
 * at or after `fromPos`. It keeps to pages: part of one page, or whole pages,
 * never a page and a couple of ayahs of another.
 *  - More than a day's amount left on the page: it's split into even days, as
 *    many as come closest to `quotaLines` (a single ayah longer than that is
 *    taken alone).
 *  - Starting partway into a page (after an older, longer portion, or "I
 *    memorized further"): the rest of that page, so the days line up with
 *    pages again.
 *  - Otherwise the page, and with a page or more a day (`quotaLines` / 15,
 *    rounded), whole pages up to that many. A page you partly know already
 *    gets a day of its own.
 *  - Going backwards, surah by surah, surahs start and end partway into pages:
 *    short ones fill the day up to those pages' lines, and one that is only a
 *    little longer is taken whole.
 * Stops at a gap (already-memorized ayah) or a jump of more than one page.
 */
export function takePortion(
  seq: number[],
  memorized: Uint8Array,
  quotaLines: number,
  q: QuranIndex,
  fromPos = 0,
): Portion & { startPos: number; endPos: number } {
  let pos = fromPos;
  while (pos < seq.length && memorized[seq[pos]]) pos++;
  const startPos = pos;
  if (quotaLines <= 0 || pos >= seq.length) return { indices: [], lines: 0, startPos, endPos: pos };
  const linesIn = (from: number, to: number) => q.linesOf(seq.slice(from, to));
  // Where the plan leaves the page of `from` (or meets an ayah already memorized).
  const pageEnd = (from: number) => {
    let e = from;
    while (e < seq.length && !memorized[seq[e]] && q.pageOf[seq[e]] === q.pageOf[seq[from]]) e++;
    return e;
  };
  let end = pageEnd(pos);
  let lines = linesIn(pos, end);
  if (lines > quotaLines) {
    const aim = lines / Math.round(lines / quotaLines);
    const last = end;
    end = pos + 1;
    lines = linesIn(pos, end);
    while (end < last) {
      const more = linesIn(pos, end + 1);
      // Aim for the closest fit: go over only if that lands nearer than stopping short.
      if (more > aim && more - aim >= aim - lines) break;
      end++;
      lines = more;
    }
    return { indices: seq.slice(pos, end), lines, startPos, endPos: end };
  }
  if (pos > 0 && q.pageOf[seq[pos - 1]] === q.pageOf[seq[pos]]) return { indices: seq.slice(pos, end), lines, startPos, endPos: end };
  // The next pages while they fit, each as far as the plan goes through it (a page cut short by an ayah you know already waits).
  const room = quotaLines < LINES_PER_PAGE ? quotaLines : Math.round(quotaLines / LINES_PER_PAGE) * LINES_PER_PAGE;
  while (end < seq.length && !memorized[seq[end]] && Math.abs(q.pageOf[seq[end]] - q.pageOf[seq[end - 1]]) <= 1) {
    const next = pageEnd(end);
    const piece = linesIn(end, next);
    if (lines + piece > room || (next < seq.length && q.pageOf[seq[next]] === q.pageOf[seq[end]])) break;
    end = next;
    lines += piece;
  }
  // Going backwards: the rest of a surah begun today, when the day isn't whole pages and that's only a little more.
  const last = seq[end - 1];
  const surahLast = q.surahRange(q.surahOf[last])[1];
  const surahEnd = end + surahLast - last;
  const rest = seq.slice(end, surahEnd);
  const wholePages = seq[pos] === q.pageRange(q.pageOf[seq[pos]])[0] && last === q.pageRange(q.pageOf[last])[1];
  if (q.ayahOf[seq[pos]] === 1 && !wholePages && seq[surahEnd - 1] === surahLast && !rest.some((i) => memorized[i])) {
    const more = q.linesOf(rest);
    if (lines + more < room * LITTLE_OVER) {
      end = surahEnd;
      lines += more;
    }
  }
  return { indices: seq.slice(pos, end), lines, startPos, endPos: end };
}

export type ContinuationStep = { index: number; lines: number };

/**
 * The ayahs that come right after `afterIndex` in the plan's order, for
 * recording extra memorization ("I went further today"). Each step carries the
 * total lines up to and including that ayah. Stops at already-memorized
 * material, at the end of the target, or after `maxLines`.
 */
export function continuation(
  seq: number[],
  memorized: Uint8Array,
  afterIndex: number,
  q: QuranIndex,
  maxLines = 45,
): ContinuationStep[] {
  const at = seq.indexOf(afterIndex);
  if (at < 0) return [];
  const out: ContinuationStep[] = [];
  const picked: number[] = [];
  for (let pos = at + 1; pos < seq.length; pos++) {
    const i = seq[pos];
    if (memorized[i]) break;
    picked.push(i);
    const lines = q.linesOf(picked);
    if (lines > maxLines && out.length) break;
    out.push({ index: i, lines });
  }
  return out;
}
