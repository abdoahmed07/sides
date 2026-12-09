/**
 * /api/hear: the dashboard edition's Quran model. Passes a phrase of your recitation to whisper.cpp
 * running on the Mac (HIFZ_WHISPER_URL, set by JobSearch/scripts/install-hifz.sh) and returns its text.
 * Anywhere else (Vercel, `pnpm dev` without it) the route answers 404.
 *   GET: is the model running?   POST (16 kHz mono float32, ?hint=the words said before): { text }
 */
import { NextResponse, type NextRequest } from "next/server";

const WHISPER = process.env.HIFZ_WHISPER_URL;
const RATE = 16000;
/** Tashkeel and Quran marks: a hint without them keeps the model's answer short (fewer tokens, faster). */
const MARKS = /[\u0610-\u061A\u064B-\u065F\u0670\u06D6-\u06ED]/g;
/** What Whisper makes up from silence: subtitle credits from the videos it learned on. */
const MADE_UP = /ترجمة|نانسي|قنقر|اشترك|شكرا للمشاهدة|المترجم|للمزيد من/;

/** Float samples → a 16-bit WAV file, the format whisper.cpp reads. */
function wav(samples: Float32Array): Blob {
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
  return new Blob([buf], { type: "audio/wav" });
}

export async function GET() {
  if (!WHISPER) return new NextResponse("No Quran model on this server.", { status: 404 });
  try {
    await fetch(WHISPER, { signal: AbortSignal.timeout(3000) });
    return new NextResponse(null, { status: 204 });
  } catch {
    return new NextResponse("The Quran model isn't running on this Mac.", { status: 503 });
  }
}

export async function POST(req: NextRequest) {
  if (!WHISPER) return new NextResponse(null, { status: 404 });
  const bytes = await req.arrayBuffer();
  // A phrase is at most 20 s (mic.ts); anything much bigger isn't from the recite screen.
  if (bytes.byteLength % 4 || bytes.byteLength > 60 * RATE * 4) return new NextResponse(null, { status: 413 });
  const form = new FormData();
  form.set("file", wav(new Float32Array(bytes)), "phrase.wav");
  form.set("language", "ar");
  form.set("response_format", "json");
  form.set("temperature", "0");
  // No second tries at a higher temperature: they double the wait, and a guess is worse than a miss.
  form.set("temperature_inc", "0");
  form.set("suppress_nst", "true");
  // Only as much of Whisper's 30 s window as the phrase needs (50 per second), twice as fast. Not under
  // 15 s: tighter than that, it made up words in tests (السلام ميم for الٓمٓ).
  form.set("audio_ctx", String(Math.min(1500, Math.max(750, Math.ceil((bytes.byteLength / 4 / RATE + 2) * 50)))));
  form.set("prompt", (req.nextUrl.searchParams.get("hint") ?? "").replace(MARKS, "").replace(/ٱ/g, "ا").slice(-400));
  const r = await fetch(`${WHISPER}/inference`, { method: "POST", body: form });
  if (!r.ok) return new NextResponse(await r.text(), { status: 502 });
  const { text } = (await r.json()) as { text: string };
  // A made-up credit, and anything after it, is dropped.
  const cut = text.search(MADE_UP);
  return NextResponse.json({ text: (cut < 0 ? text : text.slice(0, cut)).trim() });
}
