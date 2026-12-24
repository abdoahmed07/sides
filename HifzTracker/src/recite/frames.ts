/**
 * Checking a recitation against the page, letter by letter: the dashboard edition's way (on the Mac).
 *
 * The Quran model there (scripts/hear-server.mjs) doesn't just write down what it heard: for each moment of
 * a phrase, 60 a second, it says how likely each letter is. Each phrase is lined up with the page's letters from
 * where you are (CTC alignment: every letter takes at least one moment, in order, with pauses between), and each
 * word gets a score: how far, per moment, the page's letters are from the letters the model heard best there.
 * A word said right scores close to 0; another word in its place, well below.
 *
 * Whisper hears each phrase too, as a second opinion: a word either of them heard right counts as right
 * (`secondOpinion`). Other voices in the room confuse each model in different places. So a mistake isn't
 * sure until Whisper has had its say: until then it shows as right (`checking`, reveal.ts).
 *
 * Tested on 17 of your own recitations (1,608 words). At normal loudness it flags 23 of 1,006 words, and 22 of those
 * were really said differently (the other one: people talking in the room). Said quietly, on a phone: 15 of 602, about
 * 5 of them really. There the phone's filter for calls has taken out the soft letters, which no rule here can bring
 * back (hearing the phrase again at other speeds, or averaging those, didn't help either). Of words swapped on the
 * page for others, it catches 99% of very different ones and 81% of close ones; said quietly, 93% and 53%.
 * The phone edition follows what the phone writes instead (hearing.ts); both tell the recite screen the
 * same things.
 */
import type { HearingEvents, Settled } from "./hearing";
import { align, fold, LOOSE_SCORE } from "./match";
import type { MixUp } from "./mixed";
import type { Live } from "./reveal";
import { heardWords } from "./webspeech";

/**
 * What the model heard in a phrase: `lp`, frames × tokens log-probabilities; `tokens`, what each one is.
 * `voice`: when your voice began and ended in it (seconds since the microphone started), for a whole phrase.
 * From the phone's own model (letters.ts) there may be more: `also`, the same phrase heard another way, and `again`,
 * what it heard listening once more to the words it wasn't sure of. `whole`: the phrase was cut from a longer flow, and
 * between these moments its words are whole; the others are whole in the phrase before or after it. `stopped`: the moment
 * your voice stopped (none: it goes on to the end). `going`: you're still saying it.
 */
export type Frames = {
  lp: Float32Array;
  frames: number;
  tokens: string[];
  voice?: [from: number, to: number];
  also?: Frames[];
  again?: Again[];
  whole?: [from: number, to: number];
  stopped?: number;
  going?: boolean;
};
/** A second hearing of a small piece of a phrase, for the words `from`…`to` of the page. `begin`: the moment of the phrase it begins at. */
export type Again = { frames: Frames; from: number; to: number; begin: number };

/**
 * How far off a word may be and still count as said right: this much on average (log-probability per moment),
 * and more the less sure the model is of what it heard in the phrase (you recite quietly, others are talking)…
 */
const OFF = 0.4;
const UNSURE = 3;
const MOST_OFF = 1;
/**
 * …and so may each letter's worth of it (this many moments, 0.13 s), as if the word were no longer than 0.3 s: one
 * letter said as another, or one too many, gets lost in a long word's average.
 */
const LETTER = 8;
const SHORT = 19;
/** A word's score is how much of that it used up: 0 is exactly what was heard, and at -1 it still counts as said right. */
export const RIGHT = -1;
/** The last word of a live check shows only when this close (it may be cut off mid-word), or right and done. */
const SURE = -0.25;
/** Moments (0.2 s) after a phrase's last word that show you've finished it. */
const DONE = 12;
/** Moments (2.5 s) of a first phrase by which a start further on is found: if not, it's the surah's opening letters. */
const OPENING = 150;
/** The letters of the words that show you started further on, at least: two short ones may be anything. */
export const PLACE = 6;
/** A phrase may begin this many words back from where you are: a word said again, or the end of the last phrase. */
const BACK = 3;
/** At least this share of the letters heard in a phrase must be the page's, or it's something else (a cough, the isti'adha). */
const PAGE = 0.5;
/** How much likelier a phrase has to be as the page's words than as other words, to be the page's (log-probability). */
const CLEARLY = 1.5;
/** How far back a phrase may begin at all (saying a part again). */
const FAR_BACK = 12;
/** What going on further ahead than expected (a skipped word) or further back costs, per word (for so many words at most). */
const JUMP = 2;
const FAR = 20;
/**
 * Seconds of silence before a word that are more than a breath: you had to think of it. Of the 144 pauses in
 * your own recitations, 125 were shorter; the places you got stuck were all longer.
 */
