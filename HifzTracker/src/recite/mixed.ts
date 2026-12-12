/**
 * Mixing up two ayahs that go alike: you're in one (2:120) and go on as in another (2:145). It's noticed from
 * what was heard: a few words in a row that are in another ayah you know, not all of them the page's.
 * Practising then takes you through both places (practice.ts). Pure, so it can be tested.
 */
import { align, ayahWords, findRun, isAround } from "./match";

/** Words in a row from another ayah that tell you went into it. */
const RUN = 3;
/** Words that are in more places than this are a phrase the Quran often uses, not one ayah you mixed up. */
const MOST_PLACES = 2;

/** The words of the ayahs you know, in order, and the ayah each is from. */
export type Memorized = { words: string[]; ayahs: number[] };

export function memorizedWords(text: string[], memorized: Iterable<number>): Memorized {
  const words: string[] = [];
  const ayahs: number[] = [];
  for (const a of [...new Set(memorized)].sort((x, y) => x - y))
    for (const w of ayahWords(text[a])) {
      words.push(w);
      ayahs.push(a);
    }
  return { words, ayahs };
}

/**
 * The ayah you went into: the one with the longest stretch of what was heard, if a word in it isn't the page's.
 * `off`: whether each heard word isn't the page's. `here`: ayahs it can't be (where you are).
 * Returns the first heard word that's from there and not the page's, and the ayah.
 */
export function mixedUpWith(
  mine: Memorized,
  heard: string[],
  off: boolean[],
  here: (ayah: number) => boolean,
  known: Set<string>,
): { heard: number; ayah: number } | null {
  let best: { words: number; found: { heard: number; ayah: number }[] } | null = null;
  for (let a = 0; a + RUN <= heard.length; a++)
    for (let b = a + RUN; b <= heard.length; b++) {
      const run = heard.slice(a, b);
      if (!off.slice(a, b).includes(true) || run.every(isAround)) continue;
      const places = findRun(mine.words, run, known);
      const found = places.flatMap((p) => {
        const said = align(mine.words, run, p, { known }).statuses.filter((s) => s.status === "correct" && s.heard >= 0);
        const first = said.find((s) => off[a + s.heard]);
        if (!first || said.length < RUN || here(mine.ayahs[first.index])) return [];
        return [{ heard: a + first.heard, ayah: mine.ayahs[first.index], words: said.length }];
      });
      const words = Math.max(0, ...found.map((f) => f.words));
      if (words > (best?.words ?? 0)) best = { words, found: found.filter((f) => f.words === words) };
    }
  return best && best.found.length <= MOST_PLACES ? best.found[0] : null;
}
