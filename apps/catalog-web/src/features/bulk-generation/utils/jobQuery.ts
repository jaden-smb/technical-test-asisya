import { PAGE_SIZE_OPTIONS } from '@/shared/types/pagination';
import type { BulkGenerationJobQuery } from '../types/bulkGenerationTypes';
import { JOB_STATUSES } from './bulkJobs';

const DEFAULT_JOB_QUERY: BulkGenerationJobQuery = { page: 1, pageSize: 10 };

function positiveInt(value: string | null): number | undefined {
  if (value === null || !/^\d+$/.test(value)) return undefined;
  const parsed = Number(value);
  return parsed > 0 ? parsed : undefined;
}

export function parseJobQuery(params: URLSearchParams): BulkGenerationJobQuery {
  const pageSize = positiveInt(params.get('pageSize'));
  const status = params.get('status');
  return {
    page: positiveInt(params.get('page')) ?? DEFAULT_JOB_QUERY.page,
    pageSize: pageSize && (PAGE_SIZE_OPTIONS as readonly number[]).includes(pageSize) ? pageSize : DEFAULT_JOB_QUERY.pageSize,
    status: JOB_STATUSES.find((s) => s === status),
  };
}

export function toJobSearchParams(query: BulkGenerationJobQuery): URLSearchParams {
  const params = new URLSearchParams();
  if (query.page !== DEFAULT_JOB_QUERY.page) params.set('page', String(query.page));
  if (query.pageSize !== DEFAULT_JOB_QUERY.pageSize) params.set('pageSize', String(query.pageSize));
  if (query.status) params.set('status', query.status);
  return params;
}
