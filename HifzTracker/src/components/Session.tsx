"use client";
import Link from "next/link";
import { useEffect, useEffectEvent, useState } from "react";
import type { Strength } from "@/core/srs";
import type { DayItem } from "@/data/types";
import { t, tx } from "@/i18n";
import { useLang } from "@/i18n/react";
import { takeRecited } from "@/lib/read";
import { MINE } from "@/me/edition";
import { AyahText } from "./AyahText";
import { ListenPlayer, usePref } from "./Listen";
import { EYEBROW, Icon, MIC } from "./ui";

/** The kinds of parts a day has: name, what it is, icon, and where the guide explains it. */
export const KIND: Record<DayItem["kind"], { name: string; what: string; d: string; guide?: string }> = {
  sabaq: { name: tx("Sabaq"), what: tx("New memorization"), d: "M12 5v14M5 12h14", guide: "/guide/#memorize" },
  sabqi: {
    name: tx("Sabqi"),
    what: tx("Recent pages"),
    d: "M4 12a8 8 0 0113.7-5.7L20 8.5M20 4v4.5h-4.5M20 12a8 8 0 01-13.7 5.7L4 15.5M4 20v-4.5h4.5",
    guide: "/guide/#revise",
  },
  manzil: { name: tx("Manzil"), what: tx("Older pages"), d: "M12 3l9 5-9 5-9-5zM3 13l9 5 9-5M3 17.5l9 5 9-5", guide: "/guide/#revise" },
  reading: {
    name: tx("Reading"),
    what: tx("This week's surah"),
    d: "M12 6.5C10.5 5 8 4.5 4 4.5v13c4 0 6.5.5 8 2 1.5-1.5 4-2 8-2v-13c-4 0-6.5.5-8 2zM12 6.5v13",
  },
};

const RATINGS: { value: Strength; label: string; cls: string }[] = [
  { value: "weak", label: tx("Weak"), cls: "bg-danger-soft text-danger" },
  { value: "okay", label: tx("Okay"), cls: "bg-warn-soft text-warn" },
  { value: "strong", label: tx("Strong"), cls: "bg-accent text-accent-text" },
];
export const ratingLabel = (r: Strength) => t(RATINGS.find((x) => x.value === r)!.label);
/** The colour of a part that's done: how it went. */
export const ratingColor = (r: Strength | null) => (r === "weak" ? "bg-danger" : r === "okay" ? "bg-warn" : "bg-accent");

const TICK = "M5 12l5 5L20 7";

/** How a kind of part is done, in the guide. (Not in the dashboard edition, which has no guide.) */
export function How({ kind }: { kind: DayItem["kind"] }) {
  const href = KIND[kind].guide;
  if (MINE || !href) return null;
  return (
    <Link href={href} className="text-xs font-normal normal-case tracking-normal text-accent underline-offset-2 hover:underline">
      {t("How?")}
    </Link>
  );
}

