import type { ProductListItem } from '../types/productTypes';
import { getStockFill, getStockStatus, type StockStatus } from '../utils/stockLevel';

const STATUS_LABELS: Partial<Record<StockStatus, string>> = {
  low: 'Por reordenar',
  out: 'Agotado',
};

interface StockGaugeProps {
  product: Pick<ProductListItem, 'unitsInStock' | 'reorderLevel' | 'discontinued'>;
  size?: 'small' | 'large';
}

export function StockGauge({ product, size = 'small' }: StockGaugeProps) {
  const status = getStockStatus(product);
  const fill = getStockFill(product);
  const label = STATUS_LABELS[status];

  return (
    <div className={`stock-gauge ${size} ${product.discontinued ? 'inactive' : status}`}>
      {fill !== null && (
        <span className="stock-track" aria-hidden="true">
          <span className="stock-fill" style={{ width: `${fill}%` }} />
        </span>
      )}
      {label && <span className="stock-label">{label}</span>}
    </div>
  );
}