export const LONG_STOP = 3;

/**
 * Your voice isn't clear enough when the model is less sure than this of the letters it heard best (their
 * log-probability: 0 is sure) in your latest phrases. Your own recitations: -0.01 to -0.07, with others
 * talking -0.15, and two said very quietly -0.20 to -0.29.
 */
const UNCLEAR = -0.18;
/** How many phrases that is, and the least one of them counts (a cough isn't your voice). */
const LATEST = 4;
const LEAST_SURE = -0.4;

/** Tokens that aren't letters: pauses, word breaks, harakat and the mushaf's small signs. */
const BLANK = ["<pad>", "<blk>", "|", "▁", "-", "<s>", "</s>", "<unk>", "\u0640", "\u064B", "\u064C", "\u064D", "\u064E", "\u064F", "\u0650", "\u0651", "\u0652", "\u0670", "\u0653", "\u06E5", "\u06E6"];
const ALIF = ["ا", "أ", "إ", "آ", "ٱ", "\u0670"];
const HAMZA = ["ء", "أ", "إ", "ؤ", "ئ", "آ"];
/** The model's letters that count for a letter of the page (spellings differ: hamza seats, ة/ه/ت, ى/ي/ا). */
const SETS: Record<string, string[]> = {
  ا: ALIF,
  ٱ: ALIF,
  أ: [...ALIF, ...HAMZA],
  إ: [...ALIF, ...HAMZA],
  آ: [...ALIF, ...HAMZA],
  ء: HAMZA,
  ؤ: [...HAMZA, "و"],
  ئ: [...HAMZA, "ي", "ى"],
  ي: ["ي", "ى", "ئ", "ۦ"],
  ى: ["ي", "ى", "ئ", "ۦ"],
  "\u0649\u0670": ["ى", ...ALIF],
  // The alif of ًا isn't a letter of its own: said quietly or short, it comes out as a fatha.
  "\u0627\u0670": ["ى", ...ALIF, "\u064E", "\u064B"],
  و: ["و", "ؤ", "ۥ"],
  ة: ["ة", "ه", "ت"],
  ت: ["ت", "ة"],
  ه: ["ه", "ة"],
  // Said very quietly, a ح comes out as a خ (and then a ق sounds nearer to the model: سَبْحًا was heard as سَبْقًا).
  ح: ["ح", "خ"],
  "\u0635\u06DC": ["س", "ص"],
};
/** After a letter: the model may leave it out (see `lettersOf`). */
const MAYBE = "?";

/**
 * Stands for a surah's opening letters (الٓمٓ), said by the letters' names, which the model writes every which
 * way: whatever it heard best there fits, at a cost per moment (so the page's own letters come first, even
 * with a word said wrong among them).
 */
const ANY = "*";
const ANY_COST = -2;

/**
 * A word of the page → the letters to look for, as the model spells it (plain Arabic), without harakat and signs:
 * ٱلصَّلَوٰةَ = الصلاة, ذَٰلِكَ = ذالك. Letters that aren't said, or that only one of the spellings has, come with a
 * "?" (قَالُوا۟ = قالو, شَيْـًٔا = شيئا, إِبْرَٰهِـۧمَ = إبراهيم): heard or not, they're right.
 */
