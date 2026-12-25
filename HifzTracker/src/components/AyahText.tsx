"use client";
import { useEffect, useMemo } from "react";
import { q } from "@/lib/app";
import { portionOrder } from "@/audio/recitation";
import { t, tp } from "@/i18n";
import { useLang } from "@/i18n/react";
import { useMissed, useUnits } from "@/data/hooks";
import { isMark, piecesOf, wordsOfPieces } from "@/core/quran/mushaf";
import { placeOf } from "@/recite/heard-as";
import { MushafPage, pagesOf, toArabicDigits, useMushaf } from "./Mushaf";
import { Button } from "./ui";

/** A word you got wrong last time (recite/missed.ts), and the bar over it while it's hidden. */
export const MISSED = "rounded-md underline decoration-danger decoration-dotted decoration-2 underline-offset-8 [text-decoration-skip-ink:none]";
export const MISSED_BAR = "bg-danger/45";

/** The text can't be fetched right now. It's asked for again by itself; opening the page anew also gets the newest version of the app. */
export function NoText() {
  return (
    <div className="space-y-3 text-sm">
      <p className="text-danger">{t("Could not load the text.")}</p>
      <Button onClick={() => location.reload()}>{t("Try again")}</Button>
    </div>
  );
}

/**
 * Some ayahs as they are in the mushaf: each of their pages whole, line for line, with what isn't part of
 * them shown faintly. With audio: `active` is highlighted (and scrolled to), `hidden` hides the words
 * (for reciting from memory; the page keeps its shape), and tapping an ayah calls `onPick`. The words you
 * got wrong last time are marked.
 */
export function AyahText({
  indices,
  active = null,
  hidden = false,
  onPick,
  fill = false,
}: {
  indices: number[];
  active?: number | null;
  hidden?: boolean;
  onPick?: (ayah: number) => void;
  /** The ayahs' (first) page alone, sized so it all fits the room it's given (in a flex column). */
  fill?: boolean;
}) {
  const data = useMushaf();
  useLang();
  const sorted = useMemo(() => portionOrder(indices, q.surahOf), [indices]);
  const included = useMemo(() => new Set(indices), [indices]);
  const units = useUnits();
  const missed = useMissed();
  /** Each ayah's pieces you got wrong last time. */
  const wrong = useMemo(() => {
    const out = new Map<number, Set<number>>();
    if (!data || data === "error" || !Object.keys(missed).length) return out;
    for (const a of included) {
      const words = wordsOfPieces(data.text[a]);
      const mine = piecesOf(data.text[a]).flatMap((piece, k) => (!isMark(piece) && missed[placeOf(a, words[k])] ? [k] : []));
      if (mine.length) out.set(a, new Set(mine));
    }
    return out;
  }, [data, missed, included]);
  /** How many of each page's ayahs you've memorized. */
  const known = useMemo(() => new Map((units ?? []).map((u) => [u.page, u.ayahs.length])), [units]);
  useEffect(() => {
    // A page that fits the screen needs no scrolling.
    if (active === null || fill) return;
    document.getElementById(`ayah-${active}`)?.scrollIntoView({ block: "center", behavior: "smooth" });
  }, [active, fill]);
  /** A portion can be far down a page it shares with others: it opens there, not at the top of the page. */
  const from = sorted[0];
  const to = sorted[sorted.length - 1];
  const ready = !!data && data !== "error";
  useEffect(() => {
    if (!ready || fill || active !== null) return;
    let live = true;
    // Once the Quran font is in, and the page has its size.
    void document.fonts.ready.then(() =>
      requestAnimationFrame(() => {
        if (!live) return;
        document.getElementById(`ayah-end-${to}`)?.scrollIntoView({ block: "nearest" });
        document.getElementById(`ayah-${from}`)?.scrollIntoView({ block: "nearest" });
      }),
    );
    return () => {
      live = false;
    };
  }, [ready, fill, active, from, to]);
  if (data === "error") return <NoText />;
  if (!data) return <p className="text-sm text-muted">{t("Loading text…")}</p>;
  const page = (p: number) => ({
    page: p,
    data,
    dim: (a: number) => !included.has(a),
    ayahClass: (a: number) => (a === active ? "bg-accent-soft" : ""),
    onPick: onPick ? (a: number) => included.has(a) && onPick(a) : undefined,
    word: (a: number, k: number, w: string) => {
      if (!included.has(a)) return w;
      const bad = wrong.get(a)?.has(k);
      if (!hidden) return bad ? <span className={MISSED}>{w}</span> : w;
      return isMark(w.trim()) ? <span className="text-transparent">{w}</span> : <Hidden text={w} className={bad ? MISSED_BAR : undefined} />;
    },
  });
  const wrongOn = (p: number) => <WrongLastTime n={[...wrong].reduce((sum, [a, ks]) => sum + (q.pageOf[a] === p ? ks.size : 0), 0)} />;
  /** How much of a page you've memorized, if any. */
  const badge = (p: number) => {
    const [first, last] = q.pageRange(p);
    const have = known.get(p) ?? 0;
    const all = have >= last - first + 1;
    return (
      have > 0 && (
        <span className={`flex items-center gap-1 normal-case tracking-normal ${all ? "text-accent" : ""}`}>
          <span className={`inline-block h-1.5 w-1.5 rounded-full ${all ? "bg-accent" : "border border-current"}`} aria-hidden />
          {all ? t("Memorized") : t("Partly memorized")}
        </span>
      )
    );
  };
  if (fill) {
    const p = pagesOf(sorted)[0];
    return (
      <MushafPage
        {...page(p)}
        fill
        footer={
          <div className="relative flex h-5 items-center justify-center text-[11px] text-muted">
            <span className="absolute start-0">{badge(p)}</span>
            <PageNumber page={p} />
            <span className="absolute end-0">{wrongOn(p)}</span>
          </div>
        }
      />
    );
  }
  return (
    <div className="space-y-4">
      {pagesOf(sorted).map((p) => {
        const [first, last] = q.pageRange(p);
        const surahs = [...new Set(Array.from({ length: last - first + 1 }, (_, k) => q.surahOf[first + k]))];
        return (
          <section key={p} aria-label={t("page {n}", { n: p })} className="mushaf-sheet">
            <p className="mb-2 flex items-baseline justify-between gap-3 border-b border-accent/15 pb-2 text-[11px] font-medium uppercase tracking-wider text-muted">
              <span className="min-w-0 truncate">{surahs.map((s) => q.surahName(s)).join(" · ")}</span>
              <span className="flex shrink-0 items-baseline gap-2 whitespace-nowrap">
                {wrongOn(p)}
                {badge(p)}
                <span>{t("Juz {n}", { n: q.juzOf[first] })}</span>
              </span>
            </p>
            <MushafPage {...page(p)} />
            <p className="mt-2 text-center text-xs text-muted">
              <PageNumber page={p} />
            </p>
          </section>
        );
      })}
    </div>
  );
}

