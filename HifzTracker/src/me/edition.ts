/**
 * The dashboard edition: the build the dashboard on the Mac shows (HIFZ_BASE_PATH, see next.config.ts).
 * It's just for me: a different Today, no tab bar, no guide or help, same plan, data and sign-in.
 */
export const MINE = process.env.NEXT_PUBLIC_EDITION === "dashboard";