export function lettersOf(word: string): string[] {
  const w = word
    .replace(/\u0648\u0670/g, "\u0627") // وٰ = ا, while وَٰ is a و and then ا (أَزْوَٰجًا)
    .replace(/(\u0671\u0644)\u0651/, "$1\u0644?") // ٱلَّيْلِ = الليل
    .replace(/([\u0627\u0648-\u064A])[\u06DF\u06E0]/g, "$1?") // marked silent: أُو۟لَـٰٓئِكَ, أَنَا۠
    .replace(/\u0649\u0650(?=[\u06D6-\u06ED]*$)/, "\u0649\u064A?") // يُحْىِ = يحيي
    .replace(/\u06E5/g, "\u0648?") // small letters: دَاوُۥدَ = داوود
    .replace(/[\u06E6\u06E7]/g, "\u064A?")
    .replace(/\u06E8/g, "\u0646?")
    .replace(/\u0635[\u06DC\u06E3]/g, "\u0635\u06DC") // بَصْۜطَةً = بسطة
    .replace(/[\u0640\u064B-\u0653\u0656-\u065F\u06D6-\u06DB\u06DD-\u06ED]/g, "")
    .replace(/\u0654|\u0621(?=[\u0627\u0670])/g, "\u0621?") // a hamza on a stroke, and ءا = آ
    .replace(/(?<!\u0649)\u0670/g, "\u0627") // the dagger alif: ا
    .replace(/\u0627$/, /\u064B\u06E2?\u0627$/.test(word) ? "\u0627\u0670" : "\u0649\u0670"); // at the end, ا or ى (رَءَا = رأى), or the alif of ًا
  const letters = w.match(/[\u0649\u0627]\u0670|\u0635\u06DC|[\u0621-\u064A\u0671]\??/g) ?? [];
  // The opening letters are the only words of the Quran written without harakat.
  return letters.length && !/[\u064B-\u0652]/.test(word) ? [ANY] : letters;
}

/**
 * One phrase lined up with the page: the words it covered, in order, with their scores, how much of what
 * was heard they explain (the share of its letters heard within them), the moments before the first word and
 * after the last one, and how likely the phrase is this way (log-probability, with what beginning there costs).
 */
export type Fit = {
  words: { index: number; score: number }[];
  first: number;
  last: number;
  cover: number;
  before: number;
  after: number;
  likely: number;
};

function logSumExp(row: Float32Array, ids: number[]): number {
  let m = -Infinity;
  for (const i of ids) if (row[i] > m) m = row[i];
  if (m === -Infinity) return m;
  let s = 0;
  for (const i of ids) s += Math.exp(row[i] - m);
  return m + Math.log(s);
}

/**
 * Lines a phrase up with the words `from`…`to` of the page. It may begin at a word for which `cost` gives
 * a number (≤ 0, added to how well it fits) and end after any word. Null: no word with letters there.
 */
