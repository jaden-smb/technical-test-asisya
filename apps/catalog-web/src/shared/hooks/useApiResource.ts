import { useCallback, useEffect, useEffectEvent, useState } from 'react';
import { getErrorMessage, isCancellation } from '../api/apiErrors';

interface Settled<T> {
  requestKey: string;
  data: T | null;
  error: string | null;
}

export interface ApiResource<T> {
  data: T | null;
  error: string | null;
  loading: boolean;
  reload: () => void;
}

export function useApiResource<T>(key: string | null, load: (signal: AbortSignal) => Promise<T>): ApiResource<T> {
  const [settled, setSettled] = useState<Settled<T> | null>(null);
  const [version, setVersion] = useState(0);
  const requestKey = key === null ? null : `${key}#${version}`;
  const runLoad = useEffectEvent(load);

  useEffect(() => {
    if (requestKey === null) return undefined;
    const controller = new AbortController();
    runLoad(controller.signal).then(
      (data) => {
        setSettled({ requestKey, data, error: null });
      },
      (error: unknown) => {
        if (!isCancellation(error)) setSettled({ requestKey, data: null, error: getErrorMessage(error) });
      },
    );
    return () => {
      controller.abort();
    };
  }, [requestKey]);

  const reload = useCallback(() => {
    setVersion((v) => v + 1);
  }, []);

  const current = settled?.requestKey === requestKey;
  return {
    data: settled?.data ?? null,
    error: current ? settled.error : null,
    loading: requestKey !== null && !current,
    reload,
  };
}
