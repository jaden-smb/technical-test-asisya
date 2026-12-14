import { useDocumentTitle } from '@/shared/hooks/useDocumentTitle';
import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { Controller, useForm } from 'react-hook-form';
import { Link, useNavigate } from 'react-router';
import { Alert } from '@/shared/components/Alert';
import { FieldError } from '@/shared/components/FieldError';
import { fieldA11y } from '@/shared/utils/fieldA11y';
import { LoadingState } from '@/shared/components/LoadingState';
import { getErrorMessage } from '@/shared/api/apiErrors';
import type { GenerateProductsRequest, GenerateProductsResult } from '../types/bulkGenerationTypes';
import { formatNumber } from '@/shared/utils/format';
import { useCategories } from '@/features/categories/useCategories';
import { createIdempotencyKey, isTransientError, JOB_HISTORY_PATH, jobDetailsPath, type JobAcceptedState } from '../utils/bulkJobs';
import { bulkGenerationApi } from '../api/bulkGenerationApi';
import { bulkSchema, MAX_COUNT, toGenerateRequest, type BulkFormValues } from '../schemas/bulkGenerationSchema';

type GenerationMode = 'sync' | 'async';

interface PendingSubmission {
  payload: string;
  key: string;
}

export function BulkGeneratePage() {
  useDocumentTitle('Generación masiva');
  const { categories, loading, error: categoriesError, reload: reloadCategories } = useCategories();
  const [result, setResult] = useState<GenerateProductsResult | null>(null);
  const [submitError, setSubmitError] = useState<string | null>(null);
  const [mode, setMode] = useState<GenerationMode>('sync');
  const [pendingSubmission, setPendingSubmission] = useState<PendingSubmission | null>(null);
  const navigate = useNavigate();

  const {
    register,
    control,
    handleSubmit,
    formState: { errors, isSubmitting },
  } = useForm<BulkFormValues>({
    resolver: zodResolver(bulkSchema),
    defaultValues: { count: MAX_COUNT, categoryIds: [], seed: undefined },
  });

  const submitInBackground = async (request: GenerateProductsRequest) => {
    const payload = JSON.stringify(request);
    const key = pendingSubmission?.payload === payload ? pendingSubmission.key : createIdempotencyKey();
    try {
      const job = await bulkGenerationApi.submitJob(request, key);
      setPendingSubmission(null);
      const state: JobAcceptedState = { acceptedJobId: job.jobId };
      void navigate(jobDetailsPath(job.jobId), { state });
    } catch (error) {
      setPendingSubmission(isTransientError(error) ? { payload, key } : null);
      setSubmitError(getErrorMessage(error));
    }
  };

  const onSubmit = async (values: BulkFormValues) => {
    setSubmitError(null);
    setResult(null);
    const request = toGenerateRequest(values);
    if (mode === 'async') {
      await submitInBackground(request);
      return;
    }
    try {
      setResult(await bulkGenerationApi.generate(request));
    } catch (error) {
      setSubmitError(getErrorMessage(error));
    }
  };

  const submitLabel = mode === 'async'
    ? (isSubmitting ? 'Enviando…' : 'Generar en segundo plano')
    : (isSubmitting ? 'Generando…' : 'Generar productos');

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <Link to="/products" className="back-link">
            ← Volver al listado
          </Link>
          <h1>Generación masiva de productos</h1>
        </div>
        <Link to={JOB_HISTORY_PATH} className="button">
          Historial de trabajos
        </Link>
      </header>

      <section className="card narrow-card">
        <p className="muted">
          Genera productos aleatorios y los inserta en bloque. Se distribuyen por igual entre las categorías seleccionadas
          (por ejemplo, SERVIDORES y CLOUD).
        </p>
        {categoriesError && <Alert onRetry={reloadCategories}>{categoriesError}</Alert>}
        {submitError && <Alert>{submitError}</Alert>}
        {result && (
          <Alert tone="success">
            Se insertaron {formatNumber(result.insertedCount)} productos en {formatNumber(result.elapsedMilliseconds)} ms (semilla{' '}
            {result.seed}). <Link to="/products">Ver productos</Link>
          </Alert>
        )}

        {loading ? (
          <LoadingState label="Cargando categorías…" />
        ) : (
          <form onSubmit={handleSubmit(onSubmit)} noValidate className="form-stack" aria-busy={isSubmitting}>
            <div className="field">
              <label htmlFor="count">Cantidad de productos</label>
              <input type="number" min={1} max={MAX_COUNT} step={1} {...fieldA11y('count', errors.count)} {...register('count', { valueAsNumber: true })} />
              <FieldError id="count" error={errors.count} />
            </div>

            <fieldset className="field" aria-describedby={errors.categoryIds ? 'categoryIds-error' : undefined}>
              <legend>Categorías</legend>
              {categories.length === 0 && !categoriesError && (
                <p className="muted">
                  No hay categorías. <Link to="/categories">Crea SERVIDORES y CLOUD</Link> primero.
                </p>
              )}
              <Controller
                control={control}
                name="categoryIds"
                render={({ field }) => (
                  <div className="checkbox-group">
                    {categories.map((category) => (
                      <label key={category.categoryId} className="checkbox-label choice">
                        <input
                          type="checkbox"
                          checked={field.value.includes(category.categoryId)}
                          onChange={(e) => {
                            field.onChange(
                              e.target.checked
                                ? [...field.value, category.categoryId]
                                : field.value.filter((id) => id !== category.categoryId),
                            );
                          }}
                        />
                        {category.categoryName}
                      </label>
                    ))}
                  </div>
                )}
              />
              <FieldError id="categoryIds" error={errors.categoryIds} />
            </fieldset>

            <div className="field">
              <label htmlFor="seed">Semilla (opcional, para resultados reproducibles)</label>
              <input
                type="number"
                step={1}
                {...fieldA11y('seed', errors.seed)}
                {...register('seed', { setValueAs: (v: string) => (v === '' ? undefined : Number(v)) })}
              />
              <FieldError id="seed" error={errors.seed} />
            </div>

            <fieldset className="field" aria-describedby="mode-hint">
              <legend>Modo de ejecución</legend>
              <div className="checkbox-group">
                <label className="checkbox-label choice">
                  <input
                    type="radio"
                    name="mode"
                    value="sync"
                    checked={mode === 'sync'}
                    disabled={isSubmitting}
                    onChange={() => { setMode('sync'); }}
                  />
                  Inmediata
                </label>
                <label className="checkbox-label choice">
                  <input
                    type="radio"
                    name="mode"
                    value="async"
                    checked={mode === 'async'}
                    disabled={isSubmitting}
                    onChange={() => { setMode('async'); }}
                  />
                  En segundo plano
                </label>
              </div>
              <p id="mode-hint" className="muted small-text">
                {mode === 'async'
                  ? 'El servidor procesa la solicitud en segundo plano: podrás seguir su estado y consultarlo después en el historial.'
                  : 'Espera en esta página hasta que se inserten los productos.'}
              </p>
            </fieldset>

            <button type="submit" className="button primary" disabled={isSubmitting || categories.length === 0}>
              {submitLabel}
            </button>
            {isSubmitting && mode === 'sync' && <LoadingState label="Generando e insertando productos, esto puede tardar unos segundos…" />}
            {isSubmitting && mode === 'async' && <LoadingState label="Enviando la solicitud…" />}
          </form>
        )}
      </section>
    </div>
  );
}
