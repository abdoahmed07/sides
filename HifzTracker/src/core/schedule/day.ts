/**
 * Builds one day's plan from the config and current memorization state:
 *   - Sabaq:  the next new portion (respecting weekday/exception intensity),
 *             lighter after a new portion that was rated weak.
 *   - Sabqi:  pages that received new material in the last N days, and pages
 *             kept there after an okay or weak rating, until rated strong.
 *   - Manzil: a round through all older pages in mushaf order, each once per
 *             cycle: as many pages a day as that takes, at least one. The round
 *             goes on from where it left off (a missed day just waits). Pages
 *             rated okay or weak come back on top (in 3 days, or tomorrow).
 * Revision far behind halves or pauses new work.
 *
 * A day doesn't grow much past its usual size: what's piled up (come-backs, pages kept in sabqi) waits for
 * the next days, in order of priority (see `limitDay`).
 */
import { addDays, diffDays, type IsoDate } from "../dates";
import type { QuranIndex } from "../quran";
import { dayIntensity, type DayIntensity } from "../plan/engine";
import type { PlanConfig, RevisionLevel } from "../plan/schema";
import { buildSequence, takePortion } from "../plan/sequence";
import type { MemUnit } from "../srs";
import { tx } from "@/i18n";

export type DayPlan = {
  date: IsoDate;
  intensity: DayIntensity;
  sabaq: { indices: number[]; lines: number } | null;
  /** Why the sabaq is smaller than usual (or missing), if it is. */
  sabaqNote: string | null;
  sabqi: number[]; // pages
  manzil: number[]; // pages: today's turn of the round, then come-backs
  /** Of manzil, the pages back early after an okay or weak rating (not their turn in the round). */
  comebacks: number[];
  /** Pages due today that wait for another day, so the day stays about its usual size (by priority). */
  waiting: number[];
  overdueLines: number;
  manzilQuotaLines: number;
};

const MANZIL_FACTOR: Record<RevisionLevel, number> = { normal: 1, light: 0.5, none: 0, extra: 2 };

export function memorizedFromUnits(units: MemUnit[], count: number): Uint8Array {
  const m = new Uint8Array(count);
  for (const u of units) for (const i of u.ayahs) m[i] = 1;
  return m;
}

export function unitLines(u: MemUnit, q: QuranIndex): number {
  return q.linesOf(u.ayahs);
}

/** Whether a page is in sabqi on a day: new material in the last N days, or kept there until rated strong. */
export function inSabqi(u: MemUnit, date: IsoDate, windowDays: number): boolean {
  if (u.lastAdded >= date) return false;
  return u.lastAdded > addDays(date, -windowDays) || (!!u.holdUntil && u.holdUntil >= date);
}

/** A page rated weak or okay in revision: it comes back on the day it said, ahead of everything else. */
export function comesBack(u: MemUnit, date: IsoDate): boolean {
  return u.lastRevised !== null && (u.strength === "weak" || u.strength === "okay") && u.nextDue <= date;
}

/** A fixed day to count from, so the pages a day come out evenly (some days one more) over the cycle. */
const EPOCH: IsoDate = "2024-01-01";

/**
 * How many pages of the round today: all of them once per cycle, at least one a day (so with fewer pages
 * than days, one a day and the round comes sooner). With more, some days one more, evenly.
 */
export function roundSize(pages: number, perDay: number, date: IsoDate): number {
  if (pages === 0) return 0;
  if (perDay <= 1) return 1;
  const d = diffDays(EPOCH, date);
  return Math.floor((d + 1) * perDay) - Math.floor(d * perDay);
}

/**
 * Pages a day the round needs so each page still gets its turn within a month of its last one, when pages
 * joining the round (out of sabqi) push the others back. At most twice the usual, so a long break is
 * caught up over days, not in one.
 */
export function roundRate(order: MemUnit[], cycleDays: number, date: IsoDate): number {
  const usual = order.length / cycleDays;
  // A page known from before the app, never revised here yet, counts from the first day of the round.
  const begun = order.map((u) => u.lastRound ?? u.lastRevised).filter((d): d is IsoDate => !!d).sort()[0];
  if (!begun) return usual;
  let need = usual;
  order.forEach((u, k) => {
    const last = u.lastRound ?? u.lastRevised ?? begun;
    // Days left until its month is up, with one day of grace so the even spread alone never trips it.
    const days = Math.max(1, diffDays(date, addDays(last, cycleDays)) + 2);
    need = Math.max(need, (k + 1) / days);
  });
  return Math.min(need, Math.max(2, usual * 2));
}

