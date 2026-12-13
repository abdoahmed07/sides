/**
 * The dashboard edition: the build the dashboard on the Mac shows (HIFZ_BASE_PATH, see next.config.ts).
 * It's just for me: no tab bar (Today links to the other pages), no guide or help. Same Today, plan, data
 * and sign-in as the public app.
 */
export const MINE = process.env.NEXT_PUBLIC_EDITION === "dashboard";
