import { describe, expect, it } from "vitest";
import { applyRating, newUnit, rateInSabqi, unitStatus, EASE_MIN, OKAY_DAYS, type MemUnit, type Strength } from "../src/core/srs";
import { buildDay } from "../src/core/schedule/day";
import { manzilRound } from "../src/core/schedule/revision-info";
import { markPrior, memorizeNew, unmark } from "../src/core/memorize";
import { detectMissed, recommendMissed, missedChoicePatch } from "../src/core/missed";
import { gains, streaks, pageStatuses } from "../src/core/stats";
import { addDays } from "../src/core/dates";
import { targetIndices } from "../src/core/plan/sequence";
import { cfg, q, TODAY } from "./helpers";

describe("ratings", () => {
  const u = newUnit(600, [6200], TODAY, "plan");

  it("weak brings a page back tomorrow, okay in 3 days, strong on its next turn (a cycle later)", () => {
    expect(applyRating(u, "weak", TODAY, 30).nextDue).toBe(addDays(TODAY, 1));
    expect(applyRating(u, "okay", TODAY, 30).nextDue).toBe(addDays(TODAY, OKAY_DAYS));
    expect(applyRating(u, "strong", TODAY, 30).nextDue).toBe(addDays(TODAY, 30));
  });

  it("only a revision in its turn moves the round on", () => {
    expect(applyRating(u, "strong", TODAY, 30, true).lastRound).toBe(TODAY);
    expect(applyRating(u, "strong", TODAY, 30).lastRound).toBeUndefined();
  });

  it("ease never drops below the minimum", () => {
    let x = u;
    for (let k = 0; k < 20; k++) x = applyRating(x, "weak", TODAY, 30);
    expect(x.ease).toBe(EASE_MIN);
  });

  it("status reflects weak / due / strong", () => {
    expect(unitStatus(applyRating(u, "weak", TODAY, 30), TODAY)).toBe("weak");
    expect(unitStatus(u, addDays(TODAY, 5))).toBe("due");
    expect(unitStatus(applyRating(u, "strong", TODAY, 30), TODAY)).toBe("strong");
  });
});

describe("the manzil round", () => {
  const c = cfg({ manzilCycleDays: 30, sabqiWindowDays: 7, studyWeekdays: ["sat", "sun", "mon", "tue", "wed", "thu", "fri"] });
  const juz30 = targetIndices({ type: "juz", juz: [30] }, q); // 23 pages
  const juz29_30 = targetIndices({ type: "juz", juz: [29, 30] }, q); // 43 pages
  const prior = (ayahs: number[]) => markPrior([], ayahs, q, addDays(TODAY, -100), 30);

  /** A day done: every manzil page revised and rated (strong unless said), as its turn or a come-back. */
  function revise(units: MemUnit[], date: string, rating: (page: number) => Strength = () => "strong") {
    const day = buildDay(c, q, units, date);
    const units2 = units.map((u) =>
      day.manzil.includes(u.page) ? applyRating(u, rating(u.page), date, 30, !day.comebacks.includes(u.page)) : u,
    );
    return { day, units: units2 };
  }

  it("goes through the pages in mushaf order, one a day when there are fewer pages than days", () => {
    let units = prior(juz30);
    const seen: number[] = [];
    for (let d = 0; d < units.length; d++) {
      const r = revise(units, addDays(TODAY, d));
      expect(r.day.manzil).toHaveLength(1);
      seen.push(...r.day.manzil);
      units = r.units;
    }
    expect(seen).toEqual(units.map((u) => u.page).sort((a, b) => a - b));
    // …and round again from the start.
    expect(buildDay(c, q, units, addDays(TODAY, units.length)).manzil).toEqual([seen[0]]);
  });

  it("with more pages than days, some days one more, so each page still comes once per cycle", () => {
    let units = prior(juz29_30);
    const counts = new Map<number, number>();
    const perDay: number[] = [];
    for (let d = 0; d < 30; d++) {
      const r = revise(units, addDays(TODAY, d));
      perDay.push(r.day.manzil.length);
      for (const p of r.day.manzil) counts.set(p, (counts.get(p) ?? 0) + 1);
      units = r.units;
    }
    expect(Math.min(...perDay)).toBe(1);
    expect(Math.max(...perDay)).toBe(2);
    expect(counts.size).toBe(units.length);
    expect([...counts.values()].every((n) => n === 1)).toBe(true);
  });

  it("a missed day waits: the round goes on from where it was", () => {
    const units = prior(juz30);
    const first = buildDay(c, q, units, TODAY).manzil;
    expect(buildDay(c, q, units, addDays(TODAY, 3)).manzil).toEqual(first);
  });

  it("okay comes back in 3 days and weak tomorrow, on top of the round; strong waits for its turn", () => {
    let units = prior(juz30);
    const r = revise(units, TODAY, () => "weak");
    const page = r.day.manzil[0];
    units = r.units;
    const tomorrow = buildDay(c, q, units, addDays(TODAY, 1));
    expect(tomorrow.comebacks).toEqual([page]);
    expect(tomorrow.manzil).toHaveLength(2);
    // Okay: back in 3 days, not before.
    const okay = revise(prior(juz30), TODAY, () => "okay").units;
    expect(buildDay(c, q, okay, addDays(TODAY, 1)).comebacks).toEqual([]);
    expect(buildDay(c, q, okay, addDays(TODAY, OKAY_DAYS)).comebacks).toEqual([page]);
    // Strong: not back early.
    const strong = revise(prior(juz30), TODAY).units;
    for (let d = 1; d < 10; d++) expect(buildDay(c, q, strong, addDays(TODAY, d)).manzil).not.toContain(page);
  });

  it("a newly memorized page joins after its week in sabqi, in its place in mushaf order", () => {
    const [m1] = q.surahRange(77);
    let units = memorizeNew(prior(juz30), [m1], q, TODAY);
    const page = q.pageOf[m1];
    expect(buildDay(c, q, units, addDays(TODAY, 3)).sabqi).toEqual([page]);
    units = units.map((u) => (u.page === page ? u : { ...u, lastRound: addDays(TODAY, 5) }));
    const later = buildDay(c, q, units, addDays(TODAY, 8));
    expect(later.sabqi).toEqual([]);
    expect(manzilRound(c, units, addDays(TODAY, 8)).coming).toContain(page);
  });

  it("revision far behind (turns long overdue) holds back new material", () => {
    const plan = cfg({ target: { type: "juz", juz: [29] }, direction: "backward", start: { surah: 77, ayah: 1 } });
    const behind = prior(juz30).map((u) => ({ ...u, lastRound: addDays(TODAY, -80) }));
    const day = buildDay(plan, q, behind, TODAY);
    expect(day.sabaq).toBeNull();
    expect(day.sabaqNote).toMatch(/revision/i);
  });
});

