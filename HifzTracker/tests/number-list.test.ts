import { describe, expect, it } from "vitest";
import { formatNumberList, parseNumberList } from "../src/components/PlanForm";

describe("typing juz and surahs by number", () => {
  const surahs = (text: string) => formatNumberList(parseNumberList(text, 1, 114));

  it("reads lists and ranges the way people type them", () => {
    expect(surahs("67")).toBe("67");
    expect(surahs("2, 78-114")).toBe("2, 78-114");
    expect(surahs("78 - 114 2")).toBe("2, 78-114");
    expect(surahs("114–112")).toBe("112-114");
  });

  it("reads the digits and comma of an Arabic or Persian keyboard", () => {
    expect(surahs("٦٧، ٧٨-١١٤")).toBe("67, 78-114");
    expect(surahs("۲، ۳۶")).toBe("2, 36");
  });

  it("leaves out what isn't a surah", () => {
    expect(surahs("Yasin")).toBe("");
    expect(surahs("0, 36, 200")).toBe("36");
  });
});
