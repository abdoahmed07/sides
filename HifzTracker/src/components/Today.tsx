"use client";
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { useEffect, useMemo, useState } from "react";
import { addDays, diffDays, formatDate, localToday, type IsoDate } from "@/core/dates";
import { manzilRound, sabqiDay } from "@/core/schedule/revision-info";
import type { Strength } from "@/core/srs";
import { activeDatesOf, gains, streaks, totals } from "@/core/stats";
import { useDayLog, useDayLogs, useMeta, usePlan, useToday, useUnits } from "@/data/hooks";
import type { DayItem, DayLog, MemUnit } from "@/data/types";
import { t, tp, tx } from "@/i18n";
import { useLang } from "@/i18n/react";
import { AI_ENABLED } from "@/lib/ai-client";
import { addWaiting, ensureDayLog, extraOptions, forecastFor, nextSabaq, q, recordExtra, updateItem } from "@/lib/app";
import { finishedDates } from "@/lib/encourage";
import { readHref, TEST_HREF } from "@/lib/read";
import { MINE } from "@/me/edition";
import { AccountCard, SignInNudge } from "./Account";
import { Sheet } from "./AyahText";
import { TellDashboard } from "./Dashboard";
import { DoneCard, Party } from "./DayDone";
import { ManzilRound } from "./ManzilRound";
import { MissedDays } from "./MissedDays";
import { loadMushaf } from "./Mushaf";
import { How, KIND, ratingColor, ratingLabel, Session } from "./Session";
import { Card, EYEBROW, GreenCard, Icon, MIC } from "./ui";

/** Today's parts come in this order: the new portion, then revision, then reading. */
const ORDER: DayItem["kind"][] = ["sabaq", "sabqi", "manzil", "reading"];
/** Rough reading speed for weekly readings (looking at the mushaf). */
const READING_MINUTES_PER_PAGE = 2;

const SMALL = "h-[18px] w-[18px]";
const BOOK = "M12 6.5C10.5 5 8 4.5 4 4.5v13c4 0 6.5.5 8 2 1.5-1.5 4-2 8-2v-13c-4 0-6.5.5-8 2zM12 6.5v13";
/** A card to tap: a part in the lists, a link. */
const ROW =
  "flex w-full items-center gap-3 rounded-2xl border border-border bg-surface p-3.5 text-start transition hover:border-accent/40 active:scale-[.99]";
/** The button on the green card. */
const WHITE = "flex h-12 w-full items-center justify-center gap-2 rounded-2xl bg-white text-[15px] font-semibold text-[#1f4a36] transition active:scale-[.98]";

/**
 * Today: a card with what's left and a button that takes you through it one part at a time, the parts by
 * kind, and how it's going. The same in both editions; the dashboard edition has no tab bar, so there it
 * links to the other pages itself.
 */
