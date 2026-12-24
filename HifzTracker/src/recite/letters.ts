/**
 * Checking a recitation against the page, letter by letter, on the phone itself.
 *
 * A small Quran model runs in the browser (ear.ts). For each moment of a phrase, 25 a second, it says how likely
 * each letter is. A phrase is lined up with the page's letters from where you are, and every letter the page has
 * and you didn't say, or the other way round, costs. One letter that's surely another makes a word wrong.
 *
 * It follows a recitation the way the Mac's model does (`FrameHearing`, frames.ts), with two differences:
 *  - Reciting fast, you go back a few words or skip some without a pause: a phrase may jump back and ahead.
 *  - The model was taught whole ayahs. In a phrase with parts of two it may write nothing for one of them, so it
 *    hears a phrase in short pieces (phone-speech.ts), and doubtful words once more on their own (`doubts`).
 *    A word any of these heard right is right.
 *
 * Tested on 357 ayahs said right by ordinary people from many countries, into their phones: 0.8% of their words were
 * flagged. (Of a professional reciter's, phone dictation gets one in five wrong; this next to none.) Of words changed
 * on the page for others it catches every very different one and every one left out, and nine in ten of those one or
 * two letters off. On your own recitations (fast and quiet, 1,566 words) it flags 4%, more than half of them really
 * said differently.
 *
 * A word really said wrong is harder than one changed on the page: the model knows the Quran by heart, and often writes
 * the ayah's word all the same. In 291 recordings with somebody else's word put in where they stop, it caught 26 there,
 * and took 122 for right.
 */
import { FrameHearing, PLACE, RIGHT, type Fit, type Frames } from "./frames";

/** Moments a second. */
export const MOMENTS = 25;

/** Tokens that aren't letters: a pause, and the break between two words. */
const PAUSE = "<blk>";
const BREAK = "▁";
/** After a letter: it may be missing (see `spell`). */
const MAYBE = "?";
/** The model writes the mushaf's letters without marks, and these as one. */
const SAME: Record<string, string> = { أ: "ا", إ: "ا", آ: "ا", ٱ: "ا", ئ: "ي", ؤ: "و" };
/** Letters said in two ways: ة as ه at a stop and ت going on, ى as ا or, in some words, ي. */
const EITHER: Record<string, string[]> = { ة: ["ه", "ت"], ى: ["ي", "ا"] };

/** What a letter that isn't the one heard costs at most, per moment: surely another is no worse than very likely another. */
const MOST = 4;
/** A word this far off or further is wrong: just less than one letter that's surely another. */
const WRONG = 3.8;
/** What skipping words inside a phrase costs, and each further one; and going back to say some again. */
const SKIP = 5;
const SKIP_MORE = 0.7;
const AGAIN = 3;
const AGAIN_MORE = 0.2;
const jumpCost = (from: number, to: number) => (from < to ? SKIP + SKIP_MORE * (to - from - 2) : AGAIN + AGAIN_MORE * (from - to));
/** At most this many words skipped, or gone back, at once. */
const JUMP = 12;
/** A phrase further off than this for each letter heard isn't the page. */
const NOT_THE_PAGE = 0.75;
/**
 * Another word than the page's comes at most this long after the last right one (0.6 s: the pause that ends a phrase), and
 * is heard this surely (a log-probability). Or nearly, when a second hearing has just the same word.
 */
const AT_ONCE = 15;
const SURELY = -0.05;
const NEARLY = -0.2;
/** Or both hearings have something this far from the page there (two letters and more), a scrap of a word, say. */
const FAR = 10;
/** After a word gone past, one right word this long shows you did go on there. Shorter ones, or after more words, it takes two. */
const LONG_WORD = 4;
/**
 * Moments a letter takes at least (0.09 s). Where the sound ends, the model may go on with the ayah by itself, faster than
 * that: words it wrote so weren't said. (Of 1,100 last words really said, one was that fast.)
 */
