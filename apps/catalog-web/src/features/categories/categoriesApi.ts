import { httpClient } from '@/shared/api/httpClient';
import type { Category, CreateCategoryRequest } from './categoryTypes';

export const categoriesApi = {
  async list(signal?: AbortSignal): Promise<Category[]> {
    const { data } = await httpClient.get<Category[]>('/Categories/', { signal });
    return data;
  },

  async create(request: CreateCategoryRequest): Promise<Category> {
    const { data } = await httpClient.post<Category>('/Category/', request);
    return data;
  },
};
