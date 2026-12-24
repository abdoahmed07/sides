/**
 * Moves the recitations people shared (supabase/recitations.sql) from the database, which has little room, to
 * ~/.hifz/shared on this Mac: a folder for each person (a random number), with every phrase as a WAV file, what the app
 * heard in it, and how the recitation went (.marks.json: what was marked, and what they then tapped as right). What
 * people took back is deleted here too.
 *
 *   pnpm recitations        at least once a month: the privacy page promises that for what's taken back
 *
 * It needs the project's secret key (Supabase → Project Settings → API Keys) as SUPABASE_SECRET_KEY in .env.local. That
 * key opens everything in the database: only ever on this Mac, never in the app or on Vercel.
 */
import { mkdirSync, rmSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";
import { createClient } from "@supabase/supabase-js";
import { unpack } from "../src/recite/pack";
import { wav } from "../src/recite/wav";

type Row = { who: string; started: string; part: number; about: object; sound: string | null };

const INTO = process.env.HIFZ_SHARED_DIR ?? join(homedir(), ".hifz/shared");

async function main() {
  process.loadEnvFile(".env.local");
  const { NEXT_PUBLIC_SUPABASE_URL: url, SUPABASE_SECRET_KEY: key } = process.env;
  if (!url || !key) throw new Error("Put SUPABASE_SECRET_KEY in .env.local first (see the top of scripts/recitations.ts).");
  const db = createClient(url, key, { auth: { persistSession: false } });

  const gone = await db.from("hifz_sharers").select("who").not("gone", "is", null).order("gone", { ascending: false });
  if (gone.error) throw gone.error;
  for (const { who } of gone.data) rmSync(join(INTO, who), { recursive: true, force: true });

  let moved = 0;
  for (;;) {
    const { data, error } = await db.from("hifz_recitations").select("who, started, part, about, sound").order("sent").limit(50).returns<Row[]>();
    if (error) throw error;
    if (!data.length) break;
    for (const { who, started, part, about, sound } of data) {
      mkdirSync(join(INTO, who), { recursive: true });
      const name = join(INTO, who, new Date(started).toISOString().replace(/[:.]/g, "-"));
      const phrase = `${name}-${String(part).padStart(3, "0")}`;
      writeFileSync(part ? `${phrase}.json` : `${name}.marks.json`, JSON.stringify(about));
      if (sound) writeFileSync(`${phrase}.wav`, new Uint8Array(wav(unpack(Buffer.from(sound.slice(2), "hex")))));
      // Only gone there once it's here.
      const { error } = await db.from("hifz_recitations").delete().match({ who, started, part });
      if (error) throw error;
      if (part) moved++;
    }
  }
  console.log(`${moved} new phrases in ${INTO}. What ${gone.data.length} people took back is deleted.`);
}

main().catch((e: { message: string }) => {
  console.error(e.message);
  process.exit(1);
});
