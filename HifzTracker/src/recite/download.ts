/** Nothing more coming in for this long (ms): it's asked for again, from there on. */
const STALLED_MS = 10_000;
/** This many times in a row without anything, the connection is gone. */
const TRIES = 4;

/**
 * Fetches a file of a known size. If the connection breaks (in a tunnel, or when you go to another app for a moment), it goes
 * on from where it was. `part`: how much of it is here (0 to 1).
 */
export async function download(url: string, size: number, part: (got: number) => void, pause = 1000): Promise<Uint8Array<ArrayBuffer>> {
  const bytes = new Uint8Array(size);
  let got = 0;
  for (let failed = 0; got < size; ) {
    const before = got;
    const stop = new AbortController();
    let stalled = setTimeout(() => stop.abort(), STALLED_MS);
    try {
      const r = await fetch(url, { signal: stop.signal, headers: got ? { Range: `bytes=${got}-` } : {} });
      if (!r.ok || !r.body) throw new Error(`HTTP ${r.status}`);
      // (A server that can't go on from there sends all of it again.)
      if (r.status !== 206) got = 0;
      for (const reader = r.body.getReader(); ; ) {
        const { done, value } = await reader.read();
        if (done) break;
        bytes.set(value, got);
        got += value.length;
        part(got / size);
        clearTimeout(stalled);
        stalled = setTimeout(() => stop.abort(), STALLED_MS);
      }
      if (got < size) throw new Error("it broke off");
    } catch (e) {
      failed = got > before ? 0 : failed + 1;
      // (A RangeError: it's longer than the file it should be.)
      if (e instanceof RangeError || failed === TRIES) throw e;
      await new Promise((r) => setTimeout(r, pause * (failed + 1)));
    } finally {
      clearTimeout(stalled);
    }
  }
  return bytes;
}
