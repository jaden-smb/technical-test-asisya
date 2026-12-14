import type { Category } from '@/features/categories/categoryTypes';

export interface ProductListItem {
  productId: number;
  productName: string;
  categoryId: number;
  categoryName: string;
  quantityPerUnit: string | null;
  unitPrice: number;
  unitsInStock: number;
  unitsOnOrder: number;
  reorderLevel: number;
  discontinued: boolean;
}

export interface ProductDetails {
  productId: number;
  productName: string;
  quantityPerUnit: string | null;
  unitPrice: number;
  unitsInStock: number;
  unitsOnOrder: number;
  reorderLevel: number;
  discontinued: boolean;
  category: Category;
}

export interface SaveProductRequest {
  productName: string;
  categoryId: number;
  quantityPerUnit: string | null;
  unitPrice: number;
  unitsInStock: number;
  unitsOnOrder: number;
  reorderLevel: number;
  discontinued: boolean;
}

export type SortField = 'id' | 'name' | 'price' | 'stock' | 'category';
export type SortDirection = 'asc' | 'desc';

export interface ProductQuery {
  page: number;
  pageSize: number;
  search?: string;
  categoryId?: number;
  minPrice?: number;
  maxPrice?: number;
  discontinued?: boolean;
  sortBy: SortField;
  sortDirection: SortDirection;
}
