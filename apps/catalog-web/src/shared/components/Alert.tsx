import type { ReactNode } from 'react';

interface AlertProps {
  tone?: 'error' | 'success' | 'info';
  onRetry?: () => void;
  children: ReactNode;
}

export function Alert({ tone = 'error', onRetry, children }: AlertProps) {
  return (
    <div className={`alert alert-${tone}`} role={tone === 'error' ? 'alert' : 'status'}>
      {children}
      {onRetry && (
        <>
          {' '}
          <button type="button" className="link-button" onClick={onRetry}>
            Reintentar
          </button>
        </>
      )}
    </div>
  );
}
