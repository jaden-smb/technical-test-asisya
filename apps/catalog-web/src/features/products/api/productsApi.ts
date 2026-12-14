import { httpClient } from '@/shared/api/httpClient';
import type { PagedResult } from '@/shared/types/pagination';
import type { ProductDetails, ProductListItem, ProductQuery, SaveProductRequest } from '../types/productTypes';

export const productsApi = {
  async list(query: ProductQuery, signal?: AbortSignal): Promise<PagedResult<ProductListItem>> {
    const { data } = await httpClient.get<PagedResult<ProductListItem>>('/Products/', { params: query, signal });
    return data;
  },

  async get(id: number, signal?: AbortSignal): Promise<{ product: ProductDetails; etag: string }> {
    const { data, headers } = await httpClient.get<ProductDetails>(`/Products/${id}`, { signal });
    const etag: unknown = headers.etag;
    if (typeof etag !== 'string') throw new Error('Product response is missing its ETag.');
    return { product: data, etag };
  },

  async create(request: SaveProductRequest): Promise<ProductDetails> {
    const { data } = await httpClient.post<ProductDetails>('/Products/', request);
    return data;
  },

  async update(id: number, request: SaveProductRequest, etag: string): Promise<ProductDetails> {
    const { data } = await httpClient.put<ProductDetails>(`/Products/${id}`, request, { headers: { 'If-Match': etag } });
    return data;
  },

  async remove(id: number): Promise<void> {
    await httpClient.delete(`/Products/${id}`);
  },
};
