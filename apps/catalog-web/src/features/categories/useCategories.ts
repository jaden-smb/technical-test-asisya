import { useApiResource } from '@/shared/hooks/useApiResource';
import { categoriesApi } from './categoriesApi';

export function useCategories() {
  const { data, ...rest } = useApiResource('categories', (signal) => categoriesApi.list(signal));
  return { categories: data ?? [], ...rest };
}
