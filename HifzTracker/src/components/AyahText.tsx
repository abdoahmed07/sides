"use client";
import { useEffect, useMemo } from "react";
import { q } from "@/lib/app";
import { portionOrder } from "@/audio/recitation";
import { t } from "@/i18n";
import { useLang } from "@/i18n/react";
import { useUnits } from "@/data/hooks";
import { MushafPage, pagesOf, toArabicDigits, useMushaf } from "./Mushaf";

export { loadText } from "./Mushaf";

/**
 * Some ayahs as they are in the mushaf: each of their pages whole, line for line, with what isn't part of
 * them shown faintly. With audio: `active` is highlighted (and scrolled to), `hidden` hides the words
 * (for reciting from memory; the page keeps its shape), and tapping an ayah calls `onPick`.
 */
export function AyahText({
  indices,
  active = null,
  hidden = false,
  onPick,
}: {
  indices: number[];
  active?: number | null;
  hidden?: boolean;
  onPick?: (ayah: number) => void;
}) {
  const data = useMushaf();
  useLang();
  const sorted = useMemo(() => portionOrder(indices, q.surahOf), [indices]);
  const included = useMemo(() => new Set(indices), [indices]);
  const units = useUnits();
  /** How many of each page's ayahs you've memorized. */
  const known = useMemo(() => new Map((units ?? []).map((u) => [u.page, u.ayahs.length])), [units]);
  useEffect(() => {
    if (active === null) return;
    document.getElementById(`ayah-${active}`)?.scrollIntoView({ block: "center", behavior: "smooth" });
  }, [active]);
  if (data === "error") return <p className="text-sm text-danger">{t("Could not load the text.")}</p>;
  if (!data) return <p className="text-sm text-muted">{t("Loading text…")}</p>;
  return (
    <div className="space-y-4">
      {pagesOf(sorted).map((p) => {
        const [first, last] = q.pageRange(p);
        const surahs = [...new Set(Array.from({ length: last - first + 1 }, (_, k) => q.surahOf[first + k]))];
        const have = known.get(p) ?? 0;
        const all = have >= last - first + 1;
        return (
          <section key={p} data-page={p} aria-label={t("page {n}", { n: p })} className="mushaf-sheet">
            <p className="mb-2 flex items-baseline justify-between border-b border-accent/15 pb-2 text-[11px] font-medium uppercase tracking-wider text-muted">
              <span>{surahs.map((s) => q.surahName(s)).join(" · ")}</span>
              <span className="flex items-baseline gap-2">
                {have > 0 && (
                  <span className={`flex items-center gap-1 normal-case tracking-normal ${all ? "text-accent" : ""}`}>
                    <span className={`inline-block h-1.5 w-1.5 rounded-full ${all ? "bg-accent" : "border border-current"}`} aria-hidden />
                    {all ? t("Memorized") : t("Partly memorized")}
                  </span>
                )}
                <span>{t("Juz {n}", { n: q.juzOf[first] })}</span>
              </span>
            </p>
            <MushafPage
              page={p}
              data={data}
              dim={(a) => !included.has(a)}
              ayahClass={(a) => (a === active ? "bg-accent-soft" : "")}
              onPick={onPick ? (a) => included.has(a) && onPick(a) : undefined}
              word={hidden ? (a, _k, w) => (included.has(a) ? <Hidden text={w} /> : w) : undefined}
            />
            <p className="mt-2 text-center text-xs text-muted" aria-hidden>
              <span className="font-[family-name:var(--font-quran)] text-sm">{toArabicDigits(p)}</span>
            </p>
          </section>
        );
      })}
    </div>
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
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/40 sm:items-center" onClick={onClose} role="presentation">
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
