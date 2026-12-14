import { formatNumber } from '../utils/format';
import { PAGE_SIZE_OPTIONS } from '../types/pagination';

interface PaginationProps {
  page: number;
  pageSize: number;
  totalPages: number;
  totalCount: number;
  noun?: string;
  onPageChange: (page: number) => void;
  onPageSizeChange: (pageSize: number) => void;
}

export function Pagination({ page, pageSize, totalPages, totalCount, noun = 'productos', onPageChange, onPageSizeChange }: PaginationProps) {
  const first = totalCount === 0 ? 0 : (page - 1) * pageSize + 1;
  const last = Math.min(page * pageSize, totalCount);

  return (
    <nav className="pagination" aria-label="Paginación">
      <p className="muted" aria-live="polite">
        Mostrando {formatNumber(first)}–{formatNumber(last)} de {formatNumber(totalCount)} {noun}
      </p>
      <div className="pagination-controls">
        <label htmlFor="page-size" className="inline-label">
          Por página
        </label>
        <select id="page-size" value={pageSize} onChange={(e) => { onPageSizeChange(Number(e.target.value)); }}>
          {PAGE_SIZE_OPTIONS.map((size) => (
            <option key={size} value={size}>
              {size}
            </option>
          ))}
        </select>
        <button type="button" className="button small" onClick={() => { onPageChange(1); }} disabled={page <= 1} aria-label="Primera página">
          «
        </button>
        <button type="button" className="button small" onClick={() => { onPageChange(page - 1); }} disabled={page <= 1}>
          Anterior
        </button>
        <span aria-current="page">
          Página {formatNumber(page)} de {formatNumber(Math.max(totalPages, 1))}
        </span>
        <button type="button" className="button small" onClick={() => { onPageChange(page + 1); }} disabled={page >= totalPages}>
          Siguiente
        </button>
        <button type="button" className="button small" onClick={() => { onPageChange(totalPages); }} disabled={page >= totalPages} aria-label="Última página">
          »
        </button>
      </div>
    </nav>
  );
}
