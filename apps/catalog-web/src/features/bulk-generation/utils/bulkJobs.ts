import axios from 'axios';
import type { BulkGenerationJobStatus } from '../types/bulkGenerationTypes';
import { formatNumber } from '@/shared/utils/format';

export const JOB_STATUSES: readonly BulkGenerationJobStatus[] = ['Pending', 'Processing', 'Retrying', 'Completed', 'Failed'];

export const JOB_STATUS_LABELS: Record<BulkGenerationJobStatus, string> = {
  Pending: 'Pendiente',
  Processing: 'En proceso',
  Retrying: 'Reintentando',
  Completed: 'Completado',
  Failed: 'Fallido',
};

export const JOB_STATUS_BADGE_CLASSES: Record<BulkGenerationJobStatus, string> = {
  Pending: 'badge badge-muted',
  Processing: 'badge badge-info',
  Retrying: 'badge badge-warning',
  Completed: 'badge badge-success',
  Failed: 'badge badge-danger',
};

export const isTerminalStatus = (status: BulkGenerationJobStatus): boolean => status === 'Completed' || status === 'Failed';

export const jobDetailsPath = (jobId: string): string => `/products/generate/jobs/${encodeURIComponent(jobId)}`;
export const JOB_HISTORY_PATH = '/products/generate/jobs';

export function isTransientError(error: unknown): boolean {
  if (!axios.isAxiosError(error)) return false;
  const status = error.response?.status;
  return status === undefined || status === 429 || status >= 500;
}

export function createIdempotencyKey(): string {
  if (window.isSecureContext) return crypto.randomUUID();
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), (byte) => byte.toString(16).padStart(2, '0')).join('');
}

export interface JobAcceptedState {
  acceptedJobId: string;
}

const dateTime = new Intl.DateTimeFormat('es-CO', { dateStyle: 'medium', timeStyle: 'medium' });
const seconds = new Intl.NumberFormat('es-CO', { maximumFractionDigits: 1 });

export const formatDateTime = (iso: string): string => dateTime.format(new Date(iso));

export function formatDuration(milliseconds: number): string {
  if (milliseconds < 1_000) return `${formatNumber(milliseconds)} ms`;
  if (milliseconds < 60_000) return `${seconds.format(milliseconds / 1_000)} s`;
  const totalSeconds = Math.round(milliseconds / 1_000);
  return `${formatNumber(Math.floor(totalSeconds / 60))} min ${totalSeconds % 60} s`;
}