const FASTEST = 2.25;
/**
 * While you're still reciting, it may write the next five words into one you draw out. So all the last words together have
 * to take half as long for each letter as yours do, or this long. (Of 619 words recited slowly none shows too early, and
 * a word shows 0.1 to 0.4 s later for it.)
 */
const FASTEST_YET = 3.5;
/** The words around a doubtful one that a second hearing of it may have, too. */
const AROUND = 4;
/**
 * Your voice isn't clear enough when the model is less sure than this of the letters it heard best in your latest phrases
 * (see `sureness`). Four of other people's clips: -0.14 at the worst; the least clear 6% of your own, very quiet or fast.
 */
const UNCLEAR = -0.22;

/**
 * A word of the page → the letters to look for, as the model spells it (the mushaf's letters, without marks):
 * ٱلْكِتَـٰبَ = الكتب. Letters that aren't said come with a "?" (قَالُوا۟, and the alif of ٱ said joined to the word before).
 */
export function spell(word: string): string[] {
  const letters = word
    .replace(/([\u0627\u0648-\u064A])[\u06DF\u06E0]/g, "$1?") // marked silent: أُو۟لَـٰٓئِكَ, أَنَا۠
    .replace(/\u0671/g, "\u0671?")
    .replace(/\u0648\u0670/g, "\u0648?\u0670") // ٱلصَّلَوٰةَ: the و is an alif
    .replace(/[\u0640\u064B-\u065F\u0670\u06D6-\u06ED]/g, "");
  return (letters.match(/[\u0621-\u064A\u0671]\??/g) ?? []).map((c) => (SAME[c[0]] ?? c[0]) + c.slice(1));
}

/**
 * A word said in a phrase: which one, from which moment to which, and how far off it was (0: exactly the page's letters).
 * `sofar`: how far off the phrase is up to its end, per letter heard.
 */
type Said = { index: number; from: number; to: number; off: number; sofar: number };
/** A phrase lined up with the page: the words in the order they were said (`fit`'s best way), and how far off it is per letter heard. */
type LinedUp = { said: Said[]; off: number };

/**
 * Lines a phrase up with the words `from`…`to` of the page. It may begin at a word for which `cost` gives a number
 * (≥ 0, what beginning there costs) and end after any word. Null: nothing of these words was said.
 */
