import { PAGE_SIZE_OPTIONS } from '@/shared/types/pagination';
import type { ProductQuery, SortDirection, SortField } from '../types/productTypes';

export const DEFAULT_QUERY: ProductQuery = { page: 1, pageSize: 25, sortBy: 'id', sortDirection: 'asc' };

const SORT_FIELDS: readonly SortField[] = ['id', 'name', 'price', 'stock', 'category'];

export function isPriceRangeInvalid(minPrice: number | undefined, maxPrice: number | undefined): boolean {
  return minPrice !== undefined && maxPrice !== undefined && minPrice > maxPrice;
}

function positiveInt(value: string | null, max = 2_147_483_647): number | undefined {
  if (value === null || !/^\d+$/.test(value)) return undefined;
  const parsed = Number(value);
  return parsed > 0 && parsed <= max ? parsed : undefined;
}

function nonNegativeNumber(value: string | null): number | undefined {
  if (value === null || value.trim() === '') return undefined;
  const parsed = Number(value);
  return Number.isFinite(parsed) && parsed >= 0 ? parsed : undefined;
}

export function parseProductQuery(params: URLSearchParams): ProductQuery {
  const pageSize = positiveInt(params.get('pageSize'));
  const sortBy = params.get('sortBy');
  const discontinued = params.get('discontinued');
  const search = params.get('search')?.trim();

  return {
    page: positiveInt(params.get('page'), 1_000_000) ?? DEFAULT_QUERY.page,
    pageSize: pageSize && (PAGE_SIZE_OPTIONS as readonly number[]).includes(pageSize) ? pageSize : DEFAULT_QUERY.pageSize,
    search: search || undefined,
    categoryId: positiveInt(params.get('categoryId')),
    minPrice: nonNegativeNumber(params.get('minPrice')),
    maxPrice: nonNegativeNumber(params.get('maxPrice')),
    discontinued: discontinued === 'true' ? true : discontinued === 'false' ? false : undefined,
    sortBy: SORT_FIELDS.includes(sortBy as SortField) ? (sortBy as SortField) : DEFAULT_QUERY.sortBy,
    sortDirection: params.get('sortDirection') === 'desc' ? 'desc' : ('asc' satisfies SortDirection),
  };
}

export function toSearchParams(query: ProductQuery): URLSearchParams {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(query)) {
    if (value === undefined) continue;
    if (key in DEFAULT_QUERY && DEFAULT_QUERY[key as keyof ProductQuery] === value) continue;
    params.set(key, String(value));
  }
  return params;
}
