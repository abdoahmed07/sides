/** Sharing recitations: only after a yes, without piling up, and all of it gone when they stop (share.ts, pack.ts). */
import { beforeEach, describe, expect, it, vi } from "vitest";
import { pack, unpack } from "../src/recite/pack";
import type { Recording } from "../src/recite/record";

vi.mock("../src/recite/ear", () => ({ earFits: () => true }));

describe("packing a phrase's sound", () => {
  /** Something like a voice: a few tones that swell and fade. */
  const voice = (loud: number, samples = 16000) =>
    Float32Array.from({ length: samples }, (_, i) => {
      const t = i / 16000;
      return loud * Math.sin(3 * t) ** 2 * (Math.sin(900 * t) + 0.5 * Math.sin(5000 * t) + 0.2 * Math.sin(15000 * t));
    });
  const noise = (a: Float32Array, b: Float32Array) => {
    let sound = 0;
    let off = 0;
    a.forEach((x, i) => {
      sound += x ** 2;
      off += (x - b[i]) ** 2;
    });
    return 10 * Math.log10(sound / off);
  };

  it("takes a quarter of a WAV file, and a murmur keeps as much as a loud voice", () => {
    for (const loud of [0.5, 0.002]) {
      const sound = voice(loud);
      const bytes = pack(sound);
      expect(bytes.length).toBeLessThan((sound.length * 2) / 4 + 10);
      expect(noise(sound, unpack(bytes))).toBeGreaterThan(20);
    }
  });

  it("copes with silence and an odd number of samples", () => {
    expect(unpack(pack(new Float32Array(8))).every((x) => Math.abs(x) < 1e-6)).toBe(true);
    expect(unpack(pack(voice(0.5, 101)))).toHaveLength(102);
  });
});