export function lineUp(f: Frames, letters: string[][], from: number, to: number, cost: (word: number) => number | null): LinedUp | null {
  const V = f.tokens.length;
  const T = f.frames;
  const id = new Map(f.tokens.map((t, i) => [t, i] as const));
  const pause = id.get(PAUSE)!;
  const wordBreak = id.get(BREAK)!;
  // Every letter position of the words, as one of a few kinds of letter (the same kind shares its numbers).
  const kinds = new Map<string, number>();
  const kindIds: number[][] = [];
  const kind: number[] = [];
  const maybe: boolean[] = [];
  const wordAt: number[] = [];
  /** Each word's place in the page, and its first and last letter position. */
  const index: number[] = [];
  const first: number[] = [];
  const last: number[] = [];
  for (let k = from; k < to; k++) {
    if (!letters[k].length) continue;
    first.push(kind.length);
    for (const c of letters[k]) {
      if (!kinds.has(c)) {
        kinds.set(c, kindIds.length);
        const ids = (EITHER[c[0]] ?? [c[0]]).flatMap((l) => id.get(l) ?? []);
        kindIds.push(c.endsWith(MAYBE) ? [...ids, pause, wordBreak] : ids);
      }
      kind.push(kinds.get(c)!);
      maybe.push(c.endsWith(MAYBE));
      wordAt.push(index.length);
    }
    last.push(kind.length - 1);
    index.push(k);
  }
  const N = kind.length;
  const W = index.length;
  const K = kindIds.length;
  if (!N || !T) return null;

  // At each moment: what each kind of letter costs, and a pause (0: just what was heard best).
  const letterCost = new Float32Array(T * K);
  const pauseCost = new Float32Array(T);
  const isBreak = new Uint8Array(T);
  const isLetter = new Uint8Array(T);
  let heard = 0;
  for (let t = 0; t < T; t++) {
    const row = f.lp.subarray(t * V, t * V + V);
    let best = 0;
    for (let i = 1; i < V; i++) if (row[i] > row[best]) best = i;
    const costOf = (ids: number[]) => {
      let sum = 0;
      for (const i of ids) sum += Math.exp(row[i] - row[best]);
      return sum > 0 ? Math.min(MOST, Math.max(0, -Math.log(sum))) : MOST;
    };
    pauseCost[t] = costOf([pause, wordBreak]);
    if (best === wordBreak) isBreak[t] = 1;
    else if (best !== pause) heard += isLetter[t] = 1;
    for (let j = 0; j < K; j++) letterCost[t * K + j] = costOf(kindIds[j]);
  }

  // The cheapest way through. States: a pause, letter 1, a pause, letter 2, …, letter N, a pause.
  const S = 2 * N + 1;
  /** How each state was reached: 0 stayed, 1 from the one before, 2 from two before, 3 began here, 4 from another word (`jumped`). */
  const how = new Uint8Array(T * S);
  const jumped = new Int16Array(T * W);
  /** Whether each word was left from the pause after it, not its last letter. */
  const paused = new Uint8Array(T * W);
  let now = new Float32Array(S).fill(Infinity);
  let next = new Float32Array(S);
  const starts = index.flatMap((k, w): [number, number][] => {
    const c = cost(k);
    return c === null ? [] : [[w, c]];
  });
  if (!starts.length) return null;
  const left = new Float32Array(W);
  /** What it cost up to each moment, when a word's last letter was said there. */
  const ended = new Float32Array(T * W);
  let before = 0;
  for (let t = 0; t < T; t++) {
    if (t) {
      for (let s = 0; s < S; s++) {
        let c = now[s];
        let h = 0;
        if (s && now[s - 1] < c) {
          c = now[s - 1];
          h = 1;
        }
        // Straight from one letter to the next, without a pause between, when they're different letters.
        if (s & 1 && s > 2 && kind[(s - 1) >> 1] !== kind[(s - 3) >> 1] && now[s - 2] < c) {
          c = now[s - 2];
          h = 2;
        }
        next[s] = c;
        how[t * S + s] = h;
      }
      for (let w = 0; w < W; w++) {
        const letter = now[2 * last[w] + 1];
        const pauseAfter = now[2 * last[w] + 2];
        paused[t * W + w] = pauseAfter < letter ? 1 : 0;
        left[w] = Math.min(letter, pauseAfter);
      }
      for (let w = 0; w < W; w++) {
        let c = Infinity;
        let u = -1;
        for (let v = Math.max(0, w - JUMP - 1); v < w - 1; v++) {
          const x = left[v] + jumpCost(v, w);
          if (x < c) {
            c = x;
            u = v;
          }
        }
        for (let v = w; v < Math.min(W, w + JUMP); v++) {
          const x = left[v] + jumpCost(v, w);
          if (x < c) {
            c = x;
            u = v;
          }
        }
        const s = 2 * first[w] + 1;
        if (c < next[s]) {
          next[s] = c;
          how[t * S + s] = 4;
          jumped[t * W + w] = u;
        }
      }
      for (let s = 0; s < S; s++) next[s] += s & 1 ? letterCost[t * K + kind[(s - 1) >> 1]] : pauseCost[t];
    } else next.fill(Infinity);
    // Beginning now: what came before was something else (a cough, the end of the phrase before), taken as pauses.
    for (const [w, c] of starts) {
      const s = 2 * first[w];
      const asPause = before + pauseCost[t] + c;
      if (asPause < next[s]) {
        next[s] = asPause;
        how[t * S + s] = 3;
      }
      const asLetter = before + letterCost[t * K + kind[first[w]]] + c;
      if (asLetter < next[s + 1]) {
        next[s + 1] = asLetter;
        how[t * S + s + 1] = 3;
      }
    }
    before += pauseCost[t];
    [now, next] = [next, now];
    for (let w = 0; w < W; w++) ended[t * W + w] = now[2 * last[w] + 1];
  }
  let end = -1;
  for (const i of last) for (const s of [2 * i + 1, 2 * i + 2]) if (end < 0 || now[s] < now[end]) end = s;
  if (now[end] === Infinity) return null;

  // Back along it from a moment: each time a word was said, and what each moment cost.
  const back = (from: number, state: number, cost: number): { said: Said[]; costs: Float32Array } => {
    const said: Said[] = [];
    const costs = pauseCost.slice();
    let word: Said | null = null;
    let s = state;
    /** What it cost until moment `t`, and the letters heard until then. */
    let until = cost;
    let letterCount = isLetter.subarray(0, from + 1).reduce((n, l) => n + l, 0);
    for (let t = from; t >= 0; t--) {
      const i = (s - 1) >> 1;
      if (s & 1) {
        costs[t] = maybe[i] ? 0 : letterCost[t * K + kind[i]];
        const k = index[wordAt[i]];
        if (!word || word.index !== k) {
          word = { index: k, from: t, to: t, off: 0, sofar: until / Math.max(1, letterCount) };
          said.push(word);
        }
        word.from = t;
      }
      until -= costs[t];
      letterCount -= isLetter[t];
      const h = how[t * S + s];
      if (h === 3) break;
      if (h === 4) {
        const u = jumped[t * W + wordAt[i]];
        until -= jumpCost(u, wordAt[i]);
        word = null;
        s = 2 * last[u] + 1 + paused[t * W + u];
      } else s -= h;
    }
    return { said: said.reverse(), costs };
  };
  /** The first `n` words of it, the last one ending where it was heard best: what comes after it (a breath, an echo, another word) isn't held against it. */
  const upTo = (way: ReturnType<typeof back>, n: number) => {
    const { index: k, from } = way.said[n - 1];
    const w = index.indexOf(k);
    let to = from;
    for (let t = from; t < T; t++) if (ended[t * W + w] < ended[to * W + w] + 0.5) to = t;
    const short = back(to, 2 * last[w] + 1, ended[to * W + w]);
    return short.said.length === n ? short : { ...way, said: way.said.slice(0, n) };
  };
  let way = back(T - 1, end, now[end]);
  if (!way.said.length) return null;
  way = upTo(way, way.said.length);
  /** How many moments its words from `a` up to `b` took for each letter. */
  const pace = ({ said }: typeof way, a: number, b = said.length) =>
    (Math.min(said[b - 1].to, f.stopped ?? T) - (said[a - 1]?.to ?? 0)) /
    said.slice(a, b).reduce((n, w) => n + letters[w.index].filter((c) => !c.endsWith(MAYBE)).length, 0);
  if (f.going) {
    // (What came two seconds ago or more, you surely said.)
    const yours = way.said.findLastIndex((w) => w.to < T - 2 * MOMENTS) + 1;
    const least = yours ? Math.min(FASTEST_YET, pace(way, 0, yours) / 2) : FASTEST_YET;
    const ahead = way.said.findIndex((_, j) => pace(way, j) < least);
    if (ahead === 0) return null;
    if (ahead > 0) way = upTo(way, ahead);
  } else while (way.said.length > 1 && pace(way, way.said.length - 1) < FASTEST) way = upTo(way, way.said.length - 1);
  const { said, costs } = way;

  // Letters heard between two words belong to the one they were said with (without a break between): وَإِيَّاكَ isn't إِيَّاكَ.
  for (const w of said) for (let t = w.from; t <= w.to; t++) w.off += costs[t];
  for (let j = 0; j <= said.length; j++) {
    const a = said[j - 1] as Said | undefined;
    const b = said[j] as Said | undefined;
    const x = a ? a.to + 1 : 0;
    const y = b ? b.from : T;
    let breaks = 0;
    const ends = [y, x - 1];
    for (let t = x; t < y; t++)
      if (isBreak[t]) {
        if (!breaks++) ends[0] = t;
        ends[1] = t;
      }
    // No break: to the nearer one. (Nor after the last word: what comes there is the next one's beginning.)
    if (!breaks) {
      const middle = a && b ? (x + y) / 2 : a ? x : y;
      ends[0] = a ? middle : x;
      ends[1] = b ? middle - 1 : y;
      if (!a) ends[1] = x - 1;
    }
    for (let t = x; t < y; t++) {
      if (a && t < ends[0]) a.off += costs[t];
      else if (b && t > ends[1]) b.off += costs[t];
    }
  }
  return { said, off: now[end] / Math.max(1, heard) };
}

