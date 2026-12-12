"use client";
import Link from "next/link";
import { useEffect, useMemo, useState } from "react";
import { addDays, formatDate, localToday, type IsoDate } from "@/core/dates";
import { useDayLog, useDayLogs, useMeta, usePlan, useToday, useUnits } from "@/data/hooks";
import { addWaiting, ensureDayLog, extraOptions, forecastFor, nextSabaq, q, recordExtra, updateItem } from "@/lib/app";
import type { DayItem, DayLog, MemUnit } from "@/data/types";
import type { Strength } from "@/core/srs";
import { activeDatesOf, gains, streaks, totals } from "@/core/stats";
import { AYAHS, ayahFor, finishedDates } from "@/lib/encourage";
import { EarnedAyah } from "@/components/Collection";
import { AyahText, Sheet } from "@/components/AyahText";
import { ListenPlayer, usePref } from "@/components/Listen";
import { MissedDays } from "@/components/MissedDays";
import { AccountCard } from "@/components/Account";
import { TellDashboard } from "@/components/Dashboard";
import { AI_ENABLED } from "@/lib/ai-client";
import { readHref, TEST_HREF } from "@/lib/read";
import { useLang } from "@/i18n/react";

const KIND: Record<DayItem["kind"], { name: string; what: string; long: string; d: string }> = {
  sabaq: { name: "Sabaq", what: "New", long: "New memorization", d: "M12 5v14M5 12h14" },
  sabqi: {
    name: "Sabqi",
    what: "Recent",
    long: "Recent pages",
    d: "M4 12a8 8 0 0113.7-5.7L20 8.5M20 4v4.5h-4.5M20 12a8 8 0 01-13.7 5.7L4 15.5M4 20v-4.5h4.5",
  },
  manzil: { name: "Manzil", what: "Older", long: "Older pages", d: "M12 3l9 5-9 5-9-5zM3 13l9 5 9-5M3 17.5l9 5 9-5" },
  reading: {
    name: "Reading",
    what: "This week",
    long: "This week's surah",
    d: "M12 6.5C10.5 5 8 4.5 4 4.5v13c4 0 6.5.5 8 2 1.5-1.5 4-2 8-2v-13c-4 0-6.5.5-8 2zM12 6.5v13",
  },
};
/** Today's parts come in this order: the new portion, then revision, then reading. */
const ORDER: DayItem["kind"][] = ["sabaq", "sabqi", "manzil", "reading"];
/** A part's card in the lists. */
const PART =
  "flex w-full items-center gap-3 rounded-2xl border border-border bg-surface p-3.5 text-start transition hover:border-accent/40 active:scale-[.99]";
const MIC = "M12 15a3 3 0 003-3V6a3 3 0 10-6 0v6a3 3 0 003 3zM19 11a7 7 0 01-14 0M12 18v3";

const RATINGS: { value: Strength; label: string; cls: string }[] = [
  { value: "weak", label: "Weak", cls: "bg-danger-soft text-danger" },
  { value: "okay", label: "Okay", cls: "bg-warn-soft text-warn" },
  { value: "strong", label: "Strong", cls: "bg-accent text-accent-text" },
];
const ratingDot = (r: Strength | null) => (r === "weak" ? "bg-danger" : r === "okay" ? "bg-warn" : "bg-accent");

const READING_MINUTES_PER_PAGE = 2;