/** What the red marks on a page are, if it has any (`n`). */
export function WrongLastTime({ n }: { n: number }) {
  if (!n) return null;
  return (
    <span className="flex items-center gap-1 normal-case tracking-normal text-danger">
      <span className="inline-block h-1.5 w-1.5 rounded-full bg-danger" aria-hidden />
      {tp({ one: "{n} wrong last time", other: "{n} wrong last time" }, n)}
    </span>
  );
}

/** A page's number under it, in the mushaf's digits. */
export function PageNumber({ page }: { page: number }) {
  return (
    <span className="font-[family-name:var(--font-quran)] text-sm leading-none text-muted" aria-hidden>
      {toArabicDigits(page)}
    </span>
  );
}

/** A word hidden: a slim bar as wide as the word, so the page keeps its shape. */
export function Hidden({ text, className = "bg-border" }: { text: string; className?: string }) {
  return (
    <span className={`inline-block h-[0.55em] overflow-hidden rounded-full align-middle leading-[0.55em] text-transparent ${className}`}>
      {text}
    </span>
  );
}

export function Sheet({ open, onClose, title, children }: { open: boolean; onClose: () => void; title: string; children: React.ReactNode }) {
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    const prev = document.body.style.overflow;
    document.body.style.overflow = "hidden";
    return () => {
      window.removeEventListener("keydown", onKey);
      document.body.style.overflow = prev;
    };
  }, [open, onClose]);
  if (!open) return null;
  return (
    // m-0: in a page with space between its parts (space-y), it would end above the bottom of the screen.
    <div className="fixed inset-0 z-50 m-0 flex items-end justify-center bg-black/40 sm:items-center" onClick={onClose} role="presentation">
      <div
        role="dialog"
        aria-modal="true"
        aria-label={title}
        onClick={(e) => e.stopPropagation()}
        className="flex max-h-[88dvh] w-full max-w-2xl flex-col overflow-hidden rounded-t-3xl bg-surface shadow-xl sm:rounded-3xl"
      >
        {/* Stays put while the text scrolls. */}
        <div className="flex shrink-0 items-center justify-between gap-3 border-b border-border px-5 py-3">
          <h2 className="font-semibold">{title}</h2>
          <button onClick={onClose} className="rounded-lg px-3 py-1.5 text-sm font-medium text-muted hover:bg-surface-2" aria-label={t("Close")}>
            {t("Close")}
          </button>
        </div>
        {/* Extra room at the bottom on phones, so the last lines can scroll above the browser's toolbar. */}
        <div className="overflow-y-auto overscroll-contain px-5 pb-28 pt-4 sm:pb-6">{children}</div>
      </div>
    </div>
  );
}