/**
 * The round's order from today: manzil's pages in mushaf order, starting after the last page revised as
 * its turn before today (and round again from the start).
 */
export function roundOrder(pool: MemUnit[], date: IsoDate): MemUnit[] {
  const sorted = [...pool].sort((a, b) => a.page - b.page);
  // Before any page has had a round turn (data from before the round), go on from the last page revised.
  const anyTurn = sorted.some((u) => u.lastRound);
  const turnOf = (u: MemUnit) => (anyTurn ? u.lastRound : u.lastRevised);
  let latest = "";
  for (const u of sorted) {
    const t = turnOf(u);
    if (t && t < date && t > latest) latest = t;
  }
  // The last page of that day's turn: the end of its run in round order (a turn can wrap, as in 604 then 1).
  let after = 0;
  sorted.forEach((u, k) => {
    const next = sorted[(k + 1) % sorted.length];
    if (turnOf(u) === latest && (turnOf(next) !== latest || after === 0)) after = u.page;
  });
  return [...sorted.filter((u) => u.page > after), ...sorted.filter((u) => u.page <= after)];
}

/** Manzil's pages on a day: older than sabqi. */
export function manzilPool(config: PlanConfig, units: MemUnit[], date: IsoDate): MemUnit[] {
  return units.filter((u) => u.lastAdded < date && !inSabqi(u, date, config.sabqiWindowDays));
}

export type DayOptions = {
  /** The last new portion was rated weak: make today's lighter, so it can be made solid first. */
  lighterSabaq?: boolean;
  /**
   * How many things you usually do in a day (from your recent days): the day can be that big. Without
   * it (or when it's less), the plan's usual day and one more. `Infinity`: everything due, nothing waits.
   */
  usual?: number;
};

/** The order things are kept in when a day is too full (first kept first). */
type Due = { page: number; rank: number };
const RANK = {
  /** Sabqi's pages with material from the last few days: new, so the most fragile. */
  fresh: 0,
  /** Kept in sabqi after a weak rating, then after an okay one. */
  keptWeak: 1,
  keptOkay: 2,
  /** Back early in manzil after a weak rating. */
  backWeak: 3,
  /** Today's turn of the manzil round. */
  turn: 4,
  /** Back early in manzil after an okay rating. */
  backOkay: 5,
} as const;

/**
 * Which of the day's pages fit in `limit` things (the new portion counts as one, and always comes first),
 * by priority: what was memorized lately, then what's weak, then the round, then what was only okay.
 * Fresh sabqi pages and the new portion are never left out. The rest waits: a come-back or a page kept
 * in sabqi stays due, and the round goes on from a page that waited, so nothing is lost, only later.
 */
export function limitDay(due: Due[], sabaq: boolean, limit: number): { kept: Set<number>; waiting: number[] } {
  const order = [...due].sort((a, b) => a.rank - b.rank);
  let room = limit - (sabaq ? 1 : 0);
  const kept = new Set<number>();
  const waiting: number[] = [];
  for (const d of order) {
    if (d.rank === RANK.fresh || room > 0) {
      kept.add(d.page);
      room--;
    } else waiting.push(d.page);
  }
  return { kept, waiting };
}

