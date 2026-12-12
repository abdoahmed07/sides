/**
 * Long runs through real plans, day by day, the way the app is used: each morning the day's list is
 * built, everything is ticked and rated, and the next day follows. It goes through the app's own code
 * (lib/app.ts) with an in-memory stand-in for the browser database.
 *
 * Two plans like mine: two months with manzil once a month, and a full year with manzil every 15 days
 * and more already known. Along the way: a weak and an okay rating, missed days (a whole week in the
 * year), a day of doing the pages that waited, and a day of memorizing further than the portion.
 */
import { beforeAll, describe, expect, it, vi } from "vitest";
import type { DayItem, DayLog, MemUnit, PlanVersion } from "../src/data/types";

const db = vi.hoisted(() => ({
  plans: [] as unknown[],
  units: [] as unknown[],
  logs: new Map<string, unknown>(),
}));

vi.mock("@/data/dexie", () => ({
  repo: {
    async getActivePlan() {
      return db.plans.at(-1);
    },
    async getUnits() {
      return structuredClone(db.units);
    },
    async getDayLog(date: string) {
      const l = db.logs.get(date);
      return l ? structuredClone(l) : undefined;
    },
    async putDayLog(log: { date: string }) {
      db.logs.set(log.date, structuredClone(log));
    },
    async commit(change: { plan?: object; units?: unknown[]; dayLog?: { date: string } }) {
      let planVersionId: number | undefined;
      if (change.plan) {
        planVersionId = db.plans.length + 1;
        db.plans.push({ ...change.plan, id: planVersionId });
      }
      if (change.units) db.units = structuredClone(change.units);
      if (change.dayLog) db.logs.set(change.dayLog.date, structuredClone(change.dayLog));
      return { planVersionId };
    },
  },
}));

import { ensureDayLog, extraOptions, markMemorized, addWaiting, nextSabaq, recordExtra, savePlan, updateItem } from "../src/lib/app";
import { repo } from "../src/data/dexie";
import { addDays, weekdayOf } from "../src/core/dates";
import { defaultConfig, type MemorizedSelection, type PlanConfig } from "../src/core/plan/schema";
import type { Strength } from "../src/core/srs";
import { q } from "./helpers";

type Scenario = {
  name: string;
  start: string;
  days: number;
  cycle: number;
  known: MemorizedSelection[];
  target: PlanConfig["target"];
  /** Day numbers (from 0) I don't open the app. */
  missed: number[];
  doWaiting: number;
  further: number;
  /** Pages I rate weak or okay the first time they come in manzil. Everything else is strong. */
  weakOnce: number;
  okayOnce: number;
};

const scenarios: Scenario[] = [
  {
    name: "two months, manzil every 30 days",
    start: "2026-12-08",
    days: 60,
    cycle: 30,
    known: [
      { type: "surah", surahs: [1] },
      { type: "ayahs", surah: 2, from: 1, to: 218 },
      { type: "pages", from: 596, to: 604 },
    ],
    target: { type: "surah", surahs: [2] },
    missed: [20, 21],
    doWaiting: 22,
    further: 5,
    weakOnce: 10,
    okayOnce: 20,
  },
  {
    name: "a full year, manzil every 15 days",
    start: "2026-12-08",
    days: 365,
    cycle: 15,
    known: [
      { type: "surah", surahs: [1] },
      { type: "ayahs", surah: 2, from: 1, to: 218 },
      { type: "juz", juz: [29, 30] },
    ],
    target: { type: "juz", juz: Array.from({ length: 28 }, (_, k) => k + 1) },
    missed: [20, 21, 100, 200, 201, 202, 203, 204, 205, 206, 300],
    doWaiting: 22,
    further: 5,
    weakOnce: 10,
    okayOnce: 590,
  },
];

type Day = { date: string; items: DayItem[]; missed: boolean; next?: ReturnType<typeof nextSabaq> };
type Revision = { date: string; kind: string; rating: Strength | null; comeback: boolean };

