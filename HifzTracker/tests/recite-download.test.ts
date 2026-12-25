/** The model's download (src/recite/download.ts) on a connection that breaks. */
import { afterEach, describe, expect, it, vi } from "vitest";
import { download } from "@/recite/download";

const FILE = Uint8Array.from({ length: 1000 }, (_, i) => i % 251);

/** A server that sends the file in pieces of 100 bytes. Each request breaks after so many of them (Infinity: never). */
function server(breaks: number[], { ranges = true, file = FILE } = {}) {
  const asked: (string | null)[] = [];
  vi.stubGlobal("fetch", async (_: string, init: RequestInit) => {
    const range = new Headers(init.headers).get("Range");
    asked.push(range);
    const most = breaks.shift() ?? Infinity;
    if (most === 0) throw new TypeError("Load failed");
    let at = ranges && range ? Number(/^bytes=(\d+)-$/.exec(range)![1]) : 0;
    let sent = 0;
    const body = new ReadableStream<Uint8Array>({
      pull(c) {
        if (sent++ === most) return c.error(new TypeError("Load failed"));
        c.enqueue(file.slice(at, at + 100));
        at += 100;
        if (at >= file.length) c.close();
      },
    });
    return new Response(body, { status: ranges && range ? 206 : 200 });
  });
  return asked;
}

afterEach(() => vi.unstubAllGlobals());

describe("downloading the model", () => {
  it("goes on from where the connection broke", async () => {
    const asked = server([3, 0, 4]);
    const parts: number[] = [];
    expect(await download("model", 1000, (p) => parts.push(p), 0)).toEqual(FILE);
    expect(asked).toEqual([null, "bytes=300-", "bytes=300-", "bytes=700-"]);
    expect(parts).toEqual([0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1]);
  });

  it("starts over with a server that can't go on from there", async () => {
    server([3], { ranges: false });
    expect(await download("model", 1000, () => {}, 0)).toEqual(FILE);
  });

  it("gives up when nothing comes any more, but not while something does", async () => {
    server([1, 1, 1, 1, 1, 1, 0, 0, 0, 0]);
    await expect(download("model", 1000, () => {}, 0)).rejects.toThrow("Load failed");
    server([1, 1, 1, 1, 1, 0, 1, 1]);
    expect(await download("model", 1000, () => {}, 0)).toEqual(FILE);
  });

  it("doesn't take a file that's too long", async () => {
    server([], { file: Uint8Array.from({ length: 1100 }) });
    await expect(download("model", 1000, () => {}, 0)).rejects.toThrow(RangeError);
  });
});
