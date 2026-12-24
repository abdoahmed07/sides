"use client";
import { useEffect, useState } from "react";
import { db } from "@/data/dexie";
import { t } from "@/i18n";
import { useLang } from "@/i18n/react";
import { Notice } from "./ui";

/** Some browsers are set to save nothing (all cookies blocked): say so, because every page stays empty then. */
export function StorageCheck() {
  const [blocked, setBlocked] = useState(false);
  useLang();
  useEffect(() => {
    db()
      .open()
      .catch((e) => {
        console.error(e);
        setBlocked(true);
      });
  }, []);
  if (!blocked) return null;
  return (
    <Notice tone="danger">
      {t(
        "This browser isn't letting the app save anything, so it can't work here. Allow cookies and site data in the browser's settings, or open the app in another browser.",
      )}
    </Notice>
  );
}
