import { useDocumentTitle } from '@/shared/hooks/useDocumentTitle';
import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { Alert } from '@/shared/components/Alert';
import { CategoryImage } from './CategoryImage';
import { EmptyState } from '@/shared/components/EmptyState';
import { FieldError } from '@/shared/components/FieldError';
import { fieldA11y } from '@/shared/utils/fieldA11y';
import { LoadingState } from '@/shared/components/LoadingState';
import { getErrorMessage, getFieldErrors } from '@/shared/api/apiErrors';
import { readFileAsBase64 } from './pictureFile';
import { categoriesApi } from './categoriesApi';
import { categorySchema, type CategoryFormValues } from './categorySchema';
import { useCategories } from './useCategories';

export function CategoriesPage() {
  useDocumentTitle('Categorías');
  const { categories, loading, error, reload } = useCategories();
  const [feedback, setFeedback] = useState<{ tone: 'success' | 'error'; message: string } | null>(null);

  const {
    register,
    handleSubmit,
    reset,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<CategoryFormValues>({
    resolver: zodResolver(categorySchema),
    defaultValues: { categoryName: '', description: '', picture: undefined },
  });

  const onSubmit = async (values: CategoryFormValues) => {
    setFeedback(null);
    try {
      const file = values.picture?.[0];
      const created = await categoriesApi.create({
        categoryName: values.categoryName,
        description: values.description || null,
        picture: file ? await readFileAsBase64(file) : null,
      });
      reset();
      reload();
      setFeedback({ tone: 'success', message: `Categoría "${created.categoryName}" creada.` });
    } catch (err) {
      const fieldErrors = getFieldErrors(err);
      for (const field of ['categoryName', 'description', 'picture'] as const) {
        const message = fieldErrors[field];
        if (message) setError(field, { message });
      }
      setFeedback({ tone: 'error', message: getErrorMessage(err) });
    }
  };

  return (
    <div className="page">
      <header className="page-header">
        <h1>Categorías</h1>
      </header>

      <div className="list-with-form">
        <section className="card" aria-labelledby="category-list-title">
          <h2 id="category-list-title">Categorías existentes</h2>
          {loading && <LoadingState />}
          {error && <Alert onRetry={reload}>{error}</Alert>}
          {!loading && !error && categories.length === 0 && (
            <EmptyState title="Aún no hay categorías.">
              <p>Crea SERVIDORES y CLOUD para generar productos.</p>
            </EmptyState>
          )}
          {categories.length > 0 && (
            <ul className="category-list">
              {categories.map((category) => (
                <li key={category.categoryId}>
                  <CategoryImage pictureUrl={category.pictureUrl} categoryName={category.categoryName} />
                  <div>
                    <strong>{category.categoryName}</strong>
                    <span className="muted"> · ID {category.categoryId}</span>
                    {category.description && <p className="muted">{category.description}</p>}
                  </div>
                </li>
              ))}
            </ul>
          )}
        </section>

        <section className="card" aria-labelledby="new-category-title">
          <h2 id="new-category-title">Nueva categoría</h2>
          {feedback && <Alert tone={feedback.tone}>{feedback.message}</Alert>}
          <form onSubmit={handleSubmit(onSubmit)} noValidate className="form-stack">
            <div className="field">
              <label htmlFor="categoryName">Nombre *</label>
              <input type="text" placeholder="SERVIDORES" {...fieldA11y('categoryName', errors.categoryName)} {...register('categoryName')} />
              <FieldError id="categoryName" error={errors.categoryName} />
            </div>
            <div className="field">
              <label htmlFor="description">Descripción</label>
              <textarea rows={3} {...fieldA11y('description', errors.description)} {...register('description')} />
              <FieldError id="description" error={errors.description} />
            </div>
            <div className="field">
              <label htmlFor="picture">Imagen (PNG, JPEG, GIF o WebP, máx. 2 MB)</label>
              <input type="file" accept="image/png,image/jpeg,image/gif,image/webp" {...fieldA11y('picture', errors.picture)} {...register('picture')} />
              <FieldError id="picture" error={errors.picture} />
            </div>
            <button type="submit" className="button primary" disabled={isSubmitting}>
              {isSubmitting ? 'Guardando…' : 'Crear categoría'}
            </button>
          </form>
        </section>
      </div>
    </div>
  );
}
