# Hifz Tracker

A calm, local-first app for memorizing the Quran. You describe your goal (in a chat or a form), the planning engine turns it into a daily routine, and the app tracks your progress and revision strength.

- **Sabaq** (new), **sabqi** (last N days) and **manzil** (everything older, in a round) each day. **Start** on Today goes through them one part at a time: the text, Listen and Recite, then how it went. The open part is in the link (`?part=…`), so the phone's back button closes it and back from Recite returns to it. Both editions share this screen (`src/components/Today.tsx`).
- **The new portion keeps to pages** (`takePortion` in `src/core/plan/sequence.ts`): part of one page, or whole pages, never a page and a few ayahs of the next. Starting partway into a page, the day is the rest of that page. Only short surahs, going backwards, share a day across pages. After changing this rule, raise `RULES` in `src/lib/app.ts`: a day built by older rules then gets its new portion made again, if it isn't done yet.
- **Manzil is a round in mushaf order** (`roundOrder`, `roundSize` in `src/core/schedule/day.ts`): each older page comes once every manzil cycle (the days chosen in the plan), picking up after the last page that had its turn. With fewer pages than days that's one page a day; with more, the pages are spread evenly (some days one more). A page leaves sabqi into the round after its sabqi days, so a newly memorized page joins in its place in the mushaf. Ratings add come-backs on top of the round: Weak brings a page back the next day, Okay after 3 days; Strong leaves it to its next turn. Today says how.
- **A page in sabqi stays there until it's rated Strong**: rated Okay or Weak on its last sabqi day, it stays (`UNTIL_STRONG`) instead of moving to manzil. After a Weak new portion the next one is lighter. Overdue revision comes before new material.
- If you miss days, nothing piles up. You choose to shift the plan, take a catch-up day, or pause new material.
- **A day doesn't get much bigger than usual** (`limitDay` in `src/core/schedule/day.ts`): it can be as big as the plan's usual day (new portion, this week's sabqi pages, the round's turn) and one more, or as the days you usually do (the middle of your last two weeks' days with anything ticked), whichever is more. What's piled up past that (come-backs and pages kept in sabqi stay due until rated) waits for the next days, by priority: the new portion and this week's sabqi pages always, then weak pages (sabqi, then manzil), the round's turn, okay pages. Today says how many wait, and **Do them today** adds them. Catch-up days have no limit.
- Did more than your portion? Tap **I memorized further** under Sabaq and pick the last ayah you reached. It is recorded as memorized today, tomorrow continues after it, and the finish date moves earlier. Your daily amount stays the same.
- Weekly readings (e.g. Al-Kahf on Fridays) appear on Today that day under Reading: nothing to rate, no effect on revision or the finish date.
- Mushaf map (604 pages), progress by juz and surah, streaks, heatmap, JSON backup. Progress shows what today added (+5 ayahs).
- A reward for finishing the day: the last part sets off a small celebration, and the day's card shows what it added, any surah, juz, round number or streak milestone reached (3, 7, 14, 30… days) and how far the next one is. Each finished day earns the next of 30 ayahs about the Quran (`src/lib/encourage.ts`), kept in **Your collection** on Progress.
- **Your week** (`/checkin/`): ayahs learned, whole pages, revision and study days compared with the week before, what you finished, how revision went, and a few honest words on what might help. Today points to it once a week; the assistant's suggestions come on top where it's available.
- The Quran tab lists the surahs and the 30 juz (where each starts, its pages and opening words), each with a ring for how much you've memorized, and picks up where you left off.

**AI proposes, the engine computes, you approve.** The assistant (Claude) only ever returns a validated `PlanConfig` patch and never a schedule or Quran text. The deterministic engine computes the schedule and the numbers, and nothing changes until you tap Accept.

## Run it locally (everything, including AI)

```bash
pnpm install
cp .env.example .env.local   # then put your ANTHROPIC_API_KEY in it
pnpm dev                     # http://localhost:3000
```

Without a key the app still works: the AI screens show a friendly message and point you to the manual form.

## Sign-in and sync (optional)

People can make an account (email and password) to keep their progress in their account and use it on several devices. Without signing in, everything stays in the browser as before.

How it works: the whole local database is stored as one private row per account in Supabase (`hifz_snapshots`, only readable by its owner). Every change uploads a few seconds later; opening the app or coming back to it downloads newer progress. Each upload carries a revision number, so two devices can't silently overwrite each other: if both changed, the app asks which progress to keep.

One-time setup (Hifz Tracker has its own Supabase project):

1. Supabase → SQL Editor: run `supabase/schema.sql`, then `supabase/delete-account.sql` (lets people delete their own account in Settings). `supabase/recitations.sql` lets people share recordings of their recitations (see Listen and Recite).
2. Authentication → Sign In / Providers → Email: keep it enabled. **Confirm email** is off on the hosted app, so people can start right away. With it on, new accounts first get a confirmation email (its link can be opened on any device), which needs your own SMTP, see below.
3. Authentication → URL Configuration: Site URL `https://abdoahmed07.github.io/sides/hifz/`; Redirect URLs `http://localhost:3000/**`, `http://localhost:3100/**` and `https://abdoahmed07.github.io/sides/hifz/**`.
4. Locally: put the project URL and anon key (Project Settings → API) in `.env.local` as `NEXT_PUBLIC_SUPABASE_URL` and `NEXT_PUBLIC_SUPABASE_ANON_KEY`, then restart `pnpm dev`.
5. For the Pages build: add the same two values as repository variables `HIFZ_SUPABASE_URL` and `HIFZ_SUPABASE_ANON_KEY` (GitHub → Settings → Secrets and variables → Actions → Variables).

**Emails need your own SMTP** (Authentication → Emails). Supabase's own sender only writes to the project's team, so without it nobody else gets the "Forgot password?" email; the app then says so and points to the contact page.

## Listen and Recite

Every portion's text sheet has a player (`src/components/Listen.tsx`): **Listen** (straight through), **Repeat after** (one ayah, then it waits for you; no timers) and **Link** (ayah 1, 1–2, 1–3…), with Alafasy, Abdul Basit and Al-Husary from EveryAyah (everyayah.com, one MP3 per ayah). Ayahs play back to back with no pause between them: the next two are downloaded ahead (`prefetch` in `src/audio/recitation.ts`, EveryAyah allows it with CORS), and two players take turns, the next ayah loaded in one while the other plays, so it starts the moment the one before ends. It only stops at the end, or where Repeat after and Link wait for you.

**The text is the mushaf's pages** (`src/components/Mushaf.tsx`, `src/core/quran/mushaf.ts`) in Read, Listen and Recite: each page whole, its 15 lines with the same words on each as the printed Madinah Mushaf, the surah names and basmalas where they are, the font sized so the longest line fits the screen and every line spread edge to edge. Ayahs that aren't part of the portion are shown faintly; hiding the text (Listen, Recite) turns words into bars of the same width, so the page keeps its shape.

**Recite** checks a recitation word by word, like Tarteel. It has one big button: **Start**, then **Finish**, with **Hint** beside it while you recite. Said to the end, it finishes by itself, right after you pause. The result is one line (how many mistakes, if any; and which ayahs, if you didn't recite them all) and two buttons: **Done**, and the one other thing you may want: **Practise** what went wrong, go on to the next page, surah or juz, or recite it again. After a part of today, Done saves it and opens the next part. Everything else is in the ⋯ menu at the top: **Start again** (drops what was heard, back to where you started), **Show the text** (the words still to come show faintly, your place highlighted; the result then says the text was shown), whether it marks mistakes, and, in the result, the details.

If no new word comes for 6 seconds, a line says what to tap if you're stuck, or done. If nothing of the page was heard at all there's no result: it asks if this is the right page. When something takes the microphone (a call), what you said until then counts, and the button says **Continue**.

- **A Quran model on the phone** (`ear.ts`, `phone-speech.ts`, `letters.ts`): [quran-asr-small](https://huggingface.co/Abdou/quran-asr-small) by Abdou (MIT licence), taught nothing but Quran recitation, run on the phone's own processor by ONNX Runtime Web in a worker. Opening Recite fetches it once from Hugging Face (36 MB: this exact version, checked by its SHA-256, kept in the `hifz-ear` cache), and a line says how far it is. After that it works offline, in Firefox too, and no sound leaves the phone. It writes the letters it hears, 25 moments a second, and those are lined up with the page's letters. While you recite it keeps hearing the last 4 seconds; at a pause, words that are still unclear are heard once more on their own. Tested on 357 ayahs said right by ordinary people from many countries: 5 of 1,325 words were flagged. On 16 pages by a professional reciter: none of 2,103, where phone dictation gets one in five wrong. It takes about 110 MB of memory.
- **Phone recognition**, when that model can't be used: it isn't there within 20 seconds, the phone takes over 0.3 s for each second of sound, or starting it closed the page last time (then not for a week). With data saving on, it isn't fetched. (Chrome, Edge, Safari, Samsung Internet; Firefox has none.) The browser's own speech recognition (Web Speech API, `ar-SA`; Google on Android/Chrome, Apple on iPhone/Safari), in `src/recite/webspeech.ts`. Nothing to download, it streams words back while you speak, and it copes with all kinds of voices. Like voice typing, the audio goes to Google or Apple. Browsers differ (Chrome sends pieces marked final; Android and iPhone send one growing result, and iPhone may never mark it final), so results are assembled into one running text. When the text stops changing for a moment (or the browser marks it final) you've paused, and what you said is settled, a wrong word you stopped on included. `follow.ts` keeps track of where you are: you can start anywhere in the portion (Ayat al-Kursi in a whole Al-Baqarah: the first words you say are looked up, listening on while they fit more than one place, as with يا أيها الذين آمنوا or Ash-Shu'ara's repeated ayahs), skip ahead (the words in between are skipped, even across Ar-Rahman's refrain) or go back to repeat yourself (not a mistake). Reciting on without a pause, older words are settled as you go, so each word costs the same to check however long you recite. Reciting freely (from the Quran tab), the result counts the stretch you recited; a portion you were given counts whole. Sessions that end are restarted; if it can't run (blocked, dictation off, some installed iPhone apps), the app says why.
Reciting shows one mushaf page at a time: before you start you can turn to the page you want to start on, and while you recite the page turns by itself; finding where you are only looks as far as the next page, so a phrase that comes again much later can't pull you there. The opening letters of a surah (الٓمٓ, حمٓ…), recited as long drawn-out letter names that phones hear badly, count as said once the words after them are heard, and whatever the phone writes for them counts too (ألف لا ميم, just ألف, or a sound-alike like علم), unless it spells another surah's letters (ألف لام را where الٓمٓ is). A guess like that on its own doesn't decide where you started. From real iPhone recordings: it writes the alif of ألف لام ميم as the number 1000 (numbers in digits are read as words), a word's last vowel joined to the next as ة (لا ريبة فيه for لَا رَيْبَ فِيهِ, which counts), and after a pause may miss the first sound, so the first word then counts without its و. Its misspellings of the right word count too, when they're no word of the Quran: letters that sound alike (خطم for خَتَمَ), a word split in two (تنظر هم, ومن ما), the ending cut off on the word you stop on (مصلح for مُصْلِحُونَ); and "ال" after tanween (عذاب الأليم) and a left-out ة (الضلال). Another word of the Quran is still a mistake. The phone also changes its mind as you go (a guess, then its final version): a word it ever wrote right stays right, and when it rewrites words already settled, they're checked again (only ever turning right). A recitation left without finishing (you left the screen or closed the app) keeps its recording, offered on the recite screen next time. A pause only settles what you said after 1.8 s, long enough for a drawn-out word (madd), and if the phone corrects itself after that, a word marked wrong becomes right. The ring around the button shows the real level (on a decibel scale, so a quiet voice moves it too). With phone recognition it listens alongside only on computers: phones let one thing use the microphone at a time, so there the ring follows the words as they're heard instead. Going on after a pause starts a new recognition session, and one still ending (an iPhone can be slow to) is let go of first, so its last words can't mix in; if the recognition doesn't start after a tap, the app says so after a few seconds rather than looking like it's listening. **Waiting instead of marking mistakes (the default).** Phones mishear, and a word marked wrong that you said right is worse than one you say again, so by default the app doesn't mark mistakes: a word not heard right stays hidden, waiting, and saying it again shows it; if you go on and a later word is heard right, it shows in grey as "not heard" (counted as half a mistake for the suggested rating). If the phone keeps writing a word you said as something else, the line above the button says it didn't catch that word and offers **I said it right**: the word counts, you go on, and what the phone wrote there is remembered (as below). **Mark mistakes** in the ⋯ menu switches to marking them (kept per device). **Teaching it your phone's spellings.** A phone stumbles on the same words in the same places with the same voice. Tapping a grey (or red) word on the result screen to say you said it right remembers what the phone wrote there (`heard-as.ts`, on the device), and from then on that spelling counts at that place, and only there. What shows (`reveal.ts`): words are revealed strictly in order, a live mistake shows once two right words follow it, and the last heard word only when it's (almost) exact, since it may be cut off. When you pause, a mistake you stopped on shows too (a word that may be the start of the next one, like the يا of يا أيها, waits for the rest). How it judges (`match.ts`, `ReciteCheck.tsx`): heard words are aligned to the Uthmani text (folded to one spelling, fuzzy edit distance; both spellings of small-alef words count, إِلَـٰهِ = إله and مَـٰلِكِ = مالك; one heard word may match two written ones or the reverse, as with يَٰٓأَيُّهَا = "يا أيها"; on a tie, a repeated word like الناس goes with its first place). Phone recognition writes real words, so it's checked strictly (`known`: every word of the Quran): a heard word counts only when it's the same word in some spelling (hamza, small alef, silent letters, the alef of tanween, يا written apart, opening letters said by name as in ألف لام ميم), and another word of the Quran (الرحيم for الرحمن, تعلمون for يعلمون) is a mistake. Checked against Tanzil's plain-spelling text of the whole Quran: a correct recitation gets 5 of 77,433 words flagged, and 99% of similar-word slips put in on purpose are caught. It checks words, not tajweed, and can mishear; people can tap a word in the result to correct it: a red one they said right, or one they got wrong that it missed (tapping again takes it back). A last word or two that weren't heard count as left out, and can be tapped too. The rating is only suggested: it's saved with Done, and "change" next to it picks another. In development, `window.__recite` in the browser console logs every check.

**The words you got wrong come back.** When you finish, the words you said wrong, left out or needed a hint for are remembered (`src/recite/missed.ts`, with the rest of your data, so in the backup too). Next time their page is open they're marked in red: underlined in Read and Listen, a red bar in Recite. A word is let go of once you say it right on another day; right after the mistake, it proves little. When mistakes aren't being marked, only words you needed a hint for are remembered.

**Going from one ayah into another that's like it** (2:120, then on as in 2:145) is noticed from what was heard: three words or more in a row that are in another ayah you've memorized, and not all of them where you are (`src/recite/mixed.ts`). An ayah close by is the likely one. One further away has to be clear from the words: an ending many ayahs share (فأولئك هم الظالمون) doesn't count. Nor does saying your own words again, going back on the same page, or the basmala. The word where you left the page is the mistake. On the Mac edition it's the only one: nothing more is marked until you're back on the page. In the result's details (⋯), the ayah shows ↔ and the number of the one you went into; tap it to hear that one. In 170 phrases of real recitations it found the 13 places where this happened, and nothing else.

**Practise n ayahs**, in the result when something went wrong: first you hear the ayahs you got something wrong in, each followed by the one you mixed it up with. Then you recite them, not on their own but with the ayahs around them, about half a page in each place, one place right after the other (`src/recite/practice.ts`). The first words of a place are given, except one you missed. Done after that saves the whole page's result as well; the arrow back shows it again.

**Test me** (`/read/?test=1`: on the Quran tab, and at the bottom of Today) gives the first words of a random ayah you've memorized, and you carry on for about half a page. The page, the surah and the ayah numbers show when you finish. `src/recite/spot.ts` picks it: ayahs that begin alike get more words (up to 6), ones that can't be told apart aren't asked, and each page is asked once before any comes again. About half the time it's a place with a word you got wrong last time.

**Long stops** (with a Quran model, which hears when your voice starts and stops): a word you got right, but only after 3 seconds or more of silence, gets a soft yellow background in the result. A surah's first word doesn't: the basmala comes before it.

**The suggested rating** (`suggestRating` in `match.ts`): Strong allows one mistake a page (about 120 words; none on less than half a page) and two long stops. Anyone slips once on a page they know well, and about one word in a hundred is marked though it was said right. Marked words next to each other are one mistake, a longer stretch one for every 5 words, and a hint counts as one too. Up to one mistake in 25 words is Okay, more is Weak. When it isn't Strong, "change" says why.

**Reciting quietly, in public** (only the Mac edition). The model hears every phrase 1.2 times slower: it learned from slow recitation, and at everyday speed it misses letters, most of all quiet ones. How far off a word may be depends on how clearly the model hears you: strict when it's sure, easier when you murmur or others talk. A phrase counts as the page's when it's clearly likelier as your next words than as any other words of the page, so a murmured one still counts, and other voices and noises mostly don't. And where the phone has filtered out the background, the microphone takes even a murmur for your voice. From 17 real recitations (1,608 words): at normal loudness 23 of 1,006 words were marked, and 22 of those really were said differently; said quietly on a phone, 15 of 602, about 5 of them really. When the model was unsure in your last four phrases, a line asks you to hold the microphone closer. The ring around the button can't tell: it only shows that there is sound. A test since 13 December 2026: on a phone, every other recitation uses the microphone without the phone's filter for calls. The filter takes out a room full of people, but also high and soft sounds, which is where ح, س and ه are. Which one it was is kept with each phrase, to find out which hears you better.

**Recordings, for fixing what goes wrong.** Every recitation is recorded (`src/recite/record.ts`): what the phone's recognition wrote and when, the microphone level and what the app decided; never sound. After a recitation, **⋯ → Details → Save a recording** saves it (on a phone through the share sheet, e.g. AirDrop to a computer). While developing (`pnpm dev`), each finished recording is also saved in `recordings/` (git-ignored) by `/api/recordings`. The Mac edition keeps it in `~/.hifz/heard`, next to the sound of its phrases, with what was marked and what you then tapped as right or wrong (`/api/hear`): that shows where the checking was wrong. A recording can be replayed in the app with a stand-in recognizer that sends the same results at the same moments, to see exactly what the app made of them and to check a fix. `pnpm bench:replay <recording.json>` replays one through the app's logic in a second (`src/recite/hearing.ts`, the part of the recite screen that follows what the phone writes), listing every word flagged.

**Shared recitations, for making it hear everyone better.** The first time someone opens Recite, the app asks if recordings of their recitations may be sent to us (`src/components/Share.tsx`, `src/recite/share.ts`). Without a yes nothing is sent. With one, phrases go to Supabase while they recite: each one with an unclear word, and one in five of the others, with what was heard, how it went and the words they tapped as right. The sound is packed to a quarter of its size (`pack.ts`). No name, email or account goes along, only a random number made on their phone, and phrases that aren't the page's (people talking) aren't sent. **Stop and delete them** in Settings deletes all they sent. To switch it on, run `supabase/recitations.sql`; until then nobody is asked. The database takes 250 MB of them at most, because the free plan stops the whole app at 500 MB. So run `pnpm recitations` now and then, at least once a month: it moves them to `~/.hifz/shared` on your Mac, as WAV files, and deletes there what people took back, as the privacy page promises.

**The recognition bench (`bench/`, see `bench/README.md`).** Instead of reciting every page to find what goes wrong, professional recitations of 74 pages from all over the Quran go through a speech recognizer and the app's own logic: recited right (every word flagged is a false mistake), with an ayah skipped, and with a look-alike ayah said in place of the right one. Apple's recognizer (iPhone dictation, run on a Mac) gets about one word in five wrong on them, which no matching can make up for (words it never writes, other words of the Quran). Every change to the matching is checked against all of it, and against the whole Quran's text, in a minute.

## Install as an app

The app can be installed from the browser (no app store): iPhone → Share → **Add to Home Screen**; Android/Chrome → **Install app**. Settings shows the right steps for each device. On an iPhone, iPad or Mac (Safari) the installed app starts empty, because Apple keeps its storage apart from Safari's: signing in there brings the progress along, and Settings says so before you install.

Installed, it opens full screen and works offline: on the first visit `public/sw.js` saves every page with its scripts, styles and fonts. Pages come from the network first, so updates arrive when online; if the connection takes more than 4 seconds, the saved page opens. After changing which pages there are, update the list in `sw.js`. `src/app/manifest.ts` gives the name, colours and icons. The worker is off during `pnpm dev`.

iOS 27 blurs the top lines of an installed app, under the clock, unless something plain is fixed there: that's what `.under-clock` in `globals.css` is for.

The logo is the ۞ Rub el Hizb with a progress ring. `python3 scripts/make-icons.py` redraws every icon and the picture shown when someone shares the link (needs Pillow).

## Hosting on Vercel (everything, including AI, for everyone)

The full app (with the AI route) runs on Vercel's free Hobby plan. Every assistant message is billed to your Anthropic key, so on the hosted app the AI only works for **signed-in** people, with a **daily limit per account** (`AI_DAILY_LIMIT`, default 30) and at most 20 messages in 10 minutes. `pnpm dev` skips the sign-in and the daily limit unless you set `AI_REQUIRE_SIGN_IN=1`. Accounts need no confirmed email, so someone could make several: the spend limit in step 6 is what protects your money.

One-time setup:

1. Supabase → SQL Editor: run `supabase/ai-usage.sql` (the daily counter).
2. vercel.com → Add New → Project → import the `sides` repo. **Root Directory: `HifzTracker`** (framework: Next.js; the build command stays `pnpm build`).
3. Environment variables (Project → Settings → Environment Variables):
   - `ANTHROPIC_API_KEY`, `ANTHROPIC_MODEL` (e.g. `claude-haiku-5-5`)
   - `NEXT_PUBLIC_SUPABASE_URL`, `NEXT_PUBLIC_SUPABASE_ANON_KEY`
   - optional: `AI_DAILY_LIMIT`
4. Deploy. Every push to `main` deploys again.
5. Supabase → Authentication → URL Configuration: Site URL = the Vercel address; add `https://<your-app>.vercel.app/**` to Redirect URLs.
6. Anthropic console → set a monthly spend limit.
7. GitHub → repo variable `HIFZ_APP_URL` = the Vercel address (no trailing slash). The old Pages address then sends people with nothing saved straight there, and asks people with progress to sign in first so it comes with them.

## GitHub Pages build (no server, no AI)

```bash
pnpm build:pages             # static export in ./out, served under /sides/hifz
```

The repo's Pages workflow builds this on every push to `main` that touches `HifzTracker/`. The AI route is left out of this build (files named `*.server.ts` are only included in the local build; see `next.config.ts`), and the UI hides the chat. To move data between your computer and your phone, sign in on both (or use **Settings → Export / Import JSON**).

## Scripts

| Command | What it does |
|---|---|
| `pnpm test` | Vitest: engine, schedule, missed days, stats, patches, AI-output validation, recite matching, mushaf pages, translations |
| `pnpm fetch:quran` | Re-downloads the Quran data from Quran.com API v4 and re-derives the layout/text files (rarely needed) |
| `pnpm fetch:lines` | Re-downloads where each word sits on its mushaf page (`data/quran-lines.json`, rarely needed) |
| `pnpm lint` | ESLint |
| `pnpm bench:audio`, `bench:hear apple`, `bench` | The recognition bench: download recitations, run Apple's recognizer on them, score the matching (`bench/README.md`) |
| `pnpm bench:replay <recording.json>` | Replays a saved recitation recording through the recite logic |
| `pnpm recitations` | Moves the recitations people shared from Supabase to `~/.hifz/shared`, and deletes what they took back (needs `SUPABASE_SECRET_KEY` in `.env.local`) |

## Quran data

`data/quran.json` is fetched once by `scripts/fetch-quran.ts` from the Quran.com API v4: Uthmani text, juz, and the Madinah Mushaf page and line of every ayah (604 pages, 15 lines). The script checks there are 6,236 ayahs, 604 pages and the right count per surah before writing, and stores a SHA-256 checksum. `quran-layout.json` (numbers only, used by the engine) and `quran-text.json` (loaded only when you open a portion) are derived from it. `quran-lines.json` (`scripts/fetch-lines.ts`, same source) says how many words of each ayah are on each line of its page, for drawing the pages as printed; the script matches every word of the API's to the stored text (by its letters: the API writes a few marks differently) and checks each ayah ends on the line the layout says. No Quran text is written by hand or by AI.

## Layout

```
src/core/        pure logic, no React/DB/AI: dates, Quran index and mushaf pages, plan schema + patches,
                 engine (forecast, alternatives), schedule (daily plan, manzil round), srs, missed days, stats
src/recite/      Recite: the phone's own Quran model or its speech recognition, following what's heard, matching, recordings, sharing
src/audio/       Listen: EveryAyah audio, what to play next, downloading ahead
src/components/  the screens' parts (Today, mushaf pages, Listen, Recite…)
src/app/         pages: Today, Quran, Progress, Plan, Settings, Adjust, Check-in, Onboarding, Guide
src/app/api/     plan-assistant (the AI), recordings (saves recitation recordings during pnpm dev only)
src/ai/          server-only: system-prompt.md, Zod schemas, validation, Claude client, rate limit
src/data/        Repo interface + Dexie (IndexedDB) implementation + React hooks
src/sync/        sign-in and sync with Supabase
src/i18n/        English, Swedish and Arabic
src/lib/app.ts   glue between storage, core and UI (atomic commits)
scripts/         one-time Quran data downloads, icons, fetching shared recitations
bench/           the recognition bench (see bench/README.md)
tests/           Vitest suites
```

## AI details

- Model: `ANTHROPIC_MODEL` (default `claude-opus-5-5`; `claude-haiku-5-5` is much cheaper and fine for this). The key stays on the server.
- Structured output (`output_config.format`) generated from the Zod schemas. Every reply is re-validated with strict Zod (bounds, no unknown fields, no Arabic script) and retried once with the validation error. Server-side refusal fallbacks are on.
- The model has one tool, `preview_plan`, which runs the deterministic engine on the server for a candidate change and returns the real numbers (finish date, minutes per day, lines per day needed to finish by a target date, alternatives). Its reply may only use numbers from those results or from your own words; anything else is rejected and retried.
- The proposal card lists **what changes**, generated from the patch itself (not from the AI's wording), above the before/after table.
- Your daily amount wins: if you say "a page a day", the plan is a page a day, and the time per day is shown as information (with a smaller amount offered as an option if it is more than the time you set). Only a target date that can't be met marks the plan as not realistic; then the preview shows up to 3 engine-computed alternatives (keep your time, keep your deadline, study every day, move the deadline). If a plan finishes well before your target date, it also offers to spread it out to finish by that date.
- Abuse protection: 4,000 characters per message, 120 KB request bodies, 20 requests per 10 minutes per IP.
- Privacy: only your message, your plan settings and aggregate numbers are sent to the AI. If you sign in, your progress is stored in your own Supabase row.
