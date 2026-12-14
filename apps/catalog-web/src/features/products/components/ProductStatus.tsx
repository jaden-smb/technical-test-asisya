export function ProductStatus({ discontinued }: { discontinued: boolean }) {
  return discontinued ? <span className="badge badge-muted">Descontinuado</span> : <span className="status-text">Activo</span>;
}
