"use client";
import { Fragment, memo, useCallback, useEffect, useEffectEvent, useImperativeHandle, useMemo, useRef, useState, type ReactNode, type Ref } from "react";
import { createPortal } from "react-dom";
import { localToday } from "@/core/dates";
import { useMissed, useUnits } from "@/data/hooks";
import { keepMissed, q } from "@/lib/app";
import { getLang, t, tp, tx } from "@/i18n";
import { useLang } from "@/i18n/react";
import { audioUrl, newAudio, reciterById } from "@/audio/recitation";
import {
  acceptAt,
  ayahWords,
  countSlips,
  isMark,
  heardKey,
  hintText,
  placesOf,
  quranWords,
  saidToEnd,
  strongest,
  suggestRating,
  upToEnd,
  type Rating,
  type WordStatus,
} from "@/recite/match";
import { earFits, loadEar, readyIn, useEar } from "@/recite/ear";
import { FrameHearing, type Frames } from "@/recite/frames";
import { Hearing, type HearingEvents } from "@/recite/hearing";
import { forgetHeardAs, heardAs, placeOf, rememberHeardAs } from "@/recite/heard-as";
import { LetterHearing } from "@/recite/letters";
import { LevelMeter, meterFits, meterOff, turnMeterOff } from "@/recite/level";
import type { Missed, Went } from "@/recite/missed";
import { mixUp, wordsOf, type Words } from "@/recite/mixed";
import { drillFor, type Drill } from "@/recite/practice";
import {
  forgetUnfinished,
  keepOnMac,
  keepUnfinished,
  keepWhileDeveloping,
  Recorder,
  saveRecording,
  unfinished,
  type Recording,
} from "@/recite/record";
import { reveal, type Live } from "@/recite/reveal";
import { deafAfterStop, WebSpeech, webSpeechAvailable, type SpeechProblem } from "@/recite/webspeech";
import type { MicSpeech } from "@/recite/mic-speech";
import { ModelSpeech } from "@/recite/model-speech";
import { PhoneSpeech } from "@/recite/phone-speech";
import { loadModel } from "@/recite/recognizer";
import { sharePhrase, shareResult, sharing, type Phrase } from "@/recite/share";
import { MINE } from "@/me/edition";
import { Hidden, loadText, MISSED, MISSED_BAR, PageNumber, WrongLastTime } from "./AyahText";
import { ListenPlayer } from "./Listen";
import { MushafPage, useMushaf } from "./Mushaf";
import { ShareQuestion } from "./Share";
import { wordsOfPieces } from "@/core/quran/mushaf";
import { Bar, Button, Icon, MAIN, MIC, SIDE } from "./ui";

type Word = { ayah: number; text: string; last: boolean };
type Phase =
  | "ready"
  | "listening"
  | "paused"
  | "finishing"
  | "done"
  | "error";

/**
 * Whether you chose to have mistakes marked, or to be waited for on each word until it's heard right (null: not chosen).
 * "0" is from when phones waited unless you changed that, and doesn't count any more.
 */
const MARK_KEY = "hifz:markMistakes";
function chosenMark(): boolean | null {
  try {
    const chosen = localStorage.getItem(MARK_KEY);
    return chosen === "1" ? true : chosen === "wait" ? false : null;
  } catch {
    return null;
  }
}

/** The ring around the main button while it listens: it grows with your voice (`--level`, 0 to 1). */
const RING =
  "0 0 0 calc(2px + var(--level, 0) * 3px) color-mix(in oklab, var(--accent) 45%, transparent), 0 0 0 calc(3px + var(--level, 0) * 6px) color-mix(in oklab, var(--accent) 20%, transparent)";

const EYE = "M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12zM12 9a3 3 0 100 6 3 3 0 000-6z";
const EYE_OFF =
  "M3 3l18 18M10.6 5.1A10 10 0 0112 5c6.5 0 10 7 10 7a17 17 0 01-3.2 4.1M6.6 6.6C3.7 8.4 2 12 2 12s3.5 7 10 7c1.8 0 3.4-.5 4.8-1.3M9.9 9.9a3 3 0 004.2 4.2";
const BOX = "M6 4h12a2 2 0 012 2v12a2 2 0 01-2 2H6a2 2 0 01-2-2V6a2 2 0 012-2z";
const AGAIN = "M3 12a9 9 0 109-9 9.75 9.75 0 00-6.74 2.74L3 8M3 3v5h5";

const RATING_LABEL: Record<Rating, string> = {
  strong: "Strong",
  okay: "Okay",
  weak: "Weak",
};

/**
 * Phone recognition: once the text hasn't changed for this long you've paused, and what you said is
 * settled, a wrong word you stopped on included (iPhone never says "final"). Long enough for a word
 * drawn out in recitation (a madd of four to six counts), which the phone often only writes once it
 * has heard all of it.
 */
const SETTLE_MS = 1800;
/** Problems this soon after the level meter started may be the meter's doing (see level.ts). */
const METER_TRIAL_MS = 8000;
/** No new word for this long: you're stuck, or done (with the last word not heard, say). */
const STOPPED_MS = 6000;
/** Said to the end, it finishes this long after your last word is settled (you've paused by then). Longer if it came out wrong: you may still be saying it. */
const AT_END_MS = { right: 300, wrong: 2500 };
/**
 * The phone's recognition hasn't said it started this long after a tap: it's stuck. (Only once it has
 * said so on this page before: then it's allowed, and isn't waiting for you to allow it. An iPhone
 * takes over a second at the best of times.)
 */
const STUCK_MS = 12000;
/** Whether the phone's recognition has worked on this page (it's allowed: a start that fails is something else). */
let workedBefore = false;
/** Whether it has said it started on this page (some browsers may not say; a start that doesn't come only counts where they do). */
let saysStarted = false;
/** The phone's recognition has worked (words came), or has said it started. */
const noteWorked = () => {
  workedBefore = true;
};
const noteStarted = () => {
  workedBefore = saysStarted = true;
};

/** Every word of the Quran, for checking phone recognition strictly: worked out once, when first needed. */
let knownWords: { text: string[]; words: Set<string> } | null = null;
function known(text: string[]): Set<string> {
  if (knownWords?.text !== text) knownWords = { text, words: quranWords(text) };
  return knownWords.words;
}

const PROBLEM: Record<Exclude<SpeechProblem, "interrupted">, string> = {
  blocked: tx(
    "The microphone is blocked. Allow it (and speech recognition, if it asks) for this site in your settings, then try again.",
  ),
  unavailable: tx(
    "Your phone's speech recognition isn't available here. On iPhone, turn on Dictation (Settings › General › Keyboard) and open the app in Safari.",
  ),
  network: tx("Speech recognition needs an internet connection. Check it and try again."),
  "no-mic": tx("No microphone was found."),
  "no-model": tx("What listens to you couldn't be downloaded. Check your internet connection and try again."),
};

/** With this long to go at most, it's worth waiting for the phone's own model (what you say meanwhile is heard then). */
const SOON_MS = 20_000;
/**
 * How this recitation is heard: with the Quran model on the Mac (the dashboard edition), with the one on the phone
 * itself (ear.ts), or with the phone's own speech recognition, where that model isn't here yet or the phone is too slow
 * for it.
 */
type Way = "mac" | "ear" | "dictation";
function bestWay(): Way {
  const way = likelyWay();
  return way === "ear" && readyIn() >= SOON_MS && webSpeechAvailable() ? "dictation" : way;
}
/** The same before you start, when the phone's model may still be on its way. */
const likelyWay = (): Way => (MINE ? "mac" : earFits() ? "ear" : "dictation");

/** A button: what it says, and what it does. */
type Action = { label: string; go: () => void };
/** What the reader's back arrow asks first: true if there was something here to go back to. */
export type ReciteHandle = { back: () => boolean };

/**
 * Recite from memory with the text hidden; the app listens and reveals each
 * word you get right, live and strictly in order. A mistake shows once you've
 * moved past it. Said to the end, it finishes by itself. Then: how it went, and
 * one button to be done. The rest (the mistakes per ayah, what was heard) is
 * behind ⋯, so that reciting needs no more than Start, Hint, Show all and Finish.
 * The words you missed are marked when their page comes up again (recite/missed.ts).
 */