describe("sabqi", () => {
  const c = cfg({ manzilCycleDays: 30, sabqiWindowDays: 7 });
  it("a page rated okay or weak stays in sabqi until it's rated strong", () => {
    const page = newUnit(600, [6200], addDays(TODAY, -6), "plan"); // its last sabqi day is today
    for (const r of ["okay", "weak"] as const) {
      const held = rateInSabqi(applyRating(page, r, TODAY, 30), r);
      expect(buildDay(c, q, [held], addDays(TODAY, 20)).sabqi).toEqual([600]);
      const strong = rateInSabqi(applyRating(held, "strong", addDays(TODAY, 20), 30), "strong");
      expect(buildDay(c, q, [strong], addDays(TODAY, 21)).sabqi).toEqual([]);
    }
  });
});

describe("sabaq", () => {
  it("after a weak new portion, the next one is lighter", () => {
    const old = markPrior([], targetIndices({ type: "juz", juz: [30] }, q), q, addDays(TODAY, -100), 30);
    const plan = cfg({ target: { type: "juz", juz: [29] }, direction: "backward", start: { surah: 77, ayah: 1 } });
    const usual = buildDay(plan, q, old, addDays(TODAY, 1));
    const lighter = buildDay(plan, q, old, addDays(TODAY, 1), { lighterSabaq: true });
    expect(lighter.sabaq!.lines).toBeLessThan(usual.sabaq!.lines);
    expect(lighter.sabaqNote).toMatch(/lighter/);
  });
});

describe("memorize / unmark", () => {
  it("groups ayahs into page units and merges additions", () => {
    const [a] = q.surahRange(114);
    let units = memorizeNew([], [a, a + 1], q, TODAY);
    expect(units).toHaveLength(1);
    units = memorizeNew(units, [a + 2], q, addDays(TODAY, 1));
    expect(units[0].ayahs).toEqual([a, a + 1, a + 2]);
    expect(units[0].lastAdded).toBe(addDays(TODAY, 1));
    expect(unmark(units, [a, a + 1, a + 2])).toHaveLength(0);
  });

  it("prior material gets spread-out due dates", () => {
    const units = markPrior([], targetIndices({ type: "juz", juz: [30] }, q), q, TODAY, 30);
    const due = new Set(units.map((u) => u.nextDue));
    expect(due.size).toBeGreaterThan(10);
  });
});