async function run(s: Scenario) {
  db.plans = [];
  db.units = [];
  db.logs = new Map();
  const missed = new Set(s.missed.map((k) => addDays(s.start, k)));
  const days: Day[] = [];
  const revised = new Map<number, Revision[]>();
  const firstRating = new Map<number, Strength>();

  const ratingFor = (item: DayItem): Strength => {
    if (item.kind !== "manzil" || item.comeback) return "strong";
    const p = item.page!;
    if ((p === s.weakOnce || p === s.okayOnce) && !firstRating.has(p)) {
      const r: Strength = p === s.weakOnce ? "weak" : "okay";
      firstRating.set(p, r);
      return r;
    }
    return "strong";
  };

  const config: PlanConfig = {
    ...defaultConfig(s.start),
    target: s.target,
    start: { surah: 2, ayah: 219 },
    direction: "forward",
    dailyNewLines: 15,
    studyWeekdays: ["sat", "sun", "mon", "tue", "wed", "thu", "fri"],
    manzilCycleDays: s.cycle,
    sabqiWindowDays: 7,
    weeklyReadings: [{ surah: 18, day: "fri" }],
  } as PlanConfig;
  await savePlan(config, "manual", "test plan", s.start);
  await markMemorized(s.known, addDays(s.start, -1), s.cycle);
  const known = (db.units as MemUnit[]).map((u) => u.page);

  for (let k = 0; k < s.days; k++) {
    const date = addDays(s.start, k);
    const log = (await ensureDayLog(date))!;
    if (missed.has(date)) {
      days.push({ date, items: log.items, missed: true });
      continue;
    }
    if (k === s.doWaiting) await addWaiting(date);
    for (const item of ((await repo.getDayLog(date)) as DayLog).items) {
      const rating = item.kind === "reading" ? null : ratingFor(item);
      await updateItem(date, item.id, { done: true, rating });
      if (item.kind === "sabqi" || item.kind === "manzil") {
        const list = revised.get(item.page!) ?? [];
        list.push({ date, kind: item.kind, rating, comeback: !!item.comeback });
        revised.set(item.page!, list);
      }
    }
    if (k === s.further) {
      const plan = (await repo.getActivePlan()) as PlanVersion;
      const steps = extraOptions(plan.config, (await repo.getUnits()) as MemUnit[], (await repo.getDayLog(date)) as DayLog);
      await recordExtra(date, steps[Math.min(steps.length - 1, 9)].index);
    }
    // What Today shows as the next portion, once the day is done.
    const next = nextSabaq(config, (await repo.getUnits()) as MemUnit[], [...db.logs.values()] as DayLog[], date);
    days.push({ date, items: ((await repo.getDayLog(date)) as DayLog).items, missed: false, next });
  }
  return { days, revised, known, missed, units: db.units as MemUnit[] };
}

const between = (a: string, b: string) => (Date.parse(b) - Date.parse(a)) / 86_400_000;