/** A word written in a phrase: its letters, those said until your voice stopped, the moments it's written in, and how sure the model was of it. */
type Written = { text: string; said: string; from: number; to: number; sure: number };

/** The words written in a phrase. (`begin`: the phrase's moment it begins at, when it's a piece of one.) */
function wordsIn({ lp, frames, tokens }: Frames, begin: number, stopped = Infinity): Written[] {
  const words: (Written & { best: number[] })[] = [];
  let was = PAUSE;
  let on = false;
  for (let t = 0; t < frames; t++) {
    const row = lp.subarray(t * tokens.length, (t + 1) * tokens.length);
    const best = Math.max(...row);
    const c = tokens[row.indexOf(best)];
    if (c === BREAK) on = false;
    else if (c !== PAUSE) {
      if (!on) words.push({ text: "", said: "", from: begin + t, to: 0, sure: 0, best: [] });
      on = true;
      const word = words[words.length - 1];
      if (c !== was) {
        word.text += c;
        word.best.push(best);
        if (begin + t <= stopped + 1) word.said += c;
      }
      word.best[word.best.length - 1] = Math.max(best, word.best[word.best.length - 1]);
      word.to = begin + t;
    }
    was = c;
  }
  return words.map(({ best, ...word }) => ({ ...word, sure: best.reduce((a, b) => a + b, 0) / best.length }));
}