export function ReciteCheck({
  ref,
  ayahs,
  onRate,
  slot,
  top,
  startPage,
  onPage,
  onLeave,
  onward,
  practice,
  test,
}: {
  ref?: Ref<ReciteHandle>;
  ayahs: number[];
  /** The mushaf page you were looking at: reciting opens there. */
  startPage?: number;
  /** Saves how it went (a portion from Today). */
  onRate?: (r: Rating) => Promise<void> | void;
  /** Where the controls go (the reader's bar at the bottom). */
  slot: HTMLElement | null;
  /** Where the ⋯ menu goes, and the arrows for a portion of several pages (the reader's header). */
  top: HTMLElement | null;
  /** Told the mushaf page shown, when it changes. */
  onPage?: (page: number) => void;
  /** Done: back to where Recite was opened. */
  onLeave: () => void;
  /** What comes after this (the next page), to go on to when nothing went wrong. */
  onward?: Action;
  /** Practising what you got wrong in a recitation: hearing it first (again), reciting it all again, or on from there. */
  practice?: { drill: Drill; onAgain: (drill: Drill) => void; onWhole: () => void; next: Action };
  /** A test from a random spot (TestMe): how many words of its first ayah are given, and on to another spot. */
  test?: { given: ReadonlyMap<number, number>; onNext: () => void };
}) {
  useLang();
  /** Where you start without going on from the words before: that ayah → how many of its words are given. */
  const starts = test?.given ?? practice?.drill.given;
  const lead = starts?.get(ayahs[0]) ?? 0;
  /** This browser can hear you one way or another. */
  const [canHear] = useState(() => MINE || earFits() || webSpeechAvailable());
  /** How this recitation is heard: decided when it starts, and kept until it's over. */
  const way = useRef<Way | null>(null);
  /** (For the screen.) */
  const [heardBy, setHeardBy] = useState(likelyWay);
  /** The phone's own model (36 MB the first time) is fetched as soon as you open this, unless you're saving data. */
  const ear = useEar();
  /** The dashboard edition's model on the Mac (recognizer.ts). "checking": not known yet. Null: ready (or not used). */
  const [model, setModel] = useState<"checking" | { error: string } | null>(MINE ? "checking" : null);
  useEffect(() => {
    if (!MINE) {
      const saving = (navigator as { connection?: { saveData?: boolean } }).connection?.saveData;
      if (earFits() && !saving) void loadEar().catch(() => {});
      return;
    }
    loadModel().then(
      () => setModel(null),
      (e: Error) => setModel({ error: e.message }),
    );
  }, []);
  const [markChosen, setMarkChosen] = useState(chosenMark);
  /**
   * Whether mistakes are marked. If you didn't choose: where a Quran model hears you. The phone's speech recognition
   * gets one word in five wrong, and a word marked wrong that you said right is worse than one to say again: there it waits.
   */
  const marksBy = (w: Way) => markChosen ?? w !== "dictation";
  const mark = marksBy(heardBy);
  const setMark = (m: boolean) => {
    setMarkChosen(m);
    try {
      localStorage.setItem(MARK_KEY, m ? "1" : "wait");
    } catch {
      /* not kept; fine for now */
    }
  };
  const [text, setText] = useState<string[] | null>(null);
  const [phase, setPhase] = useState<Phase>("ready");
  const [errorMsg, setErrorMsg] = useState<string | null>(null);
  /** Settled statuses: what a finished part or a final result decided. */
  const [statusRaw, setStatus] = useState<WordStatus[]>([]);
  /** What's being heard right now (not settled yet). */
  const [live, setLive] = useState<Live | null>(null);
  const [hintsRaw, setHints] = useState<number[]>([]);
  /** Nothing heard for a while: you've stopped (it has heard you before), it can't hear you, or it's the phone's own fault. */
  const [quiet, setQuiet] = useState<false | "stopped" | "you" | "phone">(false);
  const [heardLog, setHeardLog] = useState<string[]>([]);
  const [rating, setRating] = useState<Rating | null>(null);
  /** The result's details are open (from ⋯). */
  const [details, setDetails] = useState(false);
  /** The result has opened on the first page with a mistake. */
  const [toMistake, setToMistake] = useState(false);
  /** Tapped Done: a second tap mustn't leave twice. */
  const [leaving, setLeaving] = useState(false);
  /** The text shown while reciting (to read along, or to look): only for as long as you keep it on. */
  const [shown, setShown] = useState(false);
  /** The text was shown at some point while reciting (the summary says so). */
  const [looked, setLooked] = useState(false);

  /** Words you only got after a long stop (the dashboard edition hears them: frames.ts). */
  const [stopped, setStopped] = useState<number[]>([]);
  /** The words missed before, marked on the page… */
  const missed = useMissed();
  /** …and as they were when you finished: what this recitation changes is worked out from them. */
  const [before, setBefore] = useState<Missed | null>(null);
  /** Practising what you got wrong, in place of the result (`round`: each time from the start). */
  const [practising, setPractising] = useState<{ drill: Drill; round: number } | null>(null);
  const practise = (drill: Drill) => setPractising((p) => ({ drill, round: (p?.round ?? 0) + 1 }));
  // Back from practising is back to the result.
  useImperativeHandle(ref, () => ({
    back: () => {
      setPractising(null);
      return !!practising;
    },
  }), [practising]);
  /** The ayahs you know: going from one into another that's like it is noticed (mixed.ts)… */
  const units = useUnits();
  const mine = useRef<Words | null>(null);
  /** …where you did: the word you left the page at, and the ayah you went into. */
  const [mixed, setMixed] = useState<[at: number, ayah: number][]>([]);
  /** You're hard to hear (a quiet voice, or a noisy room; the dashboard edition only). */
  const [unclear, setUnclear] = useState(false);

  /** First word not settled yet: new speech is matched from here. */
  const pointer = useRef(0);
  const lastSound = useRef(0);
  /** When the last word showed (or you started). */
  const lastWord = useRef(0);
  /** Any word of the page heard since you started. */
  const heardAny = useRef(false);
  /** The main button: the ring around it is moved straight from the mic, without redrawing the page. */
  const mainButton = useRef<HTMLButtonElement>(null);
  /** Phone recognition gives no sound level: this listens alongside it for the ring. */
  const meter = useRef<LevelMeter | null>(null);
  const meterSince = useRef(0);
  /** A recording of this recitation (no sound), to save if something went wrong. */
  const recorder = useRef<Recorder | null>(null);
  const [recording, setRecording] = useState<Recording | null>(null);
  /** The recording of a recitation left without finishing it (something went wrong), to save now. */
  const [leftover, setLeftover] = useState<Recording | null>(unfinished);
  /** Without a meter (phones), the ring follows the words coming in: their level as it eases down. */
  const activity = useRef({ level: 0, raf: 0 });

  // Phone recognition.
  const speech = useRef<WebSpeech | MicSpeech | null>(null);
  /** Whether the recognition has started listening since the tap (it takes a moment), and when the tap was. */
  const [micOn, setMicOn] = useState(false);
  const micOnNow = useRef(false);
  const listenAt = useRef(0);
  /** Following what the phone writes (see hearing.ts): one per recitation. */
  const hearing = useRef<Hearing | FrameHearing | null>(null);
  /** What the phone wrote for words not heard right, to remember if you tap them as said right. */
  const heardFor = useRef(new Map<number, string>());
  /** Where you started reciting, when it isn't where you'd be expected to (found from your first words). */
  const [start, setStart] = useState<number | null>(null);
  /** The ayah you tapped to start from (its first word)… */
  const [tapped, setTapped] = useState<number | null>(null);
  /** …and where you chose to start, once you have: there, or on a later page. What's before it isn't part of this. */
  const [startedAt, setStartedAt] = useState(0);
  const settleTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  useEffect(() => {
    loadText().then(setText, () => setPhase("error"));
    // A recitation left before you finished it (something went wrong?): its recording is kept, to save.
    const keep = () => {
      if (document.visibilityState === "hidden" && recorder.current) keepUnfinished(recorder.current.finish("unfinished"));
    };
    document.addEventListener("visibilitychange", keep);
    return () => {
      document.removeEventListener("visibilitychange", keep);
      if (recorder.current) {
        recorder.current.add("left");
        const rec = recorder.current.finish("unfinished");
        keepUnfinished(rec);
        shareResult(rec);
      }
      meter.current?.stop();
      cancelAnimationFrame(activity.current.raf);
      void speech.current?.stop();
      clearTimeout(settleTimer.current);
    };
  }, []);

  // While reciting, anything that goes wrong in the app goes into the recording too.
  const reciting = phase === "listening" || phase === "paused" || phase === "finishing";
  useEffect(() => {
    if (!reciting) return;
    const onError = (e: ErrorEvent) => recorder.current?.add("js-error", String(e.message).slice(0, 300));
    const onRejection = (e: PromiseRejectionEvent) =>
      recorder.current?.add("js-error", String((e.reason as Error | undefined)?.stack ?? e.reason).slice(0, 300));
    window.addEventListener("error", onError);
    window.addEventListener("unhandledrejection", onRejection);
    return () => {
      window.removeEventListener("error", onError);
      window.removeEventListener("unhandledrejection", onRejection);
    };
  }, [reciting]);

  // Phone recognition is checked against every word of the Quran, and what isn't the page against the ayahs you
  // know: work those out ahead (a moment's work).
  useEffect(() => {
    if (!text) return;
    const id = setTimeout(() => {
      known(text);
      if (!units) return;
      // (These ayahs too, when they're new to you: going back to one of them isn't a mix-up.)
      mine.current = wordsOf(text, [...new Set([...units.flatMap((u) => u.ayahs), ...ayahs])].sort((a, b) => a - b));
      placesOf(mine.current.words, "");
    }, 300);
    return () => clearTimeout(id);
  }, [text, units, ayahs]);

  const words: Word[] = useMemo(() => {
    if (!text) return [];
    return ayahs.flatMap((a) => {
      const ws = ayahWords(text[a]);
      return ws.map((w, k) => ({
        ayah: a,
        text: w,
        last: k === ws.length - 1,
      }));
    });
  }, [text, ayahs]);
  const expected = useMemo(() => words.map((w) => w.text), [words]);
  /** Each word's place in the Quran (its ayah and position): for how your phone writes it (heard-as.ts), and the words you missed. */
  const places = useMemo(() => {
    const out: string[] = [];
    let k = 0;
    for (const [i, w] of words.entries()) {
      k = i > 0 && words[i - 1].ayah === w.ayah ? k + 1 : 0;
      out.push(placeOf(w.ayah, k));
    }
    return out;
  }, [words]);
  useEffect(() => {
    acceptAt(expected, (i) => (places[i] ? heardAs(places[i]) : undefined));
  }, [places, expected]);
  /** Which words are given. */
  const given = useMemo(() => {
    const out = words.map(() => false);
    for (const [ayah, n] of starts ?? []) {
      const a = words.findIndex((w) => w.ayah === ayah);
      out.fill(true, a, a + n);
    }
    return out;
  }, [words, starts]);
  /** The portion's mushaf pages ([first word, end) of each): reciting shows one at a time. */
  const pages = useMemo(() => {
    const out: [number, number][] = [];
    words.forEach((w, i) => {
      const last = out[out.length - 1];
      if (last && q.pageOf[words[last[0]].ayah] === q.pageOf[w.ayah]) last[1] = i + 1;
      else out.push([i, i + 1]);
    });
    return out;
  }, [words]);
  const pageOf = useCallback(
    (i: number) => {
      const k = pages.findIndex(([a, b]) => i >= a && i < b);
      return k === -1 ? Math.max(0, pages.length - 1) : k;
    },
    [pages],
  );
  const [page, setPageRaw] = useState(0);
  // Open on the page you were reading, once the text is in (until you start, you can still turn back).
  const [opened, setOpened] = useState(false);
  if (!opened && pages.length) {
    setOpened(true);
    const k = pages.findIndex(([a]) => q.pageOf[words[a].ayah] === startPage);
    if (k > 0) setPageRaw(k);
  }
  const setPage = (k: number) => {
    setPageRaw(k);
    recorder.current?.add("page", k);
  };
  /** Where to look for you when you aren't where you were: no further than the end of the next page. */
  const searchEnd = (from: number) => pages[Math.min(pages.length - 1, pageOf(from) + 1)]?.[1] ?? words.length;

  // Per-word state, sized to the words (fresh when the text arrives or after a reset).
  // (Memoized, so the word list below is only redrawn when a word really changes.)
  const status: WordStatus[] = useMemo(
    () => (statusRaw.length === words.length ? statusRaw : words.map(() => "pending")),
    [statusRaw, words],
  );
  const hints: number[] = useMemo(
    () => (hintsRaw.length === words.length ? hintsRaw : words.map(() => 0)),
    [hintsRaw, words],
  );
  /** The word you chose to start from (0: the first). Until you start: the ayah you tapped, or the page you turned to. */
  const from = phase !== "ready" ? startedAt : tapped !== null && pageOf(tapped) === page ? tapped : (pages[page]?.[0] ?? 0);
  /** The word you started from. */
  const began = start ?? (from || lead);
  /** What shows while reciting: settled words, then live ones, strictly in order (from where you started). */
  const view = useMemo(() => reveal(status, live, live?.start ?? began, !mark, given), [status, live, began, mark, given]);

  const reset = () => {
    pointer.current = 0;
    way.current = null;
    setHeardBy(likelyWay());
    hearing.current = null;
    heardAny.current = false;
    heardFor.current = new Map();
    recorder.current = null;
    setRecording(null);
    setStart(null);
    setStartedAt(0);
    setStatus(words.map(() => "pending"));
    setLive(null);
    setShown(false);
    setLooked(false);
    setHints(words.map(() => 0));
    setStopped([]);
    setMixed([]);
    setUnclear(false);
    setBefore(null);
    setHeardLog([]);
    setRating(null);
    setDetails(false);
    setToMistake(false);
  };

  // ---- Phone recognition ----

  /** The microphone level (0–1) on the ring around the button, straight to the page (no redraw). */
  const showLevel = (l: number) => {
    mainButton.current?.style.setProperty("--level", l.toFixed(2));
    if (l > 0.3) lastSound.current = Date.now();
  };

  /** Without a level to show (the phone's recognition), the ring follows the words heard: up with each, easing down after. */
  const pulse = (amount: number) => {
    if (meter.current || way.current !== "dictation") return;
    const a = activity.current;
    a.level = Math.max(a.level, amount);
    if (a.raf) return;
    const ease = () => {
      a.level = a.level < 0.02 ? 0 : a.level * 0.95;
      showLevel(a.level);
      a.raf = a.level ? requestAnimationFrame(ease) : 0;
    };
    a.raf = requestAnimationFrame(ease);
  };

  const stopMeter = () => {
    meter.current?.stop();
    meter.current = null;
    cancelAnimationFrame(activity.current.raf);
    activity.current = { level: 0, raf: 0 };
    showLevel(0);
  };

  /**
   * What's heard is followed by a Hearing (hearing.ts: the phone's text), or by a FrameHearing (frames.ts) or
   * LetterHearing (letters.ts: a Quran model's letters, on the Mac or the phone), made when you first start reciting.
   */
  const hearingNow = (): Hearing | FrameHearing => {
    if (hearing.current) return hearing.current;
    const on: HearingEvents = {
      statuses: (updates) => {
        heardAny.current = true;
        setStatus((prev) => {
          const next = prev.length === expected.length ? [...prev] : expected.map((): WordStatus => "pending");
          // (A word given to you is never a mistake.)
          for (const [i, st] of updates) next[i] = given[i] ? "correct" : st;
          return next;
        });
      },
      start: setStart,
      live: setLive,
      heard: (i, w) => heardFor.current.set(i, w),
      said: (said) => setHeardLog((l) => [...l.slice(-30), said.join(" ")]),
      stopped: (i) => {
        // (Where you don't go on from the words before, you need a moment to see where you are. And before a surah
        // comes the basmala.)
        const { ayah } = words[i];
        if (given[i - 1] || (words[i - 1]?.ayah !== ayah && (starts?.has(ayah) || q.ayahOf[ayah] === 1))) return;
        setStopped((s) => [...s, i]);
        recorder.current?.add("long-stop", i);
      },
      elsewhere: (heard, from) => {
        const m = mine.current && mixUp(heard, from, { words: expected, ayahs: words.map((w) => w.ayah) }, mine.current, known(text!));
        if (m) {
          setMixed((was) => [...was, [m.at, m.ayah]]);
          recorder.current?.add("mixed-up", [m.at, m.ayah]);
        }
        return m;
      },
      trace: (kind, data) => recorder.current?.add(kind, data),
    };
    way.current ??= bestWay();
    if (way.current === "dictation") return (hearing.current = new Hearing(expected, known(text!), searchEnd, on, pointer.current));
    // You go on from the words given, or start with the ayah you tapped: told so, a model notices words left out right
    // there. (The phone's recognition finds where you start by itself, as always.)
    pointer.current = Math.max(pointer.current, lead);
    hearing.current = new (way.current === "mac" ? FrameHearing : LetterHearing)(expected, known(text!), searchEnd, on, pointer.current, marksBy(way.current));
    if (pointer.current && pointer.current === (tapped ?? lead)) hearing.current.begun = true;
    return hearing.current;
  };

  /** Where the Hearing has got to, for the rest of the screen. */
  const caughtUp = () => {
    const h = hearing.current;
    if (!h) return;
    pointer.current = h.pointer;
    if (h instanceof FrameHearing) setUnclear(h.unclear);
  };

  /**
   * Settles what was heard: you paused (or the phone says the words are final), so what you said last
   * counts too. `end`: you've finished.
   */
  const settle = (end: boolean) => {
    clearTimeout(settleTimer.current);
    hearing.current?.settle(end);
    caughtUp();
  };

  const onText = (transcript: string, final: boolean, frames?: Frames | null) => {
    if (!text) return;
    // Words coming in: it's listening (whether or not the browser said it started).
    noteWorked();
    if (!micOnNow.current) {
      micOnNow.current = true;
      setMicOn(true);
    }
    const h = hearingNow();
    let rescue: ((secondOpinion: string) => void) | undefined;
    if (h instanceof Hearing) h.hear(transcript);
    else if (frames) rescue = h.hearFrames(frames, transcript, final);
    caughtUp();
    pulse(0.75);
    clearTimeout(settleTimer.current);
    if (final) settle(false);
    else settleTimer.current = setTimeout(() => settle(false), SETTLE_MS);
    // Whisper's second opinion on the phrase, when it comes (unless you've started over since).
    return (
      rescue &&
      ((t: string) => {
        if (hearing.current !== h) return;
        rescue(t);
        caughtUp();
      })
    );
  };

  const onProblem = (p: SpeechProblem) => {
    speech.current = null;
    recorder.current?.add("problem", p);
    const hadMeter = meter.current !== null && Date.now() - meterSince.current < METER_TRIAL_MS;
    stopMeter();
    // Right after the level meter started, it may be what got in the way (some phones let only one thing
    // use the microphone): no meter on this device from now on, and a tap carries on.
    if (hadMeter && p !== "blocked") {
      turnMeterOff();
      recorder.current?.add("meter-off");
      return setPhase("paused");
    }
    if (p === "interrupted") return setPhase("paused");
    // The next tap finds another way (the phone's own recognition, or trying once more), from where you are.
    if (p === "no-model") way.current = hearing.current = null;
    // It worked a moment ago on this page: it isn't unavailable, it just didn't start this time.
    setErrorMsg(p === "unavailable" && workedBefore ? t("The microphone didn't start. Try again.") : t(PROBLEM[p]));
    setPhase(heardAny.current ? "paused" : "ready");
  };

  /** The recognition didn't start after a tap: let it go, and say so (a tap tries again). */
  const stuck = () => {
    recorder.current?.add("stuck");
    const s = speech.current;
    speech.current = null;
    s?.detach();
    stopMeter();
    setErrorMsg(t("The microphone didn't start. Try again."));
    setPhase(heardAny.current ? "paused" : "ready");
  };

  // The phone's recognition has no sound level: warn when nothing has been heard for a while. And a
  // start that never came is stuck.
  const checkListening = useEffectEvent(() => {
    const now = Date.now();
    const s = speech.current;
    const deaf = way.current === "dictation" && deafAfterStop();
    if (heardAny.current && !deaf && !(s && "muted" in s && s.muted)) setQuiet(now - lastWord.current > STOPPED_MS && "stopped");
    else setQuiet(now - lastSound.current > 8000 && (deaf ? "phone" : "you"));
    if (!micOnNow.current && saysStarted && Date.now() - listenAt.current > STUCK_MS) stuck();
  });
  useEffect(() => {
    if (phase !== "listening") return;
    const id = setInterval(() => checkListening(), 1000);
    return () => clearInterval(id);
  }, [phase]);
  useEffect(() => {
    lastWord.current = Date.now();
  }, [phase, view.next]);

  // The screen stays on while you recite: you don't touch it for minutes, and a locked phone stops listening.
  useEffect(() => {
    if (phase !== "listening") return;
    const lock = navigator.wakeLock?.request("screen").catch(() => null);
    return () => void lock?.then((l) => l?.release());
  }, [phase]);

  // ---- Controls ----

  /** Before you start: you tapped an ayah, to start from there. (The page's first one, or the same again: from the top.) */
  const startFrom = useCallback((i: number) => setTapped((was) => (i === was || pages.some(([a]) => a === i) ? null : i)), [pages]);

  const listen = () => {
    setErrorMsg(null);
    setQuiet(false);
    lastSound.current = Date.now();
    if (shown) setLooked(true);
    // You chose where to start (or, with nothing heard yet, somewhere else than the last time you tapped Start).
    if (!heardAny.current && from !== startedAt) {
      setStartedAt(from);
      pointer.current = from;
      hearing.current = null;
    }
    way.current ??= bestWay();
    setHeardBy(way.current);
    recorder.current ??= new Recorder({
      ua: navigator.userAgent,
      lang: getLang(),
      standalone: matchMedia("(display-mode: standalone)").matches,
      href: location.pathname + location.search,
      ayahs: [ayahs[0], ayahs[ayahs.length - 1]],
      words: expected.length,
      page: q.pageOf[words[pages[page]?.[0] ?? 0]?.ayah ?? ayahs[0]],
      mark: marksBy(way.current),
      build: process.env.NEXT_PUBLIC_VERCEL_GIT_COMMIT_SHA?.slice(0, 7) ?? process.env.NODE_ENV,
      date: new Date().toISOString(),
      meter: meterFits() && !meterOff(),
    });
    // (Before the text has loaded there's nothing to follow yet: it starts with the first words.)
    if (text) hearingNow().newSession();
    recorder.current.add("listen", { from: pointer.current, way: way.current });
    micOnNow.current = false;
    setMicOn(false);
    listenAt.current = Date.now();
    const { date } = recorder.current;
    const handlers = {
      onText,
      onDoubts: (frames: Frames) => (hearing.current instanceof LetterHearing ? hearing.current.doubts(frames) : []),
      onPhrase: sharing()
        ? (sound: Float32Array, about: Phrase) => sharePhrase(String(date), sound, { ...about, at: pointer.current })
        : undefined,
      onActivity: () => {
        lastSound.current = Date.now();
      },
      onStart: () => {
        noteStarted();
        micOnNow.current = true;
        setMicOn(true);
      },
      onSessionEnd: () => {
        // The session's text is gone: words still waiting for what comes next go on to the next one.
        clearTimeout(settleTimer.current);
        hearing.current?.sessionEnded();
        caughtUp();
      },
      onError: onProblem,
      onLevel: (l: number) => {
        showLevel(l);
        recorder.current?.level(l);
      },
      onTrace: (kind: string, data?: unknown) => recorder.current?.add(kind, data),
    };
    const s = new { mac: ModelSpeech, ear: PhoneSpeech, dictation: WebSpeech }[way.current](handlers);
    speech.current = s;
    // Straight from the tap: browsers only start recognition from one.
    s.start();
    // It couldn't start at all (and has said why): not listening.
    if (speech.current !== s) return;
    setPhase("listening");
    // The level, from the microphone alongside the phone's recognition: on computers (phones let one thing use
    // the microphone at a time), and unless it got in the way before.
    if (way.current === "dictation" && meterFits() && !meterOff()) {
      const m = new LevelMeter((l) => {
        showLevel(l);
        recorder.current?.level(l);
      });
      meter.current = m;
      meterSince.current = Date.now();
      m.start().catch(() => {
        if (meter.current === m) meter.current = null;
        recorder.current?.add("meter-failed");
      });
    }
  };

  /** (Stop and) start over: everything heard so far is dropped, and the page where you started is shown. */
  const restart = () => {
    recorder.current?.add("restart");
    clearTimeout(settleTimer.current);
    stopMeter();
    const s = speech.current;
    speech.current = null;
    s?.detach();
    if (recorder.current) forgetUnfinished(recorder.current.date);
    const top = pageOf(began);
    reset();
    setErrorMsg(null);
    setPageRaw(top);
    setPhase("ready");
  };

  /** Finish, and see how it went. */
  const finish = async () => {
    setPhase("finishing");
    recorder.current?.add("finish");
    stopMeter();
    setPageRaw(pageOf(Math.min(view.next, words.length - 1)));
    const s = speech.current;
    speech.current = null;
    await s?.stop();
    // It couldn't be heard after all (and that has been said).
    if (s && !way.current) return;
    settle(true);
    setLive(null);
    // Nothing of the page was heard: there's no result to show, so back to the start. (Its recording can be saved.)
    if (!heardAny.current) {
      const rec = recorder.current?.finish("unfinished");
      recorder.current = null;
      if (rec) {
        keepUnfinished(rec);
        setLeftover(rec);
        (MINE ? keepOnMac : shareResult)(rec);
      }
      restart();
      return setErrorMsg(micOnNow.current ? t("I didn't hear any of these ayahs. Is this the right page?") : t("The microphone didn't start. Try again."));
    }
    setStatus(upToEnd);
    const rec = recorder.current?.finish(undefined);
    if (recorder.current) forgetUnfinished(recorder.current.date);
    recorder.current = null;
    if (rec) setRecording(rec);
    setBefore(missed);
    setPhase("done");
  };

  // Said to the end, it finishes by itself: there's nothing left to hear.
  const atEnd = phase === "listening" && saidToEnd(status.slice(from), began - from, mark) && (status[status.length - 1] === "correct" ? "right" : "wrong");
  const finishNow = useEffectEvent(() => void finish());
  useEffect(() => {
    if (!atEnd) return;
    const id = setTimeout(() => finishNow(), AT_END_MS[atEnd]);
    return () => clearTimeout(id);
  }, [atEnd]);

  /** Show or hide the text while reciting. */
  const toggleShown = () => {
    recorder.current?.add(shown ? "hide-text" : "show-text");
    if (!shown && (phase === "listening" || phase === "paused")) setLooked(true);
    setShown(!shown);
  };

  const done = phase === "done";
  /**
   * Waiting on a word the phone wrote as something else (it's settled as a mistake, but you haven't gone
   * on): you may have said it right. Not marking mistakes only; marking, it shows as a mistake already.
   */
  const notCaught =
    !mark &&
    (phase === "listening" || phase === "paused") &&
    view.next < words.length &&
    (status[view.next] === "wrong" || status[view.next] === "skipped");
  // The next word still hidden: where you are, and where the hint helps.
  const nextHidden = view.next;

  const hint = () => {
    if (nextHidden >= words.length) return;
    recorder.current?.add("hint", nextHidden);
    setHints(hints.map((v, k) => (k === nextHidden ? v + 1 : v)));
  };

  /** You tapped a word: you said it right, or you got it wrong. (Tapping it again takes that back.) */
  const fix = useCallback(
    (i: number, right: boolean) => {
      setStatus((prev) => prev.map((v, k) => (k === i ? (right ? "correct" : "wrong") : v)));
      // Said right: what the phone wrote there counts there next time.
      const w = heardFor.current.get(i);
      if (!right) forgetHeardAs(places[i]);
      else if (w && places[i]) {
        rememberHeardAs(places[i], heardKey(w));
        recorder.current?.add("remembered", { index: i, heard: w });
      }
    },
    [places],
  );

  /** "I said it right" while waiting on a word: it counts, and the phone's spelling counts there next time. */
  const saidRight = () => {
    const i = view.next;
    hearing.current?.markRight(i);
    fix(i, true);
  };

  /** The page shown: while reciting, the one you're on; otherwise the one picked. */
  const shownPage = reciting ? pageOf(Math.min(nextHidden, words.length - 1)) : Math.min(page, pages.length - 1);
  /** A recording with how it ended, to save: what each word came to (`marked`: before you tapped any of them). */
  const finished = (rec: Recording, marked?: WordStatus[]): Recording => {
    const codes = (s: WordStatus[]) => s.map((x) => CODE[x]).join("");
    return { ...rec, result: { start: start ?? (from || null), statuses: codes(status), ...(marked && { marked: codes(marked) }) } };
  };
  // While developing, finished recordings are kept in the project too (once each). The dashboard edition keeps them on
  // the Mac: what was marked, and again after each word you tap, what you said right after all. The same goes to the
  // app's database if you share your recitations.
  const kept = useRef<{ recording: Recording; marked: WordStatus[]; now: WordStatus[] } | null>(null);
  useEffect(() => {
    if (phase !== "done" || !recording || (kept.current?.recording === recording && kept.current.now === status)) return;
    const again = kept.current?.recording === recording;
    kept.current = { recording, marked: again ? kept.current!.marked : status, now: status };
    if (!again) keepWhileDeveloping(finished(recording));
    (MINE ? keepOnMac : shareResult)(finished(recording, kept.current.marked));
  });

  const shownAt = pages[shownPage]?.[0];
  useEffect(() => {
    if (shownAt !== undefined) onPage?.(q.pageOf[words[shownAt].ayah]);
  }, [onPage, shownAt, words]);

  // Results (while reciting: what's shown so far). A portion you were given counts whole, from where you chose to
  // start (what you didn't get to is "not reached"); reciting freely (from the Quran tab), what counts is the
  // stretch you recited.
  const assigned = !!onRate;
  const scope = useMemo((): [number, number] => {
    if (assigned) return [from, words.length];
    let b = began;
    status.forEach((s, i) => {
      if (s !== "pending" && i >= began) b = i + 1;
    });
    return b > began ? [began, b] : [0, words.length];
  }, [assigned, from, began, status, words.length]);
  const counted = done ? status : view.status;
  const wrong = counted.filter((s) => s === "wrong").length;
  const skipped = counted.filter((s) => s === "skipped").length;
  const notReached = done ? status.slice(scope[0], scope[1]).filter((s) => s === "pending").length : 0;
  const hinted = hints.filter((h) => h > 0).length;
  const mistakes = wrong + skipped;
  /** Words you got right without help, but only after a long stop. */
  const slow = useMemo(() => new Set(stopped.filter((i) => status[i] === "correct" && !hints[i])), [stopped, status, hints]);
  /** Where it went wrong, or you needed a hint. Not marking mistakes, a word the phone didn't catch may have been right: those count half. */
  const slips = useMemo(() => {
    const missed = status.map((s, i) => s === "wrong" || s === "skipped" || hints[i] > 0).slice(...scope);
    const left = status.map((s) => s === "pending").slice(...scope);
    return mark ? countSlips(missed.map((m, i) => m || left[i])) : countSlips(left) + countSlips(missed) / 2;
  }, [status, hints, scope, mark]);
  const suggestion = suggestRating(scope[1] - scope[0], slips, slow.size, looked);
  const chosen = rating ?? suggestion;
  // The result opens on the first page with a mistake.
  if (done && !toMistake) {
    setToMistake(true);
    const first = status.findIndex((s, i) => s === "wrong" || s === "skipped" || hints[i] > 0);
    if (first >= 0) setPageRaw(pageOf(first));
  }
  // On a small phone the result covers the end of the page: the first mistake on it comes into view.
  const toMissed = useEffectEvent(() => {
    const [a, b] = pages[shownPage];
    const i = status.findIndex((s, k) => k >= a && k < b && (s === "wrong" || s === "skipped" || hints[k] > 0));
    document.querySelector(`[data-w="${i}"]`)?.scrollIntoView({ block: "nearest" });
  });
  useEffect(() => {
    if (!done) return;
    const id = requestAnimationFrame(() => toMissed());
    return () => cancelAnimationFrame(id);
  }, [done, shownPage]);

  /** Done: saves how it went (a portion from Today), and back to where Recite was opened. */
  const leave = async () => {
    setLeaving(true);
    try {
      await onRate?.(chosen);
    } catch (e) {
      setLeaving(false);
      throw e;
    }
    onLeave();
  };
  const currentAyah = words[Math.min(nextHidden, words.length - 1)]?.ayah;
  const ayahNo = currentAyah === undefined ? 0 : ayahs.indexOf(currentAyah) + 1;

  // Finished: the words missed are remembered, and those said right again let go of (each time you correct
  // the result too). Not marking mistakes, a word that wasn't heard may have been said right.
  const went = useMemo(
    () =>
      before &&
      places.map((place, i): [string, Went] => {
        const s = status[i];
        if (hints[i] > 0 || (mark && (s === "wrong" || s === "skipped"))) return [place, "missed"];
        return [place, s === "correct" && !given[i] && !looked ? "right" : "unsure"];
      }),
    [before, places, status, hints, mark, given, looked],
  );
  // (After that only what you correct, so it doesn't undo what practising these ayahs found.)
  const told = useRef<typeof went>(null);
  useEffect(() => {
    if (before && went) void keepMissed(before, went.filter(([, how], i) => how !== told.current?.[i][1]));
    told.current = went;
  }, [before, went]);
  /** Words missed on an earlier day and right now. */
  const fixed = before && went ? went.filter(([place, how]) => how === "right" && before[place] && before[place] !== localToday()).length : 0;
  /** What to mark on the page, a letter per word: "g", given; "m", missed last time; in the result "t", it took you a hint or a long stop. */
  const notes = useMemo(
    () =>
      places
        .map((place, i) =>
          given[i] ? "g" : !done ? (missed[place] ? "m" : "-") : slow.has(i) || (hints[i] > 0 && status[i] === "correct") ? "t" : "-",
        )
        .join(""),
    [places, done, given, missed, slow, hints, status],
  );

  if (!text) return <p className="text-sm text-muted">{t("Loading text…")}</p>;

  /** On from the result: the button that's always there. */
  const next: Action = practice?.next ?? (test ? { label: t("Another spot"), go: test.onNext } : { label: t("Done"), go: () => void leave() });

  if (practising)
    return (
      <Practice
        key={practising.round}
        drill={practising.drill}
        slot={slot}
        top={top}
        onPage={onPage}
        onAgain={practise}
        onWhole={() => {
          setPractising(null);
          restart();
        }}
        next={next}
      />
    );

  if (!canHear)
    return (
      <div className="space-y-2 rounded-2xl bg-surface-2 p-4 text-sm">
        <p>{t("This browser can't listen to you.")}</p>
        <p className="text-muted">{t("Open the app in an up-to-date Safari or Chrome.")}</p>
      </div>
    );

  if (phase === "error")
    return (
      <div className="space-y-2 rounded-2xl bg-danger-soft p-4 text-sm">
        <p>
          {t(
            "Recite and check couldn't start. Check your internet connection and try again.",
          )}
        </p>
        {errorMsg && <p className="text-xs text-muted">{errorMsg}</p>}
        <div className="flex flex-wrap gap-2">
          <Button onClick={() => setPhase("ready")}>{t("Try again")}</Button>
        </div>
      </div>
    );

  const listening = phase === "listening";
  const started = reciting;
  /** The line above the buttons: what's happening, or what to do. */
  const line = errorMsg ? (
    <span className="text-danger">{errorMsg}</span>
  ) : model === "checking" ? (
    t("Getting the Quran model ready…")
  ) : model ? (
    t("The Quran model isn't running on this Mac. Run install-hifz.sh again, then reload.")
  ) : ear.state === "loading" && ear.part > 0 && ear.part < 1 && heardBy === "ear" ? (
    t("Downloading what listens to you (40 MB, only once): {n}%. You can already start.", { n: Math.round(ear.part * 100) })
  ) : phase === "finishing" ? (
    t("Checking the last part…")
  ) : notCaught ? (
    <>
      {t("The phone didn't catch that word. Say it again, or:")}{" "}
      <button className="font-medium text-accent underline underline-offset-2" onClick={saidRight}>
        {t("I said it right")}
      </button>
    </>
  ) : quiet === "stopped" && listening && !shown ? (
    t("Stuck? Tap Hint. Done? Tap Finish.")
  ) : quiet && quiet !== "stopped" && listening ? (
    <span className="text-warn">
      {quiet === "phone"
        ? t("No sound is coming through. Some iPhones and iPads do that for a minute after you stop (a fault in iOS 27). Wait a little, then try again.")
        : t("I can't hear anything. Is the microphone allowed and not muted? Try speaking a little louder.")}
    </span>
  ) : listening && !micOn ? (
    t("Starting the microphone…")
  ) : unclear && listening ? (
    <span className="text-warn">{t("I can't make out every word. Hold the microphone closer (on a phone it's at the bottom).")}</span>
  ) : phase === "paused" ? (
    t("The microphone stopped. Tap Continue to go on.")
  ) : listening ? (
    <>
      {t("Ayah {n} of {total}", { n: ayahNo, total: ayahs.length })}
      {mark && mistakes > 0 && (
        <>
          {" · "}
          <span className="font-medium text-danger">{tp({ one: "{n} mistake", other: "{n} mistakes" }, mistakes)}</span>
        </>
      )}
    </>
  ) : notes.slice(...(pages[shownPage] ?? [])).includes("g") ? (
    t("Tap Start, then carry on from the green words.")
  ) : practice ? (
    t("Your turn. Tap Start and recite.")
  ) : tapped !== null && tapped === from ? (
    t("You'll start from ayah {n}. Tap it again to undo.", { n: q.ayahOf[words[tapped].ayah] })
  ) : from > 0 ? (
    t("You'll start on this page, or from the ayah you tap.")
  ) : ayahs.length > 1 ? (
    t("Tap Start, or first tap the ayah to start from.")
  ) : (
    t("Tap Start and recite from memory.")
  );

  /** One main button, always in the same place: start, and stop to see how it went. */
  const stop = listening || phase === "finishing";
  const main = (
    <button
      ref={mainButton}
      onClick={() => (listening ? void finish() : listen())}
      disabled={phase === "finishing" || model !== null}
      aria-label={stop ? t("Finish") : started ? t("Continue reciting") : t("Start reciting")}
      style={{ boxShadow: listening ? RING : undefined }}
      className={MAIN}
    >
      {stop ? <Icon d="M8 7h8a1 1 0 011 1v8a1 1 0 01-1 1H8a1 1 0 01-1-1V8a1 1 0 011-1z" fill size="h-5 w-5" /> : <Icon d={MIC} size="h-5 w-5" />}
      {stop ? t("Finish") : started ? t("Continue") : t("Start")}
    </button>
  );
  /** At most one more on each side of it: what helps you there… */
  const side = listening ? (
    <button onClick={hint} disabled={shown || nextHidden >= words.length} className={SIDE}>
      <Icon d="M9 18h6M10 21h4M12 3a6 6 0 00-3.5 10.9c.6.5 1 1.2 1 2V17h5v-1.1c0-.8.4-1.5 1-2A6 6 0 0012 3z" size="h-[18px] w-[18px]" />
      {t("Hint")}
    </button>
  ) : phase === "paused" ? (
    <button onClick={() => void finish()} className={SIDE}>
      {t("Finish")}
    </button>
  ) : phase === "ready" && practice ? (
    <button onClick={() => practice.onAgain(practice.drill)} className={SIDE}>
      {t("Listen again")}
    </button>
  ) : null;
  /** …and, reciting, all of the text to look at. (On the narrowest phones without words: they don't fit.) */
  const reveals = (listening || phase === "paused") && (
    <button onClick={toggleShown} title={shown ? t("Hide the text") : t("Show the text")} className={SIDE}>
      <Icon d={shown ? EYE_OFF : EYE} size="h-[18px] w-[18px]" />
      <span className="max-[374px]:hidden">{shown ? t("Hide") : t("Show all")}</span>
    </button>
  );

  // The result: on from here, or the one other thing you're likely to want.
  const trouble = done ? troubles(words, status, hints, mixed) : [];
  const drill =
    trouble.length > 0
      ? drillFor(
          q,
          trouble.map(({ ayah, missed, mixed }) => ({ ayah, word: missed[0] - words.findIndex((w) => w.ayah === ayah), mixed })),
          new Set([...ayahs, ...(units ?? []).flatMap((u) => u.ayahs)]),
          (a) => ayahWords(text[a]).length,
        )
      : null;
  const again: Action = practice ? { label: t("Recite it all again"), go: practice.onWhole } : { label: t("Recite again"), go: restart };
  const goesOn = !drill && !test && !!onward && status[words.length - 1] !== "pending";
  const other: Action = drill
    ? {
        label: tp({ one: "Practise {n} ayah", other: "Practise {n} ayahs" }, drill.recite.length),
        go: () => (practice?.onAgain ?? practise)(drill),
      }
    : test
      ? { label: t("Done"), go: () => void leave() }
      : goesOn
        ? onward
        : again;

  /** An arrow in the header, for a portion of several pages (the next one is to the left, as in a mushaf). */
  const arrow = (d: 1 | -1) => (
    <button
      onClick={() => setPage(shownPage + d)}
      disabled={!pages[shownPage + d]}
      aria-label={d > 0 ? t("Next page") : t("Previous page")}
      title={d > 0 ? t("Next page") : t("Previous page")}
      className="flex h-9 w-9 items-center justify-center rounded-full text-muted transition hover:bg-surface-2 hover:text-text disabled:opacity-30"
    >
      <Icon d={d > 0 ? "M15 6l-6 6 6 6" : "M9 6l6 6-6 6"} w={2} size="h-5 w-5" />
    </button>
  );
  return (
    <div className="flex min-h-0 flex-1 flex-col">
      <RecitedText
        words={words}
        range={pages[shownPage] ?? [0, words.length]}
        status={done ? status : view.status}
        hints={hints}
        soft={!mark}
        shown={shown && !done}
        done={done}
        next={nextHidden}
        started={started}
        onFix={fix}
        begin={from}
        onStart={phase === "ready" && !practice && !test ? startFrom : undefined}
        notes={notes}
        blank={!!test && !done}
      />
      {top &&
        createPortal(
          <>
            {pages.length > 1 && (done || (phase === "ready" && !practice && !test)) && (
              <div dir="ltr" className="flex">
                {arrow(1)}
                {arrow(-1)}
              </div>
            )}
            <More>
              {done ? (
                <>
                  {(drill || test || goesOn) && (
                    <MenuItem d={AGAIN} onClick={again.go}>
                      {again.label}
                    </MenuItem>
                  )}
                  <MenuItem d="M4 7h16M4 12h16M4 17h10" onClick={() => setDetails(!details)}>
                    {details ? t("Hide the details") : t("Details")}
                  </MenuItem>
                </>
              ) : (
                <>
                  {started && (
                    <MenuItem d={AGAIN} onClick={restart}>
                      {t("Start again")}
                    </MenuItem>
                  )}
                  {!started && (
                    <MenuItem d={shown ? EYE_OFF : EYE} onClick={toggleShown}>
                      {shown ? t("Hide the text") : t("Show the text")}
                    </MenuItem>
                  )}
                  {!started && (
                    <MenuItem
                      d={`${BOX}${mark ? "M8 12.5l3 3 5-6" : ""}`}
                      on={mark}
                      onClick={() => setMark(!mark)}
                      note={mark ? t("Wrong words are marked, and you go on.") : t("Now it waits until you say each word right.")}
                    >
                      {t("Mark mistakes")}
                    </MenuItem>
                  )}
                  {!started && leftover && (
                    <MenuItem
                      d="M12 4v11M7 11l5 5 5-5M5 20h14"
                      onClick={() => {
                        void saveRecording(leftover);
                        forgetUnfinished();
                        setLeftover(null);
                      }}
                      note={t("Your last recitation stopped before you finished it.")}
                    >
                      {t("Save its recording")}
                    </MenuItem>
                  )}
                </>
              )}
            </More>
          </>,
          top,
        )}
      {slot &&
        createPortal(
          done ? (
            <Result
              words={words}
              status={status}
              scope={scope}
              notReached={notReached}
              hinted={hinted}
              slow={slow.size}
              soft={!mark}
              looked={looked}
              fixed={fixed}
              // After a test: say where in the Quran it was. Otherwise only when it wasn't all of it: which ayahs count.
              place={
                test
                  ? `${stretch(words.slice(...scope))} · ${t("page {n}", { n: q.pageOf[words[scope[0]].ayah] })}`
                  : !practice && (scope[0] > lead || scope[1] < words.length)
                    ? stretch(words.slice(...scope))
                    : undefined
              }
              rating={onRate && { chosen, slips, onChoose: setRating }}
              trouble={trouble}
              details={details}
              heardLog={heardLog}
              onSaveRecording={recording ? () => void saveRecording(finished(recording)) : undefined}
              other={other}
              next={next}
              busy={leaving}
            />
          ) : (
            <div className="relative mx-auto max-w-xl px-2 pb-2 pt-1">
              {phase === "ready" && !practice && <ShareQuestion />}
              {/* One line: a longer message grows up over the page, so the page doesn't change size. */}
              <div className="relative mb-1.5 h-5">
                <p className="absolute inset-x-0 bottom-0 rounded-lg bg-surface px-2 py-0.5 text-center text-[13px] leading-4 text-muted" aria-live="polite">
                  {line}
                </p>
              </div>
              <Bar side={side} end={reveals}>
                {main}
              </Bar>
            </div>
          ),
          slot,
        )}
    </div>
  );
}