export function fit(f: Frames, letters: string[][], from: number, to: number, cost: (word: number) => number | null): Fit | null {
  const index = new Map(f.tokens.map((t, i) => [t, i] as const));
  const idsOf = (cs: string[]) => cs.map((c) => index.get(c)).filter((i): i is number => i !== undefined);
  const blank = idsOf(BLANK);
  // Each letter position of the words, as one of a few kinds of letter (the same kind shares its numbers).
  const kinds = new Map<string, number>();
  const kindIds: (number[] | null)[] = [];
  const pos: number[] = [];
  const maybe: boolean[] = [];
  const wordOf: number[] = [];
  const firstPos = new Map<number, number>();
  const lastPos = new Map<number, number>();
  for (let k = from; k < to; k++)
    for (const c of letters[k]) {
      if (!kinds.has(c)) {
        kinds.set(c, kindIds.length);
        // A letter the model doesn't write fits anything, like the opening letters.
        const letter = c.replace(MAYBE, "");
        const ids = c === ANY ? [] : idsOf(SETS[letter] ?? [letter]);
        kindIds.push(ids.length ? (c === letter ? ids : [...ids, ...blank]) : null);
      }
      if (!firstPos.has(k)) firstPos.set(k, pos.length);
      lastPos.set(k, pos.length);
      pos.push(kinds.get(c)!);
      maybe.push(c.endsWith(MAYBE));
      wordOf.push(k);
    }
  const N = pos.length;
  if (!N) return null;
  const T = f.frames;
  const V = f.tokens.length;
  const K = kindIds.length;
  const E = new Float64Array(T * K);
  const B = new Float64Array(T);
  const best = new Float64Array(T);
  /** Whether the model heard a letter best (not a pause or a haraka). */
  const heardLetter = new Uint8Array(T);
  let sure = 0;
  let all = 0;
  const pauseIds = new Set(blank);
  for (let t = 0; t < T; t++) {
    const row = f.lp.subarray(t * V, t * V + V);
    let m = 0;
    for (let i = 1; i < V; i++) if (row[i] > row[m]) m = i;
    best[t] = row[m];
    heardLetter[t] = pauseIds.has(m) ? 0 : 1;
    if (heardLetter[t]) {
      sure += best[t];
      all++;
    }
    B[t] = logSumExp(row, blank);
    for (let j = 0; j < K; j++) {
      const ids = kindIds[j];
      E[t * K + j] = ids ? logSumExp(row, ids) : Math.max(B[t], best[t] + ANY_COST);
    }
  }
  // States: a pause, letter 1, a pause, letter 2, …, letter N, a pause.
  const S = 2 * N + 1;
  const emit = (s: number, t: number) => (s % 2 ? E[t * K + pos[(s - 1) / 2]] : B[t]);
  const starts: [state: number, cost: number][] = [];
  for (const [k, i] of firstPos) {
    const c = cost(k);
    if (c !== null) starts.push([2 * i, c]);
  }
  if (!starts.length) return null;
  // How each state was reached: 0 stayed, 1 from the one before, 2 from two before, 3 began here.
  const back = new Uint8Array(T * S);
  let dp = new Float64Array(S).fill(-Infinity);
  let next = new Float64Array(S);
  let pauses = 0;
  for (let t = 0; t < T; t++) {
    if (t > 0) {
      for (let s = 0; s < S; s++) {
        let v = dp[s];
        let how = 0;
        if (s >= 1 && dp[s - 1] > v) {
          v = dp[s - 1];
          how = 1;
        }
        // Straight from one letter to the next, without a pause between, when they're different letters.
        if (s % 2 === 1 && s >= 3 && pos[(s - 1) / 2] !== pos[(s - 3) / 2] && dp[s - 2] > v) {
          v = dp[s - 2];
          how = 2;
        }
        next[s] = v + emit(s, t);
        back[t * S + s] = how;
      }
    } else next.fill(-Infinity);
    // Beginning now: what came before was something else (a cough, the isti'adha), taken as pauses.
    for (const [s, c] of starts) {
      const pause = pauses + B[t] + c;
      if (pause > next[s]) {
        next[s] = pause;
        back[t * S + s] = 3;
      }
      const letter = pauses + emit(s + 1, t) + c;
      if (letter > next[s + 1]) {
        next[s + 1] = letter;
        back[t * S + s + 1] = 3;
      }
    }
    pauses += B[t];
    [dp, next] = [next, dp];
  }
  // It ends after any word (on its last letter, or the pause after it).
  let end = -1;
  for (const i of lastPos.values())
    for (const s of [2 * i + 1, 2 * i + 2]) if (end < 0 || dp[s] > dp[end]) end = s;
  const likely = dp[end];
  const span = new Map<number, [number, number]>();
  const got = new Float64Array(T);
  /** Moments that don't count on their own: a letter that may be missing, and the pause a letter needs before the same one again. */
  const spare = new Uint8Array(T);
  let s = end;
  for (let t = T - 1; t >= 0; t--) {
    got[t] = emit(s, t);
    spare[t] = (s % 2 ? maybe[(s - 1) / 2] : pos[s / 2 - 1] === pos[s / 2]) ? 1 : 0;
    if (s % 2) {
      const k = wordOf[(s - 1) / 2];
      const sp = span.get(k);
      span.set(k, sp ? [t, sp[1]] : [t, t]);
    }
    const how = back[t * S + s];
    if (how === 3) {
      for (let u = 0; u < t; u++) got[u] = B[u];
      break;
    }
    s -= how;
  }
  const off = Math.min(MOST_OFF, OFF - UNSURE * (all ? sure / all : 0));
  const words = [...span.keys()]
    .sort((a, b) => a - b)
    .map((k) => {
      const [a, b] = span.get(k)!;
      const less = Array.from({ length: b - a + 1 }, (_, j) => got[a + j] - best[a + j]);
      const total = (xs: number[]) => xs.reduce((sum, x) => sum + x, 0);
      const letter = less.map((x, j) => (spare[a + j] ? 0 : x));
      const worst = Math.min(...letter.map((_, j) => total(letter.slice(j, j + LETTER))));
      // The opening letters can't be checked letter by letter: said at all, they count.
      const score = letters[k][0] === ANY ? 0 : Math.min(total(less) / less.length, worst / SHORT) / off;
      return { index: k, score };
    });
  if (!words.length) return null;
  const first = words[0].index;
  const last = words[words.length - 1].index;
  const before = span.get(first)![0];
  const until = span.get(last)![1];
  let inside = 0;
  for (let t = before; t <= until; t++) inside += heardLetter[t];
  return { words, first, last, cover: all ? inside / all : 1, before, after: T - 1 - until, likely };
}