/** What it costs to hear a word in these moments of a phrase (`WRONG`: a letter off). */
function costIn({ lp, frames, tokens }: Frames, letters: string[], from: number, to: number): number {
  const [a, b] = [Math.max(0, from), Math.min(frames, to)];
  const piece = { lp: lp.subarray(a * tokens.length, b * tokens.length), frames: b - a, tokens };
  const x = b > a && lineUp(piece, [letters], 0, 1, () => 0);
  return x ? x.off * Math.max(1, lettersIn(piece, 0)) : Infinity;
}

/** Whether what was written is this word of the page, or a beginning of it. */
function begins(written: string, word: string[]): boolean {
  const rest = word.reduceRight((after, c) => `(?:[${(EITHER[c[0]] ?? [c[0]]).join("")}]${c.endsWith(MAYBE) ? "?" : ""}${after})?`, "");
  return new RegExp(`^${rest}$`).test(written);
}

/** How many moments of a phrase, from one on, a letter was heard best. */
function lettersIn({ lp, frames, tokens }: Frames, from: number): number {
  let n = 0;
  for (let t = from; t < frames; t++) {
    const row = lp.subarray(t * tokens.length, (t + 1) * tokens.length);
    const best = tokens[row.indexOf(Math.max(...row))];
    if (best !== PAUSE && best !== BREAK) n++;
  }
  return n;
}