/** The ⋯ menu in the header: closes when you pick something, or tap anywhere else. */
function More({ children }: { children: ReactNode }) {
  const menu = useRef<HTMLDetailsElement>(null);
  const close = () => menu.current?.removeAttribute("open");
  useEffect(() => {
    const away = (e: PointerEvent) => {
      if (!menu.current?.contains(e.target as Node)) close();
    };
    document.addEventListener("pointerdown", away);
    return () => document.removeEventListener("pointerdown", away);
  }, []);
  return (
    <details ref={menu} className="group relative">
      <summary
        aria-label={t("More options")}
        title={t("More options")}
        className="flex h-9 w-9 cursor-pointer list-none items-center justify-center rounded-full text-muted transition hover:bg-surface-2 hover:text-text group-open:bg-surface-2 group-open:text-text [&::-webkit-details-marker]:hidden"
      >
        <svg viewBox="0 0 24 24" className="h-5 w-5" fill="currentColor" aria-hidden>
          <circle cx="5" cy="12" r="1.8" />
          <circle cx="12" cy="12" r="1.8" />
          <circle cx="19" cy="12" r="1.8" />
        </svg>
      </summary>
      <div onClick={close} className="absolute end-0 top-full z-20 mt-1 w-64 rounded-xl border border-border bg-surface p-1.5 shadow-lg">
        {children}
      </div>
    </details>
  );
}

