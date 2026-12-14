import { httpClient } from '@/shared/api/httpClient';
import type { PagedResult } from '@/shared/types/pagination';
import type { BulkGenerationJob, BulkGenerationJobQuery, GenerateProductsRequest, GenerateProductsResult } from '../types/bulkGenerationTypes';

const BULK_TIMEOUT_MS = 150_000;

export const bulkGenerationApi = {
  async generate(request: GenerateProductsRequest): Promise<GenerateProductsResult> {
    const { data } = await httpClient.post<GenerateProductsResult>('/Product/', request, { timeout: BULK_TIMEOUT_MS });
    return data;
  },

  async submitJob(request: GenerateProductsRequest, idempotencyKey: string): Promise<BulkGenerationJob> {
    const { data } = await httpClient.post<BulkGenerationJob>('/Products/bulk-jobs', request, {
      headers: { 'Idempotency-Key': idempotencyKey },
    });
    return data;
  },

  async getJob(jobId: string, signal?: AbortSignal): Promise<BulkGenerationJob> {
    const { data } = await httpClient.get<BulkGenerationJob>(`/Products/bulk-jobs/${encodeURIComponent(jobId)}`, { signal });
    return data;
  },

  async listJobs(query: BulkGenerationJobQuery, signal?: AbortSignal): Promise<PagedResult<BulkGenerationJob>> {
    const { data } = await httpClient.get<PagedResult<BulkGenerationJob>>('/Products/bulk-jobs', { params: query, signal });
    return data;
  },
};
