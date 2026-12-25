import { useEffect, useState } from "react";

/** How long until it's asked for again when it couldn't be fetched (ms). */
const AGAIN_MS = 4000;

/**
 * Something the app fetches when it's first needed, and then keeps. If that didn't work (no connection for a
 * moment), the failure isn't kept: asking again tries again.
 */
export function once<T>(get: () => Promise<T>): () => Promise<T> {
  let kept: Promise<T> | null = null;
  return () => {
    if (kept) return kept;
    const asked = get();
    asked.catch(() => (kept = null));
    return (kept = asked);
  };
}

/** What `load` gives, once it's here (null until then). Couldn't be fetched: `"error"`, and it keeps trying by itself. */
export function useLoaded<T>(load: () => Promise<T>): T | null | "error" {
  const [data, setData] = useState<T | null | "error">(null);
  useEffect(() => {
    let live = true;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const ask = () =>
      void load().then(
        (d) => live && setData(() => d),
        () => {
          if (!live) return;
          setData("error");
          timer = setTimeout(ask, AGAIN_MS);
        },
      );
    ask();
    return () => {
      live = false;
      clearTimeout(timer);
    };
  }, [load]);
  return data;
}