/** How sure the model was of the letters it heard best in a phrase, on average (0: sure). */
export function sureness({ lp, frames, tokens }: Frames): number {
  const pauses = new Set(BLANK.map((t) => tokens.indexOf(t)));
  let sum = 0;
  let n = 0;
  for (let t = 0; t < frames; t++) {
    const row = lp.subarray(t * tokens.length, (t + 1) * tokens.length);
    let best = 0;
    for (let i = 1; i < row.length; i++) if (row[i] > row[best]) best = i;
    if (pauses.has(best)) continue;
    sum += row[best];
    n++;
  }
  return n ? sum / n : 0;
}

/**
 * Follows a recitation phrase by phrase (see the top). It does what `Hearing` does for the phone's text.
 * Whisper's text for each phrase comes a little later, as a second opinion (`secondOpinion`).
 */
export class FrameHearing {
  pointer: number;
  begun = false;
  start: number | null = null;
  protected readonly letters: string[][];
  /** The page's words last to first: what you surely didn't say, to compare a phrase with (`isPage`). */
  private readonly backwards: string[][];
  /** Each word's best score so far (said again, the better one counts). */
  private readonly best = new Map<number, number>();
  /** What each settled word was settled as. */
  protected readonly settled = new Map<number, Settled>();
  /** The phrase being said: each word's best score in its live looks so far (see `hearFrames`). */
  private readonly looks = new Map<number, number>();
  /** Mistakes of phrases whose second opinion is still to come: shown as right until it's in. */
  private readonly checking = new Set<number>();
  /** The word at which you last went into another ayah (see `untilLeft`). */
  private leftAt = -2;
  /** How sure the model was of each of your latest phrases (`sureness`). */
  private sure: number[] = [];
  /** When you last said something of the page (null: not since the microphone started)… */
  private saidTo: number | null = null;
  /** …and the seconds you've been silent since your last new word. */
  private silent = 0;

  constructor(
    private readonly expected: string[],
    /** Every word of the Quran (`quranWords`), for reading Whisper's text (see `align`). */
    private readonly known: Set<string>,
    /** Where to look for you when you aren't where you were (reciting page by page: the end of the next page). */
    private readonly searchEnd: (from: number) => number,
    private readonly on: HearingEvents,
    from = 0,
    /** Marking mistakes: a word you got wrong stays wrong, even when you say it again right. */
    protected readonly strict = false,
  ) {
    this.letters = expected.map((word) => this.spell(word));
    this.backwards = this.letters.filter((l) => l.length && l[0] !== ANY).reverse();
    this.pointer = from;
  }

  /** Whether it's a word of the Quran (without marks). */
  protected isWord(text: string): boolean {
    return this.known.has(fold(text));
  }

  /** A word's letters as the model spells them. */
  protected spell(word: string): string[] {
    return lettersOf(word);
  }

  /** Moments after a phrase's last word that show you've finished it: a breath or a pause. */
  protected get done(): number {
    return DONE;
  }

  /** Whether you're hard to hear (you recite quietly, or others are talking). */
  get unclear(): boolean {
    return this.sure.length === LATEST && this.sure.reduce((a, b) => a + b) / LATEST < this.unclearAt;
  }
  protected get unclearAt(): number {
    return UNCLEAR;
  }

  /** How far ahead you may be (and, not started yet, begin). */
  protected reach(): number {
    return Math.min(this.letters.length, Math.max(this.pointer + 1, this.searchEnd(this.pointer)));
  }

  /**
   * Whether to show a live look's words while your first phrase is still going, before it's sure where you
   * started. Going on from the words shown so far: yes. At the portion's start (the usual place) too, a word
   * on its own once it's surely that one. Anywhere else it takes two words heard right that are nowhere else
   * you might be, and more than were shown so far (those were a mistake then, and go). The opening letters
   * don't count: they fit anything (`OPENING`).
   */
  private placed(words: Fit["words"]): boolean {
    if (!words.length) return false;
    const [first, last] = [words[0].index, words[words.length - 1].index];
    const shown = [...this.looks.keys()];
    if (shown.length && first <= Math.max(...shown) + BACK && last >= Math.min(...shown) - BACK) return true;
    if (!shown.length && first === this.pointer && (last > first || (words[0].score >= SURE && this.letters[first][0] !== ANY))) return true;
    const right = words.filter((w) => w.score >= RIGHT && this.letters[w.index][0] !== ANY).map((w) => w.index);
    if (right.length < 2 || right.flatMap((k) => this.letters[k]).length < PLACE || right.length <= [...this.looks.values()].filter((score) => score >= RIGHT).length) return false;
    const [a, n] = [right[0], right[right.length - 1] - right[0] + 1];
    const said = (k: number) => this.letters.slice(k, k + n).join(" ");
    for (let k = this.pointer; k + n <= this.reach(); k++) if (k !== a && said(k) === said(a)) return false;
    this.looks.clear();
    return true;
  }

