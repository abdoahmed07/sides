"use client";
import { useState } from "react";
import { addDays, formatDate, type IsoDate } from "@/core/dates";
import type { ManzilRound as Round } from "@/core/schedule/revision-info";
import { t, tp } from "@/i18n";
import { useLang } from "@/i18n/react";
import { Sheet } from "./AyahText";
import { Rich } from "./Language";

/** How far the manzil round has come (under Manzil on Today). Tap it for its pages. */
export function ManzilRound({
  round,
  today,
  todayPages,
  labelOf,
}: {
  round: Round;
  today: IsoDate;
  /** The round's pages still to do today. */
  todayPages: Set<number>;
  labelOf: (page: number) => string;
}) {
  const [open, setOpen] = useState(false);
  useLang();
  const done = round.revised.length;
  return (
    <>
      <button
        onClick={() => setOpen(true)}
        className="block w-full rounded-2xl border border-border bg-surface p-3.5 text-start transition hover:border-accent/40 active:scale-[.99]"
      >
        <span className="flex items-baseline justify-between gap-3 text-sm">
          <span>
            <Rich
              text={tp({ one: "Last {days} days: **{done} of {n}** page revised", other: "Last {days} days: **{done} of {n}** pages revised" }, round.total, {
                days: round.cycleDays,
                done,
              })}
            />
          </span>
          <span className="shrink-0 text-xs font-medium text-accent">{t("Details")}</span>
        </span>
        <span className="mt-2 block h-1.5 overflow-hidden rounded-full bg-border" aria-hidden>
          <span className="block h-full rounded-full bg-accent" style={{ width: `${Math.round((done / round.total) * 100)}%` }} />
        </span>
        <span className="mt-1.5 block text-xs text-muted">
          {round.coming.length
            ? tp({ one: "{n} page still to come in this round.", other: "{n} pages still to come in this round." }, round.coming.length)
            : t("Every manzil page has been revised in this time.")}
        </span>
      </button>
      <Sheet open={open} onClose={() => setOpen(false)} title={tp({ one: "Manzil: the last {n} day", other: "Manzil: the last {n} days" }, round.cycleDays)}>
        <Details round={round} today={today} todayPages={todayPages} labelOf={labelOf} />
      </Sheet>
    </>
  );
}

function Details({ round, today, todayPages, labelOf }: { round: Round; today: IsoDate; todayPages: Set<number>; labelOf: (page: number) => string }) {
  const when = (d: IsoDate) => (d === today ? t("today") : d === addDays(today, -1) ? t("yesterday") : formatDate(d, { day: "numeric", month: "short" }));
  const row = (page: number, right: string, key: string) => (
    <li key={key} className="flex items-baseline justify-between gap-3 py-2 text-sm">
      <span className="min-w-0">
        <span className="font-medium">{t("Page {n}", { n: page })}</span> <span className="text-muted">· {labelOf(page)}</span>
      </span>
      <span className="shrink-0 text-xs text-muted">{right}</span>
    </li>
  );
  return (
    <div className="space-y-5">
      <p className="text-sm text-muted">
        {t("Manzil goes through your older pages in mushaf order, each once every {days}. A page you rate okay also comes back after 3 days, and one you rate weak the next day, on top of the round.", {
          days: tp({ one: "{n} day", other: "{n} days" }, round.cycleDays),
        })}
      </p>
      <section>
        <h3 className="text-sm font-semibold">{t("Coming up ({n})", { n: round.coming.length })}</h3>
        {round.coming.length ? (
          <ol className="divide-y divide-border">{round.coming.map((p, k) => row(p, todayPages.has(p) ? t("today") : k === 0 ? t("next") : "", `c${p}`))}</ol>
        ) : (
          <p className="mt-1 text-sm text-muted">{t("Nothing: every page has been revised in this time.")}</p>
        )}
      </section>
      <section>
        <h3 className="text-sm font-semibold">{t("Revised ({n})", { n: round.revised.length })}</h3>
        {round.revised.length ? (
          <ol className="divide-y divide-border">{round.revised.map((r) => row(r.page, when(r.date), `r${r.page}`))}</ol>
        ) : (
          <p className="mt-1 text-sm text-muted">{t("Nothing yet.")}</p>
        )}
      </section>
    </div>
  );
}