export function buildDay(config: PlanConfig, q: QuranIndex, units: MemUnit[], date: IsoDate, opts: DayOptions = {}): DayPlan {
  const intensity = dayIntensity(config, date);
  const memorized = memorizedFromUnits(units, q.count);

  const sabqiUnits = units.filter((u) => inSabqi(u, date, config.sabqiWindowDays));
  const sabqiPages = new Set(sabqiUnits.map((u) => u.page));
  const older = manzilPool(config, units, date);

  // Manzil: today's turn of the round, then pages back early after an okay or weak rating.
  const factor = MANZIL_FACTOR[intensity.revision];
  const order = roundOrder(older, date);
  const size = roundSize(order.length, roundRate(order, config.manzilCycleDays, date), date);
  const turn = order.slice(0, factor === 0 ? 0 : Math.max(1, Math.round(size * factor)));
  const inTurn = new Set(turn.map((u) => u.page));
  const comebacks = older
    .filter((u) => comesBack(u, date) && !inTurn.has(u.page))
    .map((u) => u.page)
    .sort((a, b) => a - b);
  const manzil = [...turn.map((u) => u.page), ...comebacks];
  const manzilQuotaLines = turn.reduce((s, u) => s + unitLines(u, q), 0);
  // Behind: pages whose last turn was well over a cycle ago (and aren't today's). A page that hasn't had a
  // turn yet isn't behind: the round gets to it.
  const longAgo = addDays(date, -(config.manzilCycleDays + 7));
  const overdueLines = older
    .filter((u) => !inTurn.has(u.page) && !!u.lastRound && u.lastRound < longAgo)
    .reduce((s, u) => s + unitLines(u, q), 0);

  // New material, reduced when revision is behind.
  let quota = Math.round(config.dailyNewLines * intensity.newMultiplier);
  let sabaqNote: string | null = null;
  if (intensity.exception && intensity.newMultiplier < 1) {
    sabaqNote = intensity.newMultiplier === 0 ? tx("No new material today (plan exception).") : tx("Lighter new portion today (plan exception).");
  }
  const backlogUnit = Math.max(15, manzilQuotaLines);
  if (quota > 0 && config.pauseNewUntilCaughtUp && overdueLines > 0) {
    quota = 0;
    sabaqNote = tx("New memorization is paused until overdue revision is caught up.");
  } else if (quota > 0 && overdueLines > 4 * backlogUnit) {
    quota = 0;
    sabaqNote = tx("Revision is far behind, so today is revision only.");
  } else if (quota > 0 && overdueLines > 2 * backlogUnit) {
    quota = Math.max(1, Math.floor(quota / 2));
    sabaqNote = tx("Revision is behind, so today's new portion is halved.");
  }
  // After a weak new portion, a lighter one (unless today's is already smaller for another reason).
  if (opts.lighterSabaq && quota > 1 && !sabaqNote) {
    quota = Math.max(1, Math.floor(quota / 2));
    sabaqNote = tx("Your last new portion felt weak, so today's is lighter. Make it solid in sabqi first.");
  }

  let sabaq: DayPlan["sabaq"] = null;
  if (quota > 0) {
    const p = takePortion(buildSequence(config, q), memorized, quota, q);
    if (p.indices.length) sabaq = { indices: p.indices, lines: p.lines };
  }

  const sabqi = [...sabqiPages].sort((a, b) => a - b);
  if (intensity.revision === "none") {
    return { date, intensity, sabaq, sabaqNote, sabqi: [], manzil: [], comebacks: [], waiting: [], overdueLines, manzilQuotaLines: 0 };
  }

  // Not much more than a usual day: the rest waits (not on a catch-up day, which is for doing more).
  const fresh = (u: MemUnit) => u.lastAdded > addDays(date, -config.sabqiWindowDays);
  const due: Due[] = [
    ...sabqiUnits.map((u) => ({ page: u.page, rank: fresh(u) ? RANK.fresh : u.strength === "weak" ? RANK.keptWeak : RANK.keptOkay })),
    ...turn.map((u) => ({ page: u.page, rank: RANK.turn })),
    ...older
      .filter((u) => comebacks.includes(u.page))
      .map((u) => ({ page: u.page, rank: u.strength === "weak" ? RANK.backWeak : RANK.backOkay })),
  ];
  const usualDay = (sabaq ? 1 : 0) + sabqiUnits.filter(fresh).length + turn.length;
  const limit = intensity.revision === "extra" ? Infinity : Math.max(usualDay + 1, opts.usual ?? 0);
  const { kept, waiting } = limitDay(due, !!sabaq, limit);
  const keep = (p: number) => kept.has(p);
  const keptTurn = turn.filter((u) => keep(u.page));
  return {
    date,
    intensity,
    sabaq,
    sabaqNote,
    sabqi: sabqi.filter(keep),
    manzil: manzil.filter(keep),
    comebacks: comebacks.filter(keep),
    waiting: waiting.sort((a, b) => a - b),
    overdueLines,
    manzilQuotaLines: keptTurn.reduce((s, u) => s + unitLines(u, q), 0),
  };
}

/** Recent additions (for the forecast's sabqi estimate). */
export function recentAdds(units: MemUnit[], q: QuranIndex, today: IsoDate, windowDays: number) {
  const byDate = new Map<IsoDate, number>();
  for (const u of units) {
    if (diffDays(u.lastAdded, today) < windowDays && u.origin === "plan") {
      byDate.set(u.lastAdded, (byDate.get(u.lastAdded) ?? 0) + unitLines(u, q));
    }
  }
  return [...byDate.entries()].sort(([a], [b]) => a.localeCompare(b)).map(([date, lines]) => ({ date, lines }));
}
