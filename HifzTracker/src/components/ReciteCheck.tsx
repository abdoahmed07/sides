"use client";
import { Fragment, memo, useCallback, useEffect, useEffectEvent, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { localToday } from "@/core/dates";
import { useMissed, useUnits } from "@/data/hooks";
import { keepMissed, q } from "@/lib/app";
import { getLang, isRtl, t, tp, tx } from "@/i18n";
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
  strongest,
  suggestRating,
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
import { drillFor, type Drill, type Wrong } from "@/recite/practice";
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
import { Hidden, loadText, MISSED, MISSED_BAR, PageNumber } from "./AyahText";
import { ListenPlayer } from "./Listen";
import { MushafPage, useMushaf } from "./Mushaf";
import { ShareQuestion } from "./Share";
import { wordsOfPieces } from "@/core/quran/mushaf";
import { Button, RoundButton } from "./ui";

type Word = { ayah: number; text: string; last: boolean };
type Phase =
  | "ready"
  | "listening"
  | "paused"
  | "finishing"
  | "done"
  | "error";

/**
 * Marking mistakes, or waiting on each word until it's heard right. On a phone, waiting is the default:
 * phones mishear, and a word marked wrong that you said right is worse than one you have to say again.
 * On the Mac, the Quran model hears well enough to mark them unless you chose to wait.
 */
const MARK_KEY = "hifz:markMistakes";
function initialMark(): boolean {
  try {
    const chosen = localStorage.getItem(MARK_KEY);
    return chosen ? chosen === "1" : MINE;
  } catch {
    return MINE;
  }
}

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
  "no-model": tx("What listens to you couldn't be downloaded. Check your internet connection, then tap the microphone again."),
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
  if (MINE) return "mac";
  return earFits() && (readyIn() < SOON_MS || !webSpeechAvailable()) ? "ear" : "dictation";
}

/**
 * Recite from memory with the text hidden; the app listens and reveals each
 * word you get right, live and strictly in order. A mistake shows once you've
 * moved past it. At the end: a score, the mistakes per ayah (with the correct
 * recitation to listen to, and practising them) and a suggested rating to confirm.
 * The words you missed are marked when their page comes up again (recite/missed.ts).
 */
