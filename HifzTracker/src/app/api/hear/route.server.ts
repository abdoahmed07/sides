/**
 * /api/hear: the dashboard edition's Quran models, on the Mac (set up by JobSearch/scripts/install-hifz.sh).
 * Anywhere else (Vercel, `pnpm dev` without them) the route answers 404.
 *   GET: is the letter model running?
 *   POST (16 kHz mono float32): what the letter model heard (HIFZ_HEAR_URL: scripts/hear-server.mjs),
 *     { text, tokens, lp } (see recognizer.ts). For a whole phrase, ?final= the microphone it came from.
 *   POST ?whisper=1: Whisper's text for a whole phrase (HIFZ_WHISPER_URL: whisper.cpp on the graphics chip),
 *     { text }. A second opinion: it can only turn words the letter model flagged right.
 *   PUT: a finished recitation (its recording, see record.ts), kept next to its phrases.
 */
import { mkdir, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { NextResponse, type NextRequest } from "next/server";

const MODEL = process.env.HIFZ_HEAR_URL;
const WHISPER = process.env.HIFZ_WHISPER_URL;
/**
 * Where each whole phrase you recite is kept (its audio and what was heard), and what each recitation came to, to
 * make the checking better on your own voice. Set by install-hifz.sh; it stays on the Mac.
 */
const KEEP = process.env.HIFZ_HEARD_DIR;
const RATE = 16000;
/** What Whisper makes up from silence: subtitle credits from the videos it learned on. */
const MADE_UP = /ترجمة|نانسي|قنقر|اشترك|شكرا للمشاهدة|المترجم|للمزيد من/;

/** Float samples → a 16-bit WAV file, the format whisper.cpp reads. */
function wav(samples: Float32Array): ArrayBuffer {
  const buf = new ArrayBuffer(44 + samples.length * 2);
  const v = new DataView(buf);
  const str = (o: number, s: string) => [...s].forEach((c, i) => v.setUint8(o + i, c.charCodeAt(0)));
  str(0, "RIFF");
  v.setUint32(4, 36 + samples.length * 2, true);
  str(8, "WAVEfmt ");
  v.setUint32(16, 16, true);
  v.setUint16(20, 1, true);
  v.setUint16(22, 1, true);
  v.setUint32(24, RATE, true);
  v.setUint32(28, RATE * 2, true);
  v.setUint16(32, 2, true);
  v.setUint16(34, 16, true);
  str(36, "data");
  v.setUint32(40, samples.length * 2, true);
  samples.forEach((s, i) => v.setInt16(44 + i * 2, Math.max(-1, Math.min(1, s)) * 0x7fff, true));
  return buf;
}

export async function GET() {
  if (!MODEL) return new NextResponse("No Quran model on this server.", { status: 404 });
  try {
    await fetch(MODEL, { signal: AbortSignal.timeout(3000) });
    return new NextResponse(null, { status: 204 });
  } catch {
    return new NextResponse("The Quran model isn't running on this Mac.", { status: 503 });
  }
}

export async function POST(req: NextRequest) {
  if (!MODEL) return new NextResponse(null, { status: 404 });
  const bytes = await req.arrayBuffer();
  // A phrase is at most 12 s (mic.ts); anything much bigger isn't from the recite screen.
  if (bytes.byteLength % 4 || bytes.byteLength > 60 * RATE * 4) return new NextResponse(null, { status: 413 });
  if (req.nextUrl.searchParams.get("whisper")) return whisper(new Float32Array(bytes));
  const r = await fetch(MODEL, { method: "POST", body: bytes });
  if (!r.ok) return new NextResponse(await r.text(), { status: 502 });
  const heard = (await r.json()) as { text: string };
  const mic = req.nextUrl.searchParams.get("final");
  if (KEEP && mic) {
    const name = join(KEEP, new Date().toISOString().replace(/[:.]/g, "-"));
    // Not kept is no reason to fail the recitation.
    await mkdir(KEEP, { recursive: true })
      .then(() => writeFile(`${name}.wav`, new Uint8Array(wav(new Float32Array(bytes)))))
      .then(() => writeFile(`${name}.json`, JSON.stringify({ heard: heard.text, mic })))
      .catch(() => {});
  }
  return NextResponse.json(heard);
}

/** What was marked in a finished recitation, and what you then tapped as right or wrong. Sent again after each tap. */
export async function PUT(req: NextRequest) {
  if (!KEEP) return new NextResponse(null, { status: 404 });
  const text = await req.text();
  if (text.length > 5_000_000) return new NextResponse(null, { status: 413 });
  const { app, meta } = JSON.parse(text) as { app?: string; meta?: { date?: string } };
  // (The date becomes the file's name: nothing else gets through.)
  if (app !== "hifz-recite-recording" || !/^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$/.test(meta?.date ?? ""))
    return new NextResponse(null, { status: 400 });
  await mkdir(KEEP, { recursive: true });
  await writeFile(join(KEEP, `${meta!.date!.replace(/[:.]/g, "-")}.marks.json`), text);
  return new NextResponse(null, { status: 204 });
}

/** Whisper's text for a whole phrase. */
async function whisper(samples: Float32Array) {
  if (!WHISPER) return new NextResponse(null, { status: 404 });
  const form = new FormData();
  form.set("file", new Blob([wav(samples)], { type: "audio/wav" }), "phrase.wav");
  form.set("language", "ar");
  form.set("response_format", "json");
  form.set("temperature", "0");
  // No second tries at a higher temperature: they double the wait, and a guess is worse than a miss.
  form.set("temperature_inc", "0");
  form.set("suppress_nst", "true");
  // Never take a phrase for silence (it only gets here when the mic heard a voice): that dropped whole
  // sentences without a word.
  form.set("no_speech_thold", "1");
  // Only as much of Whisper's 30 s window as the phrase needs (50 per second), twice as fast. Not under
  // 15 s: tighter than that, it made up words in tests (السلام ميم for الٓمٓ).
  form.set("audio_ctx", String(Math.min(1500, Math.max(750, Math.ceil((samples.length / RATE + 2) * 50)))));
  // No prompt: tested on your own recitation, the words said before as context made it worse (21.5% of
  // words off instead of 18.4%) and slower; the words ahead made it skip them.
  const r = await fetch(`${WHISPER}/inference`, { method: "POST", body: form });
  if (!r.ok) return new NextResponse(await r.text(), { status: 502 });
  const { text } = (await r.json()) as { text: string };
  // A made-up credit, and anything after it, is dropped.
  const cut = text.search(MADE_UP);
  return NextResponse.json({ text: (cut < 0 ? text : text.slice(0, cut)).trim() });
}
