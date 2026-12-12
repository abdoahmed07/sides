/**
 * Checking a recitation against the page, letter by letter: the dashboard edition's way (on the Mac).
 *
 * The Quran model there (scripts/hear-server.mjs) doesn't just write down what it heard: for every 20 ms of
 * a phrase it says how likely each letter is. Each phrase is lined up with the page's letters from where you
 * are (CTC alignment: every letter takes at least one moment, in order, with pauses between), and each word
 * gets a score: how far, per moment, the page's letters are from the letters the model heard best there.
 * A word said right scores close to 0; another word in its place, well below.
 *
 * Whisper hears each phrase too, as a second opinion: a word either of them heard right counts as right
 * (`secondOpinion`). Other voices in the room confuse each model in different places. So a mistake isn't
 * sure until Whisper has had its say: until then it shows as right (`checking`, reveal.ts).
 *
 * Tested on your own recitation of 2:1–2:16 (163 words, 20 phrases): the letter model alone flagged 4 words
 * you said, 2 with Whisper's opinion (Whisper's text alone, followed by hearing.ts: 12). In a room with
 * others talking (2:1–2:9, 73 words): 17 alone, 8 with Whisper's opinion. Of words swapped on the page for
 * others, it catches 39 of 40 very different ones and 32 of 40 close ones (33 without Whisper's opinion).
 * The phone edition follows what the phone writes instead (hearing.ts); both tell the recite screen the
 * same things.
 */
import type { HearingEvents, Settled } from "./hearing";
import { align, LOOSE_SCORE } from "./match";
import type { Live } from "./reveal";
import { heardWords } from "./webspeech";

/**
 * What the model heard in a phrase: `lp`, frames × tokens log-probabilities; `tokens`, what each one is.
 * `voice`: when your voice began and ended in it (seconds since the microphone started), for a whole phrase.
 */
export type Frames = { lp: Float32Array; frames: number; tokens: string[]; voice?: [from: number, to: number] };

/** The score a word needs to count as said right (log-probability per moment; 0 is exactly what was heard). */
export const RIGHT = -0.4;
/** The last word of a live check shows only when this close (it may be cut off mid-word), or right and done. */
const SURE = -0.1;
/** Moments (0.2 s) after a phrase's last word that show you've finished it: a breath or a pause. */
const DONE = 10;
/** Moments (2.5 s) of a first phrase by which a start further on is found: if not, it's the surah's opening letters. */
const OPENING = 125;
/** A phrase may begin this many words back from where you are: a word said again, or the end of the last phrase. */
const BACK = 3;
/** At least this share of the letters heard in a phrase must be the page's, or it's something else (a cough, the isti'adha). */
const PAGE = 0.5;
/** How far back a phrase may begin at all (saying a part again). */
const FAR_BACK = 12;
/** What going on further ahead than expected (a skipped word) or further back costs, per word. */
const JUMP = 1;
/**
 * Seconds of silence before a word that are more than a breath: you had to think of it. Of the 144 pauses in
 * your own recitations, 125 were shorter; the places you got stuck were all longer.
 */
export const LONG_STOP = 3;

/** Tokens that aren't letters: pauses, word breaks, harakat and the mushaf's small signs. */
const BLANK = ["<pad>", "|", "-", "<s>", "</s>", "<unk>", "\u0640", "\u064B", "\u064C", "\u064D", "\u064E", "\u064F", "\u0650", "\u0651", "\u0652", "\u0670", "\u0653", "\u06E5", "\u06E6"];
const ALIF = ["ا", "أ", "إ", "آ", "ٱ", "\u0670"];
/** The model's letters that count for a letter of the page (spellings differ: hamza seats, ة/ه, ى/ي). */
const SETS: Record<string, string[]> = {
  ا: ALIF,
  ٱ: ALIF,
  إ: ALIF,
  آ: ALIF,
  أ: [...ALIF, "ء"],
  ء: ["ء", "أ", "إ", "ؤ", "ئ", "آ"],
  ؤ: ["ؤ", "ء", "و"],
  ئ: ["ئ", "ء", "ي", "ى"],
  ي: ["ي", "ى", "ئ", "ۦ"],
  ى: ["ي", "ى", "ئ", "ۦ"],
  و: ["و", "ؤ", "ۥ"],
  ة: ["ة", "ه", "ت"],
  ه: ["ه", "ة"],
};

/**
 * Stands for a surah's opening letters (الٓمٓ), said by the letters' names, which the model writes every which
 * way: whatever it heard best there fits, at a cost per moment (so the page's own letters come first, even
 * with a word said wrong among them).
 */
