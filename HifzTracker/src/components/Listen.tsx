"use client";
import { useEffect, useEffectEvent, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { createPortal } from "react-dom";
import {
  audioUrl,
  newAudio,
  playable,
  portionOrder,
  prefetch,
  RECITERS,
  reciterById,
  segment,
  SPEEDS,
  waitsAfter,
  type Mode,
} from "@/audio/recitation";
import { q } from "@/lib/app";
import { t, tx } from "@/i18n";
import { useLang } from "@/i18n/react";
import { AyahText } from "./AyahText";
import { Bar, EYEBROW, Icon, MAIN, MIC, RoundButton, SIDE } from "./ui";

const MODES: { value: Mode; label: string; hint: string }[] = [
  {
    value: "listen",
    label: tx("Play all"),
    hint: tx("Plays the whole portion, ayah by ayah."),
  },
  {
    value: "repeat",
    label: tx("Repeat after"),
    hint: tx(
      "Plays one ayah, then waits while you repeat it.",
    ),
  },
  {
    value: "link",
    label: tx("Link"),
    hint: tx(
      "Plays 1, then 1–2, then 1–3, so the ayahs join up.",
    ),
  },
];

/** Remembered per device: reciter, speed, mode and hide-text. */
export function usePref<T extends string>(
  key: string,
  fallback: T,
): [T, (v: T) => void] {
  const [v, setV] = useState<T>(() => {
    try {
      return (localStorage.getItem(key) as T) || fallback;
    } catch {
      return fallback;
    }
  });
  return [
    v,
    (nv: T) => {
      setV(nv);
      try {
        localStorage.setItem(key, nv);
      } catch {
        /* ignore */
      }
    },
  ];
}

type Phase = "idle" | "playing" | "paused" | "waiting" | "finished";

/**
 * Listen to some ayahs: Play all, Repeat after (waits for you) and Link. The
 * controls go into `slot` (the reader's pinned bar); the text stays in place.
 */
export function ListenPlayer({
  indices,
  slot,
  startPage,
  fill = false,
  onPage,
  onDone,
}: {
  indices: number[];
  slot: HTMLElement | null;
  /** The mushaf page you were looking at: playing starts there. */
  startPage?: number;
  /** Shows the page of the ayah playing, alone and sized to fit (see AyahText). */
  fill?: boolean;
  /** Told the page shown, when it changes. */
  onPage?: (page: number) => void;
  /** Before reciting them (practising): plays them all straight away, then goes on to this. */
  onDone?: () => void;
}) {
  useLang();
  /** Before reciting them: in the order given (an ayah, then the one it was mixed up with). */
  const asGiven = !!onDone;
  const ayahs = useMemo(() => (asGiven ? indices : portionOrder(indices, q.surahOf)), [indices, asGiven]);
  const n = ayahs.length;
  const [reciterId, setReciterId] = usePref<string>(
    "hifz:reciter",
    RECITERS[0].id,
  );
  const [speedStr, setSpeedStr] = usePref<string>("hifz:speed", "1");
  const [storedMode, setModeRaw] = usePref<string>("hifz:listenMode", "repeat");
  const mode: Mode = onDone
    ? "listen"
    : MODES.some((m) => m.value === storedMode)
      ? (storedMode as Mode)
      : "repeat";
  const [hiddenStr, setHiddenStr] = usePref<string>("hifz:hideText", "0");
  const hidden = hiddenStr === "1" && !onDone;
  const speed = Number(speedStr) || 1;
  const reciter = reciterById(reciterId);

  const [pos, setPos] = useState(() => Math.max(0, ayahs.findIndex((a) => q.pageOf[a] === startPage)));
  const [phase, setPhase] = useState<Phase>("idle");
  const [current, setCurrent] = useState<number | null>(null);
  const [rounds, setRounds] = useState(0);
  const [error, setError] = useState(false);

  /**
   * Two players taking turns: while one plays an ayah, the other has the next one loaded, and starts
   * the moment it ends (no pause between ayahs).
   */
  const players = useRef<HTMLAudioElement[] | null>(null);
  const cur = useRef(0);
  /** The ayah file loaded in the other player, ready to go. */
  const queued = useRef<string | null>(null);
  const audio = () => players.current?.[cur.current] ?? null;
  const queue = useRef<number[]>([]);
  const qi = useRef(0);
  // The "ended" listener is created once; these keep it pointing at the current settings.
  const modeRef = useRef(mode);
  const doneRef = useRef(onDone);
  const playAtRef = useRef<() => void>(() => {});

  /** The options menu: closes when you tap anywhere else. */
  const menu = useRef<HTMLDetailsElement>(null);
  useEffect(() => {
    const away = (e: PointerEvent) => {
      if (!menu.current?.contains(e.target as Node)) menu.current?.removeAttribute("open");
    };
    document.addEventListener("pointerdown", away);
    return () => document.removeEventListener("pointerdown", away);
  }, []);

  const stop = () => {
    players.current?.forEach((p) => p.pause());
    setPhase("idle");
    setCurrent(null);
  };
  useEffect(() => () => players.current?.forEach((p) => p.pause()), []);

  const failed = (e?: Error) => {
    // (Paused, or skipped, before it had begun: nothing's wrong.)
    if (e?.name === "AbortError") return;
    setError(true);
    setPhase("idle");
  };

  const playAt = () => {
    const ps = players.current!;
    const ayah = ayahs[queue.current[qi.current]];
    const url = audioUrl(reciter, ayah);
    // You went on while one was playing: it stops, or both would sound.
    ps[cur.current].pause();
    // Loaded in the other player already: switch to it.
    const switched = queued.current === url;
    queued.current = null;
    if (switched) cur.current = 1 - cur.current;
    else ps[cur.current].src = playable(url);
    const a = ps[cur.current];
    a.playbackRate = speed;
    setCurrent(ayah);
    // Playing them all, you're at the one playing (the buttons go to the ones before and after it).
    if (mode === "listen") setPos(queue.current[qi.current]);
    setPhase("playing");
    setError(false);
    a.play().catch((e: Error) => {
      if (!switched || e.name === "AbortError") return failed(e);
      // The one that was playing plays it instead: some phones only let a player start from a tap,
      // and this one is stuck if the connection was gone when it loaded the ayah.
      cur.current = 1 - cur.current;
      const b = ps[cur.current];
      b.src = playable(url);
      b.playbackRate = speed;
      b.play().catch(failed);
    });

    // Get what comes next ready: downloaded ahead, and the very next one loaded in the other player.
    // After the last ayah of a step, the step you'll likely go on to (the next ayah, or link's first).
    const ahead = [qi.current + 1, qi.current + 2].map((k) => queue.current[k]).filter((k) => k !== undefined);
    const after = mode === "repeat" ? pos + 1 : mode === "link" ? 0 : undefined;
    if (!ahead.length && after !== undefined && after < n) ahead.push(after);
    ahead.forEach((k) => void prefetch(audioUrl(reciter, ayahs[k])));
    if (ahead.length) {
      const nextUrl = audioUrl(reciter, ayahs[ahead[0]]);
      const other = ps[1 - cur.current];
      const load = () => {
        if (queued.current !== nextUrl || !other.paused) return;
        other.src = playable(nextUrl);
        other.load();
      };
      queued.current = nextUrl;
      other.preload = "auto";
      load();
      // Once its download is in, from the local copy (which starts at once, whatever the connection).
      void prefetch(nextUrl).then(() => {
        if (other.src !== playable(nextUrl)) load();
      });
    }
  };

  useEffect(() => {
    modeRef.current = mode;
    doneRef.current = onDone;
    playAtRef.current = playAt;
  });

  const startStep = (p: number) => {
    if (!players.current) {
      // Made (and first loaded) from a tap: phones only allow sound that starts from one.
      const ps = [newAudio(), newAudio()];
      for (const a of ps) {
        a.addEventListener("ended", () => {
          if (a !== audio()) return;
          qi.current += 1;
          if (qi.current < queue.current.length) return playAtRef.current();
          if (waitsAfter(modeRef.current)) {
            setPhase("waiting");
            setRounds((r) => r + 1);
          } else {
            setPhase("finished");
            setCurrent(null);
            doneRef.current?.();
          }
        });
        a.addEventListener("error", () => {
          if (a === audio()) failed();
        });
      }
      players.current = ps;
    }
    queue.current = segment(modeRef.current, n, p);
    qi.current = 0;
    if (queue.current.length) playAt();
  };

  const go = (p: number) => {
    const np = Math.min(Math.max(p, 0), n - 1);
    setPos(np);
    setRounds(0);
    startStep(np);
  };

  // Practising: it plays by itself. (If the browser won't let it, it says so, and play starts it.)
  const begin = useEffectEvent(() => {
    if (onDone) go(0);
  });
  useEffect(() => {
    const id = setTimeout(() => begin());
    return () => clearTimeout(id);
  }, []);

  const main = () => {
    if (phase === "playing") {
      audio()?.pause();
      setPhase("paused");
    } else if (phase === "paused") {
      audio()?.play().catch(failed);
      setPhase("playing");
    } else if (phase === "finished") go(0);
    else startStep(pos);
  };

  const setMode = (m: Mode) => {
    stop();
    setRounds(0);
    setModeRaw(m);
  };

  /** With `fill`, the page shown: the ayah playing's, or the one you're at. */
  const shownPage = q.pageOf[current ?? ayahs[pos]];
  useEffect(() => {
    if (fill) onPage?.(shownPage);
  }, [fill, onPage, shownPage]);

  const label = (i: number) => q.rangeLabel([ayahs[i]]);
  const atEnd = pos >= n - 1;
  const status = onDone
    ? t("Listen first, then recite.")
    : phase === "finished"
      ? t("Finished. Play again from the start?")
      : phase === "waiting" && mode === "repeat"
        ? t("Repeat {ayah} from memory. Heard {n}×.", {
            ayah: label(pos),
            n: rounds,
          })
        : phase === "waiting" && mode === "link"
          ? pos === 0
            ? t("Recite {ayah} along. Heard {n}×.", {
                ayah: label(0),
                n: rounds,
              })
            : t("Recite {from} to {to} together. Heard {n}×.", {
                from: label(0),
                to: label(pos),
                n: rounds,
              })
          : current !== null
            ? q.rangeLabel([current])
            : t(MODES.find((m) => m.value === mode)!.hint);

  // One line: a longer message (or a mistake) grows up over the page, so the page doesn't change size.
  const line = (
    <p
      className={
        fill
          ? `absolute inset-x-0 bottom-0 rounded-lg bg-surface px-2 py-0.5 text-center leading-4 text-muted ${onDone ? "text-[13px]" : "text-[11px]"}`
          : "text-center text-xs text-muted"
      }
      aria-live="polite"
    >
      {error ? (
        <span className="text-danger">{t("Couldn't play the audio. Check your internet connection.")}</span>
      ) : (
        status
      )}
    </p>
  );

  // Before reciting them, it plays by itself, and then it's your turn: pause it, or recite right away.
  const controls = onDone ? (
    <div className="mx-auto max-w-xl px-2 pb-2 pt-1">
      <div className="relative mb-1.5 h-5">{line}</div>
      <Bar
        side={
          <button onClick={main} className={SIDE}>
            {phase === "playing" ? t("Pause") : t("Play")}
          </button>
        }
      >
        <button onClick={onDone} className={MAIN}>
          <Icon d={MIC} size="h-5 w-5" />
          {t("Recite")}
        </button>
      </Bar>
    </div>
  ) : (
    <div className={fill ? "mx-auto max-w-xl px-2 pb-1.5 pt-1" : "space-y-2 pt-2"}>
      {fill && <div className="relative h-5">{line}</div>}
      <div className="flex items-center justify-center gap-2 sm:gap-4">
        <RoundButton
          label={hidden ? t("Show the text") : t("Hide the text")}
          onClick={() => setHiddenStr(hidden ? "0" : "1")}
          active={hidden}
        >
          {hidden ? (
            <path d="M3 3l18 18M10.6 5.1A10 10 0 0112 5c6.5 0 10 7 10 7a17 17 0 01-3.2 4.1M6.6 6.6C3.7 8.4 2 12 2 12s3.5 7 10 7c1.8 0 3.4-.5 4.8-1.3M9.9 9.9a3 3 0 004.2 4.2" />
          ) : (
            <>
              <path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z" />
              <circle cx="12" cy="12" r="3" />
            </>
          )}
        </RoundButton>
        {phase === "waiting" ? (
          <>
            <button
              onClick={() => startStep(pos)}
              className="h-10 shrink-0 rounded-full border border-border px-4 text-sm font-medium hover:bg-surface-2"
            >
              ↺ {t("Again")}
            </button>
            <button
              onClick={() => (atEnd ? stop() : go(pos + 1))}
              className="h-10 min-w-0 truncate rounded-full bg-accent px-4 text-sm font-medium text-accent-text hover:opacity-90"
            >
              {atEnd ? t("Done") : mode === "link" ? t("Add the next ayah") : t("Next ayah")}
            </button>
          </>
        ) : (
          <>
            <IconButton label={t("Previous ayah")} disabled={pos === 0} onClick={() => go(pos - 1)} path="M15 6l-6 6 6 6" />
            <button
              onClick={main}
              aria-label={phase === "playing" ? t("Pause") : t("Play")}
              title={phase === "playing" ? t("Pause") : t("Play")}
              className="flex h-12 w-12 shrink-0 items-center justify-center rounded-full bg-accent text-accent-text shadow-lg transition hover:opacity-90 active:scale-95"
            >
              <svg viewBox="0 0 24 24" className="h-6 w-6" fill="currentColor" aria-hidden>
                {phase === "playing" ? <path d="M7 5h4v14H7zM13 5h4v14h-4z" /> : <path d="M8 5v14l11-7z" />}
              </svg>
            </button>
            <IconButton label={t("Next ayah")} disabled={atEnd} onClick={() => go(pos + 1)} path="M9 6l6 6-6 6" />
          </>
        )}
        {/* The options, in a menu that opens over the page. (A phone on its side has no room for all of it: it scrolls.) */}
        <details ref={menu} className="group relative shrink-0">
          <summary className="flex h-10 cursor-pointer list-none items-center gap-1 rounded-full border border-border px-3 text-xs font-medium text-muted transition hover:text-text group-open:border-accent group-open:text-accent [&::-webkit-details-marker]:hidden">
            {t(MODES.find((m) => m.value === mode)!.label)}
            <svg
              viewBox="0 0 24 24"
              className="h-3.5 w-3.5 transition group-open:rotate-180"
              fill="none"
              stroke="currentColor"
              strokeWidth={2.2}
              strokeLinecap="round"
              strokeLinejoin="round"
              aria-hidden
            >
              <path d={fill ? "M6 15l6-6 6 6" : "M6 9l6 6 6-6"} />
            </svg>
          </summary>
          <div
            className={`absolute end-0 z-10 w-72 divide-y divide-border overflow-y-auto overscroll-contain rounded-xl border border-border bg-surface px-3 text-xs text-muted shadow-lg ${
              fill
                ? "bottom-full mb-2 max-h-[calc(100dvh-4.5rem-var(--safe-t)-var(--safe-b))]"
                : "top-full mt-2 max-h-[calc(100dvh-17rem-var(--safe-t))]"
            }`}
          >
            <Options title={t("How to listen")}>
              {MODES.map((m) => (
                <Option key={m.value} on={mode === m.value} onClick={() => setMode(m.value)} name={t(m.label)} about={t(m.hint)} />
              ))}
            </Options>
            <Options title={t("Reciter")}>
              {RECITERS.map((r) => (
                <Option
                  key={r.id}
                  on={r.id === reciter.id}
                  onClick={() => {
                    stop();
                    setReciterId(r.id);
                  }}
                  name={r.name}
                  about={t(r.style)}
                />
              ))}
            </Options>
            <Options title={t("Speed")}>
              <div className="flex gap-1.5">
                {SPEEDS.map((sp) => (
                  <button
                    key={sp}
                    role="radio"
                    aria-checked={sp === speed}
                    onClick={() => {
                      setSpeedStr(String(sp));
                      players.current?.forEach((p) => (p.playbackRate = sp));
                    }}
                    className={`${OPTION} flex-1 text-center font-medium ${sp === speed ? CHOSEN : NOT_CHOSEN}`}
                  >
                    {sp}×
                  </button>
                ))}
              </div>
            </Options>
          </div>
        </details>
      </div>
      {!fill && line}
    </div>
  );

  return (
    <>
      {slot && createPortal(controls, slot)}
      <AyahText
        fill={fill}
        indices={fill ? ayahs.filter((a) => q.pageOf[a] === shownPage) : ayahs}
        active={current ?? (phase === "waiting" ? ayahs[pos] : null)}
        hidden={hidden}
        onPick={(a) => go(ayahs.indexOf(a))}
      />
    </>
  );
}

/** A choice in the options menu. */
const OPTION = "rounded-lg border px-3 py-1.5";
const CHOSEN = "border-accent text-text";
const NOT_CHOSEN = "border-border hover:text-text";

/** A section of the options menu: its title, and what there is to choose from. */
function Options({ title, children }: { title: string; children: ReactNode }) {
  const id = useId();
  return (
    <div role="radiogroup" aria-labelledby={id} className="space-y-1 py-3">
      <p id={id} className={`${EYEBROW} pb-0.5 text-[11px] text-accent`}>
        {title}
      </p>
      {children}
    </div>
  );
}

function Option({ on, onClick, name, about }: { on: boolean; onClick: () => void; name: string; about: string }) {
  return (
    <button role="radio" aria-checked={on} onClick={onClick} className={`${OPTION} block w-full text-start ${on ? CHOSEN : NOT_CHOSEN}`}>
      <span className="font-medium">{name}</span>
      <span className="block leading-snug text-muted">{about}</span>
    </button>
  );
}

function IconButton({
  label,
  path,
  onClick,
  disabled,
}: {
  label: string;
  path: string;
  onClick: () => void;
  disabled?: boolean;
}) {
  return (
    <button
      onClick={onClick}
      disabled={disabled}
      aria-label={label}
      className="flex h-9 w-9 shrink-0 items-center justify-center rounded-full text-muted hover:bg-surface-2 hover:text-text disabled:opacity-30 rtl:-scale-x-100"
    >
      <svg
        viewBox="0 0 24 24"
        className="h-5 w-5"
        fill="none"
        stroke="currentColor"
        strokeWidth={2}
        strokeLinecap="round"
        strokeLinejoin="round"
        aria-hidden
      >
        <path d={path} />
      </svg>
    </button>
  );
}
