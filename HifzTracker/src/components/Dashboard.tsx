"use client";
import { useEffect } from "react";

/**
 * Inside the dashboard on the Mac (same address): tells it when today's portion is all done,
 * so the dashboard ticks Hifz off on its home page. Does nothing anywhere else.
 */
export function TellDashboard({ done, date }: { done: boolean; date: string }) {
  useEffect(() => {
    if (!done || window.parent === window) return;
    window.parent.postMessage({ hifz: "done", date }, location.origin);
  }, [done, date]);
  return null;
}