/** A line of the ⋯ menu, with what it's like now under it. `on`: it's a switch, and the menu stays open so you see it change. */
function MenuItem({ d, on, onClick, note, children }: { d: string; on?: boolean; onClick: () => void; note?: string; children: ReactNode }) {
  return (
    <button
      aria-pressed={on}
      onClick={(e) => {
        if (on !== undefined) e.stopPropagation();
        onClick();
      }}
      className="flex w-full gap-2.5 rounded-lg px-2.5 py-2.5 text-start hover:bg-surface-2"
    >
      <Icon d={d} size="mt-px h-[18px] w-[18px]" className={on ? "text-accent" : "text-muted"} />
      <span className="min-w-0 text-sm font-medium">
        {children}
        {note && <span className="mt-0.5 block text-xs font-normal leading-snug text-muted">{note}</span>}
      </span>
    </button>
  );
}

/** Practising what you got wrong (recite/practice.ts): it's played for you first, then you recite. */
function Practice({
  drill,
  slot,
  top,
  onPage,
  onAgain,
  onWhole,
  next,
}: {
  drill: Drill;
  slot: HTMLElement | null;
  top: HTMLElement | null;
  onPage?: (page: number) => void;
  onAgain: (drill: Drill) => void;
  onWhole: () => void;
  next: Action;
}) {
  const [turn, setTurn] = useState(false);
  return turn ? (
    <ReciteCheck ayahs={drill.recite} slot={slot} top={top} onPage={onPage} onLeave={next.go} practice={{ drill, onAgain, onWhole, next }} />
  ) : (
    <ListenPlayer fill indices={drill.hear} slot={slot} onPage={onPage} onDone={() => setTurn(true)} />
  );
}