describe("sharing recitations", () => {
  type Sent = { p_who: string; p_started: string; p_part: number; p_about: Record<string, unknown>; p_sound: string | null };
  /** What reached the database, and how it answers. */
  let sent: Sent[];
  let deleted: string[];
  let answer: (name: string) => Response | Promise<Response>;
  const json = (x: unknown) => new Response(JSON.stringify(x));
  const settled = () => new Promise((r) => setTimeout(r, 5));
  const sound = new Float32Array(1600).fill(0.1);
  const about = (unsure: boolean) => ({ heard: "قل هو", unsure, shared: [0, 0] as [number, number], voice: [0, 1] as [number, number], at: 2 });
  const started = "2026-12-23T20:00:00.000Z";
  const load = async () => {
    vi.resetModules();
    return import("../src/recite/share");
  };

  beforeEach(() => {
    vi.useRealTimers();
    vi.stubEnv("NEXT_PUBLIC_SUPABASE_URL", "https://db.test");
    vi.stubEnv("NEXT_PUBLIC_SUPABASE_ANON_KEY", "key");
    const kept = new Map<string, string>();
    vi.stubGlobal("localStorage", { getItem: (k: string) => kept.get(k) ?? null, setItem: (k: string, v: string) => void kept.set(k, v) });
    sent = [];
    deleted = [];
    answer = (name) => (name === "hifz_unshare" ? new Response(null, { status: 204 }) : json(true));
    vi.stubGlobal("fetch", async (url: string, { body }: { body: string }) => {
      const name = url.replace("https://db.test/rest/v1/rpc/", "");
      const r = await answer(name);
      if (r.ok && name === "hifz_share") sent.push(JSON.parse(body) as Sent);
      if (r.ok && name === "hifz_unshare") deleted.push((JSON.parse(body) as Sent).p_who);
      return r;
    });
  });

  it("sends nothing without a yes", async () => {
    const s = await load();
    expect(s.sharing()).toBe(null);
    s.sharePhrase(started, sound, about(true));
    await s.stopSharing();
    expect(s.sharing()).toBe(false);
    s.sharePhrase(started, sound, about(true));
    await settled();
    expect(sent).toEqual([]);
    expect(deleted).toEqual([]);
  });

  it("only asks where the database is ready for it", async () => {
    expect(await (await load()).canShare()).toBe(true);
    answer = () => json(false);
    expect(await (await load()).canShare()).toBe(false);
    answer = () => new Response("{}", { status: 404 });
    expect(await (await load()).canShare()).toBe(false);
    answer = () => Promise.reject(new TypeError("Failed to fetch"));
    expect(await (await load()).canShare()).toBe(false);
  });

  it("sends every phrase with something unclear, and one in five of the others", async () => {
    const s = await load();
    s.startSharing();
    for (const unsure of [false, false, true, false, false, false, true, false]) {
      s.sharePhrase(started, sound, about(unsure));
      await settled();
    }
    expect(sent.map((x) => x.p_part)).toEqual([1, 3, 7, 8]);
    expect(new Set(sent.map((x) => x.p_who)).size).toBe(1);
    expect(sent[0]).toMatchObject({ p_started: started, p_about: { heard: "قل هو", at: 2 } });
    const back = unpack(Uint8Array.from(atob(sent[0].p_sound!), (c) => c.charCodeAt(0)));
    expect(back[800]).toBeCloseTo(0.1, 2);
  });

  it("leaves phrases out on a slow connection, and stops once the database is full", async () => {
    const s = await load();
    s.startSharing();
    let go = () => {};
    const slow = new Promise<void>((r) => (go = r));
    answer = () => slow.then(() => json(true));
    for (let k = 0; k < 6; k++) s.sharePhrase(started, sound, about(true));
    go();
    await settled();
    expect(sent.map((x) => x.p_part)).toEqual([1, 2, 3]);
    answer = () => json(false);
    s.sharePhrase(started, sound, about(true));
    await settled();
    answer = () => json(true);
    sent = [];
    s.sharePhrase(started, sound, about(true));
    await settled();
    expect(sent).toEqual([]);
  });

  it("then sends how it went, once they've stopped correcting it", async () => {
    vi.useFakeTimers();
    const s = await load();
    s.startSharing();
    const rec = (date: string, result: string): Recording => ({
      app: "hifz-recite-recording",
      version: 1,
      meta: { date },
      events: [
        [0, "listen"],
        [100, "level", 0.2],
      ],
      result,
    });
    s.shareResult(rec("2026-12-23T19:00:00.000Z", "not of a recitation that was shared"));
    s.sharePhrase(started, sound, about(true));
    s.shareResult(rec(started, "wrong"));
    await vi.advanceTimersByTimeAsync(1000);
    s.shareResult(rec(started, "right after all"));
    await vi.advanceTimersByTimeAsync(3000);
    expect(sent.map((x) => x.p_part)).toEqual([1, 0]);
    expect(sent[1]).toMatchObject({ p_about: { result: "right after all", events: [[0, "listen"]] }, p_sound: null });
  });

  it("deletes all of it when they stop, what's still on its way too", async () => {
    const s = await load();
    s.startSharing();
    s.sharePhrase(started, sound, about(true));
    const order: string[] = [];
    const usual = answer;
    answer = (name) => {
      order.push(name);
      return usual(name);
    };
    s.sharePhrase(started, sound, about(true));
    const stopped = s.stopSharing();
    s.sharePhrase(started, sound, about(true));
    await stopped;
    expect(order.at(-1)).toBe("hifz_unshare");
    expect(sent).toHaveLength(2);
    expect(deleted).toEqual([sent[0].p_who]);
    expect(s.sharing()).toBe(false);
  });

  it("is still on when what they sent can't be deleted yet", async () => {
    const s = await load();
    s.startSharing();
    answer = () => Promise.reject(new TypeError("Failed to fetch"));
    await expect(s.stopSharing()).rejects.toThrow();
    expect(s.sharing()).toBe(true);
  });
});
