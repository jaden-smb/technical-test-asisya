import { useDocumentTitle } from '@/shared/hooks/useDocumentTitle';
import { Link, useNavigate, useParams } from 'react-router';
import { Alert } from '@/shared/components/Alert';
import { LoadingState } from '@/shared/components/LoadingState';
import { useApiResource } from '@/shared/hooks/useApiResource';
import { useCategories } from '@/features/categories/useCategories';
import { listReturnState, useListSearch } from '../hooks/listReturn';
import { ProductForm } from '../components/ProductForm';
import { productsApi } from '../api/productsApi';
import { emptyProductForm, toFormValues, toSaveRequest, type ProductFormValues } from '../schemas/productSchema';

export function ProductFormPage() {
  const { id } = useParams();
  const productId = id ? Number(id) : null;
  const isEdit = productId !== null;
  useDocumentTitle(isEdit ? 'Editar producto' : 'Nuevo producto');
  const navigate = useNavigate();
  const listSearch = useListSearch();
  const listPath = `/products${listSearch}`;
  const { categories, loading: categoriesLoading, error: categoriesError, reload: reloadCategories } = useCategories();
  const product = useApiResource(isEdit ? String(productId) : null, (signal) => productsApi.get(productId ?? 0, signal));
  const loaded = !product.loading && product.data?.product.productId === productId ? product.data : null;
  const initialValues = isEdit ? (loaded ? toFormValues(loaded.product) : null) : emptyProductForm;

  const handleSubmit = async (values: ProductFormValues) => {
    const request = toSaveRequest(values);
    const saved = loaded
      ? await productsApi.update(loaded.product.productId, request, loaded.etag)
      : await productsApi.create(request);
    await navigate(`/products/${saved.productId}`, { state: { ...listReturnState(listSearch), notice: loaded ? 'Producto actualizado.' : 'Producto creado.' } });
  };

  const error = product.error ?? categoriesError;

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <Link to={listPath} className="back-link">
            ← Volver al listado
          </Link>
          <h1>{isEdit ? 'Editar producto' : 'Nuevo producto'}</h1>
        </div>
      </header>
      <section className="card form-card">
        {error && <Alert onRetry={product.error ? product.reload : reloadCategories}>{error}</Alert>}
        {!error && (categoriesLoading || !initialValues) && <LoadingState />}
        {!error && !categoriesLoading && initialValues && (
          <ProductForm
            key={productId ?? 'new'}
            categories={categories}
            defaultValues={initialValues}
            submitLabel={isEdit ? 'Guardar cambios' : 'Crear producto'}
            onSubmit={handleSubmit}
            onCancel={() => void navigate(listPath, { replace: true })}
          />
        )}
      </section>
    </div>
  );
}
