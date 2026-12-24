/**
 * What the phone's Quran model listens to (ear-worker.ts): how loud each of 80 bands of sound is, 100 times a second.
 * It has to be just what the model was taught with, Kaldi's "fbank": 25 ms windows, 10 ms apart, their average taken
 * off, high sounds lifted (0.97), bands from 20 to 7600 Hz that lie closer together for low sounds (mel), as logarithms.
 */
export const BANDS = 80;
const RATE = 16000;
const STEP = 160;
const WINDOW = 400;
const FFT = 512;
const LIFT = 0.97;
/** The least a band can be: the smallest step a 32-bit number near 1 can take. */
const LEAST = 1.1920928955078125e-7;

const mel = (hz: number) => 1127 * Math.log(1 + hz / 700);
/** How much each sample of a window counts: less towards its ends (Kaldi's "povey" window). */
const shape = Float64Array.from({ length: WINDOW }, (_, i) => (0.5 - 0.5 * Math.cos((2 * Math.PI * i) / (WINDOW - 1))) ** 0.85);
/** Each band: its first frequency, and how much that and the ones after it count. */
const bands = Array.from({ length: BANDS }, (_, b) => {
  const low = mel(20);
  const width = (mel(7600) - low) / (BANDS + 1);
  const left = low + b * width;
  let from = 0;
  const weights: number[] = [];
  for (let i = 0; i < FFT / 2; i++) {
    const at = (mel((RATE / FFT) * i) - left) / width;
    if (at <= 0 || at >= 2) continue;
    if (!weights.length) from = i;
    weights.push(at <= 1 ? at : 2 - at);
  }
  return { from, weights };
});

const cos = Float64Array.from({ length: FFT / 2 }, (_, i) => Math.cos((2 * Math.PI * i) / FFT));
const sin = Float64Array.from({ length: FFT / 2 }, (_, i) => -Math.sin((2 * Math.PI * i) / FFT));
/** Each place with its bits in backward order, where an FFT begins. */
const flipped = Uint16Array.from({ length: FFT }, (_, i) => {
  let r = 0;
  for (let bit = 1, x = i; bit < FFT; bit <<= 1, x >>= 1) r = (r << 1) | (x & 1);
  return r;
});

/** Which frequencies are in a window (`re`, `im`: changed in place). */
function fft(re: Float64Array, im: Float64Array) {
  for (let i = 0; i < FFT; i++) {
    const j = flipped[i];
    if (j <= i) continue;
    [re[i], re[j]] = [re[j], re[i]];
    [im[i], im[j]] = [im[j], im[i]];
  }
  for (let size = 2; size <= FFT; size <<= 1) {
    const half = size >> 1;
    const every = FFT / size;
    for (let i = 0; i < FFT; i += size)
      for (let j = 0; j < half; j++) {
        const a = i + j;
        const b = a + half;
        const c = cos[j * every];
        const s = sin[j * every];
        const x = re[b] * c - im[b] * s;
        const y = re[b] * s + im[b] * c;
        re[b] = re[a] - x;
        im[b] = im[a] - y;
        re[a] += x;
        im[a] += y;
      }
  }
}

/** 16 kHz mono audio (samples from -1 to 1) → `BANDS` numbers for every 10 ms. */
export function fbank(audio: Float32Array): Float32Array {
  const n = audio.length;
  const frames = Math.floor((n + STEP / 2) / STEP);
  const out = new Float32Array(frames * BANDS);
  const re = new Float64Array(FFT);
  const im = new Float64Array(FFT);
  const x = new Float64Array(WINDOW);
  for (let t = 0; t < frames; t++) {
    const from = t * STEP + STEP / 2 - WINDOW / 2;
    let mean = 0;
    for (let i = 0; i < WINDOW; i++) {
      // Past either end, the sound is mirrored.
      let k = from + i;
      if (k < 0) k = -k - 1;
      if (k >= n) k = 2 * n - 1 - k;
      x[i] = audio[Math.max(0, Math.min(n - 1, k))];
      mean += x[i] / WINDOW;
    }
    re.fill(0);
    im.fill(0);
    for (let i = 0; i < WINDOW; i++) re[i] = (x[i] - mean - LIFT * (x[Math.max(0, i - 1)] - mean)) * shape[i];
    fft(re, im);
    for (let b = 0; b < BANDS; b++) {
      const { from: first, weights } = bands[b];
      let sum = 0;
      for (let i = 0; i < weights.length; i++) sum += weights[i] * (re[first + i] ** 2 + im[first + i] ** 2);
      out[t * BANDS + b] = Math.log(Math.max(sum, LEAST));
    }
  }
  return out;
}
