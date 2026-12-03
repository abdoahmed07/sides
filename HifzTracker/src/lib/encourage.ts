/**
 * The reward for finishing a day: each day you finish everything on your list earns the next ayah
 * of a collection, ayahs about the Quran, remembering it, and keeping at it. The Arabic comes from
 * the mushaf text the app already has; the meaning is a short rendering in the reader's language
 * (none in Arabic, where the ayah speaks for itself). Plus the streak's next milestone.
 */
import type { IsoDate } from "@/core/dates";
import { tx } from "@/i18n";

export type CollectedAyah = { surah: number; ayah: number; meaning: string };

/** In the order they're earned. */
export const AYAHS: CollectedAyah[] = [
  { surah: 54, ayah: 17, meaning: tx("We have made the Quran easy to remember. So is there anyone who will take heed?") },
  { surah: 87, ayah: 6, meaning: tx("We will make you recite, so you will not forget.") },
  { surah: 29, ayah: 49, meaning: tx("Rather, it is clear verses in the hearts of those given knowledge. None reject Our verses except the wrongdoers.") },
  { surah: 15, ayah: 9, meaning: tx("It is We who sent down the Reminder, and it is We who will preserve it.") },
  { surah: 94, ayah: 5, meaning: tx("Surely, with hardship comes ease.") },
  { surah: 20, ayah: 114, meaning: tx("Exalted is Allah, the True King. Do not hasten with the Quran before its revelation to you is complete, and say: My Lord, increase me in knowledge.") },
  { surah: 75, ayah: 17, meaning: tx("Upon Us is its gathering and its recitation.") },
  {
    surah: 13,
    ayah: 28,
    meaning: tx("Those who believe and whose hearts find peace in the remembrance of Allah. Truly, in the remembrance of Allah hearts find peace."),
  },
  { surah: 29, ayah: 69, meaning: tx("As for those who strive for Us, We will surely guide them to Our ways. Allah is with those who do good.") },
  { surah: 17, ayah: 9, meaning: tx("This Quran guides to what is most upright, and gives good news to the believers who do good that they will have a great reward.") },
  { surah: 2, ayah: 152, meaning: tx("So remember Me, and I will remember you. Be grateful to Me, and do not be ungrateful.") },
  { surah: 25, ayah: 32, meaning: tx("The disbelievers say: Why was the Quran not sent down to him all at once? It is so, to make your heart firm with it, and We have set it out in stages.") },
  { surah: 35, ayah: 29, meaning: tx("Those who recite the Book of Allah, keep up the prayer and give of what We have provided them, secretly and openly, hope for a trade that will never fail.") },
  { surah: 2, ayah: 153, meaning: tx("O you who believe, seek help through patience and prayer. Allah is with the patient.") },
  {
    surah: 38,
    ayah: 29,
    meaning: tx("A blessed Book We have sent down to you, so that they reflect on its verses and people of understanding take heed."),
  },
  { surah: 10, ayah: 57, meaning: tx("O people, there has come to you an admonition from your Lord, a healing for what is in the hearts, and guidance and mercy for the believers.") },
  { surah: 10, ayah: 58, meaning: tx("Say: In the grace of Allah and His mercy, in that let them rejoice. It is better than all they gather.") },
  { surah: 17, ayah: 82, meaning: tx("We send down in the Quran what is healing and mercy for the believers.") },
  { surah: 11, ayah: 115, meaning: tx("And be patient, for Allah does not let the reward of those who do good be lost.") },
  { surah: 8, ayah: 2, meaning: tx("The believers are those whose hearts tremble when Allah is mentioned, whose faith grows when His verses are recited to them, and who rely on their Lord.") },
  { surah: 7, ayah: 204, meaning: tx("When the Quran is recited, listen to it and be silent, so that you may receive mercy.") },
  { surah: 59, ayah: 21, meaning: tx("Had We sent down this Quran on a mountain, you would have seen it humbled, split apart in awe of Allah. Such examples We give people so they may reflect.") },
  { surah: 47, ayah: 24, meaning: tx("Do they not reflect on the Quran, or are there locks on their hearts?") },
  { surah: 96, ayah: 1, meaning: tx("Read in the name of your Lord who created.") },
  { surah: 56, ayah: 77, meaning: tx("It is truly a noble Quran.") },
  { surah: 16, ayah: 98, meaning: tx("When you recite the Quran, seek refuge in Allah from Satan, the outcast.") },
  { surah: 33, ayah: 41, meaning: tx("O you who believe, remember Allah often.") },
  { surah: 99, ayah: 7, meaning: tx("Whoever does an atom's weight of good will see it.") },
  { surah: 3, ayah: 8, meaning: tx("Our Lord, do not let our hearts swerve after You have guided us, and grant us mercy from You. You are the Giver.") },
  { surah: 2, ayah: 2, meaning: tx("This is the Book in which there is no doubt, a guidance for those mindful of Allah.") },
];

type LogLike = { date: IsoDate; items: { done: boolean }[] };

/** The days everything on the list was done, in order. */
export function finishedDates(logs: LogLike[]): IsoDate[] {
  return logs
    .filter((l) => l.items.length > 0 && l.items.every((i) => i.done))
    .map((l) => l.date)
    .sort();
}

/** The ayah earned on the n-th finished day (from 1); after the last they come round again. */
export const ayahFor = (n: number): CollectedAyah => AYAHS[(Math.max(1, n) - 1) % AYAHS.length];

/** How many of the collection's ayahs have been earned. */
export const collectedCount = (finished: number): number => Math.min(finished, AYAHS.length);

/** Streaks worth celebrating, in days. */
export const STREAK_MARKS = [3, 7, 14, 30, 50, 100, 200, 365, 500, 1000];

/** The next streak worth celebrating after this one (none past the last). */
export const nextStreakMark = (streak: number): number | null => STREAK_MARKS.find((m) => m > streak) ?? null;
