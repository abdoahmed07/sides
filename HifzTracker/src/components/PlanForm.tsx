"use client";
import { useMemo, useState } from "react";
import { WEEKDAYS, addDays, weekdayLabel, formatDate, type IsoDate, type Weekday } from "@/core/dates";
import {
  EXCEPTION_DEFAULTS,
  EXCEPTION_KINDS,
  PACE_BY_EXPERIENCE,
  PlanConfigSchema,
  type PlanConfig,
  type Target,
  type WeeklyReading,
} from "@/core/plan/schema";
import { describeChanges, pagesLeft, readingsLabel, surahListLabel } from "@/core/plan/preview";
import { buildSequence } from "@/core/plan/sequence";
import { keyNumbers, type KeyNumbers } from "@/core/plan/summary";
import { totals } from "@/core/stats";
import type { MemUnit } from "@/core/srs";
import { forecastFor, q, ramadanHint } from "@/lib/app";
import { isRtl, t, tp, tx, westernDigits } from "@/i18n";
import { useLang } from "@/i18n/react";
import { MINE } from "@/me/edition";
import { Button, Card, Field, Icon, inputCls, NumberInput } from "./ui";
import { FeasibilityNote, MANZIL_PRESETS, Outcome, PreviewTable, revisionLabel } from "./Preview";

export function parseNumberList(text: string, min: number, max: number): number[] {
  const out = new Set<number>();
  for (const part of westernDigits(text).replace(/\s*[-–]\s*/g, "-").split(/[,،\s]+/).filter(Boolean)) {
    const m = part.match(/^(\d+)(?:-(\d+))?$/);
    if (!m) continue;
    const a = Number(m[1]);
    const b = m[2] ? Number(m[2]) : a;
    for (let n = Math.min(a, b); n <= Math.max(a, b); n++) if (n >= min && n <= max) out.add(n);
  }
  return [...out].sort((x, y) => x - y);
}

export function formatNumberList(ns: number[]): string {
  const out: string[] = [];
  for (let k = 0; k < ns.length; k++) {
    let j = k;
    while (j + 1 < ns.length && ns[j + 1] === ns[j] + 1) j++;
    out.push(j > k ? `${ns[k]}-${ns[j]}` : `${ns[k]}`);
    k = j;
  }
  return out.join(", ");
}

/** Surahs by number ("2, 78-114"), or picked by name: not everyone knows the numbers. */
export function SurahNumbers({ label, hint, value, onChange }: { label: string; hint: string; value: string; onChange: (text: string) => void }) {
  return (
    <div className="space-y-2">
      <Field label={label} hint={hint}>
        <input className={inputCls} value={value} onChange={(e) => onChange(e.target.value)} />
      </Field>
      <select
        aria-label={t("Add a surah by name")}
        className={inputCls}
        value=""
        onChange={(e) => onChange(formatNumberList(parseNumberList(`${value} ${e.target.value}`, 1, 114)))}
      >
        <option value="">{t("Add a surah by name")}</option>
        {q.surahs.map((s) => (
          <option key={s.n} value={s.n}>
            {s.n}. {q.surahName(s.n)}
          </option>
        ))}
      </select>
    </div>
  );
}

const DAILY_PRESETS = [
  { lines: 3, label: tx("3 lines") },
  { lines: 5, label: tx("5 lines") },
  { lines: 8, label: tx("Half a page") },
  { lines: 15, label: tx("1 page") },
  { lines: 30, label: tx("2 pages") },
];

function Question({ n, title, hint, children }: { n: number; title: string; hint?: string; children: React.ReactNode }) {
  return (
    <fieldset className="space-y-2.5">
      <legend className="mb-2.5 flex items-center gap-2.5 font-semibold">
        <span className="flex h-6 w-6 items-center justify-center rounded-full bg-accent-soft text-xs text-accent">{n}</span>
        {t(title)}
      </legend>
      {hint && <p className="-mt-1 text-xs text-muted">{t(hint)}</p>}
      {children}
    </fieldset>
  );
}

function Chips({
  value,
  options,
  onChange,
}: {
  value: string;
  options: { value: string; label: string; hint?: string }[];
  onChange: (v: string) => void;
}) {
  const hint = options.find((o) => o.value === value)?.hint;
  return (
    <div className="space-y-1.5">
      <div className="flex flex-wrap gap-1.5" role="radiogroup">
        {options.map((o) => (
          <button
            key={o.value}
            type="button"
            role="radio"
            aria-checked={o.value === value}
            onClick={() => onChange(o.value)}
            className={`rounded-full border px-3.5 py-1.5 text-sm transition ${
              o.value === value ? "border-accent bg-accent text-accent-text" : "border-border text-muted hover:border-accent hover:text-text"
            }`}
          >
            {t(o.label)}
          </button>
        ))}
      </div>
      {hint && <p className="text-xs text-muted">{t(hint)}</p>}
    </div>
  );
}

