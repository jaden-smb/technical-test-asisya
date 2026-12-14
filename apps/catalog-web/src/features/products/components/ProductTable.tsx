import { Link, useLocation } from 'react-router';
import { listReturnState } from '../hooks/listReturn';
import type { ProductListItem, ProductQuery, SortField } from '../types/productTypes';
import { formatCurrency, formatNumber } from '@/shared/utils/format';
import { ProductStatus } from './ProductStatus';
import { StockGauge } from './StockGauge';

interface ProductTableProps {
  products: ProductListItem[];
  query: ProductQuery;
  onSort: (field: SortField) => void;
  onDelete: (product: ProductListItem) => void;
}

const columns: { field: SortField; label: string; numeric?: boolean }[] = [
  { field: 'id', label: 'ID', numeric: true },
  { field: 'name', label: 'Nombre' },
  { field: 'category', label: 'Categoría' },
  { field: 'price', label: 'Precio', numeric: true },
  { field: 'stock', label: 'Stock', numeric: true },
];

export function ProductTable({ products, query, onSort, onDelete }: ProductTableProps) {
  const { search } = useLocation();
  return (
    <div className="table-wrapper">
      <table className="data-table stacked products-table" role="table">
        <caption className="visually-hidden">Listado de productos. Los encabezados con botón permiten ordenar.</caption>
        <thead role="rowgroup">
          <tr role="row">
            {columns.map((column) => {
              const active = query.sortBy === column.field;
              return (
                <th
                  key={column.field}
                  scope="col"
                  role="columnheader"
                  className={column.numeric ? 'numeric' : undefined}
                  aria-sort={active ? (query.sortDirection === 'asc' ? 'ascending' : 'descending') : 'none'}
                >
                  <button type="button" className="sort-button" onClick={() => { onSort(column.field); }}>
                    {column.label}
                    <span aria-hidden="true" className="sort-indicator">
                      {active ? (query.sortDirection === 'asc' ? '▲' : '▼') : '↕'}
                    </span>
                  </button>
                </th>
              );
            })}
            <th scope="col" role="columnheader">Estado</th>
            <th scope="col" role="columnheader">
              <span className="visually-hidden">Acciones</span>
            </th>
          </tr>
        </thead>
        <tbody role="rowgroup">
          {products.map((product) => (
            <tr key={product.productId} role="row">
              <td role="cell" className="numeric cell-id">{product.productId}</td>
              <td role="cell" className="cell-title">
                <Link to={`/products/${product.productId}`} state={listReturnState(search)}>{product.productName}</Link>
                {product.quantityPerUnit && <div className="muted small-text">{product.quantityPerUnit}</div>}
              </td>
              <td role="cell" className="cell-category">{product.categoryName}</td>
              <td role="cell" className="numeric cell-price">{formatCurrency(product.unitPrice)}</td>
              <td role="cell" className="numeric cell-stock" data-label="Stock">
                {formatNumber(product.unitsInStock)}
                <StockGauge product={product} />
              </td>
              <td role="cell" className="cell-status">
                <ProductStatus discontinued={product.discontinued} />
              </td>
              <td role="cell" className="cell-actions">
                <Link className="button small quiet" to={`/products/${product.productId}/edit`} state={listReturnState(search)} aria-label={`Editar ${product.productName}`}>
                  Editar
                </Link>
                <button type="button" className="button small quiet danger-text" onClick={() => { onDelete(product); }} aria-label={`Eliminar ${product.productName}`}>
                  Eliminar
                </button>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
