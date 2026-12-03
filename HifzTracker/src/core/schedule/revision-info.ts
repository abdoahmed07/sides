/**
 * Plain-language facts about revision for the Today screen: how long a page
 * stays in sabqi, and how far the manzil round has come. Uses the same rules
 * as buildDay (day.ts), so what it says matches what the schedule does.
 */
import { addDays, diffDays, type IsoDate } from "../dates";
import type { PlanConfig } from "../plan/schema";
import { UNTIL_STRONG, type MemUnit } from "../srs";
import { manzilPool, roundOrder } from "./day";

export type SabqiDay = {
  /** 1 = the day after it was memorized. */
  day: number;
  /** Days a page is revised in sabqi. */
  of: number;
  /** First day it is part of manzil instead (null: kept in sabqi until it's rated strong). */
  manzilFrom: IsoDate | null;
  /** Kept in sabqi past its usual days, until it's rated strong. */
  kept: boolean;
};

/** Where a page is in its sabqi days (it shows on days 1 … window−1 after it was memorized). */
export function sabqiDay(u: MemUnit, windowDays: number, today: IsoDate): SabqiDay {
  const of = Math.max(1, windowDays - 1);
  const usual = addDays(u.lastAdded, windowDays);
  const kept = !!u.holdUntil && u.holdUntil >= today && today >= usual;
  const manzilFrom = u.holdUntil === UNTIL_STRONG ? null : u.holdUntil && u.holdUntil >= usual ? addDays(u.holdUntil, 1) : usual;
  return { day: Math.min(of, Math.max(1, diffDays(u.lastAdded, today))), of, manzilFrom, kept };
}

export type ManzilRound = {
  /** Days in the round (the plan's manzil cycle). */
  cycleDays: number;
  /** Pages that are part of manzil now. */
  total: number;
  /** Of those, revised within the last `cycleDays` days (newest first). */
  revised: { page: number; date: IsoDate }[];
  /** Not revised in that time, in the order they will come up. */
  coming: number[];
};

export function manzilRound(config: PlanConfig, units: MemUnit[], today: IsoDate): ManzilRound {
  const pool = manzilPool(config, units, today);
  const cycleDays = config.manzilCycleDays;
  /** When it last had its turn (before the round, when it was last revised at all). */
  const turn = (u: MemUnit) => u.lastRound ?? u.lastRevised;
  const recent = (u: MemUnit) => !!turn(u) && diffDays(turn(u)!, today) < cycleDays;

  const revised = pool
    .filter(recent)
    .map((u) => ({ page: u.page, date: turn(u)! }))
    .sort((a, b) => b.date.localeCompare(a.date) || a.page - b.page);
  // In the order the round takes them.
  const coming = roundOrder(pool, today)
    .filter((u) => !recent(u))
    .map((u) => u.page);

  return { cycleDays, total: pool.length, revised, coming };
}
