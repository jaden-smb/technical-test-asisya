import type { ProductListItem } from '../types/productTypes';

export type StockStatus = 'ok' | 'low' | 'out';

type StockFields = Pick<ProductListItem, 'unitsInStock' | 'reorderLevel' | 'discontinued'>;

export const GAUGE_REORDER_MULTIPLE = 4;

export function getStockStatus({ unitsInStock, reorderLevel, discontinued }: StockFields): StockStatus {
  if (discontinued) return 'ok';
  if (unitsInStock === 0) return 'out';
  return unitsInStock <= reorderLevel ? 'low' : 'ok';
}

export function getStockFill({ unitsInStock, reorderLevel }: StockFields): number | null {
  if (reorderLevel <= 0) return null;
  return Math.min((unitsInStock / (reorderLevel * GAUGE_REORDER_MULTIPLE)) * 100, 100);
}
