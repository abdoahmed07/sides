/**
 * The Quran model for Recite on the Mac (the dashboard edition). A phrase of your recitation goes in (16 kHz
 * mono, raw float32). Out comes, 60 times a second, how likely each letter is (log-probabilities), and the
 * letters it heard best, as text. The app lines those up with the page (src/recite/frames.ts).
 *
 * The model: wav2vec2 XLSR-53 trained on Quran recitation by rabah2026, writing letters with harakat, as the
 * 4-bit ONNX export mostafanewir70/quran-recitation-ctc-onnx. It runs on the CPU with onnxruntime-node,
 * installed next to the model (the web app doesn't need it). JobSearch/scripts/install-hifz.sh sets it up
 * and keeps it running:
 *   node hear-server.mjs <model folder> <port>
 */
import { readFileSync } from "node:fs";
import { createServer } from "node:http";
import { createRequire } from "node:module";
import { join } from "node:path";

const [dir, port] = process.argv.slice(2);
const RATE = 16000;
/**
 * How much slower the model gets to hear a phrase. It learned from slow recitation: at everyday speed it
 * misses letters, most of all quiet ones. This way it hears your own recitations better at any loudness.
 * (The model gives 50 moments a second, so that's 60 a second of yours.)
 */
const SLOWER = 1.2;
const ort = createRequire(join(dir, "package.json"))("onnxruntime-node");
const vocab = JSON.parse(readFileSync(join(dir, "vocab.json"), "utf8"));
const tokens = [];
for (const [t, i] of Object.entries(vocab)) tokens[i] = t;
const session = await ort.InferenceSession.create(join(dir, "onnx/model_q4.onnx"), { intraOpNumThreads: 6 });

/** The pieces `slower` works with: 25 ms, half over each other, fading in and out. */
const PIECE = RATE / 40;
const STEP = PIECE / 2;
const FADE = Float32Array.from({ length: PIECE }, (_, k) => 0.5 - 0.5 * Math.cos((2 * Math.PI * k) / PIECE));
/** How far from its place a piece may be taken. */
const NEAR = PIECE / 4;

/**
 * The same sound, longer, at the same pitch: pieces of it, laid further apart than they were taken, each from
 * where it goes on most like the piece before it (WSOLA).
 */
function slower(audio) {
  const length = Math.floor(audio.length * SLOWER);
  const out = new Float32Array(length + PIECE);
  const faded = new Float32Array(length + PIECE);
  let at = 0;
  for (let to = 0; to < length; to += STEP) {
    const goesOn = at + STEP;
    const place = Math.floor(to / SLOWER);
    at = place;
    let most = -Infinity;
    if (to && goesOn + PIECE < audio.length)
      for (let i = Math.max(place % 2, place - NEAR); i <= place + NEAR && i + PIECE < audio.length; i += 2) {
        let alike = 0;
        let loud = 1e-9;
        for (let k = 0; k < PIECE; k += 2) {
          alike += audio[i + k] * audio[goesOn + k];
          loud += audio[i + k] ** 2;
        }
        alike /= Math.sqrt(loud);
        if (alike > most) {
          most = alike;
          at = i;
        }
      }
    for (let k = 0; k < PIECE && at + k < audio.length; k++) {
      out[to + k] += audio[at + k] * FADE[k];
      faded[to + k] += FADE[k];
    }
  }
  return out.subarray(0, length).map((v, i) => (faded[i] > 1e-3 ? v / faded[i] : 0));
}

/** A phrase → what the model heard in it. */
async function hear(phrase) {
  const audio = slower(phrase);
  // The model's own normalizing (preprocessor_config.json): zero mean, unit variance.
  let mean = 0;
  for (const v of audio) mean += v;
  mean /= audio.length;
  let sq = 0;
  for (const v of audio) sq += (v - mean) ** 2;
  const sd = Math.sqrt(sq / audio.length + 1e-7);
  const x = audio.map((v) => (v - mean) / sd);
  const out = await session.run({ [session.inputNames[0]]: new ort.Tensor("float32", x, [1, x.length]) });
  const { data, dims } = out[session.outputNames[0]];
  const [, frames, V] = dims;
  const lp = new Float32Array(frames * V);
  let text = "";
  let prev = -1;
  for (let f = 0; f < frames; f++) {
    const row = data.subarray(f * V, f * V + V);
    let best = 0;
    for (let k = 1; k < V; k++) if (row[k] > row[best]) best = k;
    let z = 0;
    for (let k = 0; k < V; k++) z += Math.exp(row[k] - row[best]);
    const lz = row[best] + Math.log(z);
    for (let k = 0; k < V; k++) lp[f * V + k] = row[k] - lz;
    // Its best letters, each once (a letter spans several moments), without pauses and special tokens.
    if (best !== prev) text += best === vocab["|"] ? " " : tokens[best].length === 1 ? tokens[best] : "";
    prev = best;
  }
  return { text: text.replace(/\s+/g, " ").trim(), tokens, lp: Buffer.from(lp.buffer).toString("base64") };
}

createServer(async (req, res) => {
  // GET: is it running?
  if (req.method !== "POST") return res.writeHead(204).end();
  const chunks = [];
  let size = 0;
  for await (const c of req) {
    size += c.length;
    // A phrase is at most 12 s (src/recite/mic.ts): anything much bigger isn't from the recite screen.
    if (size > 60 * RATE * 4) return res.writeHead(413).end();
    chunks.push(c);
  }
  if (size % 4) return res.writeHead(400).end();
  const b = Buffer.concat(chunks);
  const audio = new Float32Array(b.buffer.slice(b.byteOffset, b.byteOffset + b.length));
  const send = (r) => res.writeHead(200, { "content-type": "application/json" }).end(JSON.stringify(r));
  // Too short for the model to tell anything (it looks at 25 ms at a time).
  if (audio.length < RATE / 10) return send({ text: "", tokens, lp: "" });
  try {
    send(await hear(audio));
  } catch (e) {
    res.writeHead(500).end(String(e?.message ?? e));
  }
}).listen(Number(port), "127.0.0.1", () => console.log(`The Quran model is listening at 127.0.0.1:${port}`));
