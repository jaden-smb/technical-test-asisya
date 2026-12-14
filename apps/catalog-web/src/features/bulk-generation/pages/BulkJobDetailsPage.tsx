import { useEffect, useState } from 'react';
import { Link, useLocation, useNavigate, useParams } from 'react-router';
import { Alert } from '@/shared/components/Alert';
import { LoadingState } from '@/shared/components/LoadingState';
import { useDocumentTitle } from '@/shared/hooks/useDocumentTitle';
import type { BulkGenerationJob, BulkGenerationJobStatus } from '../types/bulkGenerationTypes';
import { formatNumber } from '@/shared/utils/format';
import { useCategories } from '@/features/categories/useCategories';
import {
  formatDateTime,
  formatDuration,
  JOB_HISTORY_PATH,
  JOB_STATUS_LABELS,
  JOB_STATUS_BADGE_CLASSES,
  type JobAcceptedState,
} from '../utils/bulkJobs';
import { useBulkJobPolling } from '../hooks/useBulkJobPolling';

const PROGRESS_LABELS: Partial<Record<BulkGenerationJobStatus, string>> = {
  Pending: 'En cola, esperando a que el servidor lo procese…',
  Processing: 'Generando e insertando productos…',
  Retrying: 'Se produjo un error temporal; el servidor volverá a intentarlo…',
};

function Timestamp({ value }: { value: string | null }) {
  return value ? <time dateTime={value}>{formatDateTime(value)}</time> : <>—</>;
}

export function BulkJobDetailsPage() {
  useDocumentTitle('Trabajo de generación');
  const { jobId = '' } = useParams();
  const location = useLocation();
  const navigate = useNavigate();
  const [acceptedJobId] = useState(() => (location.state as Partial<JobAcceptedState> | null)?.acceptedJobId);

  useEffect(() => {
    if (acceptedJobId) void navigate(`${location.pathname}${location.search}`, { replace: true, state: null });
    // eslint-disable-next-line react-hooks/exhaustive-deps -- runs once on mount
  }, []);

  const { job, error, stale } = useBulkJobPolling(jobId);

  return (
    <div className="page">
      <header className="page-header">
        <div>
          <Link to="/products/generate" className="back-link">
            ← Volver a la generación masiva
          </Link>
          <h1>Trabajo de generación</h1>
        </div>
        <Link to={JOB_HISTORY_PATH} className="button">
          Historial de trabajos
        </Link>
      </header>

      {acceptedJobId === jobId && (
        <Alert tone="success">
          Solicitud aceptada. El trabajo <code>{jobId}</code> se procesará en segundo plano; puedes salir de esta página y
          consultarlo después en el historial.
        </Alert>
      )}
      {error && <Alert>{error}</Alert>}
      {stale && <Alert tone="info">No se pudo actualizar el estado. Reintentando…</Alert>}
      {!job && !error && <LoadingState label="Cargando trabajo…" />}
      {job && <JobSummary job={job} />}
    </div>
  );
}

function JobSummary({ job }: { job: BulkGenerationJob }) {
  const { categories } = useCategories();
  const categoryNames = job.categoryIds
    .map((id) => categories.find((category) => category.categoryId === id)?.categoryName ?? `#${id}`)
    .join(', ');
  const progressLabel = PROGRESS_LABELS[job.status];
  const showFailure = (job.status === 'Retrying' || job.status === 'Failed') && job.failureReason;

  return (
    <section className="card" aria-labelledby="job-summary-title">
      <h2 id="job-summary-title">Detalle del trabajo</h2>
      {progressLabel && <LoadingState label={progressLabel} />}
      {job.status === 'Completed' && (
        <Alert tone="success">
          Se insertaron {formatNumber(job.insertedCount)} productos
          {job.durationMilliseconds !== null && <> en {formatDuration(job.durationMilliseconds)}</>}.{' '}
          <Link to="/products">Ver productos</Link>
        </Alert>
      )}
      {job.status === 'Failed' && <Alert>La generación falló y no se insertó ningún producto.</Alert>}

      <dl className="details-list">
        <dt>ID del trabajo</dt>
        <dd>
          <code>{job.jobId}</code>
        </dd>
        <dt>Estado</dt>
        <dd>
          <span className={JOB_STATUS_BADGE_CLASSES[job.status]}>{JOB_STATUS_LABELS[job.status]}</span>
        </dd>
        <dt>Cantidad solicitada</dt>
        <dd>{formatNumber(job.requestedCount)}</dd>
        <dt>Productos insertados</dt>
        <dd>{formatNumber(job.insertedCount)}</dd>
        <dt>Categorías</dt>
        <dd>{categoryNames}</dd>
        <dt>Semilla</dt>
        <dd>{job.seed}</dd>
        <dt>Creado</dt>
        <dd>
          <Timestamp value={job.createdAt} />
        </dd>
        <dt>Iniciado</dt>
        <dd>
          <Timestamp value={job.startedAt} />
        </dd>
        <dt>Finalizado</dt>
        <dd>
          <Timestamp value={job.completedAt} />
        </dd>
        <dt>Duración</dt>
        <dd>{job.durationMilliseconds === null ? '—' : formatDuration(job.durationMilliseconds)}</dd>
        <dt>Intentos</dt>
        <dd>{formatNumber(job.attemptCount)}</dd>
        {showFailure && (
          <>
            <dt>Motivo del error</dt>
            <dd className="failure-reason">{job.failureReason}</dd>
          </>
        )}
      </dl>
    </section>
  );
}
