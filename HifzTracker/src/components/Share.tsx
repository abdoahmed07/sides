"use client";
import { useEffect, useState, useSyncExternalStore } from "react";
import { t } from "@/i18n";
import { useLang } from "@/i18n/react";
import { canShare, onAnswer, sharing, startSharing, stopSharing } from "@/recite/share";
import { Rich } from "./Language";
import { Button } from "./ui";

/** Whether they share their recitations (null: not asked yet), and whether they can from here. */
function useSharing() {
  useLang();
  const on = useSyncExternalStore(onAnswer, sharing, () => null);
  const [can, setCan] = useState(false);
  useEffect(() => void canShare().then(setCan), []);
  return { on, can };
}

/** What they say yes to: the same words wherever it's asked. */
function About() {
  return (
    <div className="space-y-1.5 leading-relaxed text-muted">
      <p>
        <Rich
          text={t(
            "If you say yes, recordings of your recitations are sent to us from now on, to find what the app hears wrong and teach it. Your name and email aren't on them, and nobody else gets them. You can stop and delete them any time in Settings. [Read more](/privacy/)",
          )}
        />
      </p>
      <p>{t("Under 16? Ask a parent first.")}</p>
    </div>
  );
}

/** Asked once, when they first open Recite. It lies over the page, so nothing moves when it's answered. */
export function ShareQuestion() {
  const { on, can } = useSharing();
  if (!can || on !== null) return null;
  return (
    <section className="absolute inset-x-2 bottom-full z-10 mb-2 space-y-3 rounded-2xl border border-border bg-surface p-4 text-sm shadow-lg">
      <h2 className="font-semibold">{t("Help the app hear everyone better?")}</h2>
      <About />
      <div className="grid grid-cols-2 gap-2">
        <Button onClick={startSharing}>{t("Yes, share them")}</Button>
        <Button onClick={() => void stopSharing()}>{t("No")}</Button>
      </div>
    </section>
  );
}

/** The same answer in Settings, to change. */
export function ShareSetting() {
  const { on, can } = useSharing();
  const [busy, setBusy] = useState(false);
  const [said, setSaid] = useState<"stopped" | "failed" | null>(null);
  if (!can && !on) return null;
  const stop = async () => {
    setBusy(true);
    await stopSharing().then(
      () => setSaid("stopped"),
      () => setSaid("failed"),
    );
    setBusy(false);
  };
  return (
    <details className="group rounded-xl bg-surface-2 px-3 py-2 text-sm">
      <summary className="cursor-pointer font-medium">{on ? t("The recordings you share") : t("Help the app hear everyone better?")}</summary>
      <div className="mt-2 space-y-3">
        {on ? (
          <>
            <p className="leading-relaxed text-muted">
              <Rich text={t("You share recordings of your recitations with us. Thank you! [Read more](/privacy/)")} />
            </p>
            <Button disabled={busy} onClick={() => void stop()}>
              {t("Stop and delete them")}
            </Button>
          </>
        ) : (
          <>
            <About />
            <Button
              onClick={() => {
                setSaid(null);
                startSharing();
              }}
            >
              {t("Yes, share them")}
            </Button>
          </>
        )}
        {said && (
          <p role="status" className={said === "failed" ? "text-danger" : "text-muted"}>
            {said === "failed" ? t("Couldn't reach the server. Check your internet connection and try again.") : t("Stopped. Everything you sent is being deleted.")}
          </p>
        )}
      </div>
    </details>
  );
}
