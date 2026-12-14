export interface GenerateProductsRequest {
  count: number;
  categoryIds: number[];
  seed: number | null;
}

export interface GenerateProductsResult {
  requestedCount: number;
  insertedCount: number;
  categories: { categoryId: number; categoryName: string }[];
  seed: number;
  elapsedMilliseconds: number;
}

export type BulkGenerationJobStatus = 'Pending' | 'Processing' | 'Retrying' | 'Completed' | 'Failed';

export interface BulkGenerationJob {
  jobId: string;
  status: BulkGenerationJobStatus;
  requestedCount: number;
  insertedCount: number;
  categoryIds: number[];
  seed: number;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
  durationMilliseconds: number | null;
  attemptCount: number;
  failureReason: string | null;
}

export interface BulkGenerationJobQuery {
  page: number;
  pageSize: number;
  status?: BulkGenerationJobStatus;
}