  /** What it costs a phrase to begin at word `k`, further on than where you are or far back (added to how likely it is). */
  protected cost(k: number): number {
    const ahead = k - this.pointer;
    // Not started yet: you may begin anywhere on the way (a little further costs a little).
    if (!this.begun) return -0.1 * ahead;
    return -JUMP * Math.min(FAR, Math.max(0, ahead, -ahead - BACK));
  }

  protected fitPhrase(f: Frames): Fit | null {
    return fit(f, this.letters, this.begun ? Math.max(0, this.pointer - FAR_BACK) : this.pointer, this.reach(), (k) => this.cost(k));
  }

  /**
   * Whether a phrase is the page's at all, or something else (a cough, the isti'adha, people around you). Most of its
   * letters must be the page's. Going on from where you are, hearing its words right says so (but for a last one
   * that may be cut off). Otherwise it must be clearly likelier as those words than as any of the page's words in
   * backward order, which you surely didn't say. So it can tell when no word is heard right, too (you recite very
   * quietly). Going on past words not said takes two words heard right: a short noise can sound like one word.
   */
  protected isPage(f: Frames, page: Fit): boolean {
    const right = page.words.map((w) => w.score >= RIGHT);
    // From where you are, or where the looks at this phrase so far took you.
    const on = page.first <= Math.max(this.pointer, ...[...this.looks.keys()].map((k) => k + 1));
    if (page.cover < PAGE || (!on && right.filter(Boolean).length < 2)) return false;
    if (this.begun && on && right.every((r, j) => r || (j > 0 && j === right.length - 1))) return true;
    const first = this.letters[page.first];
    // Any sound fits the opening letters.
    if (first[0] === ANY) return true;
    const said = { ...f, lp: f.lp.subarray(page.before * f.tokens.length), frames: f.frames - page.before };
    const these = fit(said, this.letters, page.first, page.last + 1, (k) => (k === page.first ? this.cost(k) : null));
    // Words that begin alike would fit as well.
    const others = fit(said, this.backwards, 0, this.backwards.length, (k) => (this.backwards[k].join() === first.join() ? null : 0));
    return !these || !others || these.likely - others.likely >= CLEARLY;
  }

  /**
   * A phrase in which you went into another ayah and stayed there (mixed.ts): only what you said before that is
   * the page's, and the word you left at is a mistake. (The other ayah has words that sound like some further on:
   * lined up with the page whole, the phrase would take you there.)
   */
  private untilLeft(left: MixUp, page: Fit | null): Fit | null {
    const scores = new Map(page?.words.map((w) => [w.index, w.score]));
    // Letter by letter is surer than the text: words surely said right are the page's (مُصَدِّقٌ, written مصدقا),
    // and if the rest was right too, you never left.
    let at = left.at;
    while (scores.get(at)! >= SURE) at++;
    if (at > left.at && page!.words.every((w) => w.index < at || w.score >= RIGHT)) return page;
    // So were you back by the end, when its last two words are right (the text may have them otherwise).
    const end = page?.words.slice(-2) ?? [];
    if (end.length === 2 && end.every((w) => w.index > at && w.score >= RIGHT)) return page;
    const first = Math.min(at, page?.first ?? at, ...left.said);
    // Still in the other ayah since the last phrase: that's one mistake, not one for each phrase.
    if (first === at && (!this.begun || at === this.leftAt + 1)) return null;
    this.leftAt = at;
    const words = Array.from({ length: at - first + 1 }, (_, k) => first + k).map((index) => ({
      index,
      score: index === at ? -Infinity : (scores.get(index) ?? (left.said.includes(index) ? 0 : -Infinity)),
    }));
    return { words, first, last: at, cover: 1, before: 0, after: this.done, likely: 0 };
  }

