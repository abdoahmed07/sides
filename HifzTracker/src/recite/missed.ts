/**
 * The words you missed: said wrong, left out, or only remembered with a hint. They're marked when their page
 * comes up again, until you say them right on another day (right after the mistake, it proves little).
 * Kept with the rest of your data (lib/app.ts), so they're in the backup too. Pure, so it can be tested.
 */
import type { IsoDate } from "@/core/dates";

/** Each missed word's place (`placeOf`) → the day you last missed it. */
export type Missed = Record<string, IsoDate>;

/** How a word went. Unsure: you didn't get to it, or it isn't clear whether you knew it. */
export type Went = "missed" | "right" | "unsure";

/**
 * The missed words after a recitation, from those before it (`before`) and how each of its words went. The
 * result can still change when you tap a word to correct it: it's then worked out from `before` again. Words
 * that weren't part of it stay as they are `now`.
 */
export function afterReciting(now: Missed, before: Missed, went: [place: string, Went][], today: IsoDate): Missed {
  const next = { ...now };
  for (const [place, how] of went) {
    const was = before[place];
    if (how === "missed") next[place] = today;
    else if (was && (how === "unsure" || was === today)) next[place] = was;
    else delete next[place];
  }
  return next;
}
