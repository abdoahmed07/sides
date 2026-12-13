"use client";
import { useEffect, useState } from "react";
import { q } from "@/lib/app";
import { t } from "@/i18n";
import { AYAHS, ayahFor, collectedCount, type CollectedAyah } from "@/lib/encourage";
import { endMark, loadText } from "@/components/Mushaf";
import { Card } from "@/components/ui";

/** An ayah of the collection: its text, and its meaning in the reader's language. */
export function EarnedAyah({ a, size = "1.3rem" }: { a: CollectedAyah; size?: string }) {
  const [text, setText] = useState<string[] | null>(null);
  useEffect(() => {
    loadText().then(setText, () => {});
  }, []);
  if (!text) return null;
  const meaning = t(a.meaning);
  return (
    <figure className="text-center">
      {/* `!`: .quran is aligned to the right (globals.css). */}
      <p className="quran text-center! leading-loose" style={{ fontSize: size }} lang="ar" dir="rtl">
        {text[q.indexOf(a.surah, a.ayah)]} <span className="ayah-num">{endMark(a.ayah)}</span>
      </p>
      <figcaption className="mt-1 text-xs text-muted">
        {meaning && <>{meaning} </>}({q.surahName(a.surah)} {a.ayah})
      </figcaption>
    </figure>
  );
}

/** The ayahs earned so far by finishing days, newest first, and how many are still to come. */
export function Collection({ finished }: { finished: number }) {
  const [all, setAll] = useState(false);
  const n = collectedCount(finished);
  const earned = Array.from({ length: n }, (_, k) => ayahFor(n - k));
  const shown = all ? earned : earned.slice(0, 1);
  return (
    <Card>
      <div className="mb-2 flex items-baseline justify-between gap-2">
        <h2 className="font-semibold">{t("Your collection")}</h2>
        <span className="text-xs text-muted">{t("{n} of {total}", { n, total: AYAHS.length })}</span>
      </div>
      <div className="mb-3 flex gap-1" aria-hidden>
        {AYAHS.map((_, k) => (
          <span key={k} className={`h-1.5 flex-1 rounded-full ${k < n ? "bg-accent" : "bg-surface-2"}`} />
        ))}
      </div>
      {n === 0 ? (
        <p className="text-sm text-muted">{t("Each day you finish everything on your list earns an ayah about the Quran for your collection.")}</p>
      ) : (
        <>
          <ul className="divide-y divide-border">
            {shown.map((a) => (
              <li key={`${a.surah}:${a.ayah}`} className="py-3 first:pt-0 last:pb-0">
                <EarnedAyah a={a} size="1.15rem" />
              </li>
            ))}
          </ul>
          <p className="mt-3 text-xs text-muted">
            {n < AYAHS.length
              ? t("{n} more to collect: finish a day to earn the next.", { n: AYAHS.length - n })
              : t("You've collected them all. Masha'Allah! They now come round again, one each day you finish.")}
          </p>
          {n > 1 && (
            <button className="mt-2 text-xs text-accent underline underline-offset-2" onClick={() => setAll((v) => !v)}>
              {all ? t("Show only the newest") : t("Show all {n}", { n })}
            </button>
          )}
        </>
      )}
    </Card>
  );
}