export function ReciteCheck({
  ayahs,
  onRate,
  slot,
  startPage,
  onPage,
  practice,
  test,
}: {
  ayahs: number[];
  /** The mushaf page you were looking at: reciting opens there. */
  startPage?: number;
  onRate?: (r: Rating) => Promise<void> | void;
  /** Where the controls go (the reader's bar at the bottom). */
  slot: HTMLElement | null;
  /** Told the mushaf page shown, when it changes. */
  onPage?: (page: number) => void;
  /** Practising what you got wrong in a recitation: hearing it first (again), and back to the result. */
  practice?: { drill: Drill; onAgain: (drill: Drill) => void; onDone: () => void };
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
  /** (For the screen: by the phone's own model.) */
  const [byEar, setByEar] = useState(false);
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
  const [mark, setMarkRaw] = useState(initialMark);
  const setMark = (m: boolean) => {
    setMarkRaw(m);
    try {
      localStorage.setItem(MARK_KEY, m ? "1" : "0");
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
  /** Nothing heard for a while: you're quiet, or it's the phone's own fault. */
  const [quiet, setQuiet] = useState<false | "you" | "phone">(false);
  const [heardLog, setHeardLog] = useState<string[]>([]);
  const [rating, setRating] = useState<Rating | null>(null);
  const [saved, setSaved] = useState(false);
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
  /** The rings around the microphone button: moved straight from the mic, without redrawing the page. */
  const ring = useRef<HTMLSpanElement>(null);
  const halo = useRef<HTMLSpanElement>(null);
  /** Phone recognition gives no sound level: this listens alongside it for the rings. */
  const meter = useRef<LevelMeter | null>(null);
  const meterSince = useRef(0);
  /** A recording of this recitation (no sound), to save if something went wrong. */
  const recorder = useRef<Recorder | null>(null);
  const [recording, setRecording] = useState<Recording | null>(null);
  /** The recording of a recitation left without finishing it (something went wrong), to save now. */
  const [leftover, setLeftover] = useState<Recording | null>(unfinished);
  /** Without a meter (phones), the rings follow the words coming in: their level as it eases down. */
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
  /** Where you started reciting, when it isn't where the portion starts (found from your first words). */
  const [start, setStart] = useState<number | null>(null);
  const startAt = useRef<number | null>(null);
  /** Whether you've started: any word settled yet. */
  const begun = useRef(!!test);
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
  /** What shows while reciting: settled words, then live ones, strictly in order (from where you started). */
  const view = useMemo(() => reveal(status, live, live?.start ?? start ?? lead, !mark, given), [status, live, start, lead, mark, given]);

  const reset = () => {
    pointer.current = 0;
    way.current = null;
    hearing.current = null;
    heardFor.current = new Map();
    startAt.current = null;
    begun.current = !!test;
    recorder.current = null;
    setRecording(null);
    setStart(null);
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
    setSaved(false);
  };

  // ---- Phone recognition ----

  /** The microphone level (0–1) on the rings around the button, straight to the page (no redraw). */
  const showLevel = (l: number) => {
    if (ring.current) ring.current.style.transform = `scale(${1 + l * 0.32})`;
    if (halo.current) {
      halo.current.style.transform = `scale(${1 + l * 0.75})`;
      halo.current.style.opacity = String(0.25 + l * 0.75);
    }
    if (l > 0.3) lastSound.current = Date.now();
  };

  /** Without a level to show (the phone's recognition), the rings follow the words heard: up with each, easing down after. */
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
      statuses: (updates) =>
        setStatus((prev) => {
          const next = prev.length === expected.length ? [...prev] : expected.map((): WordStatus => "pending");
          // (A word given to you is never a mistake.)
          for (const [i, st] of updates) next[i] = given[i] ? "correct" : st;
          return next;
        }),
      start: (i) => {
        startAt.current = i;
        setStart(i);
      },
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
    // You go on from the words given: told so, a model notices words left out right after them. (The phone's
    // recognition finds where you start by itself, as always.)
    pointer.current = Math.max(pointer.current, lead);
    hearing.current = new (way.current === "mac" ? FrameHearing : LetterHearing)(expected, known(text!), searchEnd, on, pointer.current, mark);
    if (lead && pointer.current === lead) hearing.current.begun = true;
    return hearing.current;
  };

  /** Where the Hearing has got to, for the rest of the screen. */
  const caughtUp = () => {
    const h = hearing.current;
    if (!h) return;
    pointer.current = h.pointer;
    begun.current = h.begun;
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
    setErrorMsg(p === "unavailable" && workedBefore ? t("The microphone didn't start. Tap it to try again.") : t(PROBLEM[p]));
    setPhase(begun.current || pointer.current > 0 ? "paused" : "ready");
  };

  /** The recognition didn't start after a tap: let it go, and say so (a tap tries again). */
  const stuck = () => {
    recorder.current?.add("stuck");
    const s = speech.current;
    speech.current = null;
    s?.detach();
    stopMeter();
    setErrorMsg(t("The microphone didn't start. Tap it to try again."));
    setPhase("paused");
  };

  // The phone's recognition has no sound level: warn when nothing has been heard for a while. And a
  // start that never came is stuck.
  const checkListening = useEffectEvent(() => {
    setQuiet(Date.now() - lastSound.current > 8000 && (way.current === "dictation" && deafAfterStop() ? "phone" : "you"));
    if (!micOnNow.current && saysStarted && Date.now() - listenAt.current > STUCK_MS) stuck();
  });
  useEffect(() => {
    if (phase !== "listening") return;
    const id = setInterval(() => checkListening(), 1000);
    return () => clearInterval(id);
  }, [phase]);

  // The screen stays on while you recite: you don't touch it for minutes, and a locked phone stops listening.
  useEffect(() => {
    if (phase !== "listening") return;
    const lock = navigator.wakeLock?.request("screen").catch(() => null);
    return () => void lock?.then((l) => l?.release());
  }, [phase]);

  // ---- Controls ----

  /** Not started yet, on a later page: reciting starts on the page shown. */
  const beginHere = () => {
    if (!begun.current && startAt.current === null && pages[page] && pages[page][0] > pointer.current) {
      pointer.current = pages[page][0];
      startAt.current = pages[page][0];
      setStart(pages[page][0]);
      hearing.current?.startAt(pages[page][0]);
    }
  };

  /**
   * Checking yourself, with the mic off: the rest of the ayah you're at counts as said right (a word you
   * got wrong, you tap). The microphone carries on from after it.
   */
  const ayahRight = () => {
    beginHere();
    const from = view.next;
    if (from >= words.length) return;
    let end = from;
    while (end < words.length && words[end].ayah === words[from].ayah) end++;
    recorder.current?.add("ayah-right", [from, end]);
    setStatus((prev) => {
      const next = prev.length === expected.length ? [...prev] : expected.map((): WordStatus => "pending");
      for (let i = from; i < end; i++) if (next[i] === "pending") next[i] = "correct";
      return next;
    });
    pointer.current = end;
    begun.current = true;
    // What the microphone hears next is followed from here.
    hearing.current = null;
    if (phase === "ready") setPhase("paused");
  };

  const listen = () => {
    setErrorMsg(null);
    setQuiet(false);
    lastSound.current = Date.now();
    beginHere();
    recorder.current ??= new Recorder({
      ua: navigator.userAgent,
      lang: getLang(),
      standalone: matchMedia("(display-mode: standalone)").matches,
      href: location.pathname + location.search,
      ayahs: [ayahs[0], ayahs[ayahs.length - 1]],
      words: expected.length,
      page: q.pageOf[words[pages[page]?.[0] ?? 0]?.ayah ?? ayahs[0]],
      mark,
      build: process.env.NEXT_PUBLIC_VERCEL_GIT_COMMIT_SHA?.slice(0, 7) ?? process.env.NODE_ENV,
      date: new Date().toISOString(),
      meter: meterFits() && !meterOff(),
    });
    way.current ??= bestWay();
    setByEar(way.current === "ear");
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
    const rec = recorder.current?.finish(undefined);
    if (recorder.current) forgetUnfinished(recorder.current.date);
    recorder.current = null;
    if (rec) setRecording(rec);
    setBefore(missed);
    setPhase("done");
  };

  /**
   * Stop and start over: everything heard so far is dropped, and the page where you started is shown,
   * ready for a tap on the microphone.
   */
  const restart = () => {
    recorder.current?.add("restart");
    clearTimeout(settleTimer.current);
    stopMeter();
    const s = speech.current;
    speech.current = null;
    s?.detach();
    if (recorder.current) forgetUnfinished(recorder.current.date);
    const from = pageOf(start ?? pointer.current);
    reset();
    setErrorMsg(null);
    setPageRaw(from);
    setPhase("ready");
  };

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

  /** The page shown: while reciting, the one you're on; otherwise the one picked (where you paused or finished). */
  const shownPage = phase === "listening" || phase === "finishing" ? pageOf(Math.min(nextHidden, words.length - 1)) : Math.min(page, pages.length - 1);
  /** A recording with how it ended, to save: what each word came to (`marked`: before you tapped any of them). */
  const finished = (rec: Recording, marked?: WordStatus[]): Recording => {
    const codes = (s: WordStatus[]) => s.map((x) => CODE[x]).join("");
    return { ...rec, result: { start, statuses: codes(status), ...(marked && { marked: codes(marked) }) } };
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

  /** The ⋯ menu: closes when you tap anywhere else. */
  const more = useRef<HTMLDetailsElement>(null);
  const closeMore = () => more.current?.removeAttribute("open");
  useEffect(() => {
    const away = (e: PointerEvent) => {
      if (!more.current?.contains(e.target as Node)) closeMore();
    };
    document.addEventListener("pointerdown", away);
    return () => document.removeEventListener("pointerdown", away);
  }, []);

  // Results (while reciting: what's shown so far). A portion you were given counts whole (what you didn't
  // get to is "not reached"); reciting freely (from the Quran tab), what counts is the stretch you recited.
  const assigned = !!onRate;
  const scope = useMemo((): [number, number] => {
    if (assigned) return [0, words.length];
    const a = start ?? lead;
    let b = a;
    status.forEach((s, i) => {
      if (s !== "pending" && i >= a) b = i + 1;
    });
    return b > a ? [a, b] : [0, words.length];
  }, [assigned, start, lead, status, words.length]);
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
  const suggestion = suggestRating(scope[1] - scope[0], slips, slow.size);
  const chosen = rating ?? suggestion;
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

  if (practising)
    return (
      <Practice
        key={practising.round}
        drill={practising.drill}
        slot={slot}
        onPage={onPage}
        onAgain={practise}
        onDone={() => {
          setPractising(null);
          if (shownAt !== undefined) onPage?.(q.pageOf[words[shownAt].ayah]);
        }}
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
  const started = listening || phase === "paused" || phase === "finishing";
  const onThisPage = notes.slice(...(pages[shownPage] ?? []));
  /** The line above the buttons: what's happening, or what to do. */
  const line = errorMsg ? (
    <span className="text-danger">{errorMsg}</span>
  ) : model === "checking" ? (
    t("Getting the Quran model ready…")
  ) : model ? (
    t("The Quran model isn't running on this Mac. Run install-hifz.sh again, then reload.")
  ) : ear.state === "loading" && ear.part > 0 && ear.part < 1 && (byEar || phase === "ready") ? (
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
  ) : quiet && listening ? (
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
    <>
      {t("Paused. Tap the microphone to continue, or check yourself: ✓✓ for each ayah said right, then tap any word you got wrong.")}{" "}
      <button className="font-medium text-accent underline underline-offset-2" onClick={() => void finish()}>
        {t("Finish")}
      </button>
    </>
  ) : listening ? (
    <>
      {t("Ayah {n} of {total}", { n: ayahNo, total: ayahs.length })}
      {mark && (
        <>
          {" · "}
          <span className={mistakes ? "font-medium text-danger" : ""}>{tp({ one: "{n} mistake", other: "{n} mistakes" }, mistakes)}</span>
        </>
      )}
    </>
  ) : practice ? (
    <>
      {onThisPage.includes("g") ? t("Tap the microphone, then carry on from the green words.") : t("Your turn. Tap the microphone and recite.")}{" "}
      <button className="font-medium text-accent underline underline-offset-2" onClick={() => practice.onAgain(practice.drill)}>
        {t("Listen again")}
      </button>
    </>
  ) : test ? (
    t("Tap the microphone, then carry on from the green words.")
  ) : page > 0 ? (
    t("You'll start on this page")
  ) : onThisPage.includes("m") ? (
    t("Red: words you got wrong last time. Tap the microphone and start.")
  ) : (
    t("Tap the microphone and start reciting. Use the bulb if you get stuck.")
  );
  const pageBar = <PageBar pages={pages} page={shownPage} onPage={setPage} locked={listening || phase === "finishing"} />;
  /** A page arrow at each end of the bar (the next page is to the left, as in a mushaf). */
  const arrow = (d: 1 | -1, edge: string) => (
    <button
      onClick={() => setPage(shownPage + d)}
      disabled={listening || phase === "finishing" || !pages[shownPage + d]}
      aria-label={d > 0 ? t("Next page") : t("Previous page")}
      title={d > 0 ? t("Next page") : t("Previous page")}
      className={`${edge} flex h-10 w-8 shrink-0 items-center justify-center rounded-full text-muted transition hover:text-text disabled:opacity-30 ${pages.length > 1 ? "" : "invisible"}`}
    >
      <svg viewBox="0 0 24 24" className="h-5 w-5" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden>
        <path d={d > 0 ? "M15 6l-6 6 6 6" : "M9 6l6 6-6 6"} />
      </svg>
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
        markable={phase === "paused"}
        onFix={fix}
        notes={notes}
        blank={!!test && !done}
      />
      {slot &&
        createPortal(
          done ? (
            <div className="mx-auto max-h-[55dvh] max-w-xl space-y-2 overflow-y-auto overscroll-contain px-3 py-2.5">
              {pages.length > 1 && <div className="flex justify-center text-xs text-muted">{pageBar}</div>}
              <Summary
                words={words}
                ayahs={ayahs}
                status={status}
                notReached={notReached}
                scope={scope}
                hinted={hinted}
                hints={hints}
                mixed={mixed}
                slow={slow}
                slips={slips}
                fixed={fixed}
                suggestion={suggestion}
                chosen={chosen}
                onChoose={setRating}
                saved={saved}
                heardLog={heardLog}
                onSaveRecording={recording ? () => void saveRecording(finished(recording)) : undefined}
                soft={!mark}
                looked={looked}
                onSave={
                  onRate
                    ? async () => {
                        await onRate(chosen);
                        setSaved(true);
                      }
                    : undefined
                }
                onAgain={() => {
                  reset();
                  setPhase("ready");
                }}
                drillFor={(wrong) =>
                  drillFor(q, wrong, new Set([...ayahs, ...(units ?? []).flatMap((u) => u.ayahs)]), (a) => ayahWords(text[a]).length)
                }
                onPractise={(drill) => {
                  player?.pause();
                  (practice?.onAgain ?? practise)(drill);
                }}
                place={!!test}
                next={test ? { label: t("Another spot"), go: test.onNext } : practice && { label: t("Done"), go: practice.onDone }}
              />
            </div>
          ) : (
            <div className="relative mx-auto max-w-xl px-2 pb-1.5 pt-1">
              {phase === "ready" && !practice && <ShareQuestion />}
              {/* One line: a longer message grows up over the page, so the page doesn't change size. */}
              <div className="relative h-5">
                <p className="absolute inset-x-0 bottom-0 rounded-lg bg-surface px-2 py-0.5 text-center text-[11px] leading-4 text-muted" aria-live="polite">
                  {line}
                </p>
              </div>
              <div className="flex items-center gap-2 sm:gap-4">
                {arrow(isRtl() ? -1 : 1, "me-auto")}
                <RoundButton label={shown ? t("Hide the text") : t("Show the text")} onClick={toggleShown} active={shown}>
                  {shown ? (
                    <path d="M3 3l18 18M10.6 5.1A10 10 0 0112 5c6.5 0 10 7 10 7a17 17 0 01-3.2 4.1M6.6 6.6C3.7 8.4 2 12 2 12s3.5 7 10 7c1.8 0 3.4-.5 4.8-1.3M9.9 9.9a3 3 0 004.2 4.2" />
                  ) : (
                    <>
                      <path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z" />
                      <circle cx="12" cy="12" r="3" />
                    </>
                  )}
                </RoundButton>
                <RoundButton label={t("Hint")} onClick={hint} disabled={nextHidden >= words.length || phase === "finishing"}>
                  <path d="M9 18h6M10 21h4M12 3a6 6 0 00-3.5 10.9c.6.5 1 1.2 1 2V17h5v-1.1c0-.8.4-1.5 1-2A6 6 0 0012 3z" />
                </RoundButton>
                {/* One button: start, and stop to see how it went. */}
                <button
                  onClick={() => (listening ? void finish() : listen())}
                  disabled={phase === "finishing" || model !== null}
                  aria-label={listening ? t("Finish") : started ? t("Continue reciting") : t("Start reciting")}
                  title={listening ? t("Finish") : started ? t("Continue reciting") : t("Start reciting")}
                  className="relative flex h-12 w-12 shrink-0 items-center justify-center rounded-full bg-accent text-accent-text shadow-lg transition active:scale-95 disabled:opacity-50"
                >
                  {listening && (
                    <>
                      <span
                        ref={halo}
                        aria-hidden
                        className="absolute -inset-1 rounded-full bg-accent/20 opacity-25 transition-[transform,opacity] duration-100 ease-out"
                      />
                      <span ref={ring} aria-hidden className="absolute inset-0 rounded-full bg-accent/35 transition-transform duration-75 ease-out" />
                    </>
                  )}
                  <svg viewBox="0 0 24 24" className="relative h-6 w-6" fill="currentColor" aria-hidden>
                    {listening ? (
                      <rect x="6.5" y="6.5" width="11" height="11" rx="2" />
                    ) : (
                      <path d="M12 15a3 3 0 003-3V6a3 3 0 10-6 0v6a3 3 0 003 3zm5-3a5 5 0 01-10 0H5a7 7 0 006 6.9V21h2v-2.1A7 7 0 0019 12h-2z" />
                    )}
                  </svg>
                </button>
                <RoundButton
                  label={t("Said this ayah right")}
                  onClick={ayahRight}
                  disabled={listening || nextHidden >= words.length || phase === "finishing"}
                >
                  <path d="M2 12l5 5L17 7M12 16l1 1L23 7" />
                </RoundButton>
                <details ref={more} className="group relative">
                  <summary
                    aria-label={t("More options")}
                    title={t("More options")}
                    className="flex h-10 w-10 cursor-pointer list-none items-center justify-center rounded-full border border-border text-muted transition hover:text-text group-open:border-accent group-open:text-accent [&::-webkit-details-marker]:hidden"
                  >
                    <svg viewBox="0 0 24 24" className="h-5 w-5" fill="currentColor" aria-hidden>
                      <circle cx="5" cy="12" r="1.7" />
                      <circle cx="12" cy="12" r="1.7" />
                      <circle cx="19" cy="12" r="1.7" />
                    </svg>
                  </summary>
                  <div className="absolute bottom-full end-0 z-10 mb-2 w-64 space-y-2.5 rounded-xl border border-border bg-surface p-3 text-xs leading-snug text-muted shadow-lg">
                    {started && (
                      <button
                        onClick={() => {
                          closeMore();
                          restart();
                        }}
                        className="flex w-full items-center gap-2 rounded-lg px-2 py-1.5 text-sm font-medium text-text hover:bg-surface-2"
                      >
                        <svg viewBox="0 0 24 24" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden>
                          <path d="M3 12a9 9 0 109-9 9.75 9.75 0 00-6.74 2.74L3 8" />
                          <path d="M3 3v5h5" />
                        </svg>
                        {t("Start again")}
                      </button>
                    )}
                    {!started && (
                      <p>
                        {mark
                          ? t("Marks mistakes as you recite.")
                          : t("Waits on each word until it hears it right; say it again if it doesn't show.")}{" "}
                        <button className="underline underline-offset-2 hover:text-text" onClick={() => setMark(!mark)}>
                          {mark ? t("Just wait for each word instead") : t("Mark mistakes instead")}
                        </button>
                      </p>
                    )}
                    {!started && leftover && (
                      <p>
                        {t("Your last recitation stopped before you finished it.")}{" "}
                        <button
                          className="underline underline-offset-2 hover:text-text"
                          onClick={() => {
                            void saveRecording(leftover);
                            forgetUnfinished();
                            setLeftover(null);
                          }}
                        >
                          {t("Save its recording")}
                        </button>
                      </p>
                    )}
                  </div>
                </details>
                {arrow(isRtl() ? 1 : -1, "ms-auto")}
              </div>
            </div>
          ),
          slot,
        )}
    </div>
  );
}

/** Practising what you got wrong (recite/practice.ts): it's played for you first, then you recite. */
function Practice({
  drill,
  slot,
  onPage,
  onAgain,
  onDone,
}: {
  drill: Drill;
  slot: HTMLElement | null;
  onPage?: (page: number) => void;
  onAgain: (drill: Drill) => void;
  onDone: () => void;
}) {
  const [turn, setTurn] = useState(false);
  return turn ? (
    <ReciteCheck ayahs={drill.recite} slot={slot} onPage={onPage} practice={{ drill, onAgain, onDone }} />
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
  markable,
  onFix,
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
  /** Paused: you can check yourself, tapping the words you got wrong. */
  markable: boolean;
  onFix: (i: number, right: boolean) => void;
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
      markable={markable}
      onFix={onFix}
      notes={notes.slice(a, b)}
      blank={blank}
      lang={lang}
    />
  );
});

/**
 * Which mushaf page of the portion is shown, with buttons to turn it (as in a mushaf, the next page is to the
 * left). Before you start, the page shown is where reciting starts; while you recite, it turns by itself.
 */
function PageBar({
  pages,
  page,
  onPage,
  locked,
}: {
  pages: [number, number][];
  page: number;
  onPage: (k: number) => void;
  locked: boolean;
}) {
  useLang();
  if (pages.length < 2) return null;
  const button = (k: number, label: string, path: string) => (
    <button
      onClick={() => onPage(k)}
      disabled={locked || k < 0 || k >= pages.length}
      aria-label={label}
      title={label}
      className="flex h-7 w-7 shrink-0 items-center justify-center rounded-full hover:bg-surface-2 hover:text-text disabled:opacity-30"
    >
      <svg viewBox="0 0 24 24" className="h-4 w-4" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden>
        <path d={path} />
      </svg>
    </button>
  );
  return (
    <div dir="ltr" className="flex shrink-0 items-center tabular-nums">
      {button(page + 1, t("Next page"), "M15 6l-6 6 6 6")}
      <span className="px-0.5">{t("{n} of {total}", { n: page + 1, total: pages.length })}</span>
      {button(page - 1, t("Previous page"), "M9 6l6 6-6 6")}
    </div>
  );
}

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
  markable,
  onFix,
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
  markable: boolean;
  onFix: (i: number, right: boolean) => void;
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

  const draw = (i: number, text: string, mark: boolean) => {
    const k = i - from;
    const st = STATUS[states[k]];
    const isShown = done || st !== "pending";
    const isGiven = !isShown && notes[k] === "g";
    const missed = notes[k] === "m";
    if (mark) return isShown || isGiven || shown ? text : <span className="text-transparent">{text}</span>;
    const fixable = (done || markable) && st !== "pending" && notes[k] !== "g";
    const hintShown = !isShown && hint[k] > 0;
    if (!isShown && !isGiven && !hintShown && !shown) {
      // Hidden: a slim word-shaped bar, as wide as the word itself.
      const here = i === next && started;
      return (
        <span data-w={i} data-hidden="">
          <Hidden
            text={text}
            className={`${missed ? MISSED_BAR : here ? "bg-accent/35" : "bg-border"} ${here ? "motion-safe:animate-pulse" : ""}`}
          />
        </span>
      );
    }
    const cls = isGiven
      ? "text-accent"
      : hintShown
        ? "text-muted"
        : soft && (st === "wrong" || st === "skipped")
          ? "rounded-md text-muted underline decoration-dotted decoration-1 underline-offset-8"
          : st === "wrong"
            ? "rounded-md bg-danger-soft text-danger"
            : st === "skipped"
              ? "rounded-md text-warn underline decoration-dotted decoration-2 underline-offset-8"
              : isShown
                ? done && st === "pending"
                  ? "text-muted"
                  : notes[k] === "t"
                    ? TOOK_A_WHILE
                    : ""
                : i === next && started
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
        <div className="flex h-5 items-center justify-center">
          {!blank && <PageNumber page={page} />}
        </div>
      }
      dim={(a) => !wordAt.has(a)}
      labels={!blank}
      word={(a, piece, text) => {
        const i = wordAt.get(a)?.[piece];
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

function Summary(p: {
  words: Word[];
  ayahs: number[];
  status: WordStatus[];
  /** The words that count: all of them, or (reciting freely) the stretch recited. */
  scope: [number, number];
  notReached: number;
  hinted: number;
  /** Hints used on each word. */
  hints: number[];
  /** Where you went into another ayah: the word you left the page at, and that ayah. */
  mixed: [at: number, ayah: number][];
  /** Words right only after a long stop. */
  slow: ReadonlySet<number>;
  /** Where it went wrong: words next to each other count once (`countSlips`). */
  slips: number;
  /** Words missed on an earlier day that were right now. */
  fixed: number;
  suggestion: Rating;
  chosen: Rating;
  onChoose: (r: Rating) => void;
  onSave?: () => Promise<void>;
  saved: boolean;
  heardLog: string[];
  /** The text was shown while reciting. */
  looked: boolean;
  /** Saves a recording of this recitation (no sound), to report a problem. */
  onSaveRecording?: () => void;
  /** Not marking mistakes: words not heard right are "not heard", not wrong or skipped. */
  soft: boolean;
  onAgain: () => void;
  /** What practising some ayahs is: hearing them, then reciting them with those around them. */
  drillFor: (wrong: Wrong[]) => Drill;
  onPractise: (drill: Drill) => void;
  /** After a test: say where in the Quran it was. */
  place: boolean;
  /** Where to go on to, instead of rating it (after a test, or practising). */
  next?: { label: string; go: () => void };
}) {
  const counted = p.status.slice(p.scope[0], p.scope[1]);
  const total = counted.length;
  const right = counted.filter((s) => s === "correct").length;
  const pct = total ? Math.round((right / total) * 100) : 0;
  const wrong = p.status.filter((s) => s === "wrong").length;
  const skipped = p.status.filter((s) => s === "skipped").length;
  const perfect = wrong + skipped + p.notReached + p.hinted === 0;
  const missed = wrong + skipped;
  /** How many of each, with the colour its words have on the page. */
  const parts = (
    [
      [p.soft ? missed : 0, tp({ one: "{n} word not heard", other: "{n} words not heard" }, missed), "bg-muted"],
      [p.soft ? 0 : wrong, tp({ one: "{n} wrong word", other: "{n} wrong words" }, wrong), "bg-danger"],
      [p.soft ? 0 : skipped, tp({ one: "{n} skipped word", other: "{n} skipped words" }, skipped), "bg-warn"],
      [p.notReached, tp({ one: "{n} word not reached", other: "{n} words not reached" }, p.notReached), "bg-border"],
      [p.hinted, tp({ one: "{n} hint", other: "{n} hints" }, p.hinted), "bg-warn-soft ring-1 ring-warn/60"],
      [p.slow.size, tp({ one: "{n} long stop", other: "{n} long stops" }, p.slow.size), "bg-warn-soft ring-1 ring-warn/60"],
    ] as [number, string, string][]
  ).filter(([n]) => n > 0);
  const missedAt = (i: number) => p.status[i] === "wrong" || p.status[i] === "skipped" || p.hints[i] > 0;
  // Mistakes per ayah, with the correct recitation to listen to, and the ayahs you went into from there (the
  // word you left the page at may have been one that sounds the same: the mistake is it or one right after it).
  const left = p.mixed.map(([at, ayah]) => ({ ayah, i: [0, 1, 2, 3].map((k) => at + k).find(missedAt) }));
  const byAyah = p.ayahs
    .map((a) => {
      const words = p.words.map((w, i) => ({ w, i })).filter(({ w, i }) => w.ayah === a && missedAt(i));
      return { ayah: a, words, mixed: [...new Set(left.filter(({ i }) => words.some((w) => w.i === i)).map((x) => x.ayah))] };
    })
    .filter((x) => x.words.length);
  const drill = p.drillFor(
    byAyah.map(({ ayah, words, mixed }) => ({ ayah, word: words[0].i - p.words.findIndex((w) => w.ayah === ayah), mixed })),
  );

  /** Why it isn't Strong. (Not marking mistakes, words not heard may have been right: no reason to give.) */
  const most = strongest(total);
  const why = p.next
    ? null
    : !p.soft && p.slips > most.slips
      ? p.hints.some((h) => h > 0)
        ? tp({ one: "A mistake or hint in {n} place. Strong allows {max}.", other: "Mistakes or hints in {n} places. Strong allows {max}." }, p.slips, { max: most.slips })
        : tp({ one: "A mistake in {n} place. Strong allows {max}.", other: "Mistakes in {n} places. Strong allows {max}." }, p.slips, { max: most.slips })
      : p.slow.size > most.stops
        ? tp({ one: "{n} long stop. Strong allows {max}.", other: "{n} long stops. Strong allows {max}." }, p.slow.size, { max: most.stops })
        : null;
  const [heardShown, setHeardShown] = useState(false);

  // Few and low rows: the page above it gets the room.
  return (
    <div className="space-y-2">
      <div className="flex items-center gap-3">
        <div
          className="flex h-12 w-12 shrink-0 items-center justify-center rounded-full text-sm font-semibold"
          style={{
            background: `conic-gradient(var(--accent) ${pct}%, var(--surface-2) 0)`,
          }}
          aria-label={t("{pct}% correct", { pct })}
        >
          <span className="flex h-9 w-9 items-center justify-center rounded-full bg-surface tabular-nums">
            {pct}%
          </span>
        </div>
        <div className="min-w-0">
          {perfect && <p className="font-medium">{t("No mistakes. Masha'Allah!")}</p>}
          {parts.length > 0 && (
            <p className={`flex flex-wrap gap-x-3 ${perfect ? "text-xs text-muted" : "text-sm font-medium"}`}>
              {parts.map(([, text, dot]) => (
                <span key={text} className="flex items-center gap-1.5">
                  <span className={`h-2 w-2 shrink-0 rounded-full ${dot}`} aria-hidden />
                  {text}
                </span>
              ))}
            </p>
          )}
          <p className="text-xs text-muted">
            {p.place && (
              <>
                {q.rangeLabel([...new Set(p.words.slice(...p.scope).map((w) => w.ayah))])} · {t("page {n}", { n: q.pageOf[p.words[p.scope[0]].ayah] })} ·{" "}
              </>
            )}
            {t("{right} of {total} words right", { right, total })}
            {p.looked && <> · {t("the text was shown")}</>}
            {(p.heardLog.length > 0 || p.onSaveRecording) && (
              <>
                {" · "}
                <button className="-my-1 py-1 underline underline-offset-2 hover:text-text" aria-expanded={heardShown} onClick={() => setHeardShown(!heardShown)}>
                  {t("What the app heard")}
                </button>
              </>
            )}
          </p>
          {p.fixed > 0 && (
            <p className="text-xs font-medium text-accent">
              ✓ {tp({ one: "Fixed: {n} word you got wrong last time", other: "Fixed: {n} words you got wrong last time" }, p.fixed)}
            </p>
          )}
        </div>
      </div>

      {/* One line, however much went wrong (it scrolls sideways on a phone). */}
      {byAyah.length > 0 && (
        <ul className="-mx-3 flex items-stretch gap-1.5 overflow-x-auto overscroll-x-contain px-3 sm:flex-wrap">
          <li className="flex shrink-0">
            <Button className="px-3! text-accent" onClick={() => p.onPractise(drill)}>
              {tp({ one: "Practise {n} ayah", other: "Practise {n} ayahs" }, drill.recite.length)}
            </Button>
          </li>
          {byAyah.map(({ ayah, words, mixed }) => (
            <li
              key={ayah}
              className="flex max-w-[85%] shrink-0 items-center gap-2 rounded-xl bg-surface-2 pe-3 ps-1.5"
            >
              <button
                onClick={() => playAyah(ayah)}
                aria-label={t("Listen to {ayah}", {
                  ayah: q.rangeLabel([ayah]),
                })}
                className="flex h-8 w-8 shrink-0 items-center justify-center rounded-full bg-accent text-accent-text"
              >
                <svg
                  viewBox="0 0 24 24"
                  className="h-4 w-4"
                  fill="currentColor"
                  aria-hidden
                >
                  <path d="M8 5v14l11-7z" />
                </svg>
              </button>
              <span className="shrink-0 text-xs text-muted">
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
              <span className="quran min-w-0 truncate text-xl! leading-[2]!" lang="ar" dir="rtl">
                {words.map(({ w, i }, j) => (
                  <Fragment key={i}>
                    {j > 0 && (words[j - 1].i === i - 1 ? " " : " … ")}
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
                      {w.text}
                    </span>
                  </Fragment>
                ))}
              </span>
            </li>
          ))}
        </ul>
      )}

      {/* The rating, and saving it or trying again, on one line where there's room. */}
      <div className="flex flex-wrap items-center gap-2">
        {!p.next && (
          <div
            className="flex flex-wrap items-center gap-1.5 text-sm"
            role="radiogroup"
            aria-label={t("Rating")}
          >
            <span className="hidden text-muted sm:inline">{t("Suggested rating:")}</span>
            {(["strong", "okay", "weak"] as Rating[]).map((r) => (
              <button
                key={r}
                role="radio"
                aria-checked={p.chosen === r}
                disabled={p.saved}
                onClick={() => p.onChoose(r)}
                className={`rounded-full border px-3 py-1.5 text-xs font-medium ${p.chosen === r ? "border-accent bg-accent text-accent-text" : "border-border text-muted hover:text-text"}`}
              >
                {t(RATING_LABEL[r])}
                {r === p.suggestion ? " ✓" : ""}
              </button>
            ))}
          </div>
        )}
        <div className="ms-auto flex gap-2">
          {p.onSave && (
            <Button
              variant="primary"
              disabled={p.saved}
              onClick={() => void p.onSave!()}
            >
              {p.saved ? t("Saved ✓") : t("Save as done")}
            </Button>
          )}
          <Button onClick={p.onAgain} className="px-3!" aria-label={t("Try again")} title={t("Try again")}>
            ↺{!p.onSave && <span>{t("Try again")}</span>}
          </Button>
          {p.next && (
            <Button variant="primary" onClick={p.next.go}>
              {p.next.label}
            </Button>
          )}
        </div>
      </div>
      {(why || missed > 0) && (
        <div className="flex flex-wrap gap-x-3 text-xs text-muted">
          {why && <p>{why}</p>}
          {missed > 0 && (
            <p>
              {p.soft
                ? MINE
                  ? t("Said a grey word right? Tap it to count it.")
                  : t("Said a grey word right? Tap it: next time the app accepts what your phone wrote there.")
                : t("Said it right? Tap the word.")}
            </p>
          )}
        </div>
      )}
      {heardShown && (
        <div className="text-xs text-muted">
          {p.heardLog.length > 0 ? (
            <p className="leading-relaxed" lang="ar" dir="rtl">
              {p.heardLog.join(" · ")}
            </p>
          ) : (
            <p>{t("Nothing was heard.")}</p>
          )}
          {p.onSaveRecording && (
            <div className="mt-2 space-y-1">
              <Button onClick={p.onSaveRecording}>{t("Save a recording of this recitation")}</Button>
              <p>{t("Something not right? The recording has what your phone heard and when (no sound). Send it along when you report a problem.")}</p>
            </div>
          )}
        </div>
      )}
    </div>
  );
}