/** Words said, in parts: one word of the page after another. */
function inParts(said: Said[]): Said[][] {
  const parts: Said[][] = [];
  for (const [i, w] of said.entries()) {
    if (i && w.index === said[i - 1].index + 1) parts[parts.length - 1].push(w);
    else parts.push([w]);
  }
  return parts;
}

/** A word's score, on `FrameHearing`'s scale: 0 is exactly what was heard, and down to -1 (`RIGHT`) it's right. */
const score = (w: Said) => -w.off / WRONG;

/** Words that weren't heard right in a phrase, and from which moment to which they'd be. */
export type Doubt = { from: number; to: number; at: [from: number, to: number] };

export class LetterHearing extends FrameHearing {
  /** Phrases lined up, and where from (each is asked for several times). */
  private readonly lined = new WeakMap<Frames, { from: number; begun: boolean; page: LinedUp | null }>();

  protected spell(word: string) {
    return spell(word);
  }

  protected get done() {
    return 0.2 * MOMENTS;
  }

  protected get unclearAt() {
    return UNCLEAR;
  }

  /** `repeats`: it begins with the end of the phrase before, some words back. */
  protected cost(k: number, repeats = false): number {
    const ahead = k - this.pointer;
    // Not started yet: you may begin anywhere on the way (a little further costs a little).
    return this.begun ? Math.min(20, Math.max(0, ahead, repeats ? 0 : -ahead - 3)) : 0.05 * ahead;
  }

  /** The ways a phrase was heard that are the page's, lined up from where you are: the best fitting one first. */
  private hearings(f: Frames): { f: Frames; said: Said[]; off: number }[] {
    const { whole } = f;
    return [f, ...(f.also ?? [])]
      .flatMap((g) => {
        const { pointer: from, begun } = this;
        let was = this.lined.get(g);
        if (was?.from !== from || was.begun !== begun) this.lined.set(g, (was = { from, begun, page: this.lineUp(g, whole) }));
        return was.page ? [{ f: g, ...was.page }] : [];
      })
      .sort((a, b) => a.off - b.off);
  }

  /** Lines a phrase up from where you are, without words that only something else in it sounded like. */
  private lineUp(f: Frames, whole?: Frames["whole"]): LinedUp | null {
    const repeats = !!whole?.[0];
    const from = this.begun ? Math.max(0, this.pointer - (repeats ? 2 : 1) * JUMP) : this.pointer;
    const x = lineUp(f, this.letters, from, this.reach(), (k) => this.cost(k, repeats));
    if (!x) return null;
    if (x.off > NOT_THE_PAGE) {
      // You may have said it right from where you are, and then a wrong word: what came before that is the page's.
      const n = x.said.findLastIndex((w) => score(w) >= RIGHT && w.sofar <= NOT_THE_PAGE) + 1;
      if (f.going || n < 2 || x.said[0].index > this.pointer || x.said.slice(0, n).flatMap((w) => this.letters[w.index]).length < PLACE) return null;
      x.said.length = n;
      x.off = x.said[n - 1].sofar;
    }
    if (whole) {
      // At a cut, a word that wasn't heard right is judged in the phrase where it's whole. So is what comes after it, or
      // after words left out: of a word cut off, the model may write the one it expects.
      const middle = (w: Said) => (w.from + w.to) / 2;
      const end = x.said.findIndex((w, i) => middle(w) > whole[1] && (score(w) < RIGHT || (i > 0 && w.index > x.said[i - 1].index + 1)));
      x.said = (end < 0 ? x.said : x.said.slice(0, end)).filter((w) => middle(w) >= whole[0] || score(w) >= RIGHT);
      if (!x.said.length) return null;
    }
    // Words gone past need words after them that were surely said. (And one short word at the end that was said before
    // isn't you going back, but the next word badly heard.)
    const said: Said[] = [];
    let reached = this.pointer - 1;
    const parts = inParts(x.said);
    for (const [i, part] of parts.entries()) {
      const right = part.filter((w) => score(w) >= RIGHT);
      const past = part[0].index - reached - 1;
      const sure = right.length > 1 || (right.length === 1 && past < 2 && this.letters[right[0].index].length >= LONG_WORD);
      if (!sure && (past > 0 || (past < 0 && i && i === parts.length - 1))) continue;
      said.push(...part);
      reached = Math.max(reached, part[part.length - 1].index);
    }
    return said.length ? { said, off: x.off } : null;
  }