describe.each(scenarios)("$name", (s) => {
  let r: Awaited<ReturnType<typeof run>>;
  const last = addDays(s.start, s.days - 1);
  /** The most days a page may wait between two revisions: the cycle, plus missed days in between, plus one. */
  const allowed = (a: string, b: string) => s.cycle + [...r.missed].filter((d) => d > a && d < b).length + 1;

  beforeAll(async () => {
    r = await run(s);
  }, 120_000);

  it("shows the evening before what the next day brings", () => {
    const first = (d: Day) => d.items.find((i) => i.id === "sabaq")?.ayahs;
    let checked = 0;
    r.days.forEach((d, k) => {
      const after = r.days[k + 1];
      if (d.missed || !after || after.missed) return;
      if (!first(after)) return void expect(d.next?.date).not.toBe(after.date);
      expect(d.next).toMatchObject({ date: after.date, item: { ayahs: first(after) } });
      checked++;
    });
    expect(checked).toBeGreaterThan(10);
  });

  it("starts from what I know", () => {
    expect(r.known).toContain(1);
    expect(r.known).toContain(2);
    expect(r.known).toContain(604);
    expect(r.known.length).toBeGreaterThan(40);
  });

  it("every day has a list, and no page twice in one day", () => {
    for (const d of r.days) {
      const pages = d.items.filter((i) => i.page !== undefined && i.kind !== "reading").map((i) => i.page);
      expect(new Set(pages).size, d.date).toBe(pages.length);
      expect(d.items.length, d.date).toBeGreaterThan(0);
    }
  });

  it("only revises pages I've memorized", () => {
    const have = new Set(r.units.map((u) => u.page));
    for (const d of r.days) for (const i of d.items) if (i.kind === "sabqi" || i.kind === "manzil") expect(have.has(i.page!), `${d.date} page ${i.page}`).toBe(true);
  });

  it("every page I already knew is revised within the first cycle (plus missed days)", () => {
    const by = addDays(s.start, allowed(s.start, addDays(s.start, s.cycle + 10)));
    const late = r.known.filter((p) => !(r.revised.get(p) ?? []).some((x) => x.date <= by));
    expect(late).toEqual([]);
  });

  it("no page, old or new, goes longer than a cycle without revision, up to the last day", () => {
    for (const u of r.units) {
      if (u.firstMemorized > addDays(last, -7)) continue; // still in sabaq/sabqi at the end
      const dates = (r.revised.get(u.page) ?? []).map((x) => x.date);
      const from = r.known.includes(u.page) ? s.start : u.firstMemorized;
      const all = [from, ...dates, last];
      for (let k = 1; k < all.length; k++) {
        expect(between(all[k - 1], all[k]), `page ${u.page}: ${all[k - 1]} to ${all[k]}`).toBeLessThanOrEqual(allowed(all[k - 1], all[k]));
      }
    }
  });

  it("a page rated strong isn't back much sooner than its turn, and never two days running", () => {
    for (const p of [1, 2, 3, 600, 604]) {
      const dates = (r.revised.get(p) ?? []).map((x) => x.date);
      expect(dates.length, `page ${p}`).toBeLessThanOrEqual(Math.ceil(s.days / s.cycle) + 2);
      for (let k = 1; k < dates.length; k++) expect(between(dates[k - 1], dates[k]), `page ${p}: ${dates.join(", ")}`).toBeGreaterThanOrEqual(s.cycle / 2);
    }
  });

  it("weak comes back the next day, okay in 3 days, on top of the round", () => {
    const weak = r.revised.get(s.weakOnce)!;
    const w = weak.findIndex((x) => x.rating === "weak");
    expect(w).toBeGreaterThanOrEqual(0);
    expect(weak[w + 1].date).toBe(addDays(weak[w].date, 1));
    expect(weak[w + 1].comeback).toBe(true);

    const okay = r.revised.get(s.okayOnce)!;
    const o = okay.findIndex((x) => x.rating === "okay");
    expect(o).toBeGreaterThanOrEqual(0);
    expect(okay[o + 1].date).toBe(addDays(okay[o].date, 3));
    expect(okay[o + 1].comeback).toBe(true);
  });

  it("new memorization goes on from Al-Baqarah 219 with no gaps or repeats, and after the extra day too", () => {
    // A missed day's portion comes again the next day, so only days I did count.
    const sabaq = r.days.filter((d) => !d.missed).flatMap((d) => d.items.filter((i) => i.kind === "sabaq").flatMap((i) => i.ayahs ?? []));
    expect(q.surahOf[sabaq[0]]).toBe(2);
    expect(q.ayahOf[sabaq[0]]).toBe(219);
    for (let k = 1; k < sabaq.length; k++) expect(sabaq[k], `after ${q.surahName(q.surahOf[sabaq[k - 1]])} ${q.ayahOf[sabaq[k - 1]]}`).toBe(sabaq[k - 1] + 1);
    expect(r.days[s.further].items.some((i) => i.id.startsWith("sabaq-extra"))).toBe(true);
  });

  it("a new page gets its week of sabqi, then joins the manzil round", () => {
    const fresh = r.units.filter((u) => !r.known.includes(u.page) && u.firstMemorized <= addDays(last, -(s.cycle + 10)));
    expect(fresh.length).toBeGreaterThan(5);
    for (const u of fresh) {
      const x = r.revised.get(u.page) ?? [];
      const off = [...r.missed].filter((d) => d > u.firstMemorized && d <= addDays(u.firstMemorized, 7)).length;
      expect(x.filter((y) => y.kind === "sabqi").length, `page ${u.page}`).toBeGreaterThanOrEqual(5 - off);
      expect(x.some((y) => y.kind === "manzil"), `page ${u.page} never reached manzil`).toBe(true);
    }
  });

  it("days stay a steady size: never more than twice the usual manzil, even after missed days", () => {
    for (const d of r.days.filter((x) => !x.missed && x.date !== addDays(s.start, s.doWaiting))) {
      const pool = r.units.filter((u) => r.known.includes(u.page) || u.firstMemorized < addDays(d.date, -7)).length;
      const turn = d.items.filter((i) => i.kind === "manzil" && !i.comeback).length;
      expect(turn, d.date).toBeLessThanOrEqual(Math.max(2, Math.ceil((2 * pool) / s.cycle)) + 1);
    }
  });

  it("Al-Kahf is there every Friday", () => {
    for (const d of r.days) if (weekdayOf(d.date) === "fri") expect(d.items.some((i) => i.kind === "reading" && i.surah === 18), d.date).toBe(true);
  });
});

