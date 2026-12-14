import { useDocumentTitle } from '@/shared/hooks/useDocumentTitle';
import { useEffect, useState } from 'react';
import { Link, useLocation, useNavigate, useParams } from 'react-router';
import { Alert } from '@/shared/components/Alert';
import { CategoryImage } from '@/features/categories/CategoryImage';
import { LoadingState } from '@/shared/components/LoadingState';
import { useApiResource } from '@/shared/hooks/useApiResource';
import { formatCurrency, formatNumber } from '@/shared/utils/format';
import { listReturnState, useListSearch } from '../hooks/listReturn';
import { ProductStatus } from '../components/ProductStatus';
import { productsApi } from '../api/productsApi';
import { StockGauge } from '../components/StockGauge';

export function ProductDetailsPage() {
  const { id } = useParams();
  const location = useLocation();
  const listSearch = useListSearch();
  const navigate = useNavigate();
  const incomingNotice = (location.state as { notice?: string } | null)?.notice;
  const [notice] = useState(incomingNotice);
  const { pathname, search } = location;
  useEffect(() => {
    if (incomingNotice) void navigate(`${pathname}${search}`, { replace: true, state: listReturnState(listSearch) });
  }, [incomingNotice, listSearch, navigate, pathname, search]);
  const productId = Number(id);
  const { data, error, reload } = useApiResource(String(productId), (signal) => productsApi.get(productId, signal));
  const product = data?.product.productId === productId ? data.product : null;
  useDocumentTitle(product?.productName ?? 'Detalle del producto');

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <Link to={`/products${listSearch}`} className="back-link">
            ← Volver al listado
          </Link>
          <h1>{product?.productName ?? 'Detalle del producto'}</h1>
        </div>
        {product && (
          <Link to={`/products/${product.productId}/edit`} state={listReturnState(listSearch)} className="button primary">
            Editar
          </Link>
        )}
      </header>

      {notice && <Alert tone="success">{notice}</Alert>}
      {error && <Alert onRetry={reload}>{error}</Alert>}
      {!product && !error && <LoadingState label="Cargando producto…" />}

      {product && (
        <div className="detail-layout">
          <section className="card" aria-labelledby="product-info-title">
            <h2 id="product-info-title">Información del producto</h2>
            <dl className="details-list">
              <dt>Precio unitario</dt>
              <dd className="price">{formatCurrency(product.unitPrice)}</dd>
              <dt>Cantidad por unidad</dt>
              <dd>{product.quantityPerUnit ?? '—'}</dd>
              <dt>Estado</dt>
              <dd>
                <ProductStatus discontinued={product.discontinued} />
              </dd>
              <dt>ID</dt>
              <dd>{product.productId}</dd>
            </dl>
          </section>

          <section className="card" aria-labelledby="product-inventory-title">
            <h2 id="product-inventory-title">Inventario</h2>
            <StockGauge product={product} size="large" />
            <dl className="stat-row">
              <div>
                <dt>Unidades en stock</dt>
                <dd>{formatNumber(product.unitsInStock)}</dd>
              </div>
              <div>
                <dt className="reorder-mark">Nivel de reorden</dt>
                <dd>{formatNumber(product.reorderLevel)}</dd>
              </div>
              <div>
                <dt>Unidades pedidas</dt>
                <dd>{formatNumber(product.unitsOnOrder)}</dd>
              </div>
            </dl>
          </section>

          <section className="card" aria-labelledby="product-category-title">
            <h2 id="product-category-title">Categoría</h2>
            <div className="category-detail">
              <CategoryImage pictureUrl={product.category.pictureUrl} categoryName={product.category.categoryName} size="large" />
              <div>
                <p className="category-name">{product.category.categoryName}</p>
                <p className="muted">{product.category.description ?? 'Sin descripción.'}</p>
              </div>
            </div>
          </section>
        </div>
      )}
    </div>
  );
}