  /** A phrase lined up with the page: each word's best score, in every way it was heard. */
  protected fitPhrase(f: Frames): Fit | null {
    const all = this.hearings(f);
    if (!all.length) return null;
    const scores = new Map<number, number>();
    const add = (k: number, s: number) => scores.set(k, Math.max(scores.get(k) ?? -Infinity, s));
    for (const { said } of all)
      for (const part of inParts(said)) {
        // Words further on weren't said if another hearing has you still saying one before them: a word drawn out.
        const [{ index, from, to }] = part;
        if (all.some((h) => h.said.some((w) => w.index < index - 1 && w.from < from && w.to > to && score(w) >= RIGHT))) continue;
        for (const w of part) add(w.index, score(w));
      }
    const last = Math.max(...scores.keys());
    for (const { frames, from, to } of f.again ?? [])
      for (const w of lineUp(frames, this.letters, Math.max(0, from - AROUND), Math.min(this.letters.length, to + AROUND + 1), () => 0)?.said ?? [])
        // (After the last word said it only adds one that's right: what was left there may have been no word.)
        if (scores.has(w.index) || (w.index >= from && w.index <= to && (w.index < last || score(w) >= RIGHT))) add(w.index, score(w));
    if (![...scores.values()].some((s) => s >= RIGHT)) return null;
    const words = [...scores].map(([index, s]) => ({ index, score: s })).sort((a, b) => a.index - b.index);
    const { f: best, said, off } = all[0];
    let after = best.frames - 1 - said[said.length - 1].to;
    // After the last word you said right, only the next one can be wrong, and only if it was surely another word. (If not,
    // it waits for the next phrase.)
    const { index } = words.findLast((w) => w.score >= RIGHT)!;
    const next = words.find((w) => w.index > index);
    const another = !f.going && this.saidAnother(f, index);
    if (next || another) {
      words.length = words.findLastIndex((w) => w.index <= index) + 1;
      if (another || next!.index === index + 1) words.push({ index: index + 1, score: next?.index === index + 1 ? next.score : -Infinity });
      after = another ? this.done : 0;
    }
    return { words, first: words[0].index, last: words[words.length - 1].index, cover: 1, before: said[0].from, after, likely: -off };
  }

