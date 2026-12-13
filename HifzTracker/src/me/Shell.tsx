"use client";
import Link from "next/link";
import { usePathname } from "next/navigation";
import { t } from "@/i18n";
import { useLang } from "@/i18n/react";

/**
 * The frame of the dashboard edition. Today has the whole screen. Any other page (the Quran,
 * progress, plan, settings) gets a back button to Today instead of a tab bar.
 */
export function Shell({ children }: { children: React.ReactNode }) {
  const path = usePathname();
  useLang();
  const home = path === "/" || path === "";
  return (
    <div className="mx-auto flex min-h-dvh max-w-xl flex-col px-4 pb-[calc(2.5rem+var(--safe-b))]">
      {!home && (
        <header className="sticky top-0 z-30 -mx-4 mb-3 flex h-12 items-center border-b border-border bg-bg px-2">
          <Link href="/" className="flex items-center gap-1 rounded-lg px-2 py-1.5 text-[15px] font-medium text-accent hover:bg-surface-2">
            <svg viewBox="0 0 24 24" className="h-5 w-5 rtl:rotate-180" fill="none" stroke="currentColor" strokeWidth={2.2} strokeLinecap="round" strokeLinejoin="round" aria-hidden>
              <path d="M15 5l-7 7 7 7" />
            </svg>
            {t("Today")}
          </Link>
        </header>
      )}
      <main className={`flex-1 ${home ? "pt-[calc(1rem+var(--safe-t))]" : "pt-1"}`}>{children}</main>
    </div>
  );
}
