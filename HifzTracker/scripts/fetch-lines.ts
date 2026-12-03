/**
 * One-time data pipeline: where each word of the Madinah Mushaf sits (its line on the page), from the
 * same source as the text (Quran.com API v4, default mushaf, 604 pages of 15 lines). Writes
 * data/quran-lines.json; the text itself stays as fetch-quran.ts wrote it.
 *
 * Run:  pnpm fetch:lines
 *
 * Output (one row per ayah, in mushaf order, same as quran-text.json):
 *   [startLine, n1, n2, …]: the ayah starts on line `startLine` of its page, with its first n1 pieces
 *   on that line, the next n2 on the next line, and so on. A piece is a space-separated part of the
 *   ayah's text (a word, or a sign such as the pause mark ۖ, which stays on its word's line). A last
 *   count of 0: the ayah's number is alone at the start of the next line.
 *
 * Lines no ayah is on hold a surah's name and its basmala (just before the surah's first line, the name
 * at the foot of the page before when the surah starts at the top).
 */
import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const API = "https://api.quran.com/api/v4";
const DATA = join(process.cwd(), "data");

type ApiWord = { line_number: number; char_type_name: string; text_uthmani: string };
type ApiVerse = { verse_key: string; words: ApiWord[] };

/**
 * A word's consonants (no marks, long vowels or hamza seats): enough to tell words apart, and the same
 * where the API spells a word a little differently (افتراه for ٱفْتَرَىٰهُ).
 */
const letters = (w: string) =>
  w
    .replace(/[^\u0621-\u063A\u0641-\u064A\u0671]/g, "")
    .replace(/\u0629/g, "\u0647")
    .replace(/[\u0621-\u0627\u0648\u0649\u064A\u0671]/g, "");

/** A pause mark (ۖ ۚ ۗ …) or other sign standing on its own: no letters at all. */
const isMark = (piece: string) => !/[\u0621-\u064A\u0671]/.test(piece);

/** Pages already downloaded, kept between runs while getting this right (LINES_CACHE=<folder>). */
const CACHE = process.env.LINES_CACHE;

async function getJson<T>(url: string, tries = 4): Promise<T> {
  for (let i = 0; ; i++) {
    try {
      const res = await fetch(url, { headers: { accept: "application/json" } });
      if (!res.ok) throw new Error(`${res.status} ${res.statusText}`);
      return (await res.json()) as T;
    } catch (err) {
      if (i >= tries) throw new Error(`Failed ${url}: ${String(err)}`);
      await new Promise((r) => setTimeout(r, 800 * (i + 1)));
    }
  }
}

async function fetchPage(page: number): Promise<ApiVerse[]> {
  const cached = CACHE && join(CACHE, `${page}.json`);
  if (cached && existsSync(cached)) return JSON.parse(readFileSync(cached, "utf8")) as ApiVerse[];
  const url = `${API}/verses/by_page/${page}?words=true&word_fields=line_number,text_uthmani&per_page=50`;
  const data = await getJson<{ verses: ApiVerse[]; pagination: { total_pages: number } }>(url);
  if (data.pagination.total_pages !== 1) throw new Error(`Page ${page} has more than 50 ayahs`);
  if (cached) writeFileSync(cached, JSON.stringify(data.verses));
  return data.verses;
}

async function main() {
  if (CACHE) mkdirSync(CACHE, { recursive: true });
  const q = JSON.parse(readFileSync(join(DATA, "quran.json"), "utf8")) as { ayahs: (string | number)[][] };
  const verses: ApiVerse[] = [];
  for (let p = 1; p <= 604; p += 6) {
    const batch = await Promise.all(Array.from({ length: Math.min(6, 605 - p) }, (_, k) => fetchPage(p + k)));
    for (const b of batch) verses.push(...b);
    process.stdout.write(`\rpages ${Math.min(p + 5, 604)}/604`);
  }
  process.stdout.write("\n");
  if (verses.length !== q.ayahs.length) throw new Error(`${verses.length} ayahs, expected ${q.ayahs.length}`);

  const rows = verses.map((v, i) => {
    const [surah, ayah, , , startLine, , endLine, text] = q.ayahs[i] as [number, number, number, number, number, number, number, string];
    if (v.verse_key !== `${surah}:${ayah}`) throw new Error(`${v.verse_key} where ${surah}:${ayah} was expected`);
    const pieces = text.split(/\s+/);
    const words = v.words.filter((w) => w.char_type_name === "word");
    // Each word of the API's covers one or more pieces of the text: as many as it takes to make its letters
    // (it writes a few marks differently, and a few words with a space inside), then any pause mark after it.
    const lines: number[] = [];
    for (const w of words) {
      // (Its words' page numbers have a slip or two, e.g. 5:77's say page 120 though their lines are 121's: the
      // page comes from the ayah, which fetch-quran.ts checked, and the lines are checked below.)
      const want = letters(w.text_uthmani);
      // A sign in front of it (۞, where a quarter hizb starts) is on its line too.
      while (lines.length < pieces.length && isMark(pieces[lines.length])) lines.push(w.line_number);
      let got = "";
      do {
        const piece = pieces[lines.length];
        if (piece === undefined || isMark(piece) || !want.startsWith(got + letters(piece)))
          throw new Error(`${v.verse_key}: "${w.text_uthmani}" where the text has "${pieces.slice(lines.length - 1, lines.length + 2).join(" ")}"`);
        got += letters(piece);
        lines.push(w.line_number);
      } while (got !== want);
      while (lines.length < pieces.length && isMark(pieces[lines.length])) lines.push(w.line_number);
    }
    if (lines.length !== pieces.length) throw new Error(`${v.verse_key}: ${lines.length} pieces placed, the text has ${pieces.length}`);
    if (lines[0] !== startLine) throw new Error(`${v.verse_key}: starts on line ${lines[0]}, the layout says ${startLine}`);
    const row = [lines[0]];
    for (let k = 0; k < lines.length; k++) {
      const step = lines[k] - (k ? lines[k - 1] : lines[0]);
      if (step < 0 || step > 1) throw new Error(`${v.verse_key}: line ${lines[k - 1]} then ${lines[k]}`);
      if (k === 0 || step === 1) row.push(1);
      else row[row.length - 1]++;
    }
    // The ayah's number can wrap onto the next line on its own: a line with no pieces, for it.
    const end = v.words.find((w) => w.char_type_name === "end");
    if (end && end.line_number === lines[lines.length - 1] + 1) row.push(0);
    if (row[0] + row.length - 2 !== endLine) throw new Error(`${v.verse_key}: ends on line ${row[0] + row.length - 2}, the layout says ${endLine}`);
    return row;
  });
  writeFileSync(join(DATA, "quran-lines.json"), JSON.stringify(rows));
  console.log(`Wrote data/quran-lines.json (${rows.length} ayahs)`);
}

void main().catch((e) => {
  console.error(e);
  process.exit(1);
});