/** In the result, a word you got right, but with a hint or after a long stop. */
const TOOK_A_WHILE = "rounded-md bg-warn-soft";

/** A word's state in one letter, so a page can tell whether anything on it changed. */
const CODE: Record<WordStatus, string> = { pending: "p", correct: "c", wrong: "w", skipped: "s" };
const STATUS: Record<string, WordStatus> = { p: "pending", c: "correct", w: "wrong", s: "skipped" };

/**
 * The words of the page being recited: hidden bars, revealed words, hints and mistakes. One mushaf page
 * at a time, laid out as printed, redrawn only when a word on it changes.
 */
const RecitedText = memo(function RecitedText({
  words,
  range: [a, b],
  status,
  hints,
  soft,
  shown,
  done,
  next,
  started,
  onFix,
  begin,
  onStart,
  notes,
  blank,
}: {
  words: Word[];
  /** The page shown: [first word, end). */
  range: [number, number];
  status: WordStatus[];
  hints: number[];
  /** Not marking mistakes: words not heard show softly, not as mistakes. */
  soft: boolean;
  /** The text is shown (words not recited yet show faintly instead of as bars). */
  shown: boolean;
  done: boolean;
  next: number;
  started: boolean;
  onFix: (i: number, right: boolean) => void;
  /** The word you chose to start from: the ones before it show faintly, like what isn't part of the portion. */
  begin: number;
  /** You tapped an ayah, before you started (its first word). */
  onStart?: (i: number) => void;
  /** What to mark, a letter per word (see `notes` above). */
  notes: string;
  /** In a test: the rest of the page doesn't show (nor which ayahs and page these are). */
  blank: boolean;
}) {
  const lang = useLang();
  return (
    <TextPage
      key={a}
      words={words}
      from={a}
      to={b}
      states={status.slice(a, b).map((s) => CODE[s]).join("")}
      hints={hints.slice(a, b).join(",")}
      soft={soft}
      shown={shown}
      done={done}
      next={next >= a && next < b ? next : -1}
      started={started}
      onFix={onFix}
      begin={begin}
      onStart={onStart}
      notes={notes.slice(a, b)}
      blank={blank}
      lang={lang}
    />
  );
});

