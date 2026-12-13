/**
 * Practising what you got wrong in a recitation. First you hear those ayahs, each right before the one you mixed it
 * up with (mixed.ts). Then you recite them: not on their own, but with the ayahs around them, in one place after
 * the other. Pure, so it can be tested.
 */
import type { QuranIndex } from "@/core/quran";

/** An ayah you got wrong: which of its words you missed first (0: its first), and the ayahs you went into there. */
export type Wrong = { ayah: number; word: number; mixed: number[] };

export type Drill = {
  /** The ayahs to hear. */
  hear: number[];
  /** The ayahs to recite after that. */
  recite: number[];
  /** Where each place starts: its first ayah → how many of its words are given (none that you missed). */
  given: Map<number, number>;
};

/** How much there is to recite in each place: at least the ayahs before and after it, and about half a page. */
const LINES = 7;
/** Words given where a place starts. */
const GIVEN = 3;

/** `have`: the ayahs you can be asked; `wordsIn`: how many words an ayah has. */
export function drillFor(q: QuranIndex, wrong: Wrong[], have: ReadonlySet<number>, wordsIn: (ayah: number) => number): Drill {
  const hear = [...new Set(wrong.flatMap((w) => [w.ayah, ...w.mixed]))];
  const together = (a: number, b: number) => q.pageOf[a] === q.pageOf[b] && q.surahOf[a] === q.surahOf[b];
  const through = (a: number, b: number) => Array.from({ length: b - a + 1 }, (_, k) => a + k);
  /** The places, each from one ayah to another of a surah, on one page. */
  const places: [from: number, to: number][] = [];
  for (const ayah of hear) {
    const more = (a: number) => have.has(a) && together(a, ayah);
    let [from, to] = [ayah, ayah];
    do {
      if (more(from - 1)) from--;
      if (more(to + 1)) to++;
    } while (q.linesOf([from, to]) < LINES && (more(from - 1) || more(to + 1)));
    const near = places.find(([a, b]) => through(Math.min(a, from), Math.max(b, to)).every(more));
    if (near) [near[0], near[1]] = [Math.min(near[0], from), Math.max(near[1], to)];
    else {
      // Right before one of the other places, you go on from it into that one.
      const next = places.findIndex(([a]) => a === to + 1);
      places.splice(next < 0 ? places.length : next, 0, [from, to]);
    }
  }
  const missed = new Map(wrong.map((w) => [w.ayah, w.word]));
  const starts = places.filter(([from], k) => places[k - 1]?.[1] !== from - 1);
  return {
    hear,
    recite: places.flatMap(([from, to]) => through(from, to)),
    given: new Map(starts.map(([from]) => [from, Math.min(GIVEN, missed.get(from) ?? GIVEN, wordsIn(from))])),
  };
}