const ANY = "*";
const ANY_COST = -2;

/**
 * A word of the page → the letters to look for: the mushaf's spelling as it's said (ٱلصَّلَوٰةَ = الصلاة,
 * ذَٰلِكَ = ذالك, ءَامَنُوا۟ = آمنوا), without harakat and signs.
 */
export function lettersOf(word: string): string[] {
  const w = word
    .replace(/[\u064B-\u065F]/g, "")
    .replace(/\u0648\u0670/g, "\u0627") // وٰ = ا
    .replace(/\u0649\u0670/g, "\u0649") // ىٰ = ى
    .replace(/\u0670/g, "\u0627") // the dagger alif: ا
    .replace(/[\u06D6-\u06ED\u0640]/g, "")
    .replace(/\u0621\u0627/g, "\u0627"); // ءا = آ
  const letters = [...w].filter((c) => /[\u0621-\u064A\u0671]/.test(c));
  // The opening letters are the only words of the Quran written without harakat.
  return letters.length && !/[\u064B-\u0652]/.test(word) ? [ANY] : letters;
}

/**
 * One phrase lined up with the page: the words it covered, in order, with their scores, how much of what
 * was heard they explain (the share of its letters heard within them), and the moments after the last word.
 */
export type Fit = { words: { index: number; score: number }[]; first: number; last: number; cover: number; after: number };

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
  const wordOf: number[] = [];
  const firstPos = new Map<number, number>();
  const lastPos = new Map<number, number>();
  for (let k = from; k < to; k++)
    for (const c of letters[k]) {
      if (!kinds.has(c)) {
        kinds.set(c, kindIds.length);
        // A letter the model doesn't write fits anything, like the opening letters.
        const ids = c === ANY ? [] : idsOf(SETS[c] ?? [c]);
        kindIds.push(ids.length ? ids : null);
      }
      if (!firstPos.has(k)) firstPos.set(k, pos.length);
      lastPos.set(k, pos.length);
      pos.push(kinds.get(c)!);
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
  const pauseIds = new Set(blank);
  for (let t = 0; t < T; t++) {
    const row = f.lp.subarray(t * V, t * V + V);
    let m = 0;
    for (let i = 1; i < V; i++) if (row[i] > row[m]) m = i;
    best[t] = row[m];
    heardLetter[t] = pauseIds.has(m) ? 0 : 1;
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
  const span = new Map<number, [number, number]>();
  const got = new Float64Array(T);
  let s = end;
  for (let t = T - 1; t >= 0; t--) {
    got[t] = emit(s, t);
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
  const words = [...span.keys()]
    .sort((a, b) => a - b)
    .map((k) => {
      const [a, b] = span.get(k)!;
      let sum = 0;
      for (let t = a; t <= b; t++) sum += got[t] - best[t];
      // The opening letters can't be checked letter by letter: said at all, they count.
      return { index: k, score: letters[k][0] === ANY ? 0 : sum / (b - a + 1) };
    });
  if (!words.length) return null;
  const first = words[0].index;
  const last = words[words.length - 1].index;
  let inside = 0;
  let all = 0;
  for (let t = 0; t < T; t++) {
    all += heardLetter[t];
    if (t >= span.get(first)![0] && t <= span.get(last)![1]) inside += heardLetter[t];
  }
  return { words, first, last, cover: all ? inside / all : 1, after: T - 1 - span.get(last)![1] };
}

/**
 * Follows a recitation phrase by phrase (see the top). It does what `Hearing` does for the phone's text.
 * Whisper's text for each phrase comes a little later, as a second opinion (`secondOpinion`).
 */
export class FrameHearing {
  pointer: number;
  begun = false;
  start: number | null = null;
  private readonly letters: string[][];
  /** Each word's best score so far (said again, the better one counts). */
  private readonly best = new Map<number, number>();
  /** What each settled word was settled as. */
  private readonly settled = new Map<number, Settled>();
  /** The phrase being said: each word's best score in its live looks so far (see `hearFrames`). */
  private readonly looks = new Map<number, number>();
  /** Mistakes of phrases whose second opinion is still to come: shown as right until it's in. */
  private readonly checking = new Set<number>();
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
    private readonly strict = false,
  ) {
    this.letters = expected.map(lettersOf);
    this.pointer = from;
  }

  /** Not started yet, a later page shown: reciting starts there. */
  startAt(index: number) {
    if (this.begun) return;
    this.pointer = index;
    this.start = index;
  }

  /** How far ahead you may be (and, not started yet, begin). */
  private reach(): number {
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
    if (right.length < 2 || right.length <= [...this.looks.values()].filter((score) => score >= RIGHT).length) return false;
    const [a, n] = [right[0], right[right.length - 1] - right[0] + 1];
    const said = (k: number) => this.letters.slice(k, k + n).join(" ");
    for (let k = this.pointer; k + n <= this.reach(); k++) if (k !== a && said(k) === said(a)) return false;
    this.looks.clear();
    return true;
  }

  private fitPhrase(f: Frames): Fit | null {
    const p = this.pointer;
    const end = this.reach();
    // Not started yet: you may begin anywhere on the way (a little further costs a little).
    if (!this.begun) return fit(f, this.letters, p, end, (k) => -0.1 * (k - p));
    return fit(f, this.letters, Math.max(0, p - FAR_BACK), end, (k) =>
      k < p - BACK ? -JUMP * (p - BACK - k) : k > p ? -JUMP * (k - p) : 0,
    );
  }

  /**
   * A phrase, or (`final` false) the part of one said so far, for a live look. A final phrase settles its
   * words, except a last word not heard right that you didn't stop after: it may be cut off, so the next
   * phrase checks it again. For a final phrase it returns what to do with Whisper's text for it, when that
   * comes.
   */
  hearFrames(f: Frames, text: string, final: boolean): ((secondOpinion: string) => void) | undefined {
    const fitted = this.fitPhrase(f);
    const right = fitted ? fitted.words.filter((w) => w.score >= RIGHT).length : 0;
    // Nothing of the page in it (a cough, the isti'adha): most of it isn't the page, or no word is right.
    // Going on past words not said takes two words heard right: a short noise can sound like one word.
    const r = fitted && fitted.cover >= PAGE && right >= (fitted.first > this.pointer ? 2 : 1) ? fitted : null;
    if (!final) {
      // Each look hears the last seconds of the phrase so far (model-speech.ts), and may line the words it
      // heard before up a little differently. A word shown stays shown (with its best score) until the
      // phrase is settled, so the words on screen don't vanish and come back. The last word of a look counts
      // only when it's surely complete.
      const words = r ? r.words.filter((w, j) => j < r.words.length - 1 || w.score >= SURE || (w.score >= RIGHT && r.after >= DONE)) : [];
      if (this.begun || this.placed(words)) for (const w of words) this.looks.set(w.index, Math.max(this.looks.get(w.index) ?? -Infinity, w.score));
      else if (!this.looks.size && f.frames >= OPENING && this.letters[this.pointer]?.[0] === ANY) this.looks.set(this.pointer, 0);
      this.on.live?.(this.view());
      return;
    }
    this.looks.clear();
    // Whisper's text is lined up from where this phrase began (or where you were), a few words back.
    const began = r && (!this.begun || r.first < this.pointer) ? r.first : this.pointer;
    // The phrase's mistakes, sure once Whisper has had its say (called with "" if it heard nothing).
    const held: number[] = [];
    const rescue = (t: string) => {
      const was = this.pointer;
      this.secondOpinion(t, Math.max(0, began - BACK), held);
      // New words only Whisper heard: what you've been silent for counts from them.
      if (this.pointer > was && f.voice) {
        this.saidTo = Math.max(this.saidTo ?? 0, f.voice[1]);
        this.silent = 0;
      }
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
    // Words gone past without being said: skipped (or wrong, if they were heard but not right).
    if (this.begun) for (let k = this.pointer; k < r.first; k++) if (!this.settled.has(k)) set(k, this.best.has(k) ? "wrong" : "skipped");
    let next = this.pointer;
    for (const [j, w] of r.words.entries()) {
      const score = Math.max(this.best.get(w.index) ?? -Infinity, w.score);
      this.best.set(w.index, score);
      // A mistake you stopped on shows at once; a cut-off last word waits for the next phrase.
      const done = j < r.words.length - 1 || r.after >= DONE;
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
   * Whisper's text for a phrase, lined up with the page from word `from`. The words it heard right there
   * count as right: those flagged, and those after where the letter model got to, one after another from
   * where you are (you go on from them). It never turns a word wrong. Marking mistakes, it only takes
   * back the mistakes of its own phrase (`flagged`): one of yours said again later stays a mistake.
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

  /** For the screen: the phrase being said (each word's best score in its looks), and mistakes not sure yet. */
  private view(): Live | null {
    if (!this.looks.size && !this.checking.size) return null;
    const words = [...this.looks].sort(([a], [b]) => a - b);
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
