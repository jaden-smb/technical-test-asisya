export const PAGE_SIZE_OPTIONS = [10, 25, 50, 100] as const;

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}
