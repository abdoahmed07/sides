/**
 * "Test me": a random spot in what you've memorized. You get its first words and carry on from there.
 * Pure, so it can be tested.
 */
import type { QuranIndex } from "@/core/quran";
import { ayahWords, fold } from "./match";
import type { Missed } from "./missed";

/** The ayahs to recite, and how many of their first words are given. */
export type Spot = { ayahs: number[]; given: number };

/** Words given, at least; more when several of your ayahs begin alike (يا أيها الذين آمنوا)… */
const GIVEN = 3;
/** …but at most this many: ayahs that only differ later on aren't asked. */
const MOST_GIVEN = 6;
/** How much there is to recite: about half a page… */
const LINES = 7;
/** …or at least this, where the surah (or what you've memorized) ends sooner. */
const FEW_LINES = 3;

/** How often you're asked one of the places you got wrong last time, while there are any. */
const MISSED = 0.5;

/** Every spot you can be asked: the ayahs you've memorized whose first words are enough to tell which one it is. */
export function spotsIn(q: QuranIndex, text: string[], memorized: number[]): Spot[] {
  const have = new Set(memorized);
  const words = new Map([...have].map((a) => [a, ayahWords(text[a]).map(fold)]));
  const opening = (a: number, n: number) => words.get(a)!.slice(0, n).join(" ");
  /** How many of your ayahs begin with these words. */
  const begin = new Map<string, number>();
  for (const [a, ws] of words) for (let n = 1; n <= Math.min(MOST_GIVEN, ws.length); n++) begin.set(opening(a, n), (begin.get(opening(a, n)) ?? 0) + 1);
  const spots: Spot[] = [];
  for (const [a, ws] of words) {
    const most = Math.min(MOST_GIVEN, ws.length);
    let given = Math.min(GIVEN, ws.length);
    while (given <= most && begin.get(opening(a, given)) !== 1) given++;
    if (given > most) continue;
    const ayahs = [a];
    for (let next = a + 1; have.has(next); next++) {
      if (q.linesOf(ayahs) >= (q.surahOf[next] === q.surahOf[next - 1] ? LINES : FEW_LINES)) break;
      ayahs.push(next);
    }
    if (ayahs.length > 1 || ws.length > given) spots.push({ ayahs, given });
  }
  const long = spots.filter((s) => q.linesOf(s.ayahs) >= FEW_LINES);
  return long.length ? long : spots;
}

/**
 * One of them at random: first the page, so a page of short ayahs doesn't come up more often than others, and
 * one you haven't been asked yet (`asked`) while there are any left. About half the time it's one with a word you
 * got wrong last time (`missed`).
 */
export function pickSpot(q: QuranIndex, spots: Spot[], asked: ReadonlySet<number>, missed: Missed = {}, random: () => number = Math.random): Spot | null {
  const pageOf = (s: Spot) => q.pageOf[s.ayahs[0]];
  const wrong = Object.keys(missed).map((place) => place.split(":").map(Number));
  // (A word that's given isn't asked.)
  const again = (s: Spot) => wrong.some(([ayah, word]) => s.ayahs.includes(ayah) && (ayah !== s.ayahs[0] || word >= s.given));
  const fresh = spots.filter((s) => !asked.has(pageOf(s)));
  let from = fresh.length ? fresh : spots;
  if (random() < MISSED && from.some(again)) from = from.filter(again);
  const pages = [...new Set(from.map(pageOf))];
  const page = pages[Math.floor(random() * pages.length)];
  const here = from.filter((s) => pageOf(s) === page);
  return here[Math.floor(random() * here.length)] ?? null;
}
