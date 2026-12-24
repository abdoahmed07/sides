"use client";
import { Fragment, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { q } from "@/lib/app";
import { groupsOf, isMark, kashidas, pageLines, stretch, type LinesData, type MushafItem, type MushafLine } from "@/core/quran/mushaf";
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
const GAP = 0.25;
const NUM_SIZE = 0.9;
const NUM_MARGIN = 0.3;
/** On the first two pages the lines are short and centred, with this room between words (em). */
const OPEN_GAP = 0.4;
/** Line height (em): room for the marks above and below. */
const LINE_HEIGHT = 1.85;
/** A page whose width sets its size (a phone) spreads its lines out to fill the height, up to this. */
const MOST_LINE_HEIGHT = 2.3;
const MAX_FONT = 44;
/** A line that would still have more room than this between its words (em) is set in the middle instead. */
const MOST_GAP = 1;

/** A sign sits a space away from its word, a space that doesn't break. */
const NBSP = "\u00A0";

/**
 * A page set at 100px: its widest line, the kashidas each word gets so the other lines are as wide, and
 * the lines too short for that (by their place on the page).
 */
type Layout = { widest: number; kashidas: Map<string, number>; short: Set<number> };

let canvas: CanvasRenderingContext2D | null = null;
const layouts = new Map<string, Layout>();
function layoutOf(page: number, lines: MushafLine[], family: string): Layout | null {
  const key = `${page}|${family}`;
  const known = layouts.get(key);
  if (known) return known;
  canvas ??= document.createElement("canvas").getContext("2d");
  if (!canvas) return null;
  const ctx = canvas;
  const measure = (s: string, size = 100) => {
    ctx.font = `${size}px ${family}`;
    return ctx.measureText(s).width;
  };
  const textOf = (it: MushafItem) => ("text" in it ? it.text : "");
  const rows = lines.map((l) => (l.kind === "text" ? groupsOf(l.items) : []));
  const widths = rows.map((groups) =>
    groups.reduce(
      (sum, g) =>
        sum +
        ("end" in g[0] ? measure(endMark(q.ayahOf[g[0].ayah]), 100 * NUM_SIZE) + NUM_MARGIN * 100 * NUM_SIZE : measure(g.map(textOf).join(NBSP))),
      Math.max(0, groups.length - 1) * (page <= 2 ? OPEN_GAP : GAP) * 100,
    ),
  );
  const widest = Math.max(0, ...widths);
  const out: Layout = { widest, kashidas: new Map(), short: new Set() };
  // The first two pages are set in the middle, as printed; elsewhere each line is stretched to the widest.
  if (page > 2)
    rows.forEach((groups, k) => {
      if (groups.length < 2) return;
      const words = groups.map((g) => g.find((it): it is Extract<MushafItem, { piece: number }> => "text" in it && !isMark(it.text)));
      const { counts, left } = kashidas(
        words.map((w) => w?.text ?? ""),
        widest - widths[k],
        (w) => measure(w),
      );
      if (left / (groups.length - 1) > MOST_GAP * 100) out.short.add(k);
      else words.forEach((w, i) => w && counts[i] && out.kashidas.set(`${w.ayah}:${w.piece}`, counts[i]));
    });
  layouts.set(key, out);
  return out;
}

/** The height pages with `fill` had for their lines, before a `hold`. */
let roomBefore = 0;

/**
 * One page of the mushaf as printed: its 15 lines, each spread edge to edge, with the surah names and
 * basmalas where they are. The font is sized so the longest line fits the width, and the other lines are
 * stretched with kashidas as in print, rather than with wide gaps between the words.
 *
 * With `fill`, the page is on a sheet of its own, sized so the whole page fits its box (it takes the room
 * left in a flex column), with `footer` under the lines. `hold`: something else needs some of that room now (how a
 * recitation went). The text keeps the size it had: its lines move closer together, and if that isn't enough, the
 * page scrolls.
 */
export function MushafPage({
  page,
  data,
  word,
  ayahClass,
  dim,
  onPick,
  fill,
  hold = false,
  footer,
  labels = true,
}: {
  page: number;
  data: MushafData;
  /** Draws a piece of an ayah's text (a word, or a sign such as ۖ) as given: by default the text itself. A sign
   * after a word comes on the no-break space it sits on, and a word may come stretched with kashidas (ـ) to
   * fill its line. */
  word?: (ayah: number, piece: number, text: string) => ReactNode;
  /** Extra classes for an ayah's words and number (e.g. the ayah playing). */
  ayahClass?: (ayah: number) => string;
  /** Ayahs that aren't part of what's being read, shown faintly. */
  dim?: (ayah: number) => boolean;
  onPick?: (ayah: number) => void;
  fill?: boolean;
  hold?: boolean;
  footer?: ReactNode;
  /** The ayahs' numbers and the surahs' names. A test leaves them out: it doesn't say where this is. */
  labels?: boolean;
}) {
  const lines = useMemo(() => pageLines(q, data.text, data.lines, page), [data, page]);
  const box = useRef<HTMLDivElement>(null);
  const area = useRef<HTMLDivElement>(null);
  const [fit, setFit] = useState<{ size: number; lineHeight: number; layout: Layout } | null>(null);

  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const refit = () => {
      const layout = layoutOf(page, lines, getComputedStyle(el).fontFamily);
      if (!layout?.widest) return;
      // On a sheet of its own, the room is the box less the sheet around the lines (its padding, the footer).
      const a = area.current;
      const sheet = a && el.parentElement;
      const width = sheet ? a.clientWidth - (sheet.offsetWidth - el.offsetWidth) : el.clientWidth;
      // The first two pages are set narrower, in the middle, as printed.
      let size = Math.min(MAX_FONT, ((width * (page <= 2 ? 0.86 : 1)) / layout.widest) * 100 * 0.985);
      const height = sheet ? a.clientHeight - (sheet.offsetHeight - el.offsetHeight) : 0;
      if (sheet) {
        if (!hold) roomBefore = height;
        size = Math.min(size, Math.max(height, roomBefore) / (lines.length * LINE_HEIGHT));
      }
      size = Math.max(8, Math.floor(size * 10) / 10);
      // Height to spare (the width set the size): the lines spread out into it, as on a printed page.
      const lineHeight = sheet ? Math.min(MOST_LINE_HEIGHT, Math.max(LINE_HEIGHT, Math.floor((height / (lines.length * size)) * 100) / 100)) : LINE_HEIGHT;
      setFit({ size, lineHeight, layout });
    };
    refit();
    const ro = new ResizeObserver(refit);
    // On a sheet of its own, the box (its size is the room it's given, not the page's).
    ro.observe(area.current ?? el);
    // Measured again once the Quran font is in (until then the sizes are another font's).
    let live = true;
    void document.fonts?.ready.then(() => {
      if (!live) return;
      layouts.clear();
      refit();
    });
    return () => {
      live = false;
      ro.disconnect();
    };
  }, [lines, page, hold]);

  const narrow = page <= 2;
  // Each line is as wide as the widest, and no wider (on a wide screen, where the font is at its largest).
  const lineHeight = fit?.lineHeight ?? LINE_HEIGHT;
  const row = { height: `${lineHeight}em`, maxWidth: fit ? `${fit.layout.widest / 100 / 0.985}em` : undefined, marginInline: "auto" };
  const linesEl = (
    <div
      ref={box}
      className="quran select-text"
      lang="ar"
      dir="rtl"
      style={{ fontSize: fit?.size, lineHeight, visibility: fit || fill ? undefined : "hidden" }}
    >
      {lines.map((l, k) => {
        if (l.kind === "surah")
          return (
            <div key={k} className="flex items-center" style={row} aria-label={labels ? `سورة ${q.surah(l.surah).name}` : undefined}>
              <div className="surah-frame">
                <Star />
                <span className="surah-name">{labels ? `سورة ${q.surah(l.surah).name}` : NBSP}</span>
                <Star />
              </div>
            </div>
          );
        if (l.kind === "basmala")
          return (
            <div key={k} className="text-center" style={row}>
              {data.text[0]}
            </div>
          );
        if (l.kind === "blank") return <div key={k} style={row} />;
        const groups = groupsOf(l.items);
        return (
          <div
            key={k}
            className={`flex items-baseline whitespace-nowrap ${narrow || groups.length === 1 || fit?.layout.short.has(k) ? "justify-center" : "justify-between"}`}
            style={{ ...row, columnGap: `${narrow ? OPEN_GAP : GAP}em` }}
          >
            {groups.map((g) => (
              <span key={"end" in g[0] ? `${g[0].ayah}-end` : `${g[0].ayah}-${g[0].piece}`}>
                {g.map((it, j) => {
                  const faint = dim?.(it.ayah) ? "opacity-35" : "";
                  const extra = ayahClass?.(it.ayah) ?? "";
                  const pick = onPick ? () => onPick(it.ayah) : undefined;
                  if ("end" in it)
                    return (
                      <span key="end" className={`ayah-num rounded-md transition-colors ${faint} ${extra} ${pick ? "cursor-pointer" : ""}`} onClick={pick}>
                        {labels ? endMark(q.ayahOf[it.ayah]) : "\u06DD"}
                      </span>
                    );
                  // A sign after a word sits on its space: one piece, so it hides and shows with it.
                  const after = j > 0 && isMark(it.text);
                  const text = after ? NBSP + it.text : stretch(it.text, fit?.layout.kashidas.get(`${it.ayah}:${it.piece}`) ?? 0);
                  return (
                    <Fragment key={it.piece}>
                      {j > 0 && !after && NBSP}
                      <span
                        id={it.piece === 0 ? `ayah-${it.ayah}` : undefined}
                        className={`rounded-md transition-colors ${faint} ${extra} ${pick ? "cursor-pointer" : ""}`}
                        onClick={pick}
                      >
                        {word ? word(it.ayah, it.piece, text) : text}
                      </span>
                    </Fragment>
                  );
                })}
              </span>
            ))}
          </div>
        );
      })}
    </div>
  );
  if (!fill) return linesEl;
  return (
    <div ref={area} className={`flex min-h-0 min-w-0 flex-1 ${hold ? "scroll-py-12 overflow-y-auto overscroll-contain [scrollbar-width:none]" : ""}`}>
      <div className="mushaf-sheet fill m-auto" style={{ visibility: fit ? undefined : "hidden" }}>
        {linesEl}
        {footer}
      </div>
    </div>
  );
}

/** An eight-pointed star (two squares) at each end of a surah's name. */
function Star() {
  return (
    <svg viewBox="0 0 24 24" className="surah-star" fill="currentColor" aria-hidden>
      <rect x="5" y="5" width="14" height="14" />
      <rect x="5" y="5" width="14" height="14" transform="rotate(45 12 12)" />
    </svg>
  );
}

/** The pages a set of ayahs is on, in the order they come up. */
export function pagesOf(ayahs: number[]): number[] {
  const out: number[] = [];
  for (const a of ayahs) if (out[out.length - 1] !== q.pageOf[a] && !out.includes(q.pageOf[a])) out.push(q.pageOf[a]);
  return out;
}
