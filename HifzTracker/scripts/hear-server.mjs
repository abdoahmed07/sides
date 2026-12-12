/**
 * The Quran model for Recite on the Mac (the dashboard edition). A phrase of your recitation goes in (16 kHz
 * mono, raw float32). Out comes, for every 20 ms, how likely each letter is (log-probabilities), and the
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
const ort = createRequire(join(dir, "package.json"))("onnxruntime-node");
const vocab = JSON.parse(readFileSync(join(dir, "vocab.json"), "utf8"));
const tokens = [];
for (const [t, i] of Object.entries(vocab)) tokens[i] = t;
const session = await ort.InferenceSession.create(join(dir, "onnx/model_q4.onnx"), { intraOpNumThreads: 6 });

/** A phrase → what the model heard in it. */
async function hear(audio) {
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
