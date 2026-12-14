import { useApiResource } from '@/shared/hooks/useApiResource';
import type { ProductQuery } from '../types/productTypes';
import { isPriceRangeInvalid } from '../utils/productQuery';
import { productsApi } from '../api/productsApi';

export function useProductList(query: ProductQuery) {
  const invalidRange = isPriceRangeInvalid(query.minPrice, query.maxPrice);
  const result = useApiResource(invalidRange ? null : JSON.stringify(query), (signal) => productsApi.list(query, signal));
  return invalidRange ? { ...result, data: null } : result;
}