  /**
   * A phrase, or (`final` false) the part of one said so far, for a live look. A final phrase settles its
   * words, except a last word not heard right that you didn't stop after: it may be cut off, so the next
   * phrase checks it again. For a final phrase it returns what to do with Whisper's text for it, when that
   * comes.
   */
  hearFrames(f: Frames, text: string, final: boolean): ((secondOpinion: string) => void) | undefined {
    const fitted = this.fitPhrase(f);
    const page = fitted && this.isPage(f, fitted) ? fitted : null;
    if (!final) {
      // Each look hears the last seconds of the phrase so far (model-speech.ts), and may line the words it
      // heard before up a little differently. A word shown stays shown (with its best score) until the
      // phrase is settled, so the words on screen don't vanish and come back. The last word of a look counts
      // only when it's surely complete.
      const words = page ? page.words.filter((w, j) => j < page.words.length - 1 || w.score >= SURE || (w.score >= RIGHT && page.after >= this.done)) : [];
      if (this.begun || this.placed(words)) for (const w of words) this.looks.set(w.index, Math.max(this.looks.get(w.index) ?? -Infinity, w.score));
      else if (!this.looks.size && f.frames >= OPENING && this.letters[this.pointer]?.[0] === ANY) this.looks.set(this.pointer, 0);
      this.on.live?.(this.view());
      return;
    }
    this.looks.clear();
    const heard = heardWords(text);
    if (heard.length > 1) this.sure = [...this.sure, Math.max(LEAST_SURE, sureness(f))].slice(-LATEST);
    // Whisper's text is lined up from where this phrase began (or where you were).
    const began = page && (!this.begun || page.first < this.pointer) ? page.first : this.pointer;
    const left = this.begun || page ? this.on.elsewhere?.(heard, began) : null;
    const r = left && !left.back ? this.untilLeft(left, page) : page;
    // The phrase's mistakes, sure once Whisper has had its say (called with "" if it heard nothing).
    const held: number[] = [];
    const rescue = (t: string) => {
      const was = this.pointer;
      this.secondOpinion(t, began, held);
      // New words only Whisper heard: what you've been silent for counts from them.
      if (this.pointer > was && f.voice) {
        this.saidTo = Math.max(this.saidTo ?? 0, f.voice[1]);
        this.silent = 0;
      }
      if (!left && this.begun) this.on.elsewhere?.(heardWords(t), began);
      let sure = false;
      for (const k of held) sure = this.checking.delete(k) || sure;
      if (sure) this.on.live?.(this.view());
    };
    if (!r) {
      this.on.live?.(this.view());
      this.on.trace?.("not-the-page", text);
      return rescue;
    }
    if (f.voice) {
      if (this.saidTo !== null) this.silent += Math.max(0, f.voice[0] - this.saidTo);
      this.saidTo = f.voice[1];
    }
    const updates: [number, Settled][] = [];
    const set = (k: number, status: Settled) => {
      if (this.settled.get(k) === status) return;
      this.settled.set(k, status);
      updates.push([k, status]);
    };
    if (!this.begun && r.first !== this.pointer) {
      this.start = r.first;
      this.on.start?.(r.first);
    }
    let next = this.pointer;
    /** The next word of the page. */
    let at = this.begun ? this.pointer : r.first;
    for (const [j, w] of r.words.entries()) {
      // Words gone past without being said: skipped (or wrong, if they were heard but not right).
      for (; at < w.index; at++) if (!this.settled.has(at)) set(at, this.best.has(at) ? "wrong" : "skipped");
      at = Math.max(at, w.index + 1);
      const score = Math.max(this.best.get(w.index) ?? -Infinity, w.score);
      this.best.set(w.index, score);
      // A mistake you stopped on shows at once; a cut-off last word waits for the next phrase.
      const done = j < r.words.length - 1 || r.after >= this.done;
      next = Math.max(next, score >= RIGHT || done ? w.index + 1 : w.index);
      // Marking mistakes, saying a word again doesn't take back a mistake made on it (you still go on from it).
      const was = this.settled.get(w.index);
      if (this.strict && was && was !== "correct") continue;
      if (score >= RIGHT) set(w.index, "correct");
      else if (done || was) set(w.index, "wrong");
    }
    this.begun = true;
    this.on.trace?.("frames", {
      from: this.pointer,
      words: r.words.map((w) => `${w.index}:${w.score.toFixed(2)}`).join(" "),
      next,
    });
    if (next > this.pointer) {
      // A long stop before the first word you hadn't said yet. (Words gone past are marked as skipped instead.)
      if (this.silent >= LONG_STOP && r.first <= this.pointer) this.on.stopped?.(this.pointer);
      this.silent = 0;
    }
    this.pointer = next;
    for (const [k, status] of updates)
      if (status !== "correct") {
        held.push(k);
        this.checking.add(k);
      }
    this.on.live?.(this.view());
    if (updates.length) this.on.statuses(updates);
    const said = text.split(/\s+/).filter(Boolean);
    if (said.length) this.on.said?.(said);
    return rescue;
  }

