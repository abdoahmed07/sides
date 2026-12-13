import { describe, expect, it } from "vitest";
import text from "../data/quran-text.json";
import { Hearing } from "../src/recite/hearing";
import { quranWords } from "../src/recite/match";
import { mixUp, wordsOf } from "../src/recite/mixed";
import { q } from "./helpers";

const quran = text as unknown as string[];
const known = quranWords(quran);
const through = ([a, b]: [number, number]) => Array.from({ length: b - a + 1 }, (_, k) => a + k);
const ref = (a: number) => `${q.surahOf[a]}:${q.ayahOf[a]}`;
// Al-Fatihah, Al-Baqarah and the last juz.
const mine = wordsOf(quran, [...through(q.surahRange(1)), ...through(q.surahRange(2)), ...through([q.pageRange(582)[0], q.pageRange(604)[1]])]);

/** Saying something from a word of a page on (its ayah and number in it): the word you left the page at, and the ayah you went into. */
function say(said: string, [surah, ayah, word]: [number, number, number], ayahs = through(q.pageRange(q.pageOf[q.indexOf(surah, ayah)]))) {
  const page = wordsOf(quran, ayahs);
  const m = mixUp(said.split(" "), page.ayahs.indexOf(q.indexOf(surah, ayah)) + word - 1, page, mine, known);
  return m && `${ref(page.ayahs[m.at])} word ${m.at - page.ayahs.indexOf(page.ayahs[m.at]) + 1}, into ${ref(m.ayah)}${m.back ? " and back" : ""}`;
}

