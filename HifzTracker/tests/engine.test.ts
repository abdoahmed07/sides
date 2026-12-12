import { describe, expect, it } from "vitest";
import { buildSequence, continuation, takePortion, targetIndices } from "../src/core/plan/sequence";
import { alternatives, dayIntensity, forecast, requiredLinesForTarget } from "../src/core/plan/engine";
import { cfg, memorizedRange, noneMemorized, q, TODAY } from "./helpers";
import { addDays } from "../src/core/dates";

describe("sequence", () => {
  it("backward Juz 30 starts at An-Nas and reads each surah top to bottom", () => {
    const seq = buildSequence(cfg({ direction: "backward", target: { type: "juz", juz: [30] }, start: { surah: 114, ayah: 1 } }), q);
    expect(seq[0]).toBe(q.indexOf(114, 1));
    expect(seq[1]).toBe(q.indexOf(114, 2));
    expect(seq[6]).toBe(q.indexOf(113, 1));
    expect(seq.at(-1)).toBe(q.indexOf(78, 40));
    expect(seq).toHaveLength(targetIndices({ type: "juz", juz: [30] }, q).length);
  });

  it("forward from Al-Baqarah follows mushaf order", () => {
    const seq = buildSequence(cfg({ direction: "forward", target: { type: "surah", surahs: [2] }, start: { surah: 2, ayah: 1 } }), q);
    expect(seq[0]).toBe(q.indexOf(2, 1));
    expect(seq.at(-1)).toBe(q.indexOf(2, 286));
  });

  it("rotates to a mid-target start point", () => {
    const seq = buildSequence(cfg({ direction: "forward", target: { type: "surah", surahs: [2] }, start: { surah: 2, ayah: 100 } }), q);
    expect(seq[0]).toBe(q.indexOf(2, 100));
    expect(seq.at(-1)).toBe(q.indexOf(2, 99));
  });
});