/** One mushaf page of the portion's words (the rest of the page shown faintly). */
const TextPage = memo(function TextPage({
  words,
  from,
  to,
  states,
  hints,
  soft,
  shown,
  done,
  next,
  started,
  onFix,
  begin,
  onStart,
  notes,
  blank,
}: {
  words: Word[];
  from: number;
  to: number;
  soft: boolean;
  shown: boolean;
  /** Each word's state, one letter per word (`CODE`). */
  states: string;
  /** Hint presses per word, comma-separated. */
  hints: string;
  done: boolean;
  /** The word you're at, if it's on this page (else -1). */
  next: number;
  started: boolean;
  onFix: (i: number, right: boolean) => void;
  begin: number;
  onStart?: (i: number) => void;
  /** What to mark, a letter per word. */
  notes: string;
  blank: boolean;
  /** Redraws the page when the language changes (its tooltip). */
  lang: string;
}) {
  const data = useMushaf();
  const hint = hints.split(",").map(Number);
  if (!data || data === "error") return null;
  const page = q.pageOf[words[from]?.ayah ?? 0];
  // Each piece of an ayah's text on this page → the word it is (a sign goes with the word before it).
  const wordAt = new Map<number, number[]>();
  for (let i = from; i < to; i++) {
    const a = words[i].ayah;
    if (!wordAt.has(a)) wordAt.set(a, wordsOfPieces(data.text[a]).map((k) => i + k));
  }

  /** Not part of this: an ayah that isn't in the portion, or comes before where you chose to start. */
  const outside = (a: number) => (wordAt.get(a)?.[0] ?? -1) < begin;

  const draw = (i: number, text: string, mark: boolean) => {
    const k = i - from;
    const st = STATUS[states[k]];
    const isShown = done || st !== "pending";
    const isGiven = !isShown && notes[k] === "g";
    const missed = notes[k] === "m";
    if (mark) return isShown || isGiven || shown ? text : <span className="text-transparent">{text}</span>;
    const fixable = done && st !== "pending" && notes[k] !== "g";
    const hintShown = !isShown && !shown && hint[k] > 0;
    /** Where you are, or (you tapped an ayah) where you'll start. */
    const here = i === next && (started || begin > from);
    if (!isShown && !isGiven && !hintShown && !shown) {
      // Hidden: a slim word-shaped bar, as wide as the word itself.
      return (
        <span data-w={i} data-hidden="">
          <Hidden
            text={text}
            className={`${missed ? MISSED_BAR : here ? "bg-accent/35" : "bg-border"} ${here && started ? "motion-safe:animate-pulse" : ""}`}
          />
        </span>
      );
    }
    const cls = isGiven
      ? "text-accent"
      : hintShown
        ? "text-muted"
        : soft && (st === "wrong" || st === "skipped")
          ? "rounded-md text-muted underline decoration-dotted [text-decoration-skip-ink:none] decoration-1 underline-offset-8"
          : st === "wrong"
            ? "rounded-md bg-danger-soft text-danger"
            : st === "skipped"
              ? "rounded-md text-warn underline decoration-dotted [text-decoration-skip-ink:none] decoration-2 underline-offset-8"
              : isShown
                ? done && st === "pending"
                  ? "text-muted"
                  : notes[k] === "t"
                    ? TOOK_A_WHILE
                    : ""
                : here
                  ? "rounded-md bg-accent/15 text-muted"
                  : "text-muted";
    return (
      <span
        className={`transition-colors duration-500 ${cls} ${missed && !isShown ? MISSED : ""} ${fixable ? "cursor-pointer" : ""}`}
        data-w={i}
        title={fixable ? (st === "correct" ? t("Tap if you got it wrong") : t("Tap if you said it right")) : undefined}
        onClick={fixable ? () => onFix(i, st !== "correct") : undefined}
      >
        {hintShown ? hintText(text, hint[k]) : text}
      </span>
    );
  };

  return (
    <MushafPage
      page={page}
      data={data}
      fill
      hold={done}
      footer={
        <div className="relative flex h-5 items-center justify-center text-[11px]">
          {!blank && <PageNumber page={page} />}
          <span className="absolute end-0">
            <WrongLastTime n={notes.slice(Math.max(0, begin - from)).split("m").length - 1} />
          </span>
        </div>
      }
      dim={outside}
      onPick={onStart && ((a) => wordAt.has(a) && onStart(wordAt.get(a)![0]))}
      labels={!blank}
      word={(a, piece, text) => {
        const i = outside(a) ? undefined : wordAt.get(a)?.[piece];
        if (i !== undefined) return draw(i, text, isMark(text.trim()));
        if (!blank) return text;
        return isMark(text.trim()) ? <span className="text-transparent">{text}</span> : <Hidden text={text} />;
      }}
    />
  );
});