/** Today, just for me: one card with what's left, a guided session through it, and a celebration at the end. */
export function MyToday() {
  const today = useToday();
  const plan = usePlan();
  const log = useDayLog(today);
  const units = useUnits();
  const logs = useDayLogs();
  const weekSeen = useMeta<string>("weekSeen");
  const [open, setOpen] = useState<string | null>(null);
  const [party, setParty] = useState(false);
  const [busy, setBusy] = useState(false);
  useLang();

  useEffect(() => {
    if (plan) ensureDayLog(today);
  }, [plan, today]);

  const forecast = useMemo(() => (plan && units ? forecastFor(plan.config, units, today) : null), [plan, units, today]);
  const streak = useMemo(() => (logs ? streaks(plan?.config ?? null, activeDatesOf(logs), today).current : 0), [logs, plan, today]);
  const total = useMemo(() => (units ? totals(units, q) : null), [units]);
  const todayGains = useMemo(() => (units && logs ? gains(units, logs, q, today, today) : null), [units, logs, today]);
  const finished = useMemo(() => (logs ? finishedDates(logs) : []), [logs]);
  const unitByPage = useMemo(() => new Map((units ?? []).map((u) => [u.page, u])), [units]);
  const extra = useMemo(() => (plan && units && log ? extraOptions(plan.config, units, log) : []), [plan, units, log]);
  /** Nothing left today: the next new portion, to look over. */
  const coming = useMemo(
    () => (plan && units && logs && log?.items.every((i) => i.done) ? nextSabaq(plan.config, units, logs, today) : null),
    [plan, units, logs, log, today],
  );
  const [furtherOpen, setFurtherOpen] = useState(false);

  if (plan === undefined) return null;
  if (plan === null) return <Welcome />;

  const config = plan.config;
  // In section order (pages added with "Do them today" are at the end of the log).
  const items = [...(log?.items ?? [])].sort((a, b) => ORDER.indexOf(a.kind) - ORDER.indexOf(b.kind));
  const doneCount = items.filter((i) => i.done).length;
  const allDone = items.length > 0 && doneCount === items.length;
  const minutes = Math.round(
    items
      .filter((i) => !i.done)
      .reduce(
        (s, i) =>
          s +
          (i.kind === "sabaq"
            ? i.lines * config.pace.minutesPerNewLine
            : i.kind === "reading"
              ? (i.lines / 15) * READING_MINUTES_PER_PAGE
              : (i.lines / 15) * config.pace.minutesPerRevisionPage),
        0,
      ),
  );
  const checkinDue = weekSeen !== undefined && today >= addDays(weekSeen ?? plan.createdAt.slice(0, 10), 7);
  const earned = finished.includes(today) ? finished.indexOf(today) + 1 : finished.length + 1;

  const describe = (i: DayItem) => describeItem(i, unitByPage);
  /** Recite a part straight away: the reader opens on Recite, and your result rates it here. */
  const reciteHref = (i: DayItem) =>
    i.kind === "reading" ? null : readHref({ kind: "ayahs", ayahs: ayahsOf(i, unitByPage) }, { item: i.id, date: today }, "recite");
  const firstLeft = items.find((i) => !i.done);

  const rate = async (i: DayItem, rating: Strength | null) => {
    setBusy(true);
    try {
      await updateItem(today, i.id, { done: true, rating: i.kind === "reading" ? null : rating });
    } finally {
      setBusy(false);
    }
    const after = items.indexOf(i);
    const next = [...items.slice(after + 1), ...items.slice(0, after)].find((x) => !x.done);
    if (next) setOpen(next.id);
    else {
      setOpen(null);
      setParty(true);
    }
  };
  const undo = async (i: DayItem) => {
    setBusy(true);
    try {
      await updateItem(today, i.id, { done: false });
    } finally {
      setBusy(false);
    }
  };

  const current = items.find((i) => i.id === open);
  const further = extra.length > 0 && (
    <button
      onClick={() => setFurtherOpen(true)}
      disabled={busy}
      className="flex w-full items-center justify-center gap-2 rounded-2xl border border-border bg-surface px-4 py-3 text-sm font-medium text-accent hover:border-accent/40 disabled:opacity-50"
    >
      <Icon d="M12 5v14M5 12h14" small />
      I memorized further
    </button>
  );

  return (
    <div className="space-y-4 pt-[calc(1rem+env(safe-area-inset-top))]">
      <TellDashboard done={allDone} date={today} />

      <header className="flex items-end justify-between gap-3 px-1">
        <div>
          <p className="text-xs font-semibold uppercase tracking-wider text-muted">{hijri(today)}</p>
          <h1 className="text-[1.7rem] font-semibold leading-tight tracking-tight">{greeting()}</h1>
        </div>
        <Link href="/settings/" aria-label="Settings" className="mb-1 rounded-full p-2 text-muted hover:bg-surface-2 hover:text-text">
          <Icon d={GEAR} />
        </Link>
      </header>

      <MissedDays config={config} logs={logs ?? []} units={units ?? []} today={today} />

      {/* The card at the top: what's left today and a button to start, or the day done. */}
      {items.length === 0 ? (
        <section className="rounded-3xl border border-border bg-surface p-6">
          <p className="text-xs font-semibold uppercase tracking-wider text-muted">{formatDate(today, { weekday: "long", day: "numeric", month: "long" })}</p>
          <h2 className="mt-1 text-xl font-semibold">{log?.note ?? "Nothing today. Rest well."}</h2>
        </section>
      ) : allDone ? (
        <DoneCard streak={streak} earned={earned} gains={todayGains} onShow={() => setParty(true)} />
      ) : (
        <section className="relative overflow-hidden rounded-3xl bg-gradient-to-br from-[#2f6b4f] to-[#3f8a66] p-6 text-white shadow-[0_14px_34px_-16px_rgba(47,107,79,.7)]">
          <span className="pointer-events-none absolute -right-10 -top-14 h-48 w-48 rounded-full bg-white/10" aria-hidden />
          <div className="relative flex items-start justify-between gap-4">
            <div>
              <p className="text-xs font-semibold uppercase tracking-wider text-white/80">{formatDate(today, { weekday: "long", day: "numeric", month: "long" })}</p>
              <h2 className="mt-1 text-2xl font-semibold">{doneCount === 0 ? "Today's hifz" : "Keep going"}</h2>
              <p className="mt-1 text-sm text-white/85">
                {items.length - doneCount} {items.length - doneCount === 1 ? "part" : "parts"} left · about {Math.max(1, minutes)} min
              </p>
            </div>
            <Ring done={doneCount} total={items.length} />
          </div>
          <button
            onClick={() => firstLeft && setOpen(firstLeft.id)}
            className="relative mt-5 flex h-12 w-full items-center justify-center gap-2 rounded-2xl bg-white text-[15px] font-semibold text-[#1f4a36] transition active:scale-[.98]"
          >
            <Icon d="M8 5.5v13l10-6.5z" fill />
            {doneCount === 0 ? "Start" : "Continue"}
          </button>
        </section>
      )}

      {coming && (
        <section aria-label="Coming up" className="space-y-2">
          <div className="flex items-baseline gap-2 px-1 pt-1">
            <h3 className="text-[15px] font-semibold">
              {coming.date === addDays(today, 1) ? "Tomorrow" : formatDate(coming.date, { weekday: "long" })}
            </h3>
            <span className="text-xs text-muted">Look it over</span>
          </div>
          <Link href={readHref({ kind: "ayahs", ayahs: coming.item.ayahs! })} className={PART}>
            <span className="flex h-10 w-10 shrink-0 items-center justify-center rounded-full bg-accent-soft text-accent">
              <Icon d={BOOK} small />
            </span>
            <span className="min-w-0 flex-1">
              <span className="block truncate text-[15px] font-medium">{describe(coming.item).title}</span>
              <span className="block text-xs text-muted">{describe(coming.item).detail}</span>
            </span>
            <Icon d="M9 5l7 7-7 7" small className="text-muted" />
          </Link>
        </section>
      )}

      {/* Today's parts by kind (sabaq, sabqi, manzil): tap one to open it. */}
      {ORDER.map((kind) => {
        const group = items.filter((i) => i.kind === kind);
        if (!group.length) return null;
        const done = group.filter((i) => i.done).length;
        return (
          <section key={kind} aria-label={KIND[kind].name} className="space-y-2">
            <div className="flex items-baseline gap-2 px-1 pt-1">
              <h3 className="text-[15px] font-semibold">{KIND[kind].name}</h3>
              <span className="text-xs text-muted">{KIND[kind].long}</span>
              <span className={`ms-auto text-xs tabular-nums ${done === group.length ? "font-medium text-accent" : "text-muted"}`}>
                {done === group.length ? "Done" : group.length > 1 ? `${done} of ${group.length} done` : ""}
              </span>
            </div>
            <ul className="space-y-2">
              {group.map((i) => {
                const d = describe(i);
                return (
                  <li key={i.id}>
                    <button onClick={() => setOpen(i.id)} className={PART}>
                      {/* A revision page shows its number; done, how it went. */}
                      <span
                        className={`flex h-10 w-10 shrink-0 items-center justify-center rounded-full text-sm font-semibold tabular-nums ${
                          i.done ? `${ratingDot(i.rating)} text-white dark:text-black` : "bg-accent-soft text-accent"
                        }`}
                      >
                        {i.done ? <Icon d="M5 12l5 5L20 7" w={2.8} small /> : i.page ?? <Icon d={KIND[i.kind].d} small />}
                      </span>
                      <span className="min-w-0 flex-1">
                        <span className={`block truncate text-[15px] font-medium ${i.done ? "text-muted" : ""}`}>{d.title}</span>
                        <span className="block text-xs text-muted">{i.done && i.rating ? `${cap(i.rating)} · ${d.detail}` : d.detail}</span>
                      </span>
                      <Icon d="M9 5l7 7-7 7" small className="text-muted" />
                    </button>
                  </li>
                );
              })}
            </ul>
            {kind === "sabaq" && further}
          </section>
        );
      })}
      {!items.some((i) => i.kind === "sabaq") && further}

      <Sheet open={furtherOpen} onClose={() => setFurtherOpen(false)} title="How far did you get?">
        <p className="mb-3 text-sm text-muted">
          Pick the last ayah you memorized today. Today&apos;s new part is ticked, the extra goes into revision like any new part, and
          tomorrow goes on after it.
        </p>
        <ul className="divide-y divide-border overflow-hidden rounded-xl border border-border">
          {extra.map((step) => (
            <li key={step.index}>
              <button
                disabled={busy}
                onClick={async () => {
                  setBusy(true);
                  try {
                    await recordExtra(today, step.index);
                    setFurtherOpen(false);
                  } finally {
                    setBusy(false);
                  }
                }}
                className="flex w-full items-baseline justify-between px-3 py-3 text-start text-sm hover:bg-surface-2 disabled:opacity-50"
              >
                <span>
                  {q.surahName(q.surahOf[step.index])} {q.ayahOf[step.index]}
                </span>
                <span className="text-xs text-muted">
                  +{step.lines} {step.lines === 1 ? "line" : "lines"} · page {q.pageOf[step.index]}
                </span>
              </button>
            </li>
          ))}
        </ul>
      </Sheet>

      {(log?.waiting?.length ?? 0) > 0 && (
        <button
          onClick={async () => {
            setBusy(true);
            await addWaiting(today).finally(() => setBusy(false));
          }}
          disabled={busy}
          className="w-full rounded-2xl border border-dashed border-border px-4 py-3 text-sm text-muted hover:text-text"
        >
          {log!.waiting!.length} more {log!.waiting!.length === 1 ? "page is" : "pages are"} due later. <span className="font-medium text-accent">Do them today</span>
        </button>
      )}

      {checkinDue && (
        <Link href="/checkin/" className="flex items-center justify-between rounded-2xl bg-accent-soft px-4 py-3 text-sm">
          <span>Your week in review is ready.</span>
          <span className="font-medium text-accent">See it</span>
        </Link>
      )}

      {/* How it's going. */}
      <section className="grid grid-cols-3 gap-2">
        <Stat value={streak} label="day streak" />
        {/* Ayahs until the first whole page, so the first days already show something. */}
        {(total?.fullPages ?? 0) > 0 ? (
          <Stat value={total!.fullPages} label={total!.fullPages === 1 ? "page memorized" : "pages memorized"} bar={total!.fullPages / 604} />
        ) : (
          <Stat value={total?.ayahs ?? 0} label={total?.ayahs === 1 ? "ayah memorized" : "ayahs memorized"} bar={(total?.ayahs ?? 0) / 6236} />
        )}
        <Stat
          value={forecast?.done ? "Done" : forecast?.completionDate ? formatDate(forecast.completionDate, { month: "short", year: "numeric" }) : "–"}
          label={forecast?.done ? "target reached" : "finish"}
        />
      </section>

      <Week logs={logs ?? []} today={today} />

      <nav aria-label="More" className="overflow-hidden rounded-2xl border border-border bg-surface">
        {[
          { href: TEST_HREF, label: "Test me on a random spot", d: MIC },
          { href: "/read/", label: "Read the Quran", d: BOOK },
          { href: "/progress/", label: "Progress", d: "M5 20v-7M10.5 20V9M16 20V4.5M3 20h18" },
          { href: "/plan/", label: "My plan", d: CAL },
        ].map((l, k) => (
          <Link key={l.href} href={l.href} className={`flex items-center gap-3 px-4 py-3.5 text-[15px] hover:bg-surface-2 ${k ? "border-t border-border" : ""}`}>
            <Icon d={l.d} className="text-accent" />
            <span className="flex-1">{l.label}</span>
            <Icon d="M9 5l7 7-7 7" small className="text-muted" />
          </Link>
        ))}
      </nav>

      {current && (
        <Session
          key={current.id}
          item={current}
          items={items}
          title={describe(current).title}
          detail={describe(current).detail}
          ayahs={ayahsOf(current, unitByPage)}
          reciteHref={reciteHref(current)}
          busy={busy}
          onClose={() => setOpen(null)}
          onGo={(id) => setOpen(id)}
          onRate={(r) => rate(current, r)}
          onUndo={() => undo(current)}
        />
      )}
      {party && <Party streak={streak} earned={earned} gains={todayGains} onClose={() => setParty(false)} />}
    </div>
  );
}