describe("takePortion", () => {
  const seq = buildSequence(cfg({ direction: "forward", target: { type: "surah", surahs: [2] }, start: { surah: 2, ayah: 1 } }), q);

  it("lands close to the line quota", () => {
    const p = takePortion(seq, noneMemorized(), 7, q);
    expect(p.indices[0]).toBe(q.indexOf(2, 1));
    expect(Math.abs(p.lines - 7)).toBeLessThanOrEqual(2);
  });

  it("averages close to the daily amount over many days, even with long ayahs", () => {
    const s = buildSequence(cfg({ direction: "forward", target: { type: "surah", surahs: [2] }, start: { surah: 2, ayah: 219 } }), q);
    const m = noneMemorized();
    let pos = 0;
    const sizes: number[] = [];
    for (let d = 0; d < 20; d++) {
      const p = takePortion(s, m, 5, q, pos);
      p.indices.forEach((i) => (m[i] = 1));
      pos = p.endPos;
      sizes.push(p.lines);
    }
    const avg = sizes.reduce((a, b) => a + b, 0) / sizes.length;
    expect(avg).toBeGreaterThan(4);
    expect(avg).toBeLessThan(6.5);
  });

  it("skips memorized ayahs and continues after them", () => {
    const m = memorizedRange(q.indexOf(2, 1), q.indexOf(2, 5));
    const p = takePortion(seq, m, 5, q);
    expect(p.indices[0]).toBe(q.indexOf(2, 6));
  });

  it("takes a single long ayah even when it exceeds the quota", () => {
    const debt = q.indexOf(2, 282);
    const s = buildSequence(cfg({ direction: "forward", target: { type: "surah", surahs: [2] }, start: { surah: 2, ayah: 282 } }), q);
    const p = takePortion(s, noneMemorized(), 2, q);
    expect(p.indices).toEqual([debt]);
    expect(p.lines).toBeGreaterThan(2);
  });

  it("returns nothing with a zero quota", () => {
    expect(takePortion(seq, noneMemorized(), 0, q).indices).toEqual([]);
  });

  /** Every day of a plan, start to finish: each day's ayahs. `m`: what you know before it. */
  function allDays(s: number[], quota: number, m = noneMemorized()) {
    const days: number[][] = [];
    for (let pos = 0; pos < s.length; ) {
      const p = takePortion(s, m, quota, q, pos);
      p.indices.forEach((i) => (m[i] = 1));
      pos = p.endPos;
      days.push(p.indices);
    }
    return days;
  }
  const ref = (i: number) => `${q.surahOf[i]}:${q.ayahOf[i]}`;

  it("a page a day is one page, never a page and a couple of ayahs of the next", () => {
    // Al-Imran's first page has fewer lines (its title), which used to be topped up from the next page.
    const days = allDays(buildSequence(cfg({ direction: "forward", target: { type: "juz", juz: [3, 4] }, start: { surah: 2, ayah: 253 } }), q), 15);
    for (const d of days) expect(new Set(d.map((i) => q.pageOf[i])).size).toBe(1);
    expect(days.some((d) => ref(d[0]) === "3:1")).toBe(true);
  });

  it("going backwards through Juz 30, a day is whole pages, and a surah's last ayahs over the page go with it", () => {
    const days = allDays(buildSequence(cfg({ direction: "backward", target: { type: "juz", juz: [30] }, start: { surah: 114, ayah: 1 } }), q), 15);
    expect([days[0][0], days[0].at(-1)!].map(ref)).toEqual(["114:1", "112:4"]); // page 604, not 111:1–3 as well
    expect(days.some((d) => ref(d[0]) === "83:1" && ref(d.at(-1)!) === "83:36")).toBe(true);
  });

  it("after a lighter day, the next one finishes that page and stops there", () => {
    const s = buildSequence(cfg({ direction: "forward", target: { type: "surah", surahs: [2] }, start: { surah: 2, ayah: 220 } }), q); // page 35
    const m = noneMemorized();
    const light = takePortion(s, m, 7, q);
    light.indices.forEach((i) => (m[i] = 1));
    const next = takePortion(s, m, 15, q, light.endPos);
    const page = q.pageOf[light.indices[0]];
    expect(next.indices.every((i) => q.pageOf[i] === page)).toBe(true);
    expect(q.pageOf[s[next.endPos]]).toBe(page + 1);
  });

  it("starting an ayah before a page's end, the day is just that ayah, not the next page as well", () => {
    // Where an older rule left a plan. Days were then that ayah and all of page 16 (2:101–105).
    const m = memorizedRange(q.indexOf(2, 1), q.indexOf(2, 100));
    const p = takePortion(seq, m, 15, q);
    expect(p.indices.map(ref)).toEqual(["2:101"]);
    p.indices.forEach((i) => (m[i] = 1));
    const next = takePortion(seq, m, 15, q, p.endPos);
    expect([ref(next.indices[0]), ref(next.indices.at(-1)!)]).toEqual(["2:102", "2:105"]); // page 16, whole
  });

  it("keeps to pages for any daily amount, with parts you know already anywhere", () => {
    const s = buildSequence(cfg({ direction: "forward", target: { type: "juz", juz: [1, 2, 3] }, start: { surah: 2, ayah: 1 } }), q);
    for (const quota of [5, 8, 15, 18, 20, 25, 30, 45]) {
      const known = noneMemorized();
      s.forEach((i, k) => (known[i] = k % 37 > 30 ? 1 : 0));
      for (const d of allDays(s, quota, known)) {
        const pages = [...new Set(d.map((i) => q.pageOf[i]))];
        const whole = pages.every((p) => d.includes(q.pageRange(p)[0]) && d.includes(q.pageRange(p)[1]));
        expect(pages.length === 1 || whole, `${quota} lines: ${ref(d[0])}–${ref(d.at(-1)!)}`).toBe(true);
      }
    }
  });

  it("leaves two ayahs of the next page for their own day, even when they'd fit in the daily amount", () => {
    // 2:108 on is known already: at 20 lines a day, page 16 used to bring 2:106–107 along.
    const m = memorizedRange(q.indexOf(2, 108), q.indexOf(2, 141));
    for (let i = q.indexOf(2, 1); i <= q.indexOf(2, 101); i++) m[i] = 1;
    const p = takePortion(seq, m, 20, q);
    expect([ref(p.indices[0]), ref(p.indices.at(-1)!)]).toEqual(["2:102", "2:105"]);
    p.indices.forEach((i) => (m[i] = 1));
    expect(takePortion(seq, m, 20, q).indices.map(ref)).toEqual(["2:106", "2:107"]);
  });

  it("going backwards, a long surah's last ayah on the next page doesn't go on top of a whole page", () => {
    const days = allDays(buildSequence(cfg({ direction: "backward", target: { type: "surah", surahs: [39] }, start: { surah: 39, ayah: 1 } }), q), 15);
    expect(days.slice(-2).map((d) => [ref(d[0]), ref(d.at(-1)!)])).toEqual([["39:68", "39:74"], ["39:75", "39:75"]]);
  });
});

