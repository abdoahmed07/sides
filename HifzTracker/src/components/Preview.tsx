"use client";
import { formatDate } from "@/core/dates";
import type { KeyNumbers } from "@/core/plan/summary";
import { pagesLabel } from "@/core/stats";
import { t, tp, tx } from "@/i18n";
import { useLang } from "@/i18n/react";
import { Rich } from "./Language";

/** How often every older page comes round, in days. */
export const MANZIL_PRESETS = [
  { value: "14", label: tx("2 weeks") },
  { value: "21", label: tx("3 weeks") },
  { value: "30", label: tx("1 month") },
  { value: "45", label: tx("6 weeks") },
  { value: "60", label: tx("2 months") },
];

/** "Sabqi 7 days · Manzil every month" */
export const revisionLabel = (sabqi: number, manzil: number) =>
  t("Sabqi {s} days · Manzil every {m}", {
    s: sabqi,
    m: manzil === 30 ? t("month") : t(MANZIL_PRESETS.find((x) => +x.value === manzil)?.label ?? tp({ one: "{n} day", other: "{n} days" }, manzil)),
  });

/** `answer`: what the person picks themselves in the plan form, so it isn't repeated there. */
type Row = { label: string; get: (k: KeyNumbers) => string; answer?: true };

/** (On one line: its spaces don't break.) */
const fmtDate = (d: string | null) => (d ? formatDate(d).replace(/ /g, "\u00A0") : "—");
const pagesApprox = (n: number) => tp({ one: "~{n} page", other: "~{n} pages" }, n);
const minutes = (n: number) => t("~{n} min", { n });
/** A daily amount: in whole pages if it is that, otherwise in lines. */
const amount = (lines: number) =>
  lines % 15 ? tp({ one: "{n} line", other: "{n} lines" }, lines) : tp({ one: "{n} page", other: "{n} pages" }, lines / 15);

const ROWS: Row[] = [
  {
    label: tx("Already memorized"),
    get: (k) =>
      k.memorizedPages === undefined ? "—" : k.memorizedPages === 0 && !k.memorizedPartPages ? t("Nothing yet") : pagesLabel(k.memorizedPages, k.memorizedPartPages),
  },
  {
    label: tx("Left to memorize"),
    get: (k) => (k.done ? t("Nothing") : k.pagesLeft !== undefined ? tp({ one: "{n} page", other: "{n} pages" }, k.pagesLeft) : pagesApprox(k.remainingPages)),
  },
  { label: tx("New per study day"), get: (k) => amount(k.dailyNewLines), answer: true },
  { label: tx("Study days"), get: (k) => t("{n}/week", { n: k.studyDaysPerWeek }), answer: true },
  { label: tx("Estimated finish"), get: (k) => (k.done ? t("Done") : k.completionDate ? fmtDate(k.completionDate) : t("Never at this pace")) },
  { label: tx("Time per day (now)"), get: (k) => minutes(k.typicalMinutes) },
  { label: tx("Time per day (at the end)"), get: (k) => minutes(k.peakMinutes) },
  { label: tx("Revision"), get: (k) => revisionLabel(k.sabqiWindowDays, k.manzilCycleDays), answer: true },
  { label: tx("Target date"), get: (k) => (k.targetFinishDate ? fmtDate(k.targetFinishDate) : "—"), answer: true },
  {
    label: tx("Lines/day to finish by target"),
    get: (k) => (!k.targetFinishDate || k.done ? "—" : k.linesToFinishByTarget ? `${k.linesToFinishByTarget}` : t("not possible")),
  },
];

/**
 * Before/after numbers. With a "before", only the rows that change are shown;
 * if none change, a one-line summary says the schedule stays the same.
 * `results`: only what comes out of the plan, under the form where it's made.
 */
export function PreviewTable({ before, after, results = false }: { before: KeyNumbers | null; after: KeyNumbers; results?: boolean }) {
  useLang();
  // With a "before", only what changes; for a new plan, everything that has a value.
  const rows = ROWS.filter((r) => !(results && r.answer) && (before ? r.get(before) !== r.get(after) : r.get(after) !== "—"));
  if (before && rows.length === 0) {
    return (
      <p className="rounded-xl bg-surface-2 px-3 py-2 text-sm text-muted">
        {after.done || !after.completionDate
          ? t("Your schedule stays the same.")
          : t("Your schedule stays the same: finishing around {date}, about {n} min a day.", { date: fmtDate(after.completionDate), n: after.typicalMinutes })}
      </p>
    );
  }
  return (
    <div className="overflow-hidden rounded-xl border border-border">
      <table className="w-full text-sm">
        {before && (
          <thead className="bg-surface-2 text-xs text-muted">
            <tr>
              <th className="px-3 py-2 text-start font-medium"> </th>
              <th className="px-3 py-2 text-start font-medium">{t("Now")}</th>
              <th className="px-3 py-2 text-start font-medium">{t("After")}</th>
            </tr>
          </thead>
        )}
        <tbody>
          {rows.map((r) => {
            const a = after ? r.get(after) : "";
            const b = before ? r.get(before) : null;
            const changed = b !== null;
            return (
              <tr key={r.label} className="border-t border-border first:border-t-0">
                <td className="px-3 py-2 text-muted">{t(r.label)}</td>
                {before && <td className="px-3 py-2">{b}</td>}
                <td className={`px-3 py-2 ${changed ? "font-semibold text-accent" : ""}`}>{a}</td>
              </tr>
            );
          })}
        </tbody>
      </table>
    </div>
  );
}

/** What a plan comes to, in two short lines: when it's done, and the time it takes a day. */
export function Outcome({ k }: { k: KeyNumbers }) {
  useLang();
  return (
    <>
      <span className="block font-semibold leading-snug">
        {k.done ? t("Nothing left to memorize") : k.completionDate ? t("Done around {date}", { date: fmtDate(k.completionDate) }) : t("Never at this pace")}
      </span>
      <span className="block text-xs text-muted">
        {k.peakMinutes > k.typicalMinutes
          ? t("{now} min a day, {end} by the end", { now: k.typicalMinutes, end: k.peakMinutes })
          : t("{n} min a day", { n: k.typicalMinutes })}
      </span>
    </>
  );
}

/**
 * A missed target date is a real problem. Taking longer than the time budget
 * is only a heads-up: the person's chosen daily amount stays as it is.
 */
export function FeasibilityNote({ k }: { k: KeyNumbers }) {
  useLang();
  const missed =
    k.meetsTarget === false && k.targetFinishDate
      ? k.completionDate
        ? t("**Not realistic as it stands:** this pace finishes on {date}, after your target of {target}.", {
            date: fmtDate(k.completionDate),
            target: fmtDate(k.targetFinishDate),
          })
        : t("**Not realistic as it stands:** this pace never reaches your target of {target}.", { target: fmtDate(k.targetFinishDate) })
      : null;
  const overTime =
    k.withinBudget === false && k.dailyMinutesBudget
      ? t("This takes about {now} minutes a day (about {end} near the end), more than the {budget} you set.", {
          now: k.typicalMinutes,
          end: k.peakMinutes,
          budget: k.dailyMinutesBudget,
        })
      : null;
  if (!missed && !overTime) return null;
  return (
    <div className="space-y-2">
      {missed && (
        <p className="rounded-xl bg-warn-soft px-3 py-2 text-sm">
          <Rich text={missed} />
        </p>
      )}
      {overTime && <p className="rounded-xl bg-surface-2 px-3 py-2 text-sm text-muted">{overTime}</p>}
    </div>
  );
}
