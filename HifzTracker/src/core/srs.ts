/**
 * Revision of memorized pages.
 *
 * Each memorized page is one revision unit. Manzil goes round all older pages in mushaf order, each
 * once per cycle (its turn: `lastRound`, see day.ts). After every revision you rate the page:
 *   - Strong: nothing more; it comes again on its next turn, a cycle later.
 *   - Okay:   it also comes back in OKAY_DAYS days, on top of the round.
 *   - Weak:   it also comes back tomorrow.
 * In sabqi, a page rated okay or weak stays there until you rate it strong (holdUntil).
 */
import { addDays, type IsoDate } from "./dates";

export type Strength = "strong" | "okay" | "weak";

export type MemUnit = {
  /** Mushaf page number; one unit per page. */
  page: number;
  /** Memorized ayah global indices on this page, ascending. */
  ayahs: number[];
  firstMemorized: IsoDate;
  /** Last date new ayahs were added on this page (drives the sabqi window). */
  lastAdded: IsoDate;
  lastRevised: IsoDate | null;
  strength: Strength | null;
  intervalDays: number;
  ease: number;
  nextDue: IsoDate;
  origin: "plan" | "prior";
  /** Kept in sabqi until this day (rated okay or weak there), even after its sabqi days are over. */
  holdUntil?: IsoDate | null;
  /** The last day it was revised as its turn in the manzil round (not as a come-back). */
  lastRound?: IsoDate | null;
};

export const EASE_START = 2.3;
/** A page rated okay comes back after this many days. */
export const OKAY_DAYS = 3;
/** Kept in sabqi until rated strong: no end date. */
export const UNTIL_STRONG: IsoDate = "9999-12-31";
export const EASE_MIN = 1.3;
export const EASE_MAX = 3.0;

export function newUnit(page: number, ayahs: number[], date: IsoDate, origin: MemUnit["origin"]): MemUnit {
  return {
    page,
    ayahs: [...ayahs].sort((a, b) => a - b),
    firstMemorized: date,
    lastAdded: date,
    lastRevised: null,
    strength: null,
    intervalDays: 1,
    ease: EASE_START,
    nextDue: addDays(date, 1),
    origin,
  };
}

/**
 * Material that was memorized before using the app: spread the first due
 * dates across one manzil cycle so it does not all fall due on the same day.
 */
export function priorUnit(page: number, ayahs: number[], date: IsoDate, slot: number, cycleDays: number): MemUnit {
  const u = newUnit(page, ayahs, date, "prior");
  const offset = (slot % cycleDays) + 1;
  return { ...u, lastAdded: addDays(date, -365), intervalDays: offset, nextDue: addDays(date, offset) };
}

/**
 * A revision's rating: when the page is next seen. `turn`: revised as its turn in the manzil round (not
 * as a come-back), so the round moves on past it.
 */
export function applyRating(unit: MemUnit, rating: Strength, date: IsoDate, cycleDays: number, turn = false): MemUnit {
  const intervalDays = rating === "weak" ? 1 : rating === "okay" ? OKAY_DAYS : cycleDays;
  const ease = rating === "weak" ? Math.max(EASE_MIN, unit.ease - 0.2) : rating === "okay" ? Math.max(EASE_MIN, unit.ease - 0.05) : Math.min(EASE_MAX, unit.ease + 0.1);
  return {
    ...unit,
    intervalDays,
    ease: round2(ease),
    strength: rating,
    lastRevised: date,
    nextDue: addDays(date, intervalDays),
    ...(turn && { lastRound: date }),
  };
}

/** A sabqi rating: okay or weak keeps the page in sabqi until it's rated strong; strong lets it move on. */
export function rateInSabqi(unit: MemUnit, rating: Strength): MemUnit {
  return { ...unit, holdUntil: rating === "strong" ? null : UNTIL_STRONG };
}

/** Adds newly memorized ayahs to a page's unit (or creates it). */
export function addAyahs(unit: MemUnit | undefined, page: number, ayahs: number[], date: IsoDate): MemUnit {
  if (!unit) return newUnit(page, ayahs, date, "plan");
  const set = new Set([...unit.ayahs, ...ayahs]);
  return {
    ...unit,
    ayahs: [...set].sort((a, b) => a - b),
    lastAdded: date,
    // Fresh material on the page: see it again tomorrow.
    intervalDays: 1,
    nextDue: addDays(date, 1),
  };
}

export type UnitStatus = "weak" | "due" | "strong" | "memorized";

export function unitStatus(u: MemUnit, today: IsoDate): UnitStatus {
  if (u.strength === "weak") return "weak";
  if (u.nextDue <= today) return "due";
  if (u.strength === "strong") return "strong";
  return "memorized";
}

function round2(n: number) {
  return Math.round(n * 100) / 100;
}