describe("dayIntensity", () => {
  it("non-study weekdays are inactive", () => {
    const c = cfg({ studyWeekdays: ["mon"] });
    expect(dayIntensity(c, "2026-11-16").active).toBe(true); // Monday
    expect(dayIntensity(c, "2026-11-17").active).toBe(false);
  });

  it("weekday overrides lighten a day", () => {
    const c = cfg({ studyWeekdays: ["mon", "fri"], weekdayOverrides: { fri: { newMultiplier: 0.5 } } });
    expect(dayIntensity(c, "2026-11-20").newMultiplier).toBe(0.5);
  });

  it("travel exceptions stop new material but keep light revision", () => {
    const c = cfg({ exceptions: [{ id: "t", from: "2026-11-20", to: "2026-11-27", kind: "travel" }] });
    const d = dayIntensity(c, "2026-11-22");
    expect(d.newMultiplier).toBe(0);
    expect(d.revision).toBe("light");
  });

  it("a catch-up exception activates even a non-study day", () => {
    const c = cfg({ studyWeekdays: ["mon"], exceptions: [{ id: "c", from: "2026-11-18", to: "2026-11-18", kind: "catchup" }] });
    const d = dayIntensity(c, "2026-11-18");
    expect(d.active).toBe(true);
    expect(d.revision).toBe("extra");
  });
});