describe("daily plan", () => {
  const juz30 = targetIndices({ type: "juz", juz: [30] }, q);

  it("gives sabaq, sabqi from the window and a manzil slice", () => {
    const c = cfg({ target: { type: "juz", juz: [29] }, direction: "backward", start: { surah: 77, ayah: 1 } });
    let units = markPrior([], juz30, q, addDays(TODAY, -1), 30);
    const [m1] = q.surahRange(77);
    units = memorizeNew(units, [m1, m1 + 1], q, addDays(TODAY, -2));
    const day = buildDay(c, q, units, TODAY);
    expect(day.sabaq?.indices.length).toBeGreaterThan(0);
    expect(day.sabaq!.indices).not.toContain(m1);
    expect(day.sabqi).toContain(q.pageOf[m1]);
    expect(day.manzil.length).toBeGreaterThan(0);
    expect(day.manzil.length).toBeLessThanOrEqual(5);
  });

  it("pause flag stops new material while revision is behind", () => {
    const c = cfg({ target: { type: "juz", juz: [29] }, start: { surah: 77, ayah: 1 }, pauseNewUntilCaughtUp: true });
    const units = markPrior([], juz30.slice(0, 200), q, addDays(TODAY, -100), 30).map((u, k) => (k < 3 ? { ...u, lastRound: addDays(TODAY, -60) } : u));
    const day = buildDay(c, q, units, TODAY);
    expect(day.sabaq).toBeNull();
  });

  it("a catch-up day takes twice the day's turn and adds nothing new", () => {
    const c = cfg({ exceptions: [{ id: "c", from: TODAY, to: TODAY, kind: "catchup" }], target: { type: "juz", juz: [29] }, start: { surah: 77, ayah: 1 } });
    const units = markPrior([], juz30, q, addDays(TODAY, -100), 30);
    const day = buildDay(c, q, units, TODAY);
    expect(day.sabaq).toBeNull();
    expect(day.manzil.length).toBe(2);
  });

  it("rest days schedule nothing", () => {
    const c = cfg({ exceptions: [{ id: "r", from: TODAY, to: TODAY, kind: "rest" }] });
    const day = buildDay(c, q, markPrior([], juz30, q, addDays(TODAY, -50), 30), TODAY);
    expect(day.sabaq).toBeNull();
    expect(day.manzil).toEqual([]);
    expect(day.sabqi).toEqual([]);
  });
});

describe("missed days", () => {
  const c = cfg({ startDate: addDays(TODAY, -14), studyWeekdays: ["sun", "mon", "tue", "wed", "thu", "fri", "sat"] });

  it("counts study days since the last active day", () => {
    const active = new Set([addDays(TODAY, -5)]);
    const m = detectMissed(c, active, TODAY, null);
    expect(m.missedDays).toHaveLength(4);
  });

  it("ignores days already handled", () => {
    const active = new Set([addDays(TODAY, -5)]);
    expect(detectMissed(c, active, TODAY, addDays(TODAY, -1)).missedDays).toHaveLength(0);
  });

  it("recommends shift, catch-up or pause by how many were missed", () => {
    expect(recommendMissed(1)).toBe("shift");
    expect(recommendMissed(5)).toBe("catchup");
    expect(recommendMissed(12)).toBe("pause");
    expect(missedChoicePatch("shift", TODAY)).toBeNull();
    expect(missedChoicePatch("catchup", TODAY)?.addExceptions?.[0].kind).toBe("catchup");
  });
});

