/**
 * Mixing up two ayahs that go alike: you're in one (2:120) and go on as in another (2:145). It's noticed from
 * what was heard: a few words in a row that are in another ayah you know, and not all of them the page's.
 * Practising then takes you through both places (practice.ts). Pure, so it can be tested.
 *
 * Tested on your own recitations (170 phrases): it found the 12 places where you did this, and nothing else, with
 * 218 ayahs of Al-Baqarah known or all of it. In 60 ayahs said right by reciters it found none.
 */
import { align, ayahWords, isAround, placesOf, wordFits } from "./match";

/** Words in a row from another ayah that tell you went into it. */
const RUN = 3;
/** An ayah at most this far on or back is the likely one… */
const NEAR = 5;
/** …and one further away isn't, when the words are in more ayahs than this (يا أيها الذين آمنوا)… */
const MOST_PLACES = 2;
/** …or only the last of them isn't the page's: many ayahs end alike (فأولئك هم الظالمون). */
const FROM_FAR = 2;
/** You may say up to this many words again before you go on. */
const AGAIN = 3;

/** Words in order, and the ayah each is from. */
export type Words = { words: string[]; ayahs: number[] };

export function wordsOf(text: string[], ayahs: Iterable<number>): Words {
  const each = [...ayahs].flatMap((a) => ayahWords(text[a]).map((w) => [w, a] as const));
  return { words: each.map(([w]) => w), ayahs: each.map(([, a]) => a) };
}

export type MixUp = {
  /** Where you left the page: the first of its words you didn't say. */
  at: number;
  /** The ayah you went into. */
  ayah: number;
  /** The page's words you said right in the phrase before that. */
  said: number[];
  /** You were back on the page before the phrase ended. */
  back: boolean;
};

/** Some heard words that are a stretch of your ayahs, word for word. */
type Run = [heard: number, word: number][];

/**
 * The mix-up in a phrase, if there is one. `from`: the page's word you were at; `mine`: the ayahs you know, in
 * order; `known`: every word of the Quran (`quranWords`).
 */
export function mixUp(heard: string[], from: number, page: Words, mine: Words, known: Set<string>): MixUp | null {
  let again = Math.min(AGAIN, from, heard.length);
  while (again && !heard.slice(0, again).every((w, k) => wordFits(page.words[from - again + k], w, known))) again--;
  const { statuses, rest = 0 } = align(page.words, heard.slice(again), from, { known, stopped: "pause" });
  /** The heard words that are the page's, and which of its words they are. */
  const onPage = new Map(heard.slice(0, again).map((_, k) => [k, from - again + k]));
  for (const s of statuses) if (s.status === "correct") onPage.set(again + s.heard, s.index);

  const near = (ayah: number, at: number) => Math.abs(ayah - page.ayahs[at]) <= NEAR;
  /** Where a run leaves the page: its first word that isn't the page's, the page's word there, and the ayah it goes into. */
  const leaving = (run: Run) => {
    const left = run.findIndex(([h]) => !onPage.has(h));
    if (left < 0) return null;
    const [h, word] = run[left];
    const at = Math.max(from, ...[...onPage].filter(([k]) => k < h).map(([, i]) => i + 1));
    return at < page.words.length ? { h, at, left, ayah: mine.ayahs[word] } : null;
  };
  /** By the heard word you left the page with: the longest runs through it, and the ayahs they're in. */
  const found = new Map<number, { at: number; words: number; ayahs: Set<number> }>();
  /** The heard word with which you went to another ayah of this recitation: where you are isn't known from there on. */
  let moved = Infinity;
  /** The runs up to each heard word, by the last word of your ayahs in them. */
  const ends: Map<number, Run>[] = [];
  for (let j = 0; j < heard.length - rest; j++) {
    const now = new Map<number, Run>();
    const goOn = (places: Set<number>, before: Map<number, Run> | undefined) => {
      for (const i of places) {
        const run: Run = [...(before?.get(i - 1) ?? []), [j, i]];
        if (run.length > (now.get(i)?.length ?? 0)) now.set(i, run);
      }
    };
    goOn(placesOf(mine.words, heard[j]), ends[j - 1]);
    if (j) goOn(placesOf(mine.words, heard[j - 1], heard[j]), ends[j - 2]);
    ends.push(now);
    const runs = [...now.values()].filter((run) => run.length >= RUN && !run.every(([h]) => isAround(heard[h])));
    // Words of the ayah you're in, said again, are the page's too.
    for (const run of runs) {
      const x = leaving(run);
      if (x && x.ayah === page.ayahs[x.at])
        for (const [h, word] of run) if (!onPage.has(h) && mine.ayahs[word] === x.ayah) onPage.set(h, page.ayahs.indexOf(x.ayah) + word - mine.ayahs.indexOf(x.ayah));
    }
    for (const run of runs) {
      const x = leaving(run);
      if (!x) continue;
      const { h, at, left, ayah } = x;
      // Not gone into from words of the page, another ayah of this recitation is you going back (or skipping ahead),
      // and the one after the last is you going on past the end of a part: also when it's like one elsewhere.
      if (!left && (page.ayahs.includes(ayah) || (at > 0 && ayah === page.ayahs[at - 1] + 1))) moved = Math.min(moved, h);
      if (run.length - left < FROM_FAR && !near(ayah, at)) continue;
      const was = found.get(h);
      if (!was || run.length > was.words) found.set(h, { at, words: run.length, ayahs: new Set([ayah]) });
      else if (run.length === was.words) was.ayahs.add(ayah);
    }
  }
  const [best] = [...found]
    .filter(([h, f]) => h < moved && (f.ayahs.size <= MOST_PLACES || [...f.ayahs].some((a) => near(a, f.at))))
    .sort(([, a], [, b]) => b.words - a.words);
  if (!best) return null;
  const [h, { at, ayahs }] = best;
  // In more than one ayah: the one closest by.
  const here = page.ayahs[at];
  const [ayah] = [...ayahs].sort((a, b) => Math.abs(a - here) - Math.abs(b - here));
  // Two of the page's words in a row after it: you were back (one, like مِن, may be chance).
  const after = [...onPage].filter(([k]) => k > h).sort(([a], [b]) => a - b);
  const back = after.some(([k, i], n) => n > 0 && i === after[n - 1][1] + 1 && k - after[n - 1][0] <= 2);
  return { at, ayah, said: [...onPage].filter(([k]) => k < h).map(([, i]) => i), back };
}
