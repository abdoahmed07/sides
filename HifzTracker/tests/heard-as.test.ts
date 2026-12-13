import { beforeEach, expect, it, vi } from "vitest";

const kept = new Map<string, string>();
beforeEach(() => {
  kept.clear();
  vi.resetModules();
  vi.stubGlobal("localStorage", { getItem: (k: string) => kept.get(k) ?? null, setItem: (k: string, v: string) => kept.set(k, v) });
});

it("remembers how the phone writes a word you said right, at its place, until you say you got it wrong", async () => {
  const { heardAs, placeOf, rememberHeardAs, forgetHeardAs } = await import("../src/recite/heard-as");
  const here = placeOf(5, 2);
  const there = placeOf(5, 3);
  rememberHeardAs(here, "فهشر");
  rememberHeardAs(here, "فحشد");
  rememberHeardAs(there, "فنادي");
  expect(heardAs(here)).toEqual(["فحشد", "فهشر"]);
  forgetHeardAs(here);
  expect(heardAs(here)).toBeUndefined();
  expect(heardAs(there)).toEqual(["فنادي"]);
  // And it stays that way the next time the app opens.
  vi.resetModules();
  const again = await import("../src/recite/heard-as");
  expect(again.heardAs(here)).toBeUndefined();
  expect(again.heardAs(there)).toEqual(["فنادي"]);
});