describe("stats", () => {
  it("streaks skip non-study days and do not break on today", () => {
    const c = cfg({ studyWeekdays: ["mon", "tue", "wed", "thu", "fri"] });
    // Thu 12, Fri 13, (Sat/Sun off), Mon 16 = today not yet done
    const active = new Set(["2026-11-12", "2026-11-13"]);
    expect(streaks(c, active, "2026-11-16")).toEqual({ current: 2, longest: 2 });
    // Missing Wed 11 breaks an earlier run
    const active2 = new Set(["2026-11-09", "2026-11-10", "2026-11-12"]);
    expect(streaks(c, active2, "2026-11-13")).toEqual({ current: 1, longest: 2 });
  });

  it("counts what a day added: ayahs, whole pages, surahs finished and revision", () => {
    const [a113, b114] = [q.surahRange(113)[0], q.surahRange(114)[1]];
    const before = markPrior([], Array.from({ length: b114 - a113 + 1 }, (_, k) => a113 + k), q, addDays(TODAY, -30), 30);
    const [a, b] = q.surahRange(112); // Al-Ikhlas finishes page 604 (with 113 and 114 known already)
    const ikhlas = Array.from({ length: b - a + 1 }, (_, k) => a + k);
    const units = memorizeNew(before, ikhlas, q, TODAY);
    const log = {
      date: TODAY,
      items: [
        { kind: "sabaq", done: true, rating: "strong" as const, ayahs: ikhlas },
        { kind: "manzil", done: true, rating: "weak" as const },
        { kind: "manzil", done: false },
      ],
    };
    const g = gains(units, [log], q, TODAY, TODAY);
    expect(g).toMatchObject({ ayahs: 4, pages: 1, revised: 1, days: 1, surahs: [112], ratings: { strong: 1, okay: 0, weak: 1 } });
    // The day before, nothing yet.
    expect(gains(units, [log], q, addDays(TODAY, -1), addDays(TODAY, -1)).ayahs).toBe(0);
  });

  it("colours pages by status", () => {
    const units = markPrior([], targetIndices({ type: "pages", from: 600, to: 600 }, q), q, TODAY, 30);
    const s = pageStatuses([{ ...units[0], strength: "weak" }], q, TODAY);
    expect(s[600]).toBe("weak");
    expect(s[1]).toBe("none");
  });

  it("only counts pages left on today's list as due when the list is known", () => {
    const [u] = markPrior([], targetIndices({ type: "pages", from: 600, to: 600 }, q), q, TODAY, 30);
    const overdue = { ...u, strength: "okay" as const, nextDue: "2026-11-01" };
    expect(pageStatuses([overdue], q, TODAY)[600]).toBe("due");
    // Not on today's list (left for a later manzil day), or already revised: not due.
    expect(pageStatuses([overdue], q, TODAY, new Set())[600]).toBe("memorized");
    // Still to do today: due, even if its review date is later.
    expect(pageStatuses([{ ...u, nextDue: "2026-12-30" }], q, TODAY, new Set([600]))[600]).toBe("due");
  });
});

describe("a day that's piled up", () => {
  const c = cfg({ manzilCycleDays: 30, sabqiWindowDays: 7, studyWeekdays: ["sat", "sun", "mon", "tue", "wed", "thu", "fri"] });
  const older = markPrior([], targetIndices({ type: "juz", juz: [29, 30] }, q), q, addDays(TODAY, -100), 30);
  // Twelve come-backs left undone for days: six weak, six okay. And two pages memorized this week.
  const back = (u: MemUnit, k: number): MemUnit =>
    k < 12 ? { ...u, strength: k % 2 ? "okay" : "weak", lastRevised: addDays(TODAY, -5), nextDue: addDays(TODAY, -4) } : u;
  const fresh = [5, 6].map((p) => {
    const [a, b] = q.pageRange(p);
    return newUnit(p, Array.from({ length: b - a + 1 }, (_, k) => a + k), addDays(TODAY, -2), "plan");
  });
  const units = [...older.map(back), ...fresh];
  const strength = new Map(units.map((u) => [u.page, u.strength]));
  const size = (d: ReturnType<typeof buildDay>) => (d.sabaq ? 1 : 0) + d.sabqi.length + d.manzil.length;

  const all = buildDay(c, q, units, TODAY, { usual: Infinity });
  const turn = all.manzil.filter((p) => !all.comebacks.includes(p));
  const usualDay = (all.sabaq ? 1 : 0) + 2 + turn.length;

  it("stays about a usual day (the new portion, this week's pages and the round's turn) and one more", () => {
    const day = buildDay(c, q, units, TODAY);
    expect(day.sabqi).toEqual([5, 6]);
    expect(size(day)).toBe(usualDay + 1);
    expect(size(day) + day.waiting.length).toBe(size(all));
  });

  it("keeps what matters most: this week's pages, then weak pages, then the round, then okay pages", () => {
    const slots = (n: number) => buildDay(c, q, units, TODAY, { usual: (all.sabaq ? 1 : 0) + 2 + n });
    const kinds = (d: ReturnType<typeof buildDay>) =>
      d.manzil.map((p) => (turn.includes(p) ? "turn" : strength.get(p)));
    expect(kinds(slots(6)).sort()).toEqual(Array(6).fill("weak"));
    expect(kinds(slots(6 + turn.length)).filter((k) => k === "turn")).toHaveLength(turn.length);
    expect(kinds(slots(8 + turn.length)).filter((k) => k === "okay")).toHaveLength(2);
  });

  it("puts in everything when asked, and never leaves out the new portion or this week's pages", () => {
    expect(all.waiting).toEqual([]);
    expect(all.comebacks).toHaveLength(12);
    const tight = buildDay(c, q, units, TODAY, { usual: 1 });
    expect(tight.sabqi).toEqual([5, 6]);
  });

  it("what waited comes the next day, still weak first", () => {
    const day = buildDay(c, q, units, TODAY);
    const next = buildDay(c, q, units, addDays(TODAY, 1));
    expect(next.comebacks.length).toBeGreaterThan(0);
    expect(next.comebacks.every((p) => day.waiting.includes(p) || day.comebacks.includes(p))).toBe(true);
  });
});
