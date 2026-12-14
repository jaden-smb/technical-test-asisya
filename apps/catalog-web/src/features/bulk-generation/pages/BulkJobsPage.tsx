import { useEffect } from 'react';
import { Link, useSearchParams } from 'react-router';
import { Alert } from '@/shared/components/Alert';
import { EmptyState } from '@/shared/components/EmptyState';
import { LoadingState } from '@/shared/components/LoadingState';
import { useApiResource } from '@/shared/hooks/useApiResource';
import { useDocumentTitle } from '@/shared/hooks/useDocumentTitle';
import type { BulkGenerationJobQuery } from '../types/bulkGenerationTypes';
import { formatNumber } from '@/shared/utils/format';
import {
  formatDateTime,
  formatDuration,
  JOB_STATUS_LABELS,
  JOB_STATUSES,
  jobDetailsPath,
  JOB_STATUS_BADGE_CLASSES,
} from '../utils/bulkJobs';
import { parseJobQuery, toJobSearchParams } from '../utils/jobQuery';
import { Pagination } from '@/shared/components/Pagination';
import { bulkGenerationApi } from '../api/bulkGenerationApi';

export function BulkJobsPage() {
  useDocumentTitle('Historial de trabajos');
  const [searchParams, setSearchParams] = useSearchParams();
  const query = parseJobQuery(searchParams);
  const { data, loading, error, reload } = useApiResource(JSON.stringify(query), (signal) => bulkGenerationApi.listJobs(query, signal));

  const updateQuery = (changes: Partial<BulkGenerationJobQuery>, resetPage = true) => {
    setSearchParams(toJobSearchParams({ ...query, ...changes, ...(resetPage ? { page: 1 } : {}) }));
  };

  const pastEnd = !loading && data !== null && data.page === query.page && data.totalCount > 0 && data.items.length === 0 && query.page > data.totalPages;
  const lastPage = data?.totalPages ?? 1;
  useEffect(() => {
    if (pastEnd) setSearchParams(toJobSearchParams({ ...query, page: lastPage }), { replace: true });
    // eslint-disable-next-line react-hooks/exhaustive-deps -- query is derived from searchParams
  }, [pastEnd, lastPage]);

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <Link to="/products/generate" className="back-link">
            ← Volver a la generación masiva
          </Link>
          <h1>Historial de trabajos</h1>
        </div>
      </header>

      <div className="filters">
        <div className="field">
          <label htmlFor="job-status">Estado</label>
          <select
            id="job-status"
            value={query.status ?? ''}
            onChange={(e) => { updateQuery({ status: JOB_STATUSES.find((status) => status === e.target.value) }); }}
          >
            <option value="">Todos</option>
            {JOB_STATUSES.map((status) => (
              <option key={status} value={status}>
                {JOB_STATUS_LABELS[status]}
              </option>
            ))}
          </select>
        </div>
        <button type="button" className="button" onClick={reload} disabled={loading}>
          Actualizar
        </button>
      </div>

      <section className="card sheet" aria-labelledby="jobs-heading" aria-busy={loading}>
        <h2 id="jobs-heading" className="visually-hidden">
          Trabajos
        </h2>
        {error && (
          <Alert onRetry={reload}>{error}</Alert>
        )}
        {loading && !data && <LoadingState label="Cargando trabajos…" />}
        {data && data.totalCount === 0 && !loading && (
          <EmptyState title={query.status ? 'Ningún trabajo tiene ese estado.' : 'Aún no hay trabajos en segundo plano.'}>
            {!query.status && (
              <p>
                Usa la <Link to="/products/generate">generación masiva</Link> en modo «En segundo plano».
              </p>
            )}
          </EmptyState>
        )}
        {data && data.items.length > 0 && !pastEnd && (
          <div className={loading ? 'table-wrapper is-refreshing' : 'table-wrapper'}>
            <table className="data-table stacked jobs-table" role="table">
              <caption className="visually-hidden">Trabajos de generación en segundo plano, del más reciente al más antiguo.</caption>
              <thead role="rowgroup">
                <tr role="row">
                  <th scope="col" role="columnheader">Creado</th>
                  <th scope="col" role="columnheader">Estado</th>
                  <th scope="col" role="columnheader" className="numeric">Solicitados</th>
                  <th scope="col" role="columnheader" className="numeric">Insertados</th>
                  <th scope="col" role="columnheader" className="numeric">Duración</th>
                  <th scope="col" role="columnheader" className="numeric">Intentos</th>
                  <th scope="col" role="columnheader">
                    <span className="visually-hidden">Acciones</span>
                  </th>
                </tr>
              </thead>
              <tbody role="rowgroup">
                {data.items.map((job) => (
                  <tr key={job.jobId} role="row">
                    <td role="cell" className="cell-title">
                      <time dateTime={job.createdAt}>{formatDateTime(job.createdAt)}</time>
                    </td>
                    <td role="cell" className="cell-side">
                      <span className={JOB_STATUS_BADGE_CLASSES[job.status]}>{JOB_STATUS_LABELS[job.status]}</span>
                    </td>
                    <td role="cell" className="numeric" data-label="Solicitados">{formatNumber(job.requestedCount)}</td>
                    <td role="cell" className="numeric" data-label="Insertados">{formatNumber(job.insertedCount)}</td>
                    <td role="cell" className="numeric" data-label="Duración">{job.durationMilliseconds === null ? '—' : formatDuration(job.durationMilliseconds)}</td>
                    <td role="cell" className="numeric" data-label="Intentos">{formatNumber(job.attemptCount)}</td>
                    <td role="cell" className="cell-actions">
                      <Link to={jobDetailsPath(job.jobId)} aria-label={`Ver detalle del trabajo ${job.jobId}`}>
                        Ver detalle
                      </Link>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        {data && data.totalCount > 0 && (
          <Pagination
            page={query.page}
            pageSize={query.pageSize}
            totalPages={data.totalPages}
            totalCount={data.totalCount}
            noun="trabajos"
            onPageChange={(page) => { updateQuery({ page }, false); }}
            onPageSizeChange={(pageSize) => { updateQuery({ pageSize }); }}
          />
        )}
      </section>
    </div>
  );
}
