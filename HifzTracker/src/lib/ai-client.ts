"use client";
import type { AssistantRequest, AssistantResponse } from "@/ai/schemas";
import { accessToken } from "@/sync/sync";
import { t, tx } from "@/i18n";

export const AI_ENABLED = process.env.NEXT_PUBLIC_AI_ENABLED === "1";
/** The hosted app only lets signed-in people use the assistant. */
export const AI_NEEDS_SIGN_IN = process.env.NEXT_PUBLIC_AI_REQUIRES_SIGN_IN === "1";
const BASE = process.env.NEXT_PUBLIC_BASE_PATH ?? "";

const FRIENDLY: Record<string, string> = {
  timeout: tx("The assistant is taking too long. Try again, or edit the plan by hand."),
  rate_limited: tx("You've sent a lot of requests. Give it a few minutes, or edit the plan by hand."),
  upstream_rate_limited: tx("The AI service is busy. Try again shortly, or edit the plan by hand."),
  invalid_output: tx("The assistant gave an answer the app couldn't use, so nothing was changed. Try rephrasing, or edit by hand."),
  refused: tx("The assistant couldn't help with that. You can edit the plan by hand."),
  too_long: tx("That message is too long. Try something shorter."),
  network: tx("Couldn't reach the assistant. Check your internet connection, or edit the plan by hand."),
  sign_in_required: tx("Sign in (Settings → Your account) to use the assistant. You can still edit the plan by hand."),
  daily_limit: tx("You've used up today's messages to the assistant. You get new ones tomorrow. You can still edit the plan by hand."),
};
/** Anything else that's wrong on the server (no API key, no money left on it, the AI down). */
const NOT_WORKING = tx("The assistant isn't working right now. Try again later, or edit the plan by hand.");

export async function askAssistant(req: AssistantRequest, timeoutMs = 180_000): Promise<AssistantResponse> {
  if (!AI_ENABLED) return { ok: false, error: { code: "not_configured", message: t("AI is only available when running the app locally.") } };
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), timeoutMs);
  try {
    const token = await accessToken();
    const res = await fetch(`${BASE}/api/plan-assistant`, {
      method: "POST",
      headers: { "content-type": "application/json", ...(token ? { authorization: `Bearer ${token}` } : {}) },
      body: JSON.stringify(req),
      signal: ctrl.signal,
    });
    const json = (await res.json().catch(() => null)) as AssistantResponse | null;
    if (!json) return { ok: false, error: { code: "upstream_error", message: t(FRIENDLY.network) } };
    if (!json.ok) {
      console.warn("The assistant:", json.error.message);
      return { ok: false, error: { code: json.error.code, message: t(FRIENDLY[json.error.code] ?? NOT_WORKING) } };
    }
    return json;
  } catch (e) {
    const timeout = (e as Error).name === "AbortError";
    return { ok: false, error: { code: timeout ? "timeout" : "upstream_error", message: t(timeout ? FRIENDLY.timeout : FRIENDLY.network) } };
  } finally {
    clearTimeout(timer);
  }
}
