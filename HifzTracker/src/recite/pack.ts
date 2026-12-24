/**
 * The sound of a phrase, packed for sending (share.ts): 4 bits a sample (as in IMA ADPCM), a quarter of a WAV file and
 * the same in every browser. Each code says how far the next sample is from the last, in steps that grow and shrink
 * with the sound. In front, how loud the phrase is: a quiet voice keeps as much detail as a loud one.
 */
const STEPS = Float32Array.from({ length: 89 }, (_, i) => (7 * 1.1 ** i) / 0x8000);
/** How a code's size changes the step: far from the last sample, bigger ones. */
const CHANGE = [-1, -1, -1, -1, 2, 4, 6, 8];
const HEADER = 4;

const between = (x: number, lo: number, hi: number) => Math.max(lo, Math.min(hi, x));

/** Where the codes have got to. Packing follows along with it, so what's lost never adds up. */
class Track {
  at = 0;
  private i = 0;

  get step() {
    return STEPS[this.i];
  }

  next(code: number): number {
    const d = (this.step * ((code & 7) + 0.5)) / 4;
    this.at = between(this.at + (code & 8 ? -d : d), -1, 1);
    this.i = between(this.i + CHANGE[code & 7], 0, STEPS.length - 1);
    return this.at;
  }
}

export function pack(audio: Float32Array): Uint8Array {
  const out = new Uint8Array(HEADER + Math.ceil(audio.length / 2));
  let loudest = 1e-6;
  for (const x of audio) loudest = Math.max(loudest, Math.abs(x));
  new DataView(out.buffer).setFloat32(0, loudest, true);
  const track = new Track();
  audio.forEach((x, k) => {
    const d = x / loudest - track.at;
    const code = Math.min(7, Math.floor((Math.abs(d) * 4) / track.step)) | (d < 0 ? 8 : 0);
    track.next(code);
    out[HEADER + (k >> 1)] |= k & 1 ? code << 4 : code;
  });
  return out;
}

/** The sound again (one sample more, if there was an odd number of them). */
export function unpack(bytes: Uint8Array): Float32Array {
  const loudest = new DataView(bytes.buffer, bytes.byteOffset).getFloat32(0, true);
  const out = new Float32Array((bytes.length - HEADER) * 2);
  const track = new Track();
  for (let k = 0; k < out.length; k++) out[k] = track.next((bytes[HEADER + (k >> 1)] >> (k & 1 ? 4 : 0)) & 15) * loudest;
  return out;
}
