"use client";
import { useCallback, useEffect, useState } from "react";
import { App } from "antd";

/** Loads data from an async function; re-runs when deps change; exposes reload(). */
export function useLoad<T>(fn: () => Promise<T>, deps: unknown[] = []) {
  const { message } = App.useApp();
  const [data, setData] = useState<T | undefined>();
  const [loading, setLoading] = useState(true);
  const reload = useCallback(async () => {
    setLoading(true);
    try { setData(await fn()); }
    catch (e) { message.error((e as Error).message); }
    finally { setLoading(false); }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, deps);
  useEffect(() => { void reload(); }, [reload]);
  return { data, loading, reload, setData };
}