const OVERRIDE_OPTIONS = [
  { value: "1", label: tx("Normal") },
  { value: "0.5", label: tx("Half new") },
  { value: "rev", label: tx("Revision only") },
];

/** Points at what's folded, and down once it's open. */
const ARROW = "M9 5l7 7-7 7";

/** One row of "More options": its current value in words; tap to open the editor under it. */
function Setting({
  title,
  value,
  open,
  onToggle,
  children,
}: {
  title: string;
  value: string;
  open: boolean;
  onToggle: () => void;
  children: React.ReactNode;
}) {
  return (
    <li>
      <button type="button" onClick={onToggle} aria-expanded={open} className="flex w-full items-center gap-3 px-4 py-3 text-start hover:bg-surface-2">
        <span className="min-w-0 flex-1">
          <span className="block text-sm font-medium">{t(title)}</span>
          <span className={`block truncate text-sm ${open ? "text-text" : "text-muted"}`}>{value}</span>
        </span>
        <Icon d={ARROW} size="h-4 w-4" className={`text-muted transition ${open ? "rotate-90" : "rtl:rotate-180"}`} />
      </button>
      {open && <div className="space-y-3 px-4 pb-4">{children}</div>}
    </li>
  );
}

function SubLabel({ children }: { children: React.ReactNode }) {
  return <p className="text-xs font-medium uppercase tracking-wide text-muted">{children}</p>;
}

const MINUTES_PRESETS = [15, 30, 45, 60, 90];
const SABQI_PRESETS = [
  { value: "5", label: tx("Last 5 days") },
  { value: "7", label: tx("Last 7 days") },
  { value: "10", label: tx("Last 10 days") },
  { value: "14", label: tx("Last 14 days") },
];

/** What can keep a plan from starting, in words. */
const WRONG: Partial<Record<PropertyKey, string>> = {
  target: tx("Check the pages: the first one comes after the last one."),
  studyWeekdays: tx("Pick at least one day."),
};

function exceptionEffect(kind: (typeof EXCEPTION_KINDS)[number]): string {
  const d = EXCEPTION_DEFAULTS[kind];
  const neu = d.newMultiplier === 0 ? t("no new memorization") : d.newMultiplier < 1 ? t("half the new amount") : t("the usual new amount");
  const rev = { normal: t("normal revision"), light: t("lighter revision"), none: t("no revision"), extra: t("extra revision to catch up") }[d.revision];
  return t("On these days: {new}, {revision}.", { new: neu, revision: rev });
}