describe("forecast / completion date", () => {
  it("one page a day, every day, finishes Juz 30 in about 23 study days", () => {
    const c = cfg({ dailyNewLines: 15, studyWeekdays: ["sun", "mon", "tue", "wed", "thu", "fri", "sat"] });
    const f = forecast({ config: c, q, memorized: noneMemorized(), today: TODAY });
    expect(f.done).toBe(false);
    expect(f.newStudyDays).toBeGreaterThanOrEqual(20);
    expect(f.newStudyDays).toBeLessThanOrEqual(30);
    expect(f.completionDate).toBe(addDays(TODAY, f.newStudyDays - 1));
  });

  it("fewer study days push the completion date later", () => {
    const every = forecast({ config: cfg({ studyWeekdays: ["sun", "mon", "tue", "wed", "thu", "fri", "sat"] }), q, memorized: noneMemorized(), today: TODAY });
    const three = forecast({ config: cfg({ studyWeekdays: ["mon", "wed", "fri"] }), q, memorized: noneMemorized(), today: TODAY });
    expect(three.completionDate! > every.completionDate!).toBe(true);
  });

  it("a travel week delays completion by about a week", () => {
    const base = cfg({ studyWeekdays: ["sun", "mon", "tue", "wed", "thu", "fri", "sat"] });
    const travel = { ...base, exceptions: [{ id: "t", from: addDays(TODAY, 2), to: addDays(TODAY, 8), kind: "travel" as const }] };
    const a = forecast({ config: base, q, memorized: noneMemorized(), today: TODAY });
    const b = forecast({ config: travel, q, memorized: noneMemorized(), today: TODAY });
    expect(b.daysToComplete! - a.daysToComplete!).toBe(7);
  });

  it("already-memorized material is not scheduled again", () => {
    const [a, b] = q.juzRange(30);
    const f = forecast({ config: cfg(), q, memorized: memorizedRange(a, b), today: TODAY });
    expect(f.done).toBe(true);
    expect(f.remainingLines).toBe(0);
    expect(f.completionDate).toBeNull();
  });

  it("reports infeasible when the deadline cannot be met", () => {
    const c = cfg({
      target: { type: "quran" },
      direction: "forward",
      start: { surah: 1, ayah: 1 },
      dailyNewLines: 5,
      targetFinishDate: addDays(TODAY, 60),
      dailyMinutesBudget: 20,
    });
    const f = forecast({ config: c, q, memorized: noneMemorized(), today: TODAY });
    expect(f.meetsTarget).toBe(false);
    expect(f.feasible).toBe(false);
    // Whole Quran in 60 days needs more than the 45-line maximum.
    expect(requiredLinesForTarget({ config: c, q, memorized: noneMemorized(), today: TODAY })).toBeNull();
  });

  it("offers realistic, feasible alternatives for an unrealistic goal", () => {
    const c = cfg({ dailyNewLines: 3, targetFinishDate: addDays(TODAY, 40), dailyMinutesBudget: 60 });
    const alts = alternatives({ config: c, q, memorized: noneMemorized(), today: TODAY });
    expect(alts.length).toBeGreaterThan(0);
    expect(alts.length).toBeLessThanOrEqual(3);
    for (const a of alts) expect(a.forecast.feasible).toBe(true);
  });

  it("time estimate grows with the daily amount", () => {
    const small = forecast({ config: cfg({ dailyNewLines: 3 }), q, memorized: noneMemorized(), today: TODAY });
    const big = forecast({ config: cfg({ dailyNewLines: 15 }), q, memorized: noneMemorized(), today: TODAY });
    expect(big.typicalMinutes).toBeGreaterThan(small.typicalMinutes);
  });
});

describe("recording extra memorization", () => {
  const seq = buildSequence(cfg({ direction: "forward", target: { type: "surah", surahs: [2, 78] }, start: { surah: 2, ayah: 219 } }), q);

  it("lists the ayahs after today's portion with running line totals", () => {
    const steps = continuation(seq, noneMemorized(), q.indexOf(2, 222), q);
    expect(steps[0].index).toBe(q.indexOf(2, 223));
    for (let k = 1; k < steps.length; k++) expect(steps[k].lines).toBeGreaterThanOrEqual(steps[k - 1].lines);
    expect(steps.at(-1)!.lines).toBeLessThanOrEqual(45 + 15);
  });

  it("continues into the next surah of the target and stops at memorized material", () => {
    const m = memorizedRange(q.indexOf(78, 5), q.indexOf(78, 40));
    const steps = continuation(seq, m, q.indexOf(2, 284), q, 100);
    expect(steps.map((s) => s.index)).toEqual([q.indexOf(2, 285), q.indexOf(2, 286), ...[1, 2, 3, 4].map((a) => q.indexOf(78, a))]);
  });

  it("after recording extra, tomorrow's portion starts right after it at the same daily amount", () => {
    const m = memorizedRange(q.indexOf(2, 219), q.indexOf(2, 230)); // today's page plus extra
    const p = takePortion(seq, m, 15, q);
    expect(p.indices[0]).toBe(q.indexOf(2, 231));
    expect(Math.abs(p.lines - 15)).toBeLessThanOrEqual(3);
  });
});