/* ---------------- one part at a time ---------------- */

function Session({
  item,
  items,
  title,
  detail,
  ayahs,
  reciteHref,
  busy,
  onClose,
  onGo,
  onRate,
  onUndo,
}: {
  item: DayItem;
  items: DayItem[];
  title: string;
  detail: string;
  ayahs: number[];
  /** Where to recite it straight away (not for a weekly reading). */
  reciteHref: string | null;
  busy: boolean;
  onClose: () => void;
  onGo: (id: string) => void;
  onRate: (r: Strength | null) => void;
  onUndo: () => void;
}) {
  const [slot, setSlot] = useState<HTMLElement | null>(null);
  const [listening, setListening] = useState(false);
  const [hideStr, setHideStr] = usePref<string>("hifz:hideText", "0");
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

  return (
    <div className="fixed inset-0 z-50 flex flex-col bg-bg" role="dialog" aria-modal="true" aria-label={title}>
      <div className="shrink-0 border-b border-border bg-surface px-4 pb-3 pt-[calc(.75rem+env(safe-area-inset-top))]">
        <div className="mx-auto max-w-xl">
          <div className="flex items-center gap-2">
            <button onClick={onClose} aria-label="Close" className="-ml-2 rounded-full p-2 text-muted hover:bg-surface-2 hover:text-text">
              <Icon d="M6 6l12 12M18 6L6 18" />
            </button>
            {/* One segment per part of today. */}
            <div className="flex flex-1 gap-1" aria-label={`Part ${at + 1} of ${items.length}`}>
              {items.map((i) => (
                <button
                  key={i.id}
                  onClick={() => onGo(i.id)}
                  aria-label={`${KIND[i.kind].name}${i.done ? ", done" : ""}`}
                  className={`h-1.5 flex-1 rounded-full transition ${i.done ? ratingDot(i.rating) : i.id === item.id ? "bg-text/60" : "bg-border"}`}
                />
              ))}
            </div>
            <span className="w-10 text-end text-xs font-medium tabular-nums text-muted">
              {at + 1}/{items.length}
            </span>
          </div>
          <p className="mt-3 text-[11px] font-semibold uppercase tracking-wider text-accent">
            {KIND[item.kind].name} · {KIND[item.kind].what}
          </p>
          <h2 className="text-xl font-semibold leading-snug">{title}</h2>
          <p className="text-xs text-muted">{detail}</p>
          <div className="mt-3 flex gap-2">
            {reciteHref && (
              <Link
                href={reciteHref}
                className="flex h-9 items-center gap-1.5 rounded-full bg-accent-soft px-3.5 text-sm font-medium text-accent transition active:scale-[.97]"
              >
                <Icon d={MIC} small />
                Recite
              </Link>
            )}
            <Toggle on={listening} onClick={() => setListening(!listening)} d="M11 5L6 9H3v6h3l5 4zM15.5 8.5a5 5 0 010 7M18.5 5.5a9 9 0 010 13">
              Listen
            </Toggle>
            {item.kind !== "reading" && !listening && (
              <Toggle on={hidden} onClick={() => setHideStr(hidden ? "0" : "1")} d="M3 3l18 18M10.6 6.1A9.8 9.8 0 0112 6c5 0 9 6 9 6a17 17 0 01-2.6 3.2M6.6 6.6A17 17 0 003 12s4 6 9 6a9.6 9.6 0 004.4-1">
                Hide text
              </Toggle>
            )}
          </div>
          {/* The player puts its buttons here and shows the text itself, following the recitation. */}
          <div ref={setSlot} />
        </div>
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto overscroll-contain px-4 py-5">
        <div className="mx-auto max-w-xl">
          {listening ? <ListenPlayer indices={ayahs} slot={slot} /> : <AyahText indices={ayahs} hidden={hidden} />}
        </div>
      </div>

      <div className="shrink-0 border-t border-border bg-surface px-4 pb-[calc(.75rem+env(safe-area-inset-bottom))] pt-3">
        <div className="mx-auto max-w-xl">
          {item.done ? (
            <div className="flex items-center gap-2">
              <span className={`flex h-9 w-9 items-center justify-center rounded-full ${ratingDot(item.rating)} text-white dark:text-black`}>
                <Icon d="M5 12l5 5L20 7" w={2.8} small />
              </span>
              <span className="flex-1 text-sm">
                Done{item.rating ? ` · ${cap(item.rating)}` : ""}
                <button onClick={onUndo} disabled={busy} className="ml-2 font-medium text-accent disabled:opacity-50">
                  Undo
                </button>
              </span>
              {next ? (
                <button onClick={() => onGo(next.id)} className="h-11 rounded-xl bg-surface-2 px-4 text-sm font-semibold">
                  Next
                </button>
              ) : (
                <button onClick={onClose} className="h-11 rounded-xl bg-surface-2 px-4 text-sm font-semibold">
                  Close
                </button>
              )}
            </div>
          ) : item.kind === "reading" ? (
            <button onClick={() => onRate(null)} disabled={busy} className="h-12 w-full rounded-2xl bg-accent text-[15px] font-semibold text-accent-text disabled:opacity-50">
              I read it
            </button>
          ) : (
            <>
              <p className="mb-2 text-center text-xs text-muted">Recite it from memory. How did it go?</p>
              <div className="grid grid-cols-3 gap-2">
                {RATINGS.map((r) => (
                  <button
                    key={r.value}
                    onClick={() => onRate(r.value)}
                    disabled={busy}
                    className={`h-12 rounded-2xl text-[15px] font-semibold transition active:scale-[.97] disabled:opacity-50 ${r.cls}`}
                  >
                    {r.label}
                  </button>
                ))}
              </div>
            </>
          )}
          {!item.done && (prev || next) && (
            <div className="mt-2 flex justify-between text-xs text-muted">
              <button onClick={() => prev && onGo(prev.id)} disabled={!prev} className="px-1 py-1 disabled:invisible">
                ‹ {prev && KIND[prev.kind].name}
              </button>
              <button onClick={() => next && onGo(next.id)} disabled={!next} className="px-1 py-1 disabled:invisible">
                Skip for now ›
              </button>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

/* ---------------- the day done ---------------- */

type G = ReturnType<typeof gains> | null;

function gainText(g: G, streak: number) {
  return [
    g && g.ayahs > 0 && `+${g.ayahs} ${g.ayahs === 1 ? "ayah" : "ayahs"}`,
    g && g.revised > 0 && `${g.revised} ${g.revised === 1 ? "page" : "pages"} revised`,
    streak > 1 && `${streak} days in a row`,
  ]
    .filter(Boolean)
    .join(" · ");
}

function DoneCard({ streak, earned, gains: g, onShow }: { streak: number; earned: number; gains: G; onShow: () => void }) {
  return (
    <section className="overflow-hidden rounded-3xl bg-gradient-to-br from-[#2f6b4f] to-[#3f8a66] p-6 text-white">
      <div className="flex items-center gap-3">
        <span className="flex h-11 w-11 items-center justify-center rounded-full bg-white text-[#2f6b4f]">
          <Icon d="M5 12l5 5L20 7" w={2.8} />
        </span>
        <div>
          <h2 className="text-xl font-semibold">Today is done. Masha&apos;Allah!</h2>
          <p className="text-sm text-white/85">{gainText(g, streak) || "Every part is ticked."}</p>
        </div>
      </div>
      <button onClick={onShow} className="mt-4 w-full rounded-2xl bg-white/12 p-3 text-start ring-1 ring-white/20">
        <p className="mb-1 text-center text-[11px] font-semibold uppercase tracking-wider text-white/75">
          {earned <= AYAHS.length ? `Ayah ${earned} of ${AYAHS.length} in your collection` : "Today's ayah"}
        </p>
        <div className="[&_.ayah-num]:text-white/80 [&_figcaption]:text-white/75">
          <EarnedAyah a={ayahFor(earned)} />
        </div>
      </button>
    </section>
  );
}

function Party({ streak, earned, gains: g, onClose }: { streak: number; earned: number; gains: G; onClose: () => void }) {
  return (
    <div className="me-party fixed inset-0 z-[60] flex flex-col items-center justify-center bg-gradient-to-b from-[#2f6b4f] to-[#1f4a36] px-6 text-center text-white" role="dialog" aria-modal="true" aria-label="Today is done">
      <div className="pointer-events-none absolute inset-0 overflow-hidden" aria-hidden>
        {Array.from({ length: 28 }, (_, k) => (
          <i key={k} className="me-bit" style={{ "--x": `${(k * 37) % 100}%`, "--d": `${(k % 7) * 0.12}s`, "--c": ["#d6a84d", "#efe6cf", "#9fe0bc", "#ffffff"][k % 4] } as React.CSSProperties} />
        ))}
      </div>
      <span className="me-pop flex h-20 w-20 items-center justify-center rounded-full bg-white text-[#2f6b4f] shadow-xl">
        <Icon d="M5 12l5 5L20 7" w={3} big />
      </span>
      <h2 className="mt-6 text-3xl font-semibold">Masha&apos;Allah!</h2>
      <p className="mt-1 text-white/85">Today&apos;s hifz is done.</p>
      {gainText(g, streak) && <p className="mt-3 rounded-full bg-white/12 px-4 py-1.5 text-sm">{gainText(g, streak)}</p>}
      <div className="mt-8 w-full max-w-md rounded-3xl bg-white/10 p-5 ring-1 ring-white/15 [&_.ayah-num]:text-white/80 [&_figcaption]:text-white/75">
        <p className="mb-2 text-[11px] font-semibold uppercase tracking-wider text-white/75">
          {earned <= AYAHS.length ? `New in your collection: ayah ${earned} of ${AYAHS.length}` : "Today's ayah"}
        </p>
        <EarnedAyah a={ayahFor(earned)} size="1.6rem" />
      </div>
      <button onClick={onClose} className="mt-8 h-12 w-full max-w-md rounded-2xl bg-white text-[15px] font-semibold text-[#1f4a36]">
        Alhamdulillah
      </button>
    </div>
  );
}

/* ---------------- no plan yet ---------------- */

function Welcome() {
  return (
    <div className="space-y-4 pt-[calc(1.5rem+env(safe-area-inset-top))]">
      <section className="rounded-3xl bg-gradient-to-br from-[#2f6b4f] to-[#3f8a66] p-6 text-white">
        <p className="text-xs font-semibold uppercase tracking-wider text-white/80">{hijri(localToday())}</p>
        <h1 className="mt-1 text-2xl font-semibold">Assalamu alaikum</h1>
        <p className="mt-1 text-sm text-white/85">Sign in to bring your plan and progress here. Or make a new plan.</p>
      </section>
      <AccountCard />
      <div className="grid gap-2">
        {AI_ENABLED && (
          <Link href="/onboarding/" className="flex h-12 items-center justify-center rounded-2xl border border-border bg-surface text-[15px] font-medium">
            Describe my goal
          </Link>
        )}
        <Link href="/plan/?new=1" className="flex h-12 items-center justify-center rounded-2xl border border-border bg-surface text-[15px] font-medium">
          Make a plan by hand
        </Link>
      </div>
    </div>
  );
}

/* ---------------- small pieces ---------------- */

function Week({ logs, today }: { logs: DayLog[]; today: IsoDate }) {
  const byDate = new Map(logs.map((l) => [l.date, l]));
  const days = Array.from({ length: 7 }, (_, k) => addDays(today, k - 6));
  return (
    <section className="rounded-2xl border border-border bg-surface px-4 py-3.5">
      <p className="mb-2.5 text-[11px] font-semibold uppercase tracking-wider text-muted">This week</p>
      <ol className="flex justify-between">
        {days.map((d) => {
          const l = byDate.get(d);
          const n = l?.items.length ?? 0;
          const done = l?.items.filter((i) => i.done).length ?? 0;
          const state = n && done === n ? "all" : done ? "some" : "none";
          return (
            <li key={d} className="flex flex-col items-center gap-1.5">
              <span className={`text-[11px] ${d === today ? "font-bold text-text" : "text-muted"}`}>{formatDate(d, { weekday: "narrow" })}</span>
              <span
                className={`flex h-8 w-8 items-center justify-center rounded-full text-[11px] font-semibold ${
                  state === "all"
                    ? "bg-accent text-accent-text"
                    : state === "some"
                      ? "bg-accent-soft text-accent"
                      : d === today
                        ? "border-2 border-accent/50 text-muted"
                        : "bg-surface-2 text-muted"
                }`}
                aria-label={`${formatDate(d, { weekday: "long" })}: ${state === "all" ? "all done" : state === "some" ? `${done} of ${n} done` : "nothing done"}`}
              >
                {state === "all" ? <Icon d="M5 12l5 5L20 7" w={3} tiny /> : formatDate(d, { day: "numeric" })}
              </span>
            </li>
          );
        })}
      </ol>
    </section>
  );
}

function Stat({ value, label, bar }: { value: number | string; label: string; bar?: number }) {
  return (
    <div className="rounded-2xl border border-border bg-surface px-3 py-3">
      <p className="text-xl font-semibold tabular-nums leading-tight">{value}</p>
      <p className="text-[11px] leading-tight text-muted">{label}</p>
      {bar !== undefined && (
        <span className="mt-2 block h-1 overflow-hidden rounded-full bg-surface-2">
          <span className="block h-full rounded-full bg-accent" style={{ width: `${Math.max(2, Math.round(bar * 100))}%` }} />
        </span>
      )}
    </div>
  );
}

function Ring({ done, total }: { done: number; total: number }) {
  const r = 26;
  const c = 2 * Math.PI * r;
  return (
    <div className="relative h-16 w-16 shrink-0" role="img" aria-label={`${done} of ${total} done`}>
      <svg viewBox="0 0 64 64" className="h-16 w-16 -rotate-90">
        <circle cx="32" cy="32" r={r} fill="none" stroke="rgba(255,255,255,.22)" strokeWidth="6" />
        <circle cx="32" cy="32" r={r} fill="none" stroke="#fff" strokeWidth="6" strokeLinecap="round" strokeDasharray={c} strokeDashoffset={c * (1 - done / total)} className="transition-[stroke-dashoffset] duration-700" />
      </svg>
      <span className="absolute inset-0 flex items-center justify-center text-sm font-semibold tabular-nums">
        {done}/{total}
      </span>
    </div>
  );
}

function Toggle({ on, onClick, d, children }: { on: boolean; onClick: () => void; d: string; children: React.ReactNode }) {
  return (
    <button
      onClick={onClick}
      aria-pressed={on}
      className={`flex h-9 items-center gap-1.5 rounded-full px-3.5 text-sm font-medium transition ${on ? "bg-accent text-accent-text" : "bg-surface-2 text-text"}`}
    >
      <Icon d={d} small />
      {children}
    </button>
  );
}

const GEAR =
  "M12 15a3 3 0 100-6 3 3 0 000 6zM19.4 15a1.7 1.7 0 00.3 1.8l.1.1a2 2 0 11-2.8 2.8l-.1-.1a1.7 1.7 0 00-1.8-.3 1.7 1.7 0 00-1 1.5V21a2 2 0 11-4 0v-.1a1.7 1.7 0 00-1.1-1.5 1.7 1.7 0 00-1.8.3l-.1.1a2 2 0 11-2.8-2.8l.1-.1a1.7 1.7 0 00.3-1.8 1.7 1.7 0 00-1.5-1H3a2 2 0 110-4h.1a1.7 1.7 0 001.5-1.1 1.7 1.7 0 00-.3-1.8l-.1-.1a2 2 0 112.8-2.8l.1.1a1.7 1.7 0 001.8.3H9a1.7 1.7 0 001-1.5V3a2 2 0 114 0v.1a1.7 1.7 0 001 1.5 1.7 1.7 0 001.8-.3l.1-.1a2 2 0 112.8 2.8l-.1.1a1.7 1.7 0 00-.3 1.8V9a1.7 1.7 0 001.5 1H21a2 2 0 110 4h-.1a1.7 1.7 0 00-1.5 1z";
const BOOK = "M12 6.5C10.5 5 8 4.5 4 4.5v13c4 0 6.5.5 8 2 1.5-1.5 4-2 8-2v-13c-4 0-6.5.5-8 2zM12 6.5v13";
const CAL = "M7 3.5v3M17 3.5v3M4.5 8.5h15M5.5 5h13a1 1 0 011 1v13a1 1 0 01-1 1h-13a1 1 0 01-1-1V6a1 1 0 011-1zM8.5 12.5h3M8.5 16h6";

function Icon({ d, w = 1.9, small, tiny, big, fill, className = "" }: { d: string; w?: number; small?: boolean; tiny?: boolean; big?: boolean; fill?: boolean; className?: string }) {
  const size = big ? "h-10 w-10" : tiny ? "h-3.5 w-3.5" : small ? "h-[18px] w-[18px]" : "h-[22px] w-[22px]";
  return (
    <svg viewBox="0 0 24 24" className={`${size} shrink-0 ${className}`} fill={fill ? "currentColor" : "none"} stroke="currentColor" strokeWidth={w} strokeLinecap="round" strokeLinejoin="round" aria-hidden>
      <path d={d} />
    </svg>
  );
}

/* ---------------- helpers ---------------- */

const cap = (s: string) => s[0].toUpperCase() + s.slice(1);

function greeting() {
  const h = new Date().getHours();
  return h < 5 ? "Good night" : h < 12 ? "Good morning" : h < 18 ? "Good afternoon" : "Good evening";
}

/** Today's date in the Islamic calendar, like "14 Jumada II 1448". */
function hijri(day: IsoDate) {
  try {
    return new Intl.DateTimeFormat("en-GB-u-ca-islamic-umalqura", { day: "numeric", month: "long", year: "numeric" })
      .format(new Date(`${day}T12:00:00`))
      .replace(/\s*AH$/, "");
  } catch {
    return formatDate(day, { weekday: "long", day: "numeric", month: "long" });
  }
}

function describeItem(i: DayItem, unitByPage: Map<number, MemUnit>) {
  if (i.kind === "reading") {
    const pages = Math.max(1, Math.round(i.lines / 15));
    return { title: q.surahName(i.surah!), detail: `Whole surah · about ${pages} ${pages === 1 ? "page" : "pages"}` };
  }
  const lines = `${i.lines} ${i.lines === 1 ? "line" : "lines"}`;
  if (i.kind === "sabaq") return { title: q.rangeLabel(i.ayahs ?? []), detail: `${lines} · page ${q.pageOf[i.ayahs![0]]}` };
  const u = unitByPage.get(i.page!);
  return { title: u ? q.rangeLabel(u.ayahs) : `Page ${i.page}`, detail: `Page ${i.page} · ${lines}` };
}

function ayahsOf(i: DayItem, unitByPage: Map<number, MemUnit>): number[] {
  if (i.kind === "sabaq") return i.ayahs ?? [];
  if (i.kind === "reading") {
    const [a, b] = q.surahRange(i.surah!);
    return Array.from({ length: b - a + 1 }, (_, k) => a + k);
  }
  const u = unitByPage.get(i.page!);
  if (u) return u.ayahs;
  const [a, b] = q.pageRange(i.page!);
  return Array.from({ length: b - a + 1 }, (_, k) => a + k);
}
