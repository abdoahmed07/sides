"use client";
import type { Gains } from "@/core/stats";
import { t, tp } from "@/i18n";
import { useLang } from "@/i18n/react";
import { q } from "@/lib/app";
import { AYAHS, ayahFor, nextStreakMark, STREAK_MARKS } from "@/lib/encourage";
import { EarnedAyah } from "./Collection";
import { EYEBROW, GreenCard, Icon } from "./ui";

type Done = {
  gains: Gains;
  streak: number;
  /** Which finished day this is: it earns that ayah of the collection. */
  earned: number;
  /** Everything memorized so far, today's part too. */
  total: { ayahs: number; fullPages: number };
};

const TICK = "M5 12l5 5L20 7";
/** The earned ayah on green: its number and meaning in white. (`!`: .ayah-num has its own colour, see globals.css.) */
const ON_GREEN = "[&_.ayah-num]:text-white/80! [&_figcaption]:text-white/80";

/** What the day added, in words: its numbers, what you finished or reached with it, and how far the next streak mark is. */
function inWords({ gains: g, streak, total }: Done) {
  /** A round number passed today: every 100 ayahs, every 10 whole pages. */
  const passed = (now: number, added: number, step: number) => (Math.floor(now / step) > Math.floor((now - added) / step) ? Math.floor(now / step) * step : 0);
  const ayahMark = passed(total.ayahs, g.ayahs, 100);
  const pageMark = passed(total.fullPages, g.pages, 10);
  // A milestone streak gets its own line; otherwise it's with the day's numbers.
  const milestone = STREAK_MARKS.includes(streak);
  const next = nextStreakMark(streak);
  return {
    numbers: [
      g.ayahs > 0 && tp({ one: "+{n} ayah", other: "+{n} ayahs" }, g.ayahs),
      g.pages > 0 && tp({ one: "+{n} whole page", other: "+{n} whole pages" }, g.pages),
      g.revised > 0 && tp({ one: "{n} page revised", other: "{n} pages revised" }, g.revised),
      !milestone && streak > 1 && tp({ one: "{n} day in a row", other: "{n} days in a row" }, streak),
    ]
      .filter((x): x is string => !!x)
      // A line breaks between them, never inside one.
      .map((x) => x.replaceAll(" ", "\u00a0"))
      .join(" · "),
    marks: [
      ...g.surahs.map((n) => t("You finished Surah {name}!", { name: q.surahName(n) })),
      ...g.juz.map((n) => t("You finished Juz {n}!", { n })),
      pageMark > 0 && tp({ one: "You've reached {n} whole page!", other: "You've reached {n} whole pages!" }, pageMark),
      ayahMark > 0 && tp({ one: "You've reached {n} ayah!", other: "You've reached {n} ayahs!" }, ayahMark),
      milestone && tp({ one: "{n} day in a row!", other: "{n} days in a row!" }, streak),
    ].filter((m): m is string => !!m),
    next:
      next && !milestone && streak > 0
        ? tp({ one: "{n} more day to a {mark}-day streak.", other: "{n} more days to a {mark}-day streak." }, next - streak, { mark: next })
        : null,
  };
}

const ayahTitle = (earned: number) =>
  earned <= AYAHS.length ? t("New in your collection: ayah {n} of {total}", { n: earned, total: AYAHS.length }) : t("Today's ayah");

/** The card at the top once everything today is done: what the day added, and the ayah it earned. */
export function DoneCard({ onShow, ...done }: Done & { onShow: () => void }) {
  useLang();
  const { numbers, marks, next } = inWords(done);
  return (
    <GreenCard>
      <div className="flex items-start gap-3">
        <span className="flex h-11 w-11 shrink-0 items-center justify-center rounded-full bg-white text-[#2f6b4f]">
          <Icon d={TICK} w={2.8} />
        </span>
        <div className="min-w-0">
          <h2 className="text-xl font-semibold">{t("Today is done. Masha'Allah!")}</h2>
          {numbers && <p className="text-sm text-white/85">{numbers}</p>}
          {marks.map((m) => (
            <p key={m} className="mt-1 text-sm font-semibold">
              {m}
            </p>
          ))}
          {next && <p className="mt-1 text-xs text-white/80">{next}</p>}
        </div>
      </div>
      <button onClick={onShow} className="mt-4 w-full rounded-2xl bg-white/12 p-3 text-start ring-1 ring-white/20">
        <p className={`${EYEBROW} mb-1 text-center text-[11px] text-white/80`}>{ayahTitle(done.earned)}</p>
        <div className={ON_GREEN}>
          <EarnedAyah a={ayahFor(done.earned)} />
        </div>
      </button>
    </GreenCard>
  );
}

/** The last part is done: the whole screen celebrates. */
export function Party({ onClose, ...done }: Done & { onClose: () => void }) {
  useLang();
  const { numbers, marks } = inWords(done);
  return (
    <div
      className="party fixed inset-0 z-[60] m-0 overflow-y-auto bg-gradient-to-b from-[#2f6b4f] to-[#1f4a36] text-center text-white"
      role="dialog"
      aria-modal="true"
      aria-label={t("Today is done. Masha'Allah!")}
    >
      <div className="pointer-events-none fixed inset-0 overflow-hidden" aria-hidden>
        {Array.from({ length: 28 }, (_, k) => (
          <i
            key={k}
            className="party-bit"
            style={{ "--x": `${(k * 37) % 100}%`, "--d": `${(k % 7) * 0.12}s`, "--c": ["#d6a84d", "#efe6cf", "#9fe0bc", "#ffffff"][k % 4] } as React.CSSProperties}
          />
        ))}
      </div>
      <div className="relative flex min-h-full flex-col items-center justify-center px-6 pb-[calc(2rem+var(--safe-b))] pt-[calc(2rem+var(--safe-t))]">
        <span className="party-pop flex h-20 w-20 shrink-0 items-center justify-center rounded-full bg-white text-[#2f6b4f] shadow-xl">
          <Icon d={TICK} w={3} size="h-10 w-10" />
        </span>
        <h2 className="mt-6 text-3xl font-semibold">{t("Masha'Allah!")}</h2>
        <p className="mt-1 text-white/85">{t("Today's hifz is done.")}</p>
        {numbers && <p className="mt-3 text-balance rounded-3xl bg-white/12 px-4 py-1.5 text-sm">{numbers}</p>}
        {marks.map((m) => (
          <p key={m} className="mt-2 font-semibold">
            {m}
          </p>
        ))}
        <div className={`mt-8 w-full max-w-md rounded-3xl bg-white/10 p-5 ring-1 ring-white/15 ${ON_GREEN}`}>
          <p className={`${EYEBROW} mb-2 text-[11px] text-white/80`}>{ayahTitle(done.earned)}</p>
          <EarnedAyah a={ayahFor(done.earned)} size="1.6rem" />
        </div>
        <button onClick={onClose} autoFocus className="mt-8 h-12 w-full max-w-md shrink-0 rounded-2xl bg-white text-[15px] font-semibold text-[#1f4a36]">
          {t("Alhamdulillah")}
        </button>
      </div>
    </div>
  );
}