export function Today() {
  /** The part that's open. It's in the link, so the phone's back button closes it, and back from Recite opens it. */
  const open = useSearchParams().get("part");
  const [party, setParty] = useState(false);
  const today = useToday(!!open || party);
  const plan = usePlan();
  const log = useDayLog(today);
  const units = useUnits();
  const logs = useDayLogs();
  const weekSeen = useMeta<string>("weekSeen");
  const [furtherOpen, setFurtherOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  useLang();

  useEffect(() => {
    if (plan) ensureDayLog(today);
  }, [plan, today]);
  const started = !!plan;
  useEffect(() => {
    if (!started) return;
    // Your progress lives in this browser: it's asked to keep it, also when the phone runs short of room. (Firefox would bother you with a question.)
    if (!/firefox/i.test(navigator.userAgent)) void navigator.storage?.persist?.().catch(() => {});
    // Pages then open at once, also without a connection: their text is fetched when this screen is up.
    const soon = setTimeout(() => void loadMushaf().catch(() => {}), 2000);
    return () => clearTimeout(soon);
  }, [started]);

  const forecast = useMemo(() => (plan && units ? forecastFor(plan.config, units, today) : null), [plan, units, today]);
  const streak = useMemo(() => (logs ? streaks(plan?.config ?? null, activeDatesOf(logs), today).current : 0), [logs, plan, today]);
  const total = useMemo(() => (units ? totals(units, q) : null), [units]);
  const todayGains = useMemo(() => (units && logs ? gains(units, logs, q, today, today) : null), [units, logs, today]);
  const finished = useMemo(() => (logs ? finishedDates(logs) : []), [logs]);
  const unitByPage = useMemo(() => new Map((units ?? []).map((u) => [u.page, u])), [units]);
  const extra = useMemo(() => (plan && units && log ? extraOptions(plan.config, units, log) : []), [plan, units, log]);
  const round = useMemo(() => (!MINE && plan && units ? manzilRound(plan.config, units, today) : null), [plan, units, today]);
  /** Nothing left today: the next new portion, to look over. */
  const coming = useMemo(
    () => (plan && units && logs && log?.items.every((i) => i.done) ? nextSabaq(plan.config, units, logs, today) : null),
    [plan, units, logs, log, today],
  );

  if (plan === undefined || (plan && log === undefined)) return null;
  if (plan === null) return <Welcome />;

  const config = plan.config;
  // In section order (pages added with "Do them today" are at the end of the log).
  const items = [...(log?.items ?? [])].sort((a, b) => ORDER.indexOf(a.kind) - ORDER.indexOf(b.kind));
  const doneCount = items.filter((i) => i.done).length;
  const allDone = items.length > 0 && doneCount === items.length;
  const firstLeft = items.find((i) => !i.done);
  const current = items.find((i) => i.id === open);
  const minutes = Math.round(
    items
      .filter((i) => !i.done)
      .reduce(
        (s, i) =>
          s +
          (i.kind === "sabaq"
            ? i.lines * config.pace.minutesPerNewLine
            : (i.lines / 15) * (i.kind === "reading" ? READING_MINUTES_PER_PAGE : config.pace.minutesPerRevisionPage)),
        0,
      ),
  );
  const checkinDue = weekSeen !== undefined && today >= addDays(weekSeen ?? plan.createdAt.slice(0, 10), 7);
  const earned = finished.includes(today) ? finished.indexOf(today) + 1 : finished.length + 1;
  const done = todayGains && total && { gains: todayGains, streak, earned, total };

  const describe = (i: DayItem) => {
    if (i.kind === "reading") {
      const pages = tp({ one: "{n} page", other: "{n} pages" }, Math.max(1, Math.round(i.lines / 15)));
      return { title: q.surahName(i.surah!), detail: t("Whole surah · about {pages}", { pages }) };
    }
    const lines = tp({ one: "{n} line", other: "{n} lines" }, i.lines);
    if (i.kind === "sabaq") return { title: q.rangeLabel(i.ayahs ?? []), detail: `${lines} · ${t("page {n}", { n: q.pageOf[i.ayahs![0]] })}` };
    const u = unitByPage.get(i.page!);
    const page = t("Page {n}", { n: i.page! });
    return { title: u ? q.rangeLabel(u.ayahs) : page, detail: `${page} · ${lines}` };
  };
  /** How far a recent page has come in its days in sabqi. */
  const sabqiText = (i: DayItem) => {
    const u = i.kind === "sabqi" ? unitByPage.get(i.page!) : undefined;
    if (!u) return "";
    const d = sabqiDay(u, config.sabqiWindowDays, today);
    return ` · ${d.kept ? t("kept until it's strong") : d.day >= d.of ? t("last day in sabqi") : t("day {day} of {of}", { day: d.day, of: d.of })}`;
  };
  /** What a rating does: when the page comes back, or what changes tomorrow. */
  const ratingNote = (i: DayItem): string | null => {
    if (!i.done || !i.rating) return null;
    if (i.kind === "sabaq") return i.rating === "weak" ? t("Your next new portion will be lighter, so you can make this one solid.") : null;
    const u = unitByPage.get(i.page!);
    if (!u) return null;
    if (i.kind === "sabqi") return i.rating !== "strong" ? t("It stays in sabqi until you rate it strong.") : null;
    const days = diffDays(today, u.nextDue);
    if (days <= 1) return t("It comes back tomorrow.");
    return i.rating === "strong"
      ? tp({ one: "Next time in {n} day.", other: "Next time in about {n} days." }, days)
      : tp({ one: "It comes back in {n} day.", other: "It comes back in {n} days." }, days);
  };

  const act = async (fn: () => Promise<void>) => {
    setBusy(true);
    try {
      await fn();
    } finally {
      setBusy(false);
    }
  };

  // Opening a part adds a page to the history and going on to another replaces it, so back always leads here.
  // `over` says it was opened from here (and not by its own link): then closing it is going back.
  const openPart = (id: string) => {
    const url = `?part=${encodeURIComponent(id)}`;
    if (current) window.history.replaceState({ over: window.history.state?.over }, "", url);
    else window.history.pushState({ over: true }, "", url);
  };
  const closePart = () => {
    if (window.history.state?.over) window.history.back();
    else window.history.replaceState(null, "", window.location.pathname);
  };
  /** From a part that's done on to the next one left, or, with none left, the end of the day. */
  const goOn = (i: DayItem) => {
    const at = items.indexOf(i);
    const next = [...items.slice(at + 1), ...items.slice(0, at)].find((x) => !x.done);
    if (next) return openPart(next.id);
    closePart();
    setParty(true);
  };
  const rate = async (i: DayItem, rating: Strength | null) => {
    await act(() => updateItem(today, i.id, { done: true, rating }));
    goOn(i);
  };

  return (
    <div className="space-y-4">
      <TellDashboard done={allDone} date={today} />

      <header className="flex items-end justify-between gap-3 px-1">
        <div>
          <p className={`${EYEBROW} text-xs text-muted`}>{hijri(today)}</p>
          <h1 className="text-[1.7rem] font-semibold leading-tight tracking-tight rtl:tracking-normal">{greeting()}</h1>
        </div>
        {MINE && (
          <Link href="/settings/" aria-label={t("Settings")} className="mb-1 rounded-full p-2 text-muted hover:bg-surface-2 hover:text-text">
            <Icon d={GEAR} />
          </Link>
        )}
      </header>

      {/* The card at the top: what's left today and a button to start, or the day done. */}
      {!log ? (
        // The day is being made (the account's newest progress is looked up first).
        <div className="h-48 animate-pulse rounded-3xl bg-surface-2" aria-hidden />
      ) : items.length === 0 ? (
        <section className="rounded-3xl border border-border bg-surface p-6">
          <p className={`${EYEBROW} text-xs text-muted`}>{formatDate(today, { weekday: "long", day: "numeric", month: "long" })}</p>
          <h2 className="mt-1 text-xl font-semibold">{t(log.note ?? "Nothing is scheduled today. Rest well.")}</h2>
        </section>
      ) : !allDone ? (
        <GreenCard>
          <div className="flex items-start justify-between gap-4">
            <div>
              <p className={`${EYEBROW} text-xs text-white/80`}>{formatDate(today, { weekday: "long", day: "numeric", month: "long" })}</p>
              <h2 className="mt-1 text-2xl font-semibold">{doneCount === 0 ? t("Today's hifz") : t("Keep going")}</h2>
              <p className="mt-1 text-sm text-white/85">
                {tp({ one: "{n} part left", other: "{n} parts left" }, items.length - doneCount)} · {t("about {n} min", { n: Math.max(1, minutes) })}
              </p>
            </div>
            <Ring done={doneCount} total={items.length} />
          </div>
          <button onClick={() => firstLeft && openPart(firstLeft.id)} className={`${WHITE} mt-5`}>
            <Icon d="M8 5.5v13l10-6.5z" size={SMALL} fill />
            {doneCount === 0 ? t("Start") : t("Continue")}
          </button>
        </GreenCard>
      ) : (
        done && <DoneCard {...done} onShow={() => setParty(true)} />
      )}

      {/* After days away: how to go on. (Under the card, so Start is where it always is.) */}
      <MissedDays config={config} logs={logs ?? []} units={units ?? []} today={today} />

      {!MINE && (logs?.length ?? 0) >= 2 && <SignInNudge />}

      {coming && (
        <section aria-label={t("Coming up")} className="space-y-2">
          <div className="flex items-baseline gap-2 px-1 pt-1">
            <h3 className="text-[15px] font-semibold">{coming.date === addDays(today, 1) ? t("Tomorrow") : formatDate(coming.date, { weekday: "long" })}</h3>
            <span className="text-xs text-muted">{t("Look it over")}</span>
          </div>
          <Link href={readHref({ kind: "ayahs", ayahs: coming.item.ayahs! })} className={ROW}>
            <Badge>
              <Icon d={BOOK} size={SMALL} />
            </Badge>
            <span className="min-w-0 flex-1">
              <span className="block truncate text-[15px] font-medium">{describe(coming.item).title}</span>
              <span className="block text-xs text-muted">{describe(coming.item).detail}</span>
            </span>
            <Chevron />
          </Link>
        </section>
      )}

      {/* Today's parts by kind (sabaq, sabqi, manzil): tap one to open it. */}
      {items.length > 0 &&
        ORDER.map((kind) => {
          const group = items.filter((i) => i.kind === kind);
          /** Why there's less new today, or none. */
          const why = kind === "sabaq" && log?.note;
          const showRound = kind === "manzil" && round && round.total > 0;
          if (!group.length && !why && !showRound) return null;
          const doneHere = group.filter((i) => i.done).length;
          return (
            <section key={kind} aria-label={t(KIND[kind].name)} className="space-y-2">
              <div className="flex items-baseline gap-2 px-1 pt-1">
                <h3 className="text-[15px] font-semibold">{t(KIND[kind].name)}</h3>
                <span className="text-xs text-muted">{t(KIND[kind].what)}</span>
                <How kind={kind} />
                {group.length > 0 && (
                  <span className={`ms-auto text-xs tabular-nums ${doneHere === group.length ? "font-medium text-accent" : "text-muted"}`}>
                    {doneHere === group.length ? t("Done") : group.length > 1 ? t("{done} of {n} done", { done: doneHere, n: group.length }) : ""}
                  </span>
                )}
              </div>
              {why && <p className="px-1 text-xs text-warn">{t(why)}</p>}
              {group.length > 0 && (
                <ul className="space-y-2">
                  {group.map((i) => {
                    const d = describe(i);
                    return (
                      <li key={i.id}>
                        <button onClick={() => openPart(i.id)} className={ROW}>
                          {/* A revision page shows its number; done, how it went. */}
                          <Badge cls={i.done ? `${ratingColor(i.rating)} text-white dark:text-black` : undefined}>
                            {i.done ? <Icon d="M5 12l5 5L20 7" w={2.8} size={SMALL} /> : (i.page ?? <Icon d={KIND[i.kind].d} size={SMALL} />)}
                          </Badge>
                          <span className="min-w-0 flex-1">
                            <span className={`block truncate text-[15px] font-medium ${i.done ? "text-muted" : ""}`}>{d.title}</span>
                            <span className="block text-xs text-muted">
                              {i.done && i.rating ? `${ratingLabel(i.rating)} · ${ratingNote(i) ?? d.detail}` : d.detail}
                            </span>
                          </span>
                          <Chevron />
                        </button>
                      </li>
                    );
                  })}
                </ul>
              )}
              {kind === "sabaq" && extra.length > 0 && (
                <button
                  onClick={() => setFurtherOpen(true)}
                  disabled={busy}
                  className="flex w-full items-center justify-center gap-2 rounded-2xl border border-border bg-surface px-4 py-3 text-sm font-medium text-accent hover:border-accent/40 disabled:opacity-50"
                >
                  <Icon d="M12 5v14M5 12h14" size={SMALL} />
                  {t("I memorized further")}
                </button>
              )}
              {showRound && (
                <ManzilRound
                  round={round}
                  today={today}
                  todayPages={new Set(group.filter((i) => !i.done).map((i) => i.page!))}
                  labelOf={(p) => q.rangeLabel(unitByPage.get(p)?.ayahs ?? [])}
                />
              )}
            </section>
          );
        })}

      <Sheet open={furtherOpen} onClose={() => setFurtherOpen(false)} title={t("How far did you get?")}>
        <p className="mb-3 text-sm text-muted">
          {t(
            "Pick the last ayah you memorized today. Today's portion is ticked, the extra goes into revision like any new portion, and tomorrow continues after it. Your daily amount stays the same.",
          )}
        </p>
        <ul className="divide-y divide-border overflow-hidden rounded-xl border border-border">
          {extra.map((step) => (
            <li key={step.index}>
              <button
                disabled={busy}
                onClick={() =>
                  act(async () => {
                    await recordExtra(today, step.index);
                    setFurtherOpen(false);
                    // It does today's portion too: that may have been the last part left.
                    if (!allDone && items.every((i) => i.done || i.kind === "sabaq")) setParty(true);
                  })
                }
                className="flex w-full items-baseline justify-between px-3 py-3 text-start text-sm hover:bg-surface-2 disabled:opacity-50"
              >
                <span>
                  {q.surahName(q.surahOf[step.index])} {q.ayahOf[step.index]}
                </span>
                <span className="text-xs text-muted">
                  +{tp({ one: "{n} line", other: "{n} lines" }, step.lines)} · {t("page {n}", { n: q.pageOf[step.index] })}
                </span>
              </button>
            </li>
          ))}
        </ul>
      </Sheet>

      {(log?.waiting?.length ?? 0) > 0 && (
        <button
          onClick={() => act(() => addWaiting(today))}
          disabled={busy}
          className="w-full rounded-2xl border border-dashed border-border px-4 py-3 text-sm text-muted hover:text-text"
        >
          {tp({ one: "{n} more page is due later.", other: "{n} more pages are due later." }, log!.waiting!.length)}{" "}
          <span className="font-medium text-accent">{tp({ one: "Do it today", other: "Do them today" }, log!.waiting!.length)}</span>
        </button>
      )}

      {checkinDue && (
        <Link href="/checkin/" className="flex items-center justify-between gap-3 rounded-2xl bg-accent-soft px-4 py-3 text-sm">
          <span>{t("Your week in review is ready.")}</span>
          <span className="shrink-0 font-medium text-accent">{t("See it")}</span>
        </Link>
      )}

      {/* How it's going. */}
      <section className="grid grid-cols-[1fr_1fr_1.3fr] gap-2 sm:grid-cols-3">
        <Stat value={streak} label={tp({ one: "day streak", other: "day streak" }, streak)} />
        {/* Ayahs until the first whole page, so the first days already show something. */}
        {total && total.fullPages > 0 ? (
          <Stat value={total.fullPages} label={tp({ one: "page memorized", other: "pages memorized" }, total.fullPages)} bar={total.fullPages / 604} />
        ) : (
          <Stat value={total?.ayahs ?? 0} label={tp({ one: "ayah memorized", other: "ayahs memorized" }, total?.ayahs ?? 0)} bar={(total?.ayahs ?? 0) / 6236} />
        )}
        {forecast?.done ? (
          <Stat value={t("Done")} label={t("target reached")} />
        ) : (
          <Stat value={forecast?.completionDate ? formatDate(forecast.completionDate, { month: "short", year: "numeric" }) : "–"} label={t("finish")} />
        )}
      </section>

      <Week logs={logs ?? []} today={today} />

      {(MINE || (units?.length ?? 0) > 0) && (
        <nav aria-label={t("More")} className="overflow-hidden rounded-2xl border border-border bg-surface">
          {MORE.map((l, k) => (
            <Link key={l.href} href={l.href} className={`flex items-center gap-3 px-4 py-3.5 text-[15px] hover:bg-surface-2 ${k ? "border-t border-border" : ""}`}>
              <Icon d={l.d} className="text-accent" />
              <span className="flex-1">{t(l.label)}</span>
              <Chevron />
            </Link>
          ))}
        </nav>
      )}

      {current && (
        <Session
          key={current.id}
          item={current}
          items={items}
          title={describe(current).title}
          detail={describe(current).detail + sabqiText(current)}
          note={ratingNote(current)}
          ayahs={ayahsOf(current, unitByPage)}
          // Recite it straight away: the reader opens on Recite, and your result rates it here.
          reciteHref={current.kind === "reading" ? null : readHref({ kind: "ayahs", ayahs: ayahsOf(current, unitByPage) }, { item: current.id, date: today }, "recite")}
          busy={busy}
          onClose={closePart}
          onGo={openPart}
          onNext={() => goOn(current)}
          onRate={(r) => rate(current, r)}
          onUndo={() => act(() => updateItem(today, current.id, { done: false }))}
        />
      )}
      {party && done && <Party {...done} onClose={() => setParty(false)} />}
    </div>
  );
}

/* ---------------- no plan yet ---------------- */

/** What the app does, for somebody who has just opened it. */
const WHAT = [
  { d: KIND.sabaq.d, title: tx("New ayahs each day"), text: tx("As many as you like, on the days you choose.") },
  { d: KIND.sabqi.d, title: tx("Revision in time"), text: tx("The pages you know come back before you forget them.") },
  { d: MIC, title: tx("It listens while you recite"), text: tx("And marks the words you get wrong.") },
];

function Welcome() {
  useLang();
  return (
    <div className="space-y-4">
      <GreenCard>
        <p className={`${EYEBROW} text-xs text-white/80`}>{hijri(localToday())}</p>
        <h1 className="mt-1 text-2xl font-semibold">{t("Assalamu alaikum")}</h1>
        <p className="mt-1 text-sm text-white/85">{t("Let's set up a memorization plan that fits your life.")}</p>
        <div className="mt-5 grid gap-2">
          {/* The form first: it takes a minute and needs no account. */}
          <Link href="/plan/?new=1" className={WHITE}>
            {t("Set up a plan")}
          </Link>
          {AI_ENABLED && (
            <Link
              href="/onboarding/"
              className="flex min-h-12 items-center justify-center rounded-2xl px-3 py-2 text-center text-[15px] font-semibold ring-1 ring-inset ring-white/40 transition hover:bg-white/10"
            >
              {t("Describe your goal to the assistant")}
            </Link>
          )}
        </div>
      </GreenCard>
      {MINE ? (
        <AccountCard />
      ) : (
        <>
          <Card>
            <ul className="space-y-4">
              {WHAT.map((w) => (
                <li key={w.title} className="flex items-center gap-3">
                  <Badge>
                    <Icon d={w.d} size={SMALL} />
                  </Badge>
                  <span className="min-w-0">
                    <span className="block text-[15px] font-semibold">{t(w.title)}</span>
                    <span className="block text-sm text-muted">{t(w.text)}</span>
                  </span>
                </li>
              ))}
            </ul>
            <Link href="/guide/" className="mt-4 block border-t border-border pt-3 text-center text-sm font-medium text-accent">
              {t("How it works")}
            </Link>
          </Card>
          {/* For somebody who only wants to read, listen or recite. */}
          <Link href="/read/" className={ROW}>
            <Badge>
              <Icon d={BOOK} size={SMALL} />
            </Badge>
            <span className="min-w-0 flex-1">
              <span className="block text-[15px] font-semibold">{t("Open the Quran")}</span>
              <span className="block text-sm text-muted">{t("Read, listen or recite, without a plan.")}</span>
            </span>
            <Chevron />
          </Link>
          <div className="space-y-3 px-1">
            <SignInNudge newUser />
            {!AI_ENABLED && (
              <p className="text-xs text-muted">
                {t("AI planning is available when you run the app on your computer. Everything else works here. You can also import a backup in Settings.")}
              </p>
            )}
          </div>
        </>
      )}
    </div>
  );
}

/* ---------------- small pieces ---------------- */

/** The round mark at the start of a row. */
function Badge({ cls = "bg-accent-soft text-accent", children }: { cls?: string; children: React.ReactNode }) {
  return <span className={`flex h-10 w-10 shrink-0 items-center justify-center rounded-full text-sm font-semibold tabular-nums ${cls}`}>{children}</span>;
}

function Chevron() {
  return <Icon d="M9 5l7 7-7 7" size={SMALL} className="text-muted rtl:rotate-180" />;
}

/** The last seven days: done, some of it, or nothing. */
function Week({ logs, today }: { logs: DayLog[]; today: IsoDate }) {
  useLang();
  const byDate = new Map(logs.map((l) => [l.date, l]));
  const days = Array.from({ length: 7 }, (_, k) => addDays(today, k - 6));
  return (
    <section className="rounded-2xl border border-border bg-surface px-4 py-3.5">
      <p className={`${EYEBROW} mb-2.5 text-[11px] text-muted`}>{t("This week")}</p>
      <ol className="flex justify-between">
        {days.map((d) => {
          const l = byDate.get(d);
          const n = l?.items.length ?? 0;
          const done = l?.items.filter((i) => i.done).length ?? 0;
          const all = n > 0 && done === n;
          return (
            <li key={d} className="flex flex-col items-center gap-1.5">
              <span className={`text-[11px] ${d === today ? "font-bold text-text" : "text-muted"}`} aria-hidden>
                {formatDate(d, { weekday: "narrow" })}
              </span>
              <span
                role="img"
                aria-label={`${formatDate(d, { weekday: "long" })}: ${all ? t("Done") : t("{done} of {n} done", { done, n })}`}
                className={`flex h-8 w-8 items-center justify-center rounded-full text-[11px] font-semibold ${
                  all ? "bg-accent text-accent-text" : done ? "bg-accent-soft text-accent" : d === today ? "border-2 border-accent/50 text-muted" : "bg-surface-2 text-muted"
                }`}
              >
                {all ? <Icon d="M5 12l5 5L20 7" w={3} size="h-3.5 w-3.5" /> : formatDate(d, { day: "numeric" })}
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
        <span className="mt-2 block h-1 overflow-hidden rounded-full bg-surface-2" aria-hidden>
          <span className="block h-full rounded-full bg-accent" style={{ width: bar ? `${Math.max(2, Math.round(bar * 100))}%` : 0 }} />
        </span>
      )}
    </div>
  );
}

function Ring({ done, total }: { done: number; total: number }) {
  useLang();
  const r = 26;
  const c = 2 * Math.PI * r;
  return (
    <div className="relative h-16 w-16 shrink-0" role="img" aria-label={t("{done} of {n} done", { done, n: total })}>
      <svg viewBox="0 0 64 64" className="h-16 w-16 -rotate-90">
        <circle cx="32" cy="32" r={r} fill="none" stroke="rgba(255,255,255,.22)" strokeWidth="6" />
        <circle
          cx="32"
          cy="32"
          r={r}
          fill="none"
          stroke="#fff"
          strokeWidth="6"
          strokeLinecap="round"
          strokeDasharray={c}
          strokeDashoffset={c * (1 - done / total)}
          className="transition-[stroke-dashoffset] duration-700"
        />
      </svg>
      <span className="absolute inset-0 flex items-center justify-center text-sm font-semibold tabular-nums">
        {done}/{total}
      </span>
    </div>
  );
}

/** Under everything: a test, and in the dashboard edition the pages that the tab bar has in the other. */
const MORE = [
  { href: TEST_HREF, label: tx("Test me on a random spot"), d: MIC },
  ...(MINE
    ? [
        { href: "/read/", label: tx("Read the Quran"), d: BOOK },
        { href: "/progress/", label: tx("Progress"), d: "M5 20v-7M10.5 20V9M16 20V4.5M3 20h18" },
        {
          href: "/plan/",
          label: tx("My plan"),
          d: "M7 3.5v3M17 3.5v3M4.5 8.5h15M5.5 5h13a1 1 0 011 1v13a1 1 0 01-1 1h-13a1 1 0 01-1-1V6a1 1 0 011-1zM8.5 12.5h3M8.5 16h6",
        },
      ]
    : []),
];

const GEAR =
  "M12 15a3 3 0 100-6 3 3 0 000 6zM19.4 15a1.7 1.7 0 00.3 1.8l.1.1a2 2 0 11-2.8 2.8l-.1-.1a1.7 1.7 0 00-1.8-.3 1.7 1.7 0 00-1 1.5V21a2 2 0 11-4 0v-.1a1.7 1.7 0 00-1.1-1.5 1.7 1.7 0 00-1.8.3l-.1.1a2 2 0 11-2.8-2.8l.1-.1a1.7 1.7 0 00.3-1.8 1.7 1.7 0 00-1.5-1H3a2 2 0 110-4h.1a1.7 1.7 0 001.5-1.1 1.7 1.7 0 00-.3-1.8l-.1-.1a2 2 0 112.8-2.8l.1.1a1.7 1.7 0 001.8.3H9a1.7 1.7 0 001-1.5V3a2 2 0 114 0v.1a1.7 1.7 0 001 1.5 1.7 1.7 0 001.8-.3l.1-.1a2 2 0 112.8 2.8l-.1.1a1.7 1.7 0 00-.3 1.8V9a1.7 1.7 0 001.5 1H21a2 2 0 110 4h-.1a1.7 1.7 0 00-1.5 1z";

/* ---------------- helpers ---------------- */

function greeting() {
  const h = new Date().getHours();
  return h >= 4 && h < 12 ? t("Good morning") : h >= 12 && h < 18 ? t("Good afternoon") : t("Good evening");
}

/** The day in the Islamic calendar, like "14 Jumada II 1448". */
function hijri(day: IsoDate) {
  return formatDate(day, { calendar: "islamic-umalqura", day: "numeric", month: "long", year: "numeric" }).replace(/\s*AH$/, "");
}

function ayahsOf(i: DayItem, unitByPage: Map<number, MemUnit>): number[] {
  if (i.kind === "sabaq") return i.ayahs ?? [];
  if (i.kind === "reading") return span(q.surahRange(i.surah!));
  return unitByPage.get(i.page!)?.ayahs ?? span(q.pageRange(i.page!));
}
const span = ([a, b]: [number, number]) => Array.from({ length: b - a + 1 }, (_, k) => a + k);