  /**
   * Whisper's text for a phrase, lined up with the page from word `from`. The words it heard right there count as
   * right: those flagged, and those after where the letter model got to, one after another from where you are (you
   * go on from them). It never turns a word wrong. Marking mistakes, it only takes back the mistakes of its own
   * phrase (`flagged`): one of yours said again later stays a mistake.
   */
  private secondOpinion(text: string, from: number, flagged: number[]) {
    const heard = heardWords(text);
    if (!heard.length) return;
    const { statuses } = align(this.expected, heard, from, { known: this.known, stopped: "pause" });
    const right = new Set(statuses.filter((s) => s.status === "correct" && s.score > LOOSE_SCORE).map((s) => s.index));
    const updates: [number, Settled][] = [];
    const turn = (k: number) => {
      this.best.set(k, 0);
      this.settled.set(k, "correct");
      updates.push([k, "correct"]);
    };
    for (const k of right)
      if ((this.settled.get(k) === "wrong" || this.settled.get(k) === "skipped") && (!this.strict || flagged.includes(k))) turn(k);
    while (right.has(this.pointer) && !this.settled.has(this.pointer)) {
      turn(this.pointer);
      this.pointer++;
      this.begun = true;
    }
    if (!updates.length) return;
    this.on.trace?.("second-opinion-right", updates.map(([k]) => k));
    this.on.statuses(updates);
  }

  /** You finished (`end`): a last word still waiting for the next phrase is a mistake now. A pause needs nothing (each phrase is settled when it ends). */
  settle(end: boolean): string[] {
    if (!end) return [];
    this.checking.clear();
    this.on.live?.(null);
    const k = this.pointer;
    if (end && this.best.has(k) && !this.settled.has(k)) {
      this.settled.set(k, "wrong");
      this.on.statuses([[k, "wrong"]]);
    }
    return [];
  }

  /** The microphone starts (again): its clock starts over. */
  newSession() {
    this.saidTo = null;
    this.silent = 0;
    this.sure = [];
  }
  sessionEnded() {}

  /** You say you said a word right: it's right, and you go on from it. */
  markRight(index: number) {
    this.best.set(index, 0);
    this.settled.set(index, "correct");
    this.on.trace?.("marked-right", index);
    this.on.statuses([[index, "correct"]]);
    this.pointer = Math.max(this.pointer, index + 1);
  }

  /**
   * For the screen: the phrase being said (each word's best score in its looks), and mistakes not sure yet. A few
   * words gone past that no look heard (said too quietly) are like ones heard wrong: they don't hold up the next ones.
   */
  private view(): Live | null {
    if (!this.looks.size && !this.checking.size) return null;
    const seen = [...this.looks].sort(([a], [b]) => a - b);
    const words = seen.flatMap(([index, score], j): [number, number][] => {
      const from = j ? seen[j - 1][0] + 1 : this.begun ? this.pointer : index;
      const missed = index - from <= BACK ? Array.from({ length: Math.max(0, index - from) }, (_, k): [number, number] => [from + k, -Infinity]) : [];
      return [...missed, [index, score]];
    });
    const start = this.begun ? undefined : words.find(([, score]) => score >= RIGHT)?.[0];
    return {
      ...(start !== undefined && { start }),
      statuses: words.map(([index, score], heard) => ({ index, status: score >= RIGHT ? "correct" : "wrong", score: 1, heard })),
      heard: words.length,
      // A word a look heard wrong isn't sure either (the whole phrase, and Whisper, may hear it right), unless
      // it's settled already: a mistake shown stays shown while you say it again.
      checking: [...this.checking, ...words.filter(([index, score]) => score < RIGHT && !this.settled.has(index)).map(([index]) => index)],
    };
  }
}