/** One part of the day at a time, over the whole screen: its text, Listen and Recite, and how it went. */
export function Session({
  item,
  items,
  title,
  detail,
  note,
  ayahs,
  reciteHref,
  busy,
  onClose,
  onGo,
  onNext,
  onRate,
  onUndo,
}: {
  item: DayItem;
  items: DayItem[];
  title: string;
  detail: string;
  /** What its rating does, once it has one. */
  note: string | null;
  ayahs: number[];
  /** Where to recite it straight away (not for a weekly reading). */
  reciteHref: string | null;
  busy: boolean;
  onClose: () => void;
  onGo: (id: string) => void;
  /** On to the next part that's left, or the end of the day. */
  onNext: () => void;
  onRate: (r: Strength | null) => void;
  onUndo: () => void;
}) {
  const [slot, setSlot] = useState<HTMLElement | null>(null);
  const [listening, setListening] = useState(false);
  const [hideStr, setHideStr] = usePref<string>("hifz:hideText", "0");
  useLang();
  const hidden = hideStr === "1";
  const at = items.indexOf(item);
  const prev = items[at - 1];
  const next = items[at + 1];

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    const was = document.body.style.overflow;
    document.body.style.overflow = "hidden";
    return () => {
      window.removeEventListener("keydown", onKey);
      document.body.style.overflow = was;
    };
  }, [onClose]);

  // Back from reciting it, done and saved: straight on to the next part.
  const goOn = useEffectEvent(onNext);
  useEffect(() => {
    if (item.done && takeRecited(item.id)) goOn();
  }, [item.done, item.id]);

  return (
    <div className="session-screen fixed inset-0 z-50 m-0 flex flex-col bg-bg" role="dialog" aria-modal="true" aria-label={title}>
      <div className="shrink-0 border-b border-border bg-surface px-4 pb-3 pt-[calc(.75rem+var(--safe-t))]">
        <div className="mx-auto max-w-xl">
          <div className="flex items-center gap-2">
            <button onClick={onClose} autoFocus aria-label={t("Close")} className="-ms-2 rounded-full p-2 text-muted hover:bg-surface-2 hover:text-text">
              <Icon d="M6 6l12 12M18 6L6 18" />
            </button>
            {/* One segment per part of today. */}
            <div className="flex flex-1 gap-1" role="group" aria-label={t("Part {n} of {total}", { n: at + 1, total: items.length })}>
              {items.map((i) => (
                <button
                  key={i.id}
                  onClick={() => onGo(i.id)}
                  aria-label={`${t(KIND[i.kind].name)}${i.done ? ` · ${t("Done")}` : ""}`}
                  aria-current={i.id === item.id ? "step" : undefined}
                  className="flex-1 py-2"
                >
                  <span className={`block h-1.5 rounded-full transition ${i.done ? ratingColor(i.rating) : i.id === item.id ? "bg-text/60" : "bg-border"}`} />
                </button>
              ))}
            </div>
            <span className="w-10 text-end text-xs font-medium tabular-nums text-muted">
              {at + 1}/{items.length}
            </span>
          </div>
          <p className={`${EYEBROW} mt-2 flex items-baseline gap-2 text-[11px] text-accent`}>
            {t(KIND[item.kind].name)} · {t(KIND[item.kind].what)}
            <How kind={item.kind} />
          </p>
          <h2 className="text-xl font-semibold leading-snug">{title}</h2>
          <p className="text-xs text-muted">{detail}</p>
          <div className="mt-3 flex flex-wrap gap-2">
            {reciteHref && (
              <Link
                href={reciteHref}
                className="flex h-9 items-center gap-1.5 rounded-full bg-accent-soft px-3 text-sm font-medium text-accent transition active:scale-[.97]"
              >
                <Icon d={MIC} size="h-[18px] w-[18px]" />
                {t("Recite")}
              </Link>
            )}
            <Toggle on={listening} onClick={() => setListening(!listening)} d="M11 5L6 9H3v6h3l5 4zM15.5 8.5a5 5 0 010 7M18.5 5.5a9 9 0 010 13">
              {t("Listen")}
            </Toggle>
            {item.kind !== "reading" && !listening && (
              <Toggle
                on={hidden}
                onClick={() => setHideStr(hidden ? "0" : "1")}
                d="M3 3l18 18M10.6 6.1A9.8 9.8 0 0112 6c5 0 9 6 9 6a17 17 0 01-2.6 3.2M6.6 6.6A17 17 0 003 12s4 6 9 6a9.6 9.6 0 004.4-1"
              >
                {t("Hide text")}
              </Toggle>
            )}
          </div>
          {/* The player puts its buttons here and shows the text itself, following the recitation. */}
          <div ref={setSlot} />
        </div>
      </div>

      {/* (The padding for scrolling: the text opens at today's ayahs, with a little of what's before them in sight.) */}
      <div className={`min-h-0 flex-1 overflow-y-auto overscroll-contain px-4 py-5 ${listening ? "" : "scroll-pb-6 scroll-pt-28"}`}>
        <div className="mx-auto max-w-xl">{listening ? <ListenPlayer indices={ayahs} slot={slot} /> : <AyahText indices={ayahs} hidden={hidden} />}</div>
      </div>

      <div className="shrink-0 border-t border-border bg-surface px-4 pb-[calc(.75rem+var(--safe-b))] pt-3">
        <div className="mx-auto max-w-xl">
          {item.done ? (
            <div className="flex items-center gap-3">
              <span className={`flex h-9 w-9 shrink-0 items-center justify-center rounded-full ${ratingColor(item.rating)} text-white dark:text-black`}>
                <Icon d={TICK} w={2.8} size="h-[18px] w-[18px]" />
              </span>
              <div className="min-w-0 flex-1 text-sm">
                <p>
                  {t("Done")}
                  {item.rating && ` · ${ratingLabel(item.rating)}`}
                  <button onClick={onUndo} disabled={busy} className="ms-2 font-medium text-accent disabled:opacity-50">
                    {t("Undo")}
                  </button>
                </p>
                {note && <p className="text-xs text-muted">{note}</p>}
              </div>
              <button onClick={onNext} className="h-11 shrink-0 rounded-xl bg-surface-2 px-4 text-sm font-semibold">
                {items.every((i) => i.done) ? t("Finish") : t("Next")}
              </button>
            </div>
          ) : item.kind === "reading" ? (
            <button onClick={() => onRate(null)} disabled={busy} className="h-12 w-full rounded-2xl bg-accent text-[15px] font-semibold text-accent-text disabled:opacity-50">
              {t("I read it")}
            </button>
          ) : (
            <>
              <p className="mb-2 text-center text-xs text-muted">
                {item.kind === "sabaq" ? t("Memorize it, then recite it from memory. How did it go?") : t("Recite it from memory. How did it go?")}
              </p>
              <div className="grid grid-cols-3 gap-2">
                {RATINGS.map((r) => (
                  <button
                    key={r.value}
                    onClick={() => onRate(r.value)}
                    disabled={busy}
                    className={`h-12 rounded-2xl text-[15px] font-semibold transition active:scale-[.97] disabled:opacity-50 ${r.cls}`}
                  >
                    {t(r.label)}
                  </button>
                ))}
              </div>
            </>
          )}
          {!item.done && (prev || next) && (
            <div className="mt-2 flex justify-between text-xs text-muted">
              <button onClick={() => prev && onGo(prev.id)} disabled={!prev} className="px-1 py-1 disabled:invisible">
                ‹ {prev && t(KIND[prev.kind].name)}
              </button>
              <button onClick={() => next && onGo(next.id)} disabled={!next} className="px-1 py-1 disabled:invisible">
                {t("Skip for now")} ›
              </button>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

function Toggle({ on, onClick, d, children }: { on: boolean; onClick: () => void; d: string; children: React.ReactNode }) {
  return (
    <button
      onClick={onClick}
      aria-pressed={on}
      className={`flex h-9 items-center gap-1.5 rounded-full px-3 text-sm font-medium transition ${on ? "bg-accent text-accent-text" : "bg-surface-2 text-text"}`}
    >
      <Icon d={d} size="h-[18px] w-[18px]" />
      {children}
    </button>
  );
}
