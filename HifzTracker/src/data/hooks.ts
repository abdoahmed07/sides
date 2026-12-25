"use client";
/**
 * Reactive reads for the UI. They use Dexie live queries today; a backend
 * swap would replace this file and dexie.ts only.
 */
import { useLiveQuery } from "dexie-react-hooks";
import { useEffect, useState } from "react";
import { localToday } from "@/core/dates";
import type { Missed } from "@/recite/missed";
import { repo } from "./dexie";

export function usePlan() {
  return useLiveQuery(() => repo.getActivePlan().then((p) => p ?? null), []);
}
export function usePlanVersions() {
  return useLiveQuery(() => repo.listPlanVersions(), []);
}
export function useUnits() {
  return useLiveQuery(() => repo.getUnits(), []);
}
export function useDayLog(date: string) {
  return useLiveQuery(() => repo.getDayLog(date).then((l) => l ?? null), [date]);
}
export function useDayLogs() {
  return useLiveQuery(() => repo.listDayLogs(), []);
}
export function useMeta<T>(key: string) {
  return useLiveQuery(() => repo.getMeta<T>(key).then((v) => (v === undefined ? null : v)), [key]);
}
const NONE_MISSED: Missed = {};
/** The words missed while reciting, to mark on their pages (see recite/missed.ts). */
export function useMissed(): Missed {
  return useMeta<Missed>("missed") ?? NONE_MISSED;
}
export function useCheckins() {
  return useLiveQuery(() => repo.listCheckins(), []);
}

/** What you began in the evening belongs to that day until this hour of the night. */
const NIGHT_ENDS = 4;

/**
 * Today's local date; it changes when the day does while the app is open. `busy`: you're in the middle of something, so
 * after midnight it stays the day it was until you're done.
 */
export function useToday(busy = false) {
  const [today, setToday] = useState(() => localToday());
  useEffect(() => {
    const look = () => {
      if (!busy || new Date().getHours() >= NIGHT_ENDS) setToday(localToday());
    };
    // (Done with it: soon.)
    const soon = setTimeout(look);
    const t = setInterval(look, 60_000);
    window.addEventListener("focus", look);
    // (Opened again on a phone the next morning, the app may only be told that it can be seen.)
    document.addEventListener("visibilitychange", look);
    return () => {
      clearTimeout(soon);
      clearInterval(t);
      window.removeEventListener("focus", look);
      document.removeEventListener("visibilitychange", look);
    };
  }, [busy]);
  return today;
}