/** Plays one ayah in the reciter chosen for Listen. */
let player: HTMLAudioElement | null = null;
function playAyah(ayah: number) {
  let id: string | null = null;
  try {
    id = localStorage.getItem("hifz:reciter");
  } catch {
    /* ignore */
  }
  player?.pause();
  player = newAudio(audioUrl(reciterById(id), ayah));
  void player.play().catch(() => {});
}

/** An ayah with a mistake or a hint: the words it was, and the ayahs you went into from there. */
type Trouble = { ayah: number; missed: number[]; mixed: number[] };
function troubles(words: Word[], status: WordStatus[], hints: number[], left: [at: number, ayah: number][]): Trouble[] {
  const missed = (i: number) => status[i] === "wrong" || status[i] === "skipped" || hints[i] > 0;
  const out: Trouble[] = [];
  words.forEach((w, i) => {
    if (!missed(i)) return;
    if (out.at(-1)?.ayah !== w.ayah) out.push({ ayah: w.ayah, missed: [], mixed: [] });
    out.at(-1)!.missed.push(i);
  });
  // (The word you left the page at may have been one that sounds the same: the mistake is it or one right after it.)
  for (const [at, ayah] of left) {
    const i = [0, 1, 2, 3].map((k) => at + k).find(missed);
    const from = i !== undefined && out.find((x) => x.missed.includes(i));
    if (from && !from.mixed.includes(ayah)) from.mixed.push(ayah);
  }
  return out;
}

