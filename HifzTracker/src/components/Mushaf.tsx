"use client";
import { useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { q } from "@/lib/app";
import { pageLines, type LinesData, type MushafLine } from "@/core/quran/mushaf";
let textCache: Promise<string[]> | null = null;
/** The full Uthmani text is a separate chunk, loaded only when first needed. */
export function loadText(): Promise<string[]> {
  textCache ??= import("../../data/quran-text.json").then((m) => m.default as unknown as string[]);
  return textCache;
}

let linesCache: Promise<LinesData> | null = null;
/** Where each word sits on its page: a separate chunk (about 55 KB), loaded with the text. */
function loadLines(): Promise<LinesData> {
  linesCache ??= import("../../data/quran-lines.json").then((m) => m.default as unknown as LinesData);
  return linesCache;
}

export type MushafData = { text: string[]; lines: LinesData };
let dataCache: Promise<MushafData> | null = null;
export function loadMushaf(): Promise<MushafData> {
  dataCache ??= Promise.all([loadText(), loadLines()]).then(([text, lines]) => ({ text, lines }));
  dataCache.catch(() => (dataCache = null));
  return dataCache;
}

/** The text and its layout, once loaded (`"error"` if they couldn't be). */
export function useMushaf(): MushafData | null | "error" {
  const [data, setData] = useState<MushafData | null | "error">(null);
  useEffect(() => {
    let live = true;
    loadMushaf().then(
      (d) => live && setData(d),
      () => live && setData("error"),
    );
    return () => {
      live = false;
    };
  }, []);
  return data;
}

export const toArabicDigits = (n: number) => String(n).replace(/\d/g, (d) => "٠١٢٣٤٥٦٧٨٩"[Number(d)]);

/** The end-of-ayah sign with its number: the Quran font draws ۝ as a round marker around the digits, as printed. */
export const endMark = (n: number) => `\u06DD${toArabicDigits(n)}`;

/** Room between words (em), and the ayah number's size and margins (as in .ayah-num, in its own size). */
const GAP = 0.2;
const NUM_SIZE = 0.9;
const NUM_MARGIN = 0.3;
/** On the first two pages the lines are short and centred, with this room between words (em). */
const OPEN_GAP = 0.4;
/** Line height (em): room for the marks above and below. */
const LINE_HEIGHT = 2.05;
const MAX_FONT = 44;

let canvas: CanvasRenderingContext2D | null = null;
/** Each line's width at 100px, without the room `justify-between` spreads (cached per page and font). */
const widths = new Map<string, number[]>();
function lineWidths(key: string, page: MushafLine[], family: string): number[] {
  let w = widths.get(key);
  if (w) return w;
  canvas ??= document.createElement("canvas").getContext("2d");
  if (!canvas) return [];
  const ctx = canvas;
  const measure = (s: string, size: number) => {
    ctx.font = `${size}px ${family}`;
    return ctx.measureText(s).width;
  };
  w = page.map((l) =>
    l.kind !== "text"
      ? 0
      : l.items.reduce(
          (sum, it) =>
            sum +
            ("end" in it ? measure(endMark(q.ayahOf[it.ayah]), 100 * NUM_SIZE) + NUM_MARGIN * 100 * NUM_SIZE : measure(it.text, 100)),
          (l.items.length - 1) * (key.startsWith("1|") || key.startsWith("2|") ? OPEN_GAP : GAP) * 100,
        ),
  );
  widths.set(key, w);
  return w;
}

/**
 * One page of the mushaf as printed: its 15 lines, each spread edge to edge, with the surah names and
 * basmalas where they are. The font is sized so the longest line fits the width.
 */
export function MushafPage({
  page,
  data,
  word,
  ayahClass,
  dim,
  onPick,
}: {
  page: number;
  data: MushafData;
  /** Draws a piece of an ayah's text (a word, or a sign such as ۖ): by default the text itself. */
  word?: (ayah: number, piece: number, text: string) => ReactNode;
  /** Extra classes for an ayah's words and number (e.g. the ayah playing). */
  ayahClass?: (ayah: number) => string;
  /** Ayahs that aren't part of what's being read, shown faintly. */
  dim?: (ayah: number) => boolean;
  onPick?: (ayah: number) => void;
}) {
  const lines = useMemo(() => pageLines(q, data.text, data.lines, page), [data, page]);
  const box = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState<number | null>(null);

  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const fit = () => {
      const family = getComputedStyle(el).fontFamily;
      const ws = lineWidths(`${page}|${family}`, lines, family);
      const widest = Math.max(...ws);
      if (!widest) return;
      // The first two pages are set narrower, in the middle, as printed.
      const room = el.clientWidth * (page <= 2 ? 0.86 : 1);
      setSize(Math.min(MAX_FONT, Math.floor((room / widest) * 100 * 0.985 * 10) / 10));
    };
    fit();
    const ro = new ResizeObserver(fit);
    ro.observe(el);
    // Measured again once the Quran font is in (until then the sizes are another font's).
    let live = true;
    void document.fonts?.ready.then(() => {
      if (!live) return;
      widths.clear();
      fit();
    });
    return () => {
      live = false;
      ro.disconnect();
    };
  }, [lines, page]);

  const narrow = page <= 2;
  return (
    <div
      ref={box}
      className="quran select-text"
      lang="ar"
      dir="rtl"
      style={{ fontSize: size ?? undefined, lineHeight: LINE_HEIGHT, visibility: size ? undefined : "hidden" }}
    >
      {lines.map((l, k) => {
        if (l.kind === "surah")
          return (
            <div key={k} className="flex items-center gap-[0.35em]" style={{ height: `${LINE_HEIGHT}em` }} aria-label={`سورة ${q.surah(l.surah).name}`}>
              <span className="h-px flex-1 bg-gradient-to-l from-accent/50 to-transparent" aria-hidden />
              <span className="surah-band">سورة {q.surah(l.surah).name}</span>
              <span className="h-px flex-1 bg-gradient-to-r from-accent/50 to-transparent" aria-hidden />
            </div>
          );
        if (l.kind === "basmala")
          return (
            <div key={k} className="text-center" style={{ height: `${LINE_HEIGHT}em` }}>
              {data.text[0]}
            </div>
          );
        if (l.kind === "blank") return <div key={k} style={{ height: `${LINE_HEIGHT}em` }} />;
        return (
          <div
            key={k}
            className={`flex items-baseline whitespace-nowrap ${narrow || l.items.length === 1 ? "justify-center" : "justify-between"}`}
            style={{ height: `${LINE_HEIGHT}em`, columnGap: `${narrow ? OPEN_GAP : GAP}em` }}
          >
            {l.items.map((it) => {
              const faint = dim?.(it.ayah) ? "opacity-35" : "";
              const extra = ayahClass?.(it.ayah) ?? "";
              const pick = onPick ? () => onPick(it.ayah) : undefined;
              if ("end" in it)
                return (
                  <span
                    key={`${it.ayah}-end`}
                    className={`ayah-num rounded-md transition-colors ${faint} ${extra} ${pick ? "cursor-pointer" : ""}`}
                    onClick={pick}
                  >
                    {endMark(q.ayahOf[it.ayah])}
                  </span>
                );
              return (
                <span
                  key={`${it.ayah}-${it.piece}`}
                  id={it.piece === 0 ? `ayah-${it.ayah}` : undefined}
                  className={`rounded-md transition-colors ${faint} ${extra} ${pick ? "cursor-pointer" : ""}`}
                  onClick={pick}
                >
                  {word ? word(it.ayah, it.piece, it.text) : it.text}
                </span>
              );
            })}
          </div>
        );
      })}
    </div>
  );
}

/** The pages a set of ayahs is on, in the order they come up. */
export function pagesOf(ayahs: number[]): number[] {
  const out: number[] = [];
  for (const a of ayahs) if (out[out.length - 1] !== q.pageOf[a] && !out.includes(q.pageOf[a])) out.push(q.pageOf[a]);
  return out;
}
