/**
 * The Quran model for the dashboard edition: Whisper large-v3-turbo running natively on the Mac
 * (whisper.cpp, see JobSearch/scripts/install-hifz.sh), reached through this app's own /api/hear.
 */
const URL_ = `${process.env.NEXT_PUBLIC_BASE_PATH ?? ""}/api/hear`;

/** Whether the model is running on this Mac. Rejects with the reason if it isn't. */
export async function loadModel(): Promise<void> {
  const r = await fetch(URL_);
  if (!r.ok) throw new Error((await r.text()) || `HTTP ${r.status}`);
}

/** 16 kHz mono audio → the text the model heard. `hint`: the words you're expected to say next. */
export async function transcribe(audio: Float32Array, hint = ""): Promise<string> {
  const r = await fetch(`${URL_}?hint=${encodeURIComponent(hint)}`, { method: "POST", body: audio as Float32Array<ArrayBuffer> });
  if (!r.ok) throw new Error((await r.text()) || `HTTP ${r.status}`);
  return ((await r.json()) as { text: string }).text;
}
