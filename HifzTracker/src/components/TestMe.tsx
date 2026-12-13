"use client";
import { useRouter } from "next/navigation";
import { useEffect, useMemo, useState } from "react";
import { isRtl, t } from "@/i18n";
import { useLang } from "@/i18n/react";
import { q } from "@/lib/app";
import { useMeta, useUnits } from "@/data/hooks";
import type { Missed } from "@/recite/missed";
import { pickSpot, spotsIn, type Spot } from "@/recite/spot";
import { loadText } from "./AyahText";
import { ReciteCheck } from "./ReciteCheck";

/** /read/?test=1: the first words of a random spot in what you've memorized, and you carry on (recite/spot.ts). */
export function TestMe() {
  useLang();
  const router = useRouter();
  const units = useUnits();
  /** The words you missed last time (not known until they've loaded, and the first spot waits for them). */
  const missed = useMeta<Missed>("missed");
  const [text, setText] = useState<string[] | null>(null);
  useEffect(() => {
    loadText().then(setText, () => {});
  }, []);
  const [slot, setSlot] = useState<HTMLElement | null>(null);
  const spots = useMemo(() => (units && text ? spotsIn(q, text, units.flatMap((u) => u.ayahs)) : null), [units, text]);
  return (
    <div className="reader-screen fixed inset-0 z-40 flex flex-col bg-bg">
      <header className="shrink-0 border-b border-border bg-surface pt-[var(--safe-t)]">
        <div className="mx-auto flex h-12 max-w-[54rem] items-center gap-1 px-1.5 sm:px-3">
          <button
            onClick={() => (window.history.length > 1 ? router.back() : router.push("/"))}
            aria-label={t("Back")}
            title={t("Back")}
            className="flex h-9 w-9 shrink-0 items-center justify-center rounded-full text-muted hover:bg-surface-2 hover:text-text"
          >
            <svg viewBox="0 0 24 24" className="h-5 w-5" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden>
              <path d={isRtl() ? "M9 6l6 6-6 6" : "M15 6l-6 6 6 6"} />
            </svg>
          </button>
          <div className="min-w-0 flex-1 px-1 leading-tight">
            <h1 className="truncate text-[15px] font-semibold">{t("Test me")}</h1>
            <p className="truncate text-xs text-muted">{t("A random spot in what you know")}</p>
          </div>
        </div>
      </header>
      <div className="mx-auto flex min-h-0 w-full max-w-[54rem] flex-1 flex-col px-1.5 pb-2 pt-2 sm:px-4 sm:pt-3">
        {spots && missed !== undefined && (spots.length ? <Test spots={spots} missed={missed ?? {}} slot={slot} /> : <p className="p-4 text-sm text-muted">{t("Nothing to test yet. Memorize a few ayahs first.")}</p>)}
      </div>
      <div ref={setSlot} className="shrink-0 border-t border-border bg-surface pb-[var(--safe-b)] empty:hidden" />
    </div>
  );
}

/** One spot after another. */
function Test({ spots, missed, slot }: { spots: Spot[]; missed: Missed; slot: HTMLElement | null }) {
  const [asked, setAsked] = useState(() => [pickSpot(q, spots, new Set(), missed)!]);
  const spot = asked[asked.length - 1];
  const given = useMemo(() => new Map([[spot.ayahs[0], spot.given]]), [spot]);
  return (
    <ReciteCheck
      key={asked.length}
      ayahs={spot.ayahs}
      slot={slot}
      test={{
        given,
        onNext: () => setAsked([...asked, pickSpot(q, spots, new Set(asked.map((s) => q.pageOf[s.ayahs[0]])), missed)!]),
      }}
    />
  );
}