  /**
   * Whether you surely said another word than the page's after `last`, the last one you said right: a word of the Quran,
   * said right after it, that a second hearing has nearer to that word than to the page's; or anything far from the page's
   * in both. (If not, you may have only begun the word, or it was something else: a breath, somebody talking.)
   */
  private saidAnother(f: Frames, last: number): boolean {
    const page = this.letters[last + 1];
    if (!page?.length) return false;
    const stopped = f.stopped ?? f.frames;
    const all = this.hearings(f).map(({ f: frames, said }) => ({ frames, said, begin: 0 }));
    all.push(...(f.again ?? []).map(({ frames, begin }) => ({ frames, said: all[0].said, begin })));
    // Far from any part of the page it may be: the next words as far as you got, or the last ones again (or an echo of them).
    // Its first three seconds are enough to know, and quick on a phone when you went on into another ayah.
    const again = this.letters.slice(Math.max(0, last - 2), last + 1).flat().length;
    const around = this.letters.slice(Math.max(0, last - 2), last + 5).flat();
    const far = all.map(({ frames, said, begin }) => {
      const to = said.findLast((w) => w.index === last && score(w) >= RIGHT)?.to ?? Infinity;
      const words = wordsIn(frames, begin, stopped).filter((w) => w.from > to && w.from <= stopped);
      if (!words.length || words[0].from > to + AT_ONCE) return false;
      if (Math.min(stopped, words[words.length - 1].to) - to < FASTEST * words.reduce((n, w) => n + w.said.length, 0)) return false;
      const [a, b] = [to + 1 - begin, Math.min(Math.round(stopped) + 2, to + 3 * MOMENTS) - begin];
      return around.every((_, end) => around.slice(0, Math.min(again, end) + 1).every((_, from) => costIn(frames, around.slice(from, end + 1), a, b) >= FAR));
    });
    if (far[0] && far.lastIndexOf(true) > 0 && !(f.whole && f.whole[1] < stopped)) return true;
    const echoes = this.letters[last].map((_, i, word) => word.slice(i));
    return all.some((one) => {
      const before = one.said.findLast((w) => w.index === last && score(w) >= RIGHT);
      const word = before && wordsIn(one.frames, one.begin, stopped).find((w) => w.from > before.to);
      if (!word || word.sure < NEARLY || word.from > Math.min(stopped, before.to + AT_ONCE)) return false;
      const { text, said, from, to } = word;
      if (text.length < 3 || !this.isWord(text) || [page, ...echoes].some((w) => begins(text, w))) return false;
      // Cut short, the model may have finished it by itself; and it may go on by itself, faster than anyone recites.
      if (said.length < 0.6 * text.length && begins(said, page)) return false;
      if (Math.min(to, stopped) - before.to < FASTEST * text.length || (from + to) / 2 > (f.whole?.[1] ?? Infinity)) return false;
      return all.some(({ frames, begin }) => {
        const [a, b] = [from - 2 - begin, to + 3 - begin];
        if (frames === one.frames || a < -4 || b > frames.frames + 4) return false;
        const cost = costIn(frames, [...text], a, b);
        const nearer = costIn(frames, page, a, b) - cost;
        return word.sure >= SURELY ? cost <= text.length && nearer >= WRONG : cost <= 1 && nearer >= 2 * WRONG;
      });
    });
  }

  /** (What isn't the page's, `lineUp` leaves out.) */
  protected isPage(): boolean {
    return true;
  }

  /**
   * The words of a phrase that weren't heard right, to listen to once more before it's settled (none: all of it was right).
   * Null: it isn't the page's, as far as was heard.
   */
  doubts(f: Frames): Doubt[] | null {
    const page = this.fitPhrase(f);
    if (!page) return null;
    const { said } = this.hearings(f)[0];
    const right = new Set(page.words.filter((w) => w.score >= RIGHT).map((w) => w.index));
    const out: Doubt[] = [];
    for (let k = this.begun ? Math.min(this.pointer, page.first) : page.first; k <= page.last; k++) {
      // (Marking mistakes, one stays a mistake.)
      if (right.has(k) || (this.strict ? this.settled.has(k) : this.settled.get(k) === "correct")) continue;
      const from = k;
      while (k < page.last && !right.has(k + 1)) k++;
      const inside = said.filter((w) => w.index >= from && w.index <= k);
      // Not said at all: between the words around them.
      const at = inside.length
        ? [Math.min(...inside.map((w) => w.from)), Math.max(...inside.map((w) => w.to))]
        : [said.findLast((w) => w.index < from)?.to ?? 0, said.find((w) => w.index > k)?.from ?? f.frames];
      out.push({ from, to: k, at: [Math.min(...at), Math.max(...at)] });
    }
    // Letters after the last word that fit nothing: the next one, badly heard?
    const next = page.last + 1;
    const rest = said[said.length - 1].to + 1;
    if (next >= this.pointer && next < this.letters.length && (f.whole?.[1] ?? Infinity) > f.frames && lettersIn(f, rest) > 1) out.push({ from: next, to: next, at: [rest, f.frames - 1] });
    return out;
  }
}
