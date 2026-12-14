import axios from 'axios';
import { useEffect, useState } from 'react';
import { getErrorMessage, isCancellation } from '@/shared/api/apiErrors';
import type { BulkGenerationJob } from '../types/bulkGenerationTypes';
import { isTerminalStatus, isTransientError } from '../utils/bulkJobs';
import { bulkGenerationApi } from '../api/bulkGenerationApi';

const FALLBACK_POLL_INTERVAL_MS = 2_000;
export const MAX_POLL_BACKOFF_MS = 30_000;

function parseInterval(value: string | undefined): number | undefined {
  const parsed = Number(value);
  return value && Number.isInteger(parsed) && parsed > 0 ? parsed : undefined;
}

export const DEFAULT_POLL_INTERVAL_MS = parseInterval(import.meta.env.VITE_BULK_JOB_POLL_INTERVAL_MS) ?? FALLBACK_POLL_INTERVAL_MS;

export const JOB_NOT_FOUND_MESSAGE = 'El trabajo no existe o no tienes acceso a él.';

export interface BulkJobPolling {
  job: BulkGenerationJob | null;
  error: string | null;
  stale: boolean;
}

interface PollState extends BulkJobPolling {
  jobId: string;
}

export function useBulkJobPolling(jobId: string, { intervalMs = DEFAULT_POLL_INTERVAL_MS }: { intervalMs?: number } = {}): BulkJobPolling {
  const [state, setState] = useState<PollState | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout> | undefined;
    let delay = intervalMs;
    const update = (changes: Partial<PollState>) => {
      setState((previous) => ({
        ...(previous?.jobId === jobId ? previous : { jobId, job: null, error: null, stale: false }),
        ...changes,
      }));
    };

    const poll = async () => {
      try {
        const job = await bulkGenerationApi.getJob(jobId, controller.signal);
        if (controller.signal.aborted) return;
        delay = intervalMs;
        update({ job, error: null, stale: false });
        if (!isTerminalStatus(job.status)) timer = setTimeout(() => void poll(), delay);
      } catch (error) {
        if (controller.signal.aborted || isCancellation(error)) return;
        if (isTransientError(error)) {
          delay = Math.min(delay * 2, MAX_POLL_BACKOFF_MS);
          update({ stale: true });
          timer = setTimeout(() => void poll(), delay);
        } else {
          const notFound = axios.isAxiosError(error) && error.response?.status === 404;
          update({ error: notFound ? JOB_NOT_FOUND_MESSAGE : getErrorMessage(error), stale: false });
        }
      }
    };

    void poll();
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [jobId, intervalMs]);

  const current = state?.jobId === jobId ? state : null;
  return { job: current?.job ?? null, error: current?.error ?? null, stale: current?.stale ?? false };
}