describe("noticing that you went from one ayah into another", () => {
  // What the model on the Mac wrote for your own recitations.
  it("tells where you left the page, and which ayah you went into", () => {
    expect(say("بَعْدَ الَّذِي جَاءَكَ مِنَ الْعِلْمِ إِنَّكَ إِذًا لَمِنَ الظَّالِمِينَ", [2, 120, 19])).toBe("2:120 word 24, into 2:145");
    expect(say("وَإِذْ نَجَّيْنَاكُمْ مِنْ آلِ فِرْعَوْنَ يَسُومَ", [2, 124, 1])).toBe("2:124 word 2, into 2:49");
    expect(say("وَلَقَدْ جَاءَكُمْ مُوسَىٰ", [2, 99, 1])).toBe("2:99 word 2, into 2:92");
    expect(say("أَلَا إِنَّهُمْ هُمُ الْمُفْسِدُونَ وَلَـٰكِنْ لَا يَعْلَمُونَ", [2, 12, 1])).toBe("2:12 word 7, into 2:13");
    expect(say("وَجَعَلْنَا سِرَاجًا وَهَّاجًا وَأَنْزَلَ مِنَ السَّمَاءِ مَاءً", [78, 13, 1])).toBe("78:14 word 1, into 2:22");
  });

  it("notices it from the first word, and with words misheard around it", () => {
    expect(say("أَمْ تُرِيدُونَ أَنْ تَسْأَلُوا رَسُولُلَكُمْ كَمَا سُئٍرٍ", [2, 121, 1])).toBe("2:121 word 1, into 2:108");
    expect(say("صظظ وَلَقَدْ جَاءَكُمْ مُوسَىٰ", [2, 99, 1])).toBe("2:99 word 2, into 2:92");
    // The words before it said again first.
    expect(say("وَلَـٰكِنْ لَا يَعْلَمُونَ", [2, 12, 7])).toBe("2:12 word 7, into 2:13");
  });

  it("takes an ayah close by for one common word or ending, but not one far away", () => {
    // إِن كُنتُم مُّؤْمِنِينَ ends five ayahs of Al-Baqarah; 2:93 is right before.
    expect(say("فَتَمَنَّوُا الْمَوْتَ إِنْ كُنْتُمْ مُؤْمِنِينَ", [2, 94, 13])).toBe("2:94 word 17, into 2:93");
    // فَأُو۟لَـٰٓئِكَ هُمُ ٱلظَّـٰلِمُونَ: 2:229 ends so, and many more do.
    expect(say("وَمَنْ يَكْفُرْ بِهِ فَأُولَـٰئِكَ هُمُ الظَّالِمُونَ", [2, 121, 10])).toBeNull();
    // يَـٰٓأَيُّهَا ٱلَّذِينَ ءَامَنُوا۟ for يَـٰٓأَيُّهَا ٱلنَّاسُ: 2:172, on the next page, goes on alike (كُلُوا۟ مِن).
    expect(say("يَا أَيُّهَا الَّذِينَ آمَنُوا", [2, 168, 1])).toBe("2:168 word 2, into 2:172");
  });

  it("tells when you were back on the page before you paused", () => {
    const said = "قُلْ إِنَّ هُدَى اللَّهِ هُوَ الْهُدَىٰ وَلَئِنِ اتَّبَعْتَ أَهْوَاءَهُمْ مِنْ بَعْدِ مَا جَاءَكَ مِنَ الْعِلْمِ";
    expect(say(said, [2, 120, 10])).toBe("2:120 word 19, into 2:145 and back");
    expect(say("وَاتَّقُوا يَوْمًا لَا تَجْزِي نَفْسٌ عَنْ نَفْسٍ شَيْئًا وَلَا يُؤْخَذُ مِنْهَا عَدْلٌ وَلَا", [2, 123, 1])).toBe("2:123 word 10, into 2:48 and back");
  });

  it("finds nothing when you recite the page, also from a few words back", () => {
    expect(say("وَلَئِنِ اتَّبَعْتَ أَهْوَاءَهُم بَعْدَ الَّذِي جَاءَكَ مِنَ الْعِلْمِ مَا لَكَ مِنَ اللَّهِ", [2, 120, 16])).toBeNull();
    expect(say("جَاءَكَ مِنَ الْعِلْمِ مَا لَكَ مِنَ اللَّهِ", [2, 120, 24])).toBeNull();
    expect(say("وَإِذَا قِيلَ لَهُمْ", [2, 13, 1])).toBeNull();
    // Two words misheard, so only إِلَى is left of what could be 2:136 (وَمَا أُنزِلَ إِلَىٰ).
    expect(say("وَالَّذِينَ يُحْمِنُونَ بِمَا أُنْزِلَ إِلَيْكَ وَمَاوِّلَ إِلَى", [2, 4, 1])).toBeNull();
    // The last word cut off (إِلَيْنَا), so it looks like the إِلَىٰ further on in the same ayah.
    expect(say("قُولُوا آمَنَّا بِاللَّهِ وَمَا أُنْزِلَ إِلَيْ", [2, 136, 1])).toBeNull();
  });

  it("finds nothing in words that are in many ayahs, too few, or around a recitation", () => {
    expect(say("هُمُ الْخَاسِرُونَ يَا أَيُّهَا الَّذِينَ آمَنُوا", [2, 121, 14])).toBeNull();
    expect(say("كُنْتُمْ مُؤْمِنِينَ", [2, 94, 16])).toBeNull();
    expect(say("أَعُوذُ بِاللَّهِ مِنَ الشَّيْطَانِ الرَّجِيمِ بِسْمِ اللَّهِ الرَّحْمَٰنِ الرَّحِيمِ", [2, 120, 1])).toBeNull();
  });

  it("leaves words said again alone, also when another ayah begins the same", () => {
    // 2:11 said twice (2:13 begins with the same three words).
    expect(say("وَإِذَا قِيلَ لَهُمْ آمِوَإِذَا قِيلَ لَهُمْ لَا تُفْسِدُوا فِي الْأَرْضِ", [2, 11, 1])).toBeNull();
    // Going on as in 2:13 after that still counts.
    expect(say("وَإِذَا قِيلَ لَهُمْ وَإِذَا قِيلَ لَهُمْ آمِنُوا كَمَا آمَنَ", [2, 11, 1])).toMatch(/^2:11 word [1-4], into 2:13$/);
  });

  it("leaves going back on your own page alone, and going on past the end of a part", () => {
    // 2:123, which begins like 2:48.
    expect(say("وَاتَّقُوا يَوْمًا لَا تَجْزِي نَفْسٌ", [2, 125, 1])).toBeNull();
    expect(say("وَإِذْ جَعَلْنَا وَاتَّقُوا يَوْمًا لَا تَجْزِي نَفْسٌ", [2, 125, 1])).toBeNull();
    // (Going into another ayah before that still counts.)
    expect(say("وَإِذْ نَجَّيْنَاكُمْ مِنْ آلِ فِرْعَوْنَ وَاتَّقُوا يَوْمًا لَا تَجْزِي نَفْسٌ", [2, 124, 1])).toBe("2:124 word 2, into 2:49");
    // A part of 2:120 and 2:121, then 2:144 on: you go on with 2:122 first.
    const parts = [...through([q.indexOf(2, 120), q.indexOf(2, 121)]), ...through([q.indexOf(2, 144), q.indexOf(2, 145)])];
    expect(say("يَا بَنِي إِسْرَائِيلَ اذْكُرُوا نِعْمَتِيَ الَّتِي أَنْعَمْتُ عَلَيْكُمْ وَأَنِّي فَضَّلْتُكُمْ", [2, 144, 1], parts)).toBeNull();
  });

  it("takes the closest ayah when the words are in two", () => {
    const twice = "وَاتَّقُوا يَوْمًا لَا تَجْزِي نَفْسٌ"; // 2:48 and 2:123
    expect(say(twice, [2, 130, 1])).toBe("2:130 word 1, into 2:123");
    expect(say(twice, [2, 60, 1])).toBe("2:60 word 1, into 2:48");
  });

  it("works from what a phone writes too, when a word isn't right", () => {
    const page = wordsOf(quran, through(q.surahRange(114)));
    const found: string[] = [];
    const hear = (said: string) => {
      const h = new Hearing(page.words, known, () => page.words.length, {
        statuses: () => {},
        elsewhere: (heard, from) => {
          const m = mixUp(heard, from, page, mine, known);
          if (m) found.push(`${ref(page.ayahs[m.at])} into ${ref(m.ayah)}`);
          return m;
        },
      });
      h.hear(said);
      h.settle(true);
    };
    hear("قل أعوذ برب الناس ملك الناس");
    expect(found).toEqual([]);
    hear("قل أعوذ برب الفلق");
    expect(found).toEqual(["114:1 into 113:1"]);
  });
});