/** "An-Nas 3–6"; over more than two surahs, only from where to where. */
function stretch(words: Word[]): string {
  const ayahs = [...new Set(words.map((w) => w.ayah))];
  const surahs = new Set(ayahs.map((a) => q.surahOf[a]));
  return surahs.size > 2 ? `${q.label(ayahs[0])} – ${q.label(ayahs[ayahs.length - 1])}` : q.rangeLabel(ayahs);
}

/** How it went, in a line or two, and what to do now: on from here, or the one other thing you're likely to want. */
function Result(p: {
  words: Word[];
  status: WordStatus[];
  /** The words that count: all of them, or (reciting freely) the stretch recited. */
  scope: [number, number];
  notReached: number;
  hinted: number;
  /** How many words were right only after a long stop. */
  slow: number;
  /** Not marking mistakes: words not heard right are "not heard", not mistakes. */
  soft: boolean;
  /** The text was shown while reciting. */
  looked: boolean;
  /** Words missed on an earlier day that were right now. */
  fixed: number;
  /** Where in the Quran it was, after a test or when it wasn't all of it. */
  place?: string;
  /** What it's saved as (a portion from Today). `slips`: where it went wrong, words next to each other counting once (`countSlips`). */
  rating?: { chosen: Rating; slips: number; onChoose: (r: Rating) => void };
  trouble: Trouble[];
  /** Shows the details: each mistake, and what was heard. */
  details: boolean;
  heardLog: string[];
  /** Saves a recording of this recitation (no sound), to report a problem. */
  onSaveRecording?: () => void;
  other: Action;
  next: Action;
  busy: boolean;
}) {
  const total = p.scope[1] - p.scope[0];
  const right = p.status.slice(...p.scope).filter((s) => s === "correct").length;
  const missed = p.status.filter((s) => s === "wrong" || s === "skipped").length;
  const went = [
    missed && (p.soft ? tp({ one: "{n} word not heard", other: "{n} words not heard" }, missed) : tp({ one: "{n} mistake", other: "{n} mistakes" }, missed)),
    p.notReached && tp({ one: "{n} word not reached", other: "{n} words not reached" }, p.notReached),
    p.hinted && tp({ one: "{n} hint", other: "{n} hints" }, p.hinted),
  ].filter(Boolean);
  // (With mistakes, these lines stay when you've tapped the last one, so nothing moves, and you can take it back.)
  const [hadMissed] = useState(missed > 0);
  const anyMissed = hadMissed || missed > 0;
  const more = [
    p.place,
    (anyMissed || went.length > 0) && t("{right} of {total} words right", { right, total }),
    p.slow && tp({ one: "{n} long stop", other: "{n} long stops" }, p.slow),
    p.looked && t("the text was shown"),
  ].filter(Boolean);
  const [changing, setChanging] = useState(false);
  // It may come by itself just as you reach for Finish: a tap in its first moment wasn't meant for these buttons.
  const [ready, setReady] = useState(false);
  useEffect(() => {
    const id = setTimeout(() => setReady(true), 500);
    return () => clearTimeout(id);
  }, []);

  /** Why it isn't Strong. (Not marking mistakes, words not heard may have been right: no reason to give.) */
  const most = strongest(total);
  const slips = p.rating?.slips ?? 0;
  const why =
    !p.soft && slips > most.slips
      ? p.hinted
        ? tp({ one: "A mistake or hint in {n} place. Strong allows {max}.", other: "Mistakes or hints in {n} places. Strong allows {max}." }, slips, { max: most.slips })
        : tp({ one: "A mistake in {n} place. Strong allows {max}.", other: "Mistakes in {n} places. Strong allows {max}." }, slips, { max: most.slips })
      : p.slow > most.stops
        ? tp({ one: "{n} long stop. Strong allows {max}.", other: "{n} long stops. Strong allows {max}." }, p.slow, { max: most.stops })
        : p.looked
          ? t("The text was shown. Strong is from memory.")
          : null;

  return (
    <div className="mx-auto flex max-h-[60dvh] max-w-xl flex-col gap-3 px-3 pb-2.5 pt-3">
      <div className="min-h-0 space-y-1 overflow-y-auto overscroll-contain text-center text-[13px] leading-5 text-muted">
        <p className="text-[17px] font-semibold leading-6 text-text" role="status">
          {went.join(" · ") || t("No mistakes. Masha'Allah!")}
        </p>
        {more.length > 0 && <p>{more.join(" · ")}</p>}
        {p.fixed > 0 && (
          <p className="font-medium text-accent">✓ {tp({ one: "Fixed: {n} word you got wrong last time", other: "Fixed: {n} words you got wrong last time" }, p.fixed)}</p>
        )}
        {anyMissed && <p>{p.soft ? t("Said a grey word right? Tap it to count it.") : t("Said it right? Tap the word.")}</p>}
        {p.rating && (
          <p>
            {t("Rating")}: <span className="font-medium text-text">{t(RATING_LABEL[p.rating.chosen])}</span> ·{" "}
            <button className="-my-2 py-2 font-medium text-accent" aria-expanded={changing} onClick={() => setChanging(!changing)}>
              {t("change")}
            </button>
          </p>
        )}
        {p.rating && changing && (
          <div className="space-y-1.5 py-1">
            <div className="flex justify-center gap-1.5" role="radiogroup" aria-label={t("Rating")}>
              {(["weak", "okay", "strong"] as Rating[]).map((r) => (
                <button
                  key={r}
                  role="radio"
                  aria-checked={p.rating!.chosen === r}
                  onClick={() => p.rating!.onChoose(r)}
                  className={`h-9 rounded-full border px-4 font-medium ${p.rating!.chosen === r ? "border-accent bg-accent text-accent-text" : "border-border hover:text-text"}`}
                >
                  {t(RATING_LABEL[r])}
                </button>
              ))}
            </div>
            {why && <p>{why}</p>}
          </div>
        )}
        {p.details && <Details {...p} />}
      </div>
      <div className={`grid shrink-0 grid-cols-2 gap-2 ${ready ? "" : "pointer-events-none"}`}>
        <button onClick={p.other.go} className="h-12 truncate rounded-2xl bg-surface-2 px-2 text-[15px] font-semibold transition active:scale-[.97]">
          {p.other.label}
        </button>
        <button
          onClick={p.next.go}
          disabled={p.busy}
          className="h-12 truncate rounded-2xl bg-accent px-2 text-[15px] font-semibold text-accent-text transition active:scale-[.97] disabled:opacity-50"
        >
          {p.next.label}
        </button>
      </div>
    </div>
  );
}

/** From ⋯: the mistakes ayah by ayah, to listen to, and what the app heard. */
function Details(p: { words: Word[]; status: WordStatus[]; soft: boolean; trouble: Trouble[]; heardLog: string[]; onSaveRecording?: () => void }) {
  // An ayah you're hearing stops when you go on.
  useEffect(() => () => player?.pause(), []);
  return (
    <div className="mt-2 space-y-3 border-t border-border pt-3 text-start text-xs">
      {p.trouble.length > 0 && (
        <ul className="space-y-1.5">
          {p.trouble.map(({ ayah, missed, mixed }) => (
            <li key={ayah} className="flex items-center gap-2 rounded-xl bg-surface-2 py-1 pe-3 ps-1.5">
              <button
                onClick={() => playAyah(ayah)}
                aria-label={t("Listen to {ayah}", { ayah: q.rangeLabel([ayah]) })}
                className="flex h-8 w-8 shrink-0 items-center justify-center rounded-full bg-accent text-accent-text"
              >
                <Icon d="M8 5v14l11-7z" fill size="h-4 w-4" />
              </button>
              <span className="shrink-0">
                {q.rangeLabel([ayah])}
                {mixed.map((m) => (
                  <button
                    key={m}
                    onClick={() => playAyah(m)}
                    aria-label={t("Mixed up with {ayah}. Tap to hear it.", { ayah: q.rangeLabel([m]) })}
                    title={t("Mixed up with {ayah}. Tap to hear it.", { ayah: q.rangeLabel([m]) })}
                    className="-my-2 block py-1 font-medium text-accent"
                  >
                    ↔ {q.surahOf[m] === q.surahOf[ayah] ? q.ayahOf[m] : q.rangeLabel([m])}
                  </button>
                ))}
              </span>
              <span className="quran ms-auto min-w-0 truncate text-xl! leading-[2]!" lang="ar" dir="rtl">
                {missed.map((i, j) => (
                  <Fragment key={i}>
                    {j > 0 && (missed[j - 1] === i - 1 ? " " : " … ")}
                    <span
                      className={
                        p.status[i] === "correct"
                          ? TOOK_A_WHILE
                          : p.soft || p.status[i] === "pending"
                            ? "text-muted"
                            : p.status[i] === "wrong"
                              ? "text-danger"
                              : "text-warn"
                      }
                    >
                      {p.words[i].text}
                    </span>
                  </Fragment>
                ))}
              </span>
            </li>
          ))}
        </ul>
      )}
      {p.heardLog.length > 0 && (
        <div>
          <p className="font-medium text-text">{t("What the app heard")}</p>
          <p className="leading-relaxed" lang="ar" dir="rtl">
            {p.heardLog.join(" · ")}
          </p>
        </div>
      )}
      {p.onSaveRecording && (
        <div className="space-y-1">
          <Button onClick={p.onSaveRecording}>{t("Save a recording")}</Button>
          <p>{t("Something not right? The recording has what your phone heard and when (no sound). Send it along when you report a problem.")}</p>
        </div>
      )}
    </div>
  );
}