export function PlanForm({
  initial,
  current,
  units,
  today,
  saveLabel,
  onSave,
  memorized,
}: {
  initial: PlanConfig;
  current: PlanConfig | null;
  units: MemUnit[];
  today: IsoDate;
  saveLabel: string;
  onSave: (c: PlanConfig) => Promise<void>;
  /** The "already memorized" editor, shown as the last question. */
  memorized?: React.ReactNode;
}) {
  const [c, setC] = useState<PlanConfig>(initial);
  useLang();
  const [listText, setListText] = useState(() => targetText(initial.target));
  const [saving, setSaving] = useState(false);
  const [customAmount, setCustomAmount] = useState(() => !DAILY_PRESETS.some((p) => p.lines === initial.dailyNewLines));
  const [newEx, setNewEx] = useState({ from: today, to: today, kind: "travel" as (typeof EXCEPTION_KINDS)[number], note: "" });
  const [addingEx, setAddingEx] = useState(false);
  const [openRow, setOpenRow] = useState<string | null>(null);
  const [customMinutes, setCustomMinutes] = useState(() => !!initial.dailyMinutesBudget && !MINUTES_PRESETS.includes(initial.dailyMinutesBudget));
  const [pickDate, setPickDate] = useState(false);
  const toggleRow = (id: string) => setOpenRow((r) => (r === id ? null : id));
  const set = <K extends keyof PlanConfig>(k: K, v: PlanConfig[K]) => setC((p) => ({ ...p, [k]: v }));

  const validation = PlanConfigSchema.safeParse(c);
  const numbers = useMemo(() => {
    if (!validation.success) return null;
    const t = totals(units, q);
    const withPages = (k: KeyNumbers, cfg: PlanConfig): KeyNumbers => ({
      ...k,
      memorizedPages: t.fullPages,
      memorizedPartPages: t.partialPages,
      pagesLeft: pagesLeft(cfg, units, q),
    });
    return {
      before: current ? withPages(keyNumbers(current, forecastFor(current, units, today)), current) : null,
      after: withPages(keyNumbers(c, forecastFor(c, units, today)), c),
    };
  }, [c, current, units, today, validation.success]);

  const setTargetType = (type: Target["type"]) => {
    const t: Target =
      type === "quran" ? { type } : type === "juz" ? { type, juz: [30] } : type === "surah" ? { type, surahs: [67] } : { type, from: 1, to: 20 };
    setC((p) => ({ ...p, target: t, start: firstOf(t, p.direction) }));
    setListText(targetText(t));
  };
  const onListChange = (text: string) => {
    setListText(text);
    if (c.target.type === "juz") {
      const juz = parseNumberList(text, 1, 30);
      if (juz.length) setC((p) => ({ ...p, target: { type: "juz", juz }, start: firstOf({ type: "juz", juz }, p.direction) }));
    } else if (c.target.type === "surah") {
      const surahs = parseNumberList(text, 1, 114);
      if (surahs.length) setC((p) => ({ ...p, target: { type: "surah", surahs }, start: firstOf({ type: "surah", surahs }, p.direction) }));
    }
  };
  const firstOf = (t: Target, direction: PlanConfig["direction"]) => {
    const seq = buildSequence({ target: t, direction, start: { surah: direction === "backward" ? 114 : 1, ayah: 1 } }, q);
    const i = seq[0] ?? 0;
    return { surah: q.surahOf[i], ayah: q.ayahOf[i] };
  };

  const toggleDay = (d: Weekday) =>
    set("studyWeekdays", c.studyWeekdays.includes(d) ? c.studyWeekdays.filter((x) => x !== d) : [...c.studyWeekdays, d]);

  const setOverride = (d: Weekday, v: string) => {
    const next = { ...c.weekdayOverrides };
    if (v === "1") delete next[d];
    else if (v === "rev") next[d] = { newMultiplier: 0, revisionOnly: true };
    else next[d] = { newMultiplier: Number(v) };
    set("weekdayOverrides", next);
  };

  const addException = () => {
    if (newEx.to < newEx.from || newEx.to < today) return;
    setAddingEx(false);
    set("exceptions", [
      ...c.exceptions,
      { id: `ex-${Date.now().toString(36)}`, from: newEx.from < today ? today : newEx.from, to: newEx.to, kind: newEx.kind, ...(newEx.note ? { note: newEx.note } : {}) },
    ]);
  };

  const surahAyahs = q.surah(c.start.surah)?.ayahs ?? 1;
  const first = firstOf(c.target, c.direction);
  const startChanged = first.surah !== c.start.surah || first.ayah !== c.start.ayah;

  const targetSummary =
    c.target.type === "quran"
      ? t("The whole Quran")
      : c.target.type === "juz"
        ? t("Juz {n}", { n: formatNumberList(c.target.juz) })
        : c.target.type === "surah"
          ? surahListLabel(c.target.surahs, q)
          : t("Pages {from}–{to}", { from: c.target.from, to: c.target.to });
  const isPreset = !customAmount && DAILY_PRESETS.some((p) => p.lines === c.dailyNewLines);
  const upcoming = c.exceptions.filter((e) => e.to >= today);
  const ramadan = ramadanHint(today);
  const finishChoices = [
    { value: "none", label: tx("No date"), date: null as IsoDate | null },
    { value: "3m", label: tx("In 3 months"), date: addDays(today, 91) },
    { value: "6m", label: tx("In 6 months"), date: addDays(today, 182) },
    { value: "1y", label: tx("In 1 year"), date: addDays(today, 365) },
    ...(ramadan ? [{ value: "ramadan", label: tx("Before Ramadan"), date: addDays(ramadan, -1) }] : []),
  ];
  const finishValue = pickDate
    ? "pick"
    : (finishChoices.find((f) => f.date === c.targetFinishDate)?.value ?? (c.targetFinishDate ? "pick" : "none"));
  const overrideText = WEEKDAYS.filter((d) => c.studyWeekdays.includes(d) && c.weekdayOverrides[d])
    .map((d) => `${weekdayLabel(d)} ${c.weekdayOverrides[d]!.revisionOnly ? t("revision only") : t("half new")}`)
    .join(", ");
  const changed = !current || JSON.stringify(current) !== JSON.stringify(c);

  return (
    <div className="space-y-4">
      <Card className="space-y-6">
        <Question n={1} title={tx("What do you want to memorize?")}>
          <Chips
            value={c.target.type}
            options={[
              { value: "juz", label: tx("Juz") },
              { value: "surah", label: tx("Surahs") },
              { value: "quran", label: tx("Whole Quran") },
              { value: "pages", label: tx("Pages") },
            ]}
            onChange={(v) => setTargetType(v as Target["type"])}
          />
          {c.target.type === "juz" ? (
            <Field label={t("Which juz?")} hint={t("e.g. 30, or 29-30")}>
              <input className={inputCls} value={listText} onChange={(e) => onListChange(e.target.value)} />
            </Field>
          ) : c.target.type === "surah" ? (
            <SurahNumbers
              label={t("Which surahs? (numbers)")}
              hint={t("e.g. 67, or 2, 78-114 (Al-Baqarah and Juz 30)")}
              value={listText}
              onChange={onListChange}
            />
          ) : c.target.type === "pages" ? (
            <div className="grid grid-cols-2 gap-2">
              <Field label={t("From page")}>
                <NumberInput max={604} value={c.target.from} onChange={(from) => set("target", { type: "pages", from, to: (c.target as { to: number }).to })} />
              </Field>
              <Field label={t("To page")}>
                <NumberInput max={604} value={c.target.to} onChange={(to) => set("target", { type: "pages", from: (c.target as { from: number }).from, to })} />
              </Field>
            </div>
          ) : null}
          <p className="text-sm text-muted">
            {isRtl() ? "←" : "→"} <span className="text-text">{targetSummary}</span>
            {!!numbers?.after.pagesLeft && <> · {tp({ one: "{n} page to memorize", other: "{n} pages to memorize" }, numbers.after.pagesLeft)}</>}
          </p>
        </Question>

        <Question n={2} title={tx("Where do you start?")}>
          <Chips
            value={c.direction}
            options={[
              { value: "backward", label: tx("From the end"), hint: tx("An-Nas, Al-Falaq, … each surah top to bottom") },
              { value: "forward", label: tx("From the beginning"), hint: tx("Mushaf order") },
            ]}
            onChange={(v) => {
              const direction = v as PlanConfig["direction"];
              setC((p) => ({ ...p, direction, start: firstOf(p.target, direction) }));
            }}
          />
          <details className="text-sm" open={startChanged}>
            <summary className="cursor-pointer text-muted">
              {t("Starts at")}{" "}
              <span className="text-text">
                {q.surahName(c.start.surah)} {c.start.ayah}
              </span>{" "}
              · {t("change")}
            </summary>
            <div className="mt-2 grid grid-cols-[1fr_6rem] gap-2">
              <Field label={t("Surah")}>
                <select className={inputCls} value={c.start.surah} onChange={(e) => set("start", { surah: +e.target.value, ayah: 1 })}>
                  {q.surahs.map((s) => (
                    <option key={s.n} value={s.n}>
                      {s.n}. {q.surahName(s.n)}
                    </option>
                  ))}
                </select>
              </Field>
              <Field label={t("Ayah")}>
                <NumberInput max={surahAyahs} value={c.start.ayah} onChange={(ayah) => set("start", { ...c.start, ayah })} />
              </Field>
            </div>
            <p className="mt-1 text-xs text-muted">{t("Use this if you're partway through, e.g. Al-Baqarah 219.")}</p>
          </details>
        </Question>

        <Question n={3} title={tx("How much new each day?")}>
          <Chips
            value={isPreset ? String(c.dailyNewLines) : "other"}
            options={[...DAILY_PRESETS.map((p) => ({ value: String(p.lines), label: p.label })), { value: "other", label: tx("Other") }]}
            onChange={(v) => {
              setCustomAmount(v === "other");
              if (v !== "other") set("dailyNewLines", +v);
            }}
          />
          {!isPreset && (
            <Field label={t("Lines per day")} hint={t("15 lines = 1 page")}>
              <NumberInput max={45} value={c.dailyNewLines} onChange={(n) => set("dailyNewLines", n)} />
            </Field>
          )}
        </Question>

        <Question n={4} title={tx("Which days?")}>
          {/* The week in one row. (Arabic names are too long for that: their letters, as in calendars.) */}
          <div className="grid max-w-md grid-cols-7 gap-1">
            {WEEKDAYS.map((d) => (
              <button
                key={d}
                type="button"
                aria-pressed={c.studyWeekdays.includes(d)}
                aria-label={weekdayLabel(d, "long")}
                onClick={() => toggleDay(d)}
                className={`rounded-full border py-1.5 text-[13px] ${c.studyWeekdays.includes(d) ? "border-accent bg-accent text-accent-text" : "border-border text-muted"}`}
              >
                {weekdayLabel(d, isRtl() ? "narrow" : "short")}
              </button>
            ))}
          </div>
        </Question>

        <Question n={5} title={tx("Have you memorized before?")} hint={t("Only used to estimate how long each day takes.")}>
          <Chips
            value={c.experience}
            options={[
              { value: "beginner", label: tx("First time") },
              { value: "intermediate", label: tx("Yes, some") },
              { value: "advanced", label: tx("Yes, a lot") },
            ]}
            onChange={(v) => {
              const experience = v as PlanConfig["experience"];
              setC((p) => ({ ...p, experience, pace: { ...PACE_BY_EXPERIENCE[experience] } }));
            }}
          />
        </Question>

        {memorized && (
          <Question n={6} title={tx("Already know some of it?")}>
            {memorized}
          </Question>
        )}
      </Card>

      {/* Folded for a new plan: nothing in it is needed to start. */}
      <details open={!!current} className="group overflow-hidden rounded-2xl border border-border bg-surface">
        <summary className="flex cursor-pointer list-none items-center gap-3 px-4 py-3.5 [&::-webkit-details-marker]:hidden">
          <span className="min-w-0 flex-1">
            <span className="block font-semibold">{t("More options")}</span>
            <span className="block text-xs text-muted">{t("A finish date, travel, Ramadan, revision. All optional.")}</span>
          </span>
          <Icon d={ARROW} size="h-4 w-4" className="text-muted transition group-open:rotate-90 rtl:rotate-180 rtl:group-open:rotate-90" />
        </summary>
        <ul className="divide-y divide-border border-t border-border">
          <Setting
            title={tx("Finish by")}
            value={c.targetFinishDate ? formatDate(c.targetFinishDate) : t("No date")}
            open={openRow === "finish"}
            onToggle={() => toggleRow("finish")}
          >
            <Chips
              value={finishValue}
              options={[...finishChoices.map((f) => ({ value: f.value, label: f.label })), { value: "pick", label: tx("Pick a date") }]}
              onChange={(v) => {
                setPickDate(v === "pick");
                if (v !== "pick") set("targetFinishDate", finishChoices.find((f) => f.value === v)?.date ?? null);
              }}
            />
            {finishValue === "pick" && (
              <input
                type="date"
                aria-label={t("Finish by")}
                className={`${inputCls} max-w-56`}
                value={c.targetFinishDate ?? ""}
                min={addDays(today, 1)}
                onChange={(e) => set("targetFinishDate", e.target.value || null)}
              />
            )}
            <p className="text-xs text-muted">{t("Your daily amount stays the same. The app shows whether you'll make it, and what would.")}</p>
          </Setting>

          <Setting
            title={tx("Time per day")}
            value={c.dailyMinutesBudget ? t("About {n} min", { n: c.dailyMinutesBudget }) : t("No limit")}
            open={openRow === "time"}
            onToggle={() => toggleRow("time")}
          >
            <Chips
              value={customMinutes ? "other" : String(c.dailyMinutesBudget ?? "none")}
              options={[
                { value: "none", label: tx("No limit") },
                ...MINUTES_PRESETS.map((m) => ({ value: String(m), label: t("{n} min", { n: m }) })),
                { value: "other", label: tx("Other") },
              ]}
              onChange={(v) => {
                setCustomMinutes(v === "other");
                if (v === "none") set("dailyMinutesBudget", null);
                else if (v !== "other") set("dailyMinutesBudget", Number(v));
              }}
            />
            {customMinutes && (
              <label className="flex items-center gap-2 text-sm">
                <NumberInput min={5} max={600} className="w-24" value={c.dailyMinutesBudget} onChange={(n) => set("dailyMinutesBudget", n)} />
                {t("minutes a day")}
              </label>
            )}
            <p className="text-xs text-muted">{t("Only used to tell you when a day will take longer. It never changes your daily amount.")}</p>
          </Setting>

          <Setting
            title={tx("Weekly reading")}
            value={readingsLabel(c.weeklyReadings ?? [], q) || t("None")}
            open={openRow === "reading"}
            onToggle={() => toggleRow("reading")}
          >
            <WeeklyReadingsField value={c.weeklyReadings ?? []} onChange={(v) => set("weeklyReadings", v)} />
          </Setting>

          <Setting
            title={tx("Travel, exams, Ramadan…")}
            value={
              upcoming.length
                ? upcoming
                    .map((e) => `${t(EXCEPTION_DEFAULTS[e.kind].label)} ${formatDate(e.from, { day: "numeric", month: "short" })}${e.to !== e.from ? `–${formatDate(e.to, { day: "numeric", month: "short" })}` : ""}`)
                    .join(", ")
                : t("Nothing planned")
            }
            open={openRow === "exceptions"}
            onToggle={() => toggleRow("exceptions")}
          >
            <p className="text-xs text-muted">{t("Days that should be lighter or off. The plan adjusts around them; past ones stay as history.")}</p>
            {c.exceptions.length > 0 && (
              <ul className="divide-y divide-border rounded-xl border border-border text-sm">
                {c.exceptions.map((e) => (
                  <li key={e.id} className="flex items-center justify-between gap-2 px-3 py-2">
                    <span className={e.to < today ? "text-muted" : ""}>
                      <b>{t(EXCEPTION_DEFAULTS[e.kind].label)}</b> · {formatDate(e.from)}
                      {e.to !== e.from && ` – ${formatDate(e.to)}`}
                      {e.note && <span className="text-muted"> · {t(e.note)}</span>}
                    </span>
                    {e.to >= today && (
                      <button
                        type="button"
                        className="rounded-lg px-2 py-1 text-xs text-muted hover:bg-surface-2 hover:text-text"
                        onClick={() => set("exceptions", c.exceptions.filter((x) => x.id !== e.id))}
                      >
                        {t("Remove")}
                      </button>
                    )}
                  </li>
                ))}
              </ul>
            )}
            {addingEx ? (
              <div className="space-y-3 rounded-xl border border-border p-3">
                <Chips
                  value={newEx.kind}
                  options={EXCEPTION_KINDS.map((k) => ({ value: k, label: EXCEPTION_DEFAULTS[k].label, hint: exceptionEffect(k) }))}
                  onChange={(v) => {
                    const kind = v as typeof newEx.kind;
                    // Ramadan: fill in the dates of the next Ramadan.
                    if (kind === "ramadan" && ramadan) setNewEx({ ...newEx, kind, from: ramadan < today ? today : ramadan, to: addDays(ramadan, 29) });
                    else setNewEx({ ...newEx, kind });
                  }}
                />
                <div className="grid grid-cols-2 gap-2">
                  <Field label={t("From")}>
                    <input type="date" className={inputCls} value={newEx.from} min={today} onChange={(e) => setNewEx({ ...newEx, from: e.target.value, to: e.target.value > newEx.to ? e.target.value : newEx.to })} />
                  </Field>
                  <Field label={t("To")}>
                    <input type="date" className={inputCls} value={newEx.to} min={newEx.from} onChange={(e) => setNewEx({ ...newEx, to: e.target.value })} />
                  </Field>
                </div>
                <Field label={t("Note (optional)")}>
                  <input className={inputCls} value={newEx.note} maxLength={120} placeholder={t("e.g. Umrah")} onChange={(e) => setNewEx({ ...newEx, note: e.target.value })} />
                </Field>
                <div className="flex gap-2">
                  <Button variant="primary" onClick={addException} disabled={!newEx.from || !newEx.to || newEx.to < newEx.from}>
                    {t("Add")}
                  </Button>
                  <Button variant="ghost" onClick={() => setAddingEx(false)}>
                    {t("Cancel")}
                  </Button>
                </div>
              </div>
            ) : (
              <Button onClick={() => setAddingEx(true)}>{t("+ Add days")}</Button>
            )}
          </Setting>

          <Setting
            title={tx("Revision")}
            value={revisionLabel(c.sabqiWindowDays, c.manzilCycleDays)}
            open={openRow === "revision"}
            onToggle={() => toggleRow("revision")}
          >
            <SubLabel>{t("Sabqi: how long new pages are revised daily")}</SubLabel>
            <Chips
              value={String(c.sabqiWindowDays)}
              options={SABQI_PRESETS.some((x) => +x.value === c.sabqiWindowDays) ? SABQI_PRESETS : [...SABQI_PRESETS, { value: String(c.sabqiWindowDays), label: tp({ one: "Last {n} day", other: "Last {n} days" }, c.sabqiWindowDays) }]}
              onChange={(v) => set("sabqiWindowDays", Number(v))}
            />
            <SubLabel>{t("Manzil: every older page comes round once every")}</SubLabel>
            <Chips
              value={String(c.manzilCycleDays)}
              options={MANZIL_PRESETS.some((x) => +x.value === c.manzilCycleDays) ? MANZIL_PRESETS : [...MANZIL_PRESETS, { value: String(c.manzilCycleDays), label: tp({ one: "{n} day", other: "{n} days" }, c.manzilCycleDays) }]}
              onChange={(v) => set("manzilCycleDays", Number(v))}
            />
            <p className="text-xs text-muted">{t("Shorter means a little more revision each day and stronger memory.")}</p>
            <SubLabel>{t("If revision falls behind")}</SubLabel>
            <Chips
              value={c.pauseNewUntilCaughtUp ? "pause" : "slow"}
              options={[
                { value: "slow", label: tx("Slow down new"), hint: tx("New memorization is halved, or skipped, until revision catches up.") },
                { value: "pause", label: tx("Pause new"), hint: tx("No new memorization at all until overdue revision is done.") },
              ]}
              onChange={(v) => set("pauseNewUntilCaughtUp", v === "pause")}
            />
          </Setting>

          {c.studyWeekdays.length > 0 && (
            <Setting title={tx("Lighter days")} value={overrideText || t("None")} open={openRow === "lighter"} onToggle={() => toggleRow("lighter")}>
              <p className="text-xs text-muted">{t("Make some study days easier every week, e.g. a busy Monday.")}</p>
              <ul className="space-y-2">
                {WEEKDAYS.filter((d) => c.studyWeekdays.includes(d)).map((d) => {
                  const o = c.weekdayOverrides[d];
                  const v = !o ? "1" : o.revisionOnly ? "rev" : String(o.newMultiplier);
                  return (
                    <li key={d} className="flex flex-wrap items-center gap-2">
                      <span className="w-10 text-sm font-medium">{weekdayLabel(d)}</span>
                      <Chips value={OVERRIDE_OPTIONS.some((x) => x.value === v) ? v : "1"} options={OVERRIDE_OPTIONS} onChange={(nv) => setOverride(d, nv)} />
                    </li>
                  );
                })}
              </ul>
            </Setting>
          )}

          <Setting
            title={tx("Time estimates")}
            value={t("{a} min a new line · {b} min a revised page", { a: c.pace.minutesPerNewLine, b: c.pace.minutesPerRevisionPage })}
            open={openRow === "pace"}
            onToggle={() => toggleRow("pace")}
          >
            <p className="text-xs text-muted">
              {t("Only used to estimate how long each day takes. Your answer to question 5 sets them; change them if your days take longer or shorter.")}
            </p>
            <div className="grid grid-cols-2 gap-3">
              <Field label={t("Minutes per new line")}>
                <NumberInput step={0.5} min={0.5} max={20} value={c.pace.minutesPerNewLine} onChange={(n) => set("pace", { ...c.pace, minutesPerNewLine: n })} />
              </Field>
              <Field label={t("Minutes per revised page")}>
                <NumberInput step={0.5} min={0.5} max={15} value={c.pace.minutesPerRevisionPage} onChange={(n) => set("pace", { ...c.pace, minutesPerRevisionPage: n })} />
              </Field>
            </div>
          </Setting>
        </ul>
      </details>

      {current && numbers && (
        <Card className="space-y-3">
          <h2 className="font-semibold">{changed ? t("What changes") : t("Your plan")}</h2>
          {changed && (
            <ul className="list-disc space-y-0.5 ps-5 text-sm">
              {describeChanges(current, c, [], q).map((line) => (
                <li key={line}>{line}</li>
              ))}
            </ul>
          )}
          {/* Nothing changed yet: an overview of the plan instead of "stays the same". */}
          <PreviewTable results before={changed ? numbers.before : null} after={numbers.after} />
          {changed && <p className="text-xs text-muted">{t("Changes apply from today onwards. Past days are never rewritten.")}</p>}
        </Card>
      )}
      {numbers && <FeasibilityNote k={numbers.after} />}

      {/* What the plan comes to, and the button for it: in sight all the way down the form, above the tab bar on phones. */}
      {changed && (
        <div
          className={`sticky z-20 flex items-center gap-3 rounded-2xl border border-border bg-surface p-2.5 ps-4 shadow-lg after:absolute after:inset-x-0 after:top-full after:mt-px after:h-4 after:bg-bg ${
            MINE ? "bottom-[calc(.75rem+var(--safe-b))]" : "bottom-[calc(4.6rem+var(--safe-b))] sm:bottom-4 embedded:bottom-4"
          }`}
        >
          <p className="min-w-0 flex-1 text-sm" aria-live="polite">
            {numbers ? (
              <Outcome k={numbers.after} />
            ) : (
              <span className="text-danger">
                {validation.error?.issues.map((i) => t(WRONG[i.path[0]] ?? "Please check the numbers.")).join(" ")}
              </span>
            )}
          </p>
          <Button
            variant="primary"
            className="min-h-11 shrink-0"
            disabled={!validation.success || saving}
            onClick={async () => {
              setSaving(true);
              try {
                await onSave(c);
              } finally {
                setSaving(false);
              }
            }}
          >
            {saving ? t("Saving…") : saveLabel}
          </Button>
        </div>
      )}
    </div>
  );
}

