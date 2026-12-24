import type { Metadata, Viewport } from "next";
import { Geist, Noto_Sans_Arabic, Scheherazade_New } from "next/font/google";
import "./globals.css";
import { Nav } from "@/components/Nav";
import { SyncBanner } from "@/components/Account";
import { MovedBanner } from "@/components/Moved";
import { ServiceWorker } from "@/components/ServiceWorker";
import { StorageCheck } from "@/components/StorageCheck";
import { LanguageStarter, languageScript } from "@/components/Language";
import { HelpFooter } from "@/components/Contact";
import { MINE } from "@/me/edition";
import { Shell } from "@/me/Shell";

const geistSans = Geist({ variable: "--font-geist-sans", subsets: ["latin"] });
// The Quran text: its marks sit close to their letters, and it has every sign of the Uthmani script.
const quranFont = Scheherazade_New({ variable: "--font-quran-text", weight: "400", subsets: ["arabic"] });
// The interface in Arabic (Geist has no Arabic letters). Not loaded ahead: most people never need it.
const notoArabic = Noto_Sans_Arabic({ variable: "--font-noto-arabic", subsets: ["arabic"], preload: false });

export const metadata: Metadata = {
  title: "Hifz Tracker",
  description: "Plan, memorize and revise the Quran at a sustainable pace.",
  applicationName: "Hifz Tracker",
  // What a link to the app looks like in a chat (the picture is opengraph-image.png).
  openGraph: { title: "Hifz Tracker", description: "Plan, memorize and revise the Quran at a sustainable pace.", siteName: "Hifz Tracker", type: "website" },
  twitter: { card: "summary_large_image" },
  // iPhone: "Add to Home Screen" opens it full screen, named "Hifz".
  appleWebApp: { capable: true, title: "Hifz", statusBarStyle: "default" },
};

export const viewport: Viewport = {
  width: "device-width",
  initialScale: 1,
  // Use the whole screen; what's at its edges keeps clear of the clock and the home bar (--safe-t and --safe-b).
  viewportFit: "cover",
  themeColor: [
    { media: "(prefers-color-scheme: light)", color: "#f7f5f0" },
    { media: "(prefers-color-scheme: dark)", color: "#121614" },
  ],
};

// Applies the saved theme before paint to avoid a flash, and again when the device changes between light and dark
// (many phones do at sunset, with the app still open).
const themeScript = `(function(){try{var m=matchMedia('(prefers-color-scheme: dark)');var set=function(){var t=localStorage.getItem('hifz:theme')||'system';document.documentElement.classList.toggle('dark',t==='dark'||(t==='system'&&m.matches));};set();m.addEventListener('change',set);}catch(e){}})();`;

// Inside a frame (the dashboard), the tab bar goes to the top so it doesn't sit on the dashboard's own tabs.
const embedScript = `(function(){try{if(window.self!==window.top)document.documentElement.classList.add('embedded');}catch(e){document.documentElement.classList.add('embedded');}})();`;

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return (
    <html lang="en" className={`${geistSans.variable} ${quranFont.variable} ${notoArabic.variable} h-full antialiased`} suppressHydrationWarning>
      <head>
        <script dangerouslySetInnerHTML={{ __html: themeScript }} />
        <script dangerouslySetInnerHTML={{ __html: languageScript }} />
        <script dangerouslySetInnerHTML={{ __html: embedScript }} />
      </head>
      <body className="min-h-full">
        <ServiceWorker />
        <LanguageStarter />
        <div aria-hidden className="under-clock" />
        {MINE ? (
          <Shell>
            <SyncBanner />
            {children}
          </Shell>
        ) : (
          <div className="mx-auto flex min-h-dvh max-w-2xl flex-col px-4 pb-[calc(6.5rem+var(--safe-b))] pt-[calc(1rem+var(--safe-t))] sm:pb-8 sm:pt-[calc(5rem+var(--safe-t))] embedded:pb-8 embedded:pt-20">
            <Nav />
            <main className="flex-1">
              <MovedBanner />
              <StorageCheck />
              <SyncBanner />
              {children}
              <HelpFooter />
            </main>
          </div>
        )}
      </body>
    </html>
  );
}
