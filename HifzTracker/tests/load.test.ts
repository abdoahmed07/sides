import { describe, expect, it } from "vitest";
import { once } from "@/lib/load";

describe("what's fetched when it's first needed", () => {
  it("is fetched once, also when two ask at the same time", async () => {
    let n = 0;
    const load = once(async () => ++n);
    expect(await Promise.all([load(), load()])).toEqual([1, 1]);
    expect(await load()).toBe(1);
  });

  it("is asked for again after the connection was gone for a moment", async () => {
    let n = 0;
    const load = once(async () => {
      if (++n < 3) throw new Error("offline");
      return "text";
    });
    await expect(load()).rejects.toThrow("offline");
    await expect(load()).rejects.toThrow("offline");
    expect(await load()).toBe("text");
    expect(await load()).toBe("text");
    expect(n).toBe(3);
  });
});