function targetText(t: Target) {
  return t.type === "juz" ? formatNumberList(t.juz) : t.type === "surah" ? formatNumberList(t.surahs) : "";
}

function WeeklyReadingsField({ value, onChange }: { value: WeeklyReading[]; onChange: (v: WeeklyReading[]) => void }) {
  const [surah, setSurah] = useState(18);
  const [days, setDays] = useState<Weekday[]>(["fri"]);
  const add = (s: number, ds: Weekday[]) => {
    const next = [...value];
    for (const day of ds) if (!next.some((r) => r.surah === s && r.day === day)) next.push({ surah: s, day });
    onChange(next.slice(0, 14));
  };
  const bySurah = [...new Set(value.map((r) => r.surah))];
  const hasKahf = value.some((r) => r.surah === 18 && r.day === "fri");
  const fits = value.length + days.filter((d) => !value.some((r) => r.surah === surah && r.day === d)).length <= 14;
  return (
    <div className="space-y-3">
      <p className="text-xs text-muted">{t("A surah you read (not memorize) on certain days, like Al-Kahf on Fridays. It shows on Today those days.")}</p>
      {bySurah.length > 0 && (
        <ul className="divide-y divide-border rounded-xl border border-border">
          {bySurah.map((s) => (
            <li key={s} className="flex items-center justify-between gap-2 px-3 py-2 text-sm">
              <span>{readingsLabel(value.filter((r) => r.surah === s), q)}</span>
              <button
                type="button"
                onClick={() => onChange(value.filter((r) => r.surah !== s))}
                className="rounded-lg px-2 py-1 text-xs text-muted hover:bg-surface-2 hover:text-text"
              >
                {t("Remove")}
              </button>
            </li>
          ))}
        </ul>
      )}
      {!hasKahf && (
        <Button type="button" onClick={() => add(18, ["fri"])}>
          {t("+ {surah} on Fridays", { surah: q.surahName(18) })}
        </Button>
      )}
      <div className="space-y-2 rounded-xl border border-border p-3">
        <Field label={t("Surah")}>
          <select className={inputCls} value={surah} onChange={(e) => setSurah(+e.target.value)}>
            {q.surahs.map((s) => (
              <option key={s.n} value={s.n}>
                {s.n}. {q.surahName(s.n)}
              </option>
            ))}
          </select>
        </Field>
        <div className="flex flex-wrap gap-1.5" role="group" aria-label={t("Days")}>
          {WEEKDAYS.map((d) => {
            const on = days.includes(d);
            return (
              <button
                key={d}
                type="button"
                aria-pressed={on}
                onClick={() => setDays(on ? days.filter((x) => x !== d) : [...days, d])}
                className={`rounded-full border px-3 py-1.5 text-sm ${on ? "border-accent bg-accent text-accent-text" : "border-border text-muted hover:border-accent hover:text-text"}`}
              >
                {weekdayLabel(d)}
              </button>
            );
          })}
          <button type="button" onClick={() => setDays(days.length === 7 ? [] : [...WEEKDAYS])} className="px-2 text-sm text-accent underline-offset-2 hover:underline">
            {days.length === 7 ? t("Clear") : t("Every day")}
          </button>
        </div>
        <Button type="button" disabled={!days.length || !fits || days.every((d) => value.some((r) => r.surah === surah && r.day === d))} onClick={() => add(surah, days)}>
          {t("Add {surah}", { surah: q.surahName(surah) })}
        </Button>
      </div>
    </div>
  );
}