describe("a day built by older rules (before an update, or on a device without it)", () => {
  const date = "2026-12-12";
  const ref = (i: number) => `${q.surahOf[i]}:${q.ayahOf[i]}`;
  /** A day whose new portion is page 16 and two ayahs of page 17, as older rules made it, with a page to revise. */
  async function oldDay(change: Partial<DayLog>, done: string[] = []) {
    db.plans = [];
    db.units = [];
    db.logs = new Map();
    await savePlan({ ...defaultConfig(date), target: { type: "surah", surahs: [2] }, start: { surah: 2, ayah: 1 }, direction: "forward", dailyNewLines: 15 } as PlanConfig, "manual", "", date);
    await markMemorized([{ type: "ayahs", surah: 2, from: 1, to: 101 }], "2026-12-01", 30);
    const built = (await ensureDayLog(date))!;
    const ayahs = Array.from({ length: q.indexOf(2, 107) - q.indexOf(2, 102) + 1 }, (_, k) => q.indexOf(2, 102) + k);
    const items = built.items.map((i) => (i.kind === "sabaq" ? { ...i, ayahs } : i));
    await repo.putDayLog({ ...built, items, ...change });
    for (const id of done) await updateItem(date, id === "revision" ? items.find((i) => i.kind === "manzil")!.id : id, { done: true, rating: "strong" });
    return (await ensureDayLog(date))!;
  }
  const portion = (log: DayLog) => {
    const a = log.items.find((i) => i.kind === "sabaq")!.ayahs!;
    return [ref(a[0]), ref(a.at(-1)!)];
  };

  it("gets its new portion again, and keeps what's ticked", async () => {
    expect(portion(await oldDay({ rules: undefined }))).toEqual(["2:102", "2:105"]);
    const started = await oldDay({ rules: undefined }, ["revision"]);
    expect(portion(started)).toEqual(["2:102", "2:105"]);
    expect(started.items.find((i) => i.kind === "manzil")).toMatchObject({ done: true, rating: "strong" });
  });

  it("keeps a portion that's done, and any day built by today's rules", async () => {
    expect(portion(await oldDay({ rules: undefined }, ["sabaq"]))).toEqual(["2:102", "2:107"]);
    expect(portion(await oldDay({}))).toEqual(["2:102", "2:107"]);
  });
});
