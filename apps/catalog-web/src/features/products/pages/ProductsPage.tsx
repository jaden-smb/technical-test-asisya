import { useDocumentTitle } from '@/shared/hooks/useDocumentTitle';
import { useEffect, useRef, useState } from 'react';
import { Link, useLocation, useSearchParams } from 'react-router';
import { Alert } from '@/shared/components/Alert';
import { ConfirmDialog } from '@/shared/components/ConfirmDialog';
import { EmptyState } from '@/shared/components/EmptyState';
import { LoadingState } from '@/shared/components/LoadingState';
import { getErrorMessage } from '@/shared/api/apiErrors';
import type { ProductListItem, ProductQuery, SortField } from '../types/productTypes';
import { useCategories } from '@/features/categories/useCategories';
import { listReturnState } from '../hooks/listReturn';
import { Pagination } from '@/shared/components/Pagination';
import { ProductFilters } from '../components/ProductFilters';
import { ProductTable } from '../components/ProductTable';
import { parseProductQuery, toSearchParams } from '../utils/productQuery';
import { productsApi } from '../api/productsApi';
import { useProductList } from '../hooks/useProductList';

export function ProductsPage() {
  useDocumentTitle('Productos');
  const [searchParams, setSearchParams] = useSearchParams();
  const { search: listSearch } = useLocation();
  const query = parseProductQuery(searchParams);
  const { data: pageData, loading, error, reload } = useProductList(query);
  const data = pageData?.page === query.page && pageData.pageSize === query.pageSize ? pageData : null;
  const { categories, error: categoriesError, reload: reloadCategories } = useCategories();
  const [pendingDelete, setPendingDelete] = useState<ProductListItem | null>(null);
  const [deleting, setDeleting] = useState(false);
  const [notice, setNotice] = useState<{ tone: 'success' | 'error'; message: string } | null>(null);

  const resultsHeading = useRef<HTMLHeadingElement>(null);
  const focusResultsAfterClose = useRef(false);
  const flushFilters = useRef<(() => Partial<ProductQuery>) | null>(null);

  const updateQuery = (changes: Partial<ProductQuery>, resetPage = true) => {
    const pending = flushFilters.current?.() ?? {};
    const next = { ...query, ...pending, ...changes, ...(resetPage || 'search' in pending ? { page: 1 } : {}) };
    setSearchParams(toSearchParams(next));
  };

  const handleSort = (field: SortField) => {
    const sortDirection = query.sortBy === field && query.sortDirection === 'asc' ? 'desc' : 'asc';
    updateQuery({ sortBy: field, sortDirection });
  };

  const confirmDelete = async () => {
    if (!pendingDelete) return;
    setDeleting(true);
    try {
      await productsApi.remove(pendingDelete.productId);
      focusResultsAfterClose.current = true;
      setNotice({ tone: 'success', message: `Producto "${pendingDelete.productName}" eliminado.` });

      if (data && data.items.length === 1 && query.page > 1) updateQuery({ page: query.page - 1 }, false);
      else reload();
    } catch (err) {
      setNotice({ tone: 'error', message: getErrorMessage(err) });
    } finally {
      setDeleting(false);
      setPendingDelete(null);
    }
  };

  useEffect(() => {
    if (pendingDelete === null && focusResultsAfterClose.current) {
      focusResultsAfterClose.current = false;
      resultsHeading.current?.focus();
    }
  }, [pendingDelete]);

  const pastEnd = !loading && data !== null
    && data.totalCount > 0 && data.items.length === 0 && query.page > data.totalPages;
  const lastPage = data?.totalPages ?? 1;
  useEffect(() => {
    if (pastEnd) setSearchParams(toSearchParams({ ...query, page: lastPage }), { replace: true });
    // eslint-disable-next-line react-hooks/exhaustive-deps -- query is derived from searchParams
  }, [pastEnd, lastPage]);

  const clearFilters = () => {
    const { pageSize, sortBy, sortDirection } = query;
    setSearchParams(toSearchParams({ page: 1, pageSize, sortBy, sortDirection }));
  };

  const hasFilters = [query.search, query.categoryId, query.minPrice, query.maxPrice, query.discontinued].some((v) => v !== undefined);

  return (
    <div className="page">
      <header className="page-header">
        <h1>Productos</h1>
        <div className="header-actions">
          <Link to="/products/generate" className="button">
            Generación masiva
          </Link>
          <Link to="/products/new" state={listReturnState(listSearch)} className="button primary">
            Nuevo producto
          </Link>
        </div>
      </header>

      <ProductFilters query={query} categories={categories} onChange={updateQuery} onClear={clearFilters} flushRef={flushFilters} />

      {notice && <Alert tone={notice.tone}>{notice.message}</Alert>}

      <section className="card sheet" aria-labelledby="products-heading" aria-busy={loading}>
        <h2 id="products-heading" className="visually-hidden" ref={resultsHeading} tabIndex={-1}>
          Resultados
        </h2>
        {error && (
          <Alert onRetry={reload}>{error}</Alert>
        )}
        {categoriesError && (
          <Alert onRetry={reloadCategories}>No se pudieron cargar las categorías del filtro. {categoriesError}</Alert>
        )}
        {loading && !data && <LoadingState label="Cargando productos…" />}
        {data && data.totalCount === 0 && !loading && (
          <EmptyState title={hasFilters ? 'Ningún producto coincide con los filtros.' : 'Aún no hay productos.'}>
            {hasFilters ? (
              <button type="button" className="button" onClick={clearFilters}>
                Ver todos los productos
              </button>
            ) : (
              <p>
                <Link to="/products/new">Crea un producto</Link> o usa la <Link to="/products/generate">generación masiva</Link>.
              </p>
            )}
          </EmptyState>
        )}
        {data && data.items.length > 0 && !pastEnd && (
          <div className={loading ? 'is-refreshing' : undefined}>
            <ProductTable products={data.items} query={query} onSort={handleSort} onDelete={setPendingDelete} />
          </div>
        )}
        {data && data.totalCount > 0 && !pastEnd && (
          <Pagination
            page={data.page}
            pageSize={data.pageSize}
            totalPages={data.totalPages}
            totalCount={data.totalCount}
            onPageChange={(page) => { updateQuery({ page }, false); }}
            onPageSizeChange={(pageSize) => { updateQuery({ pageSize }); }}
          />
        )}
      </section>

      <ConfirmDialog
        open={pendingDelete !== null}
        title="Eliminar producto"
        confirmLabel="Eliminar"
        busy={deleting}
        onConfirm={() => void confirmDelete()}
        onCancel={() => { setPendingDelete(null); }}
      >
        <p>
          ¿Seguro que deseas eliminar <strong>{pendingDelete?.productName}</strong>? Esta acción no se puede deshacer.
        </p>
      </ConfirmDialog>
    </div>
  );
}
