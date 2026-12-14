import { Component, type ErrorInfo, type ReactNode } from 'react';

interface Props {
  children: ReactNode;
}

interface State {
  error: Error | null;
}

export class ErrorBoundary extends Component<Props, State> {
  override state: State = { error: null };

  static getDerivedStateFromError(error: Error): State {
    return { error };
  }

  override componentDidCatch(error: Error, info: ErrorInfo) {
    console.error('Unhandled render error:', error, info.componentStack);
  }

  override render() {
    if (!this.state.error) return this.props.children;
    return (
      <div role="alert" className="crash-page">
        <h1>No se pudo mostrar esta página</h1>
        <p>Ocurrió un error inesperado en la aplicación. Tus datos guardados no se ven afectados.</p>
        <div className="header-actions">
          <button type="button" className="button primary" onClick={() => { this.setState({ error: null }); }}>
            Reintentar
          </button>
          <button type="button" className="button" onClick={() => { window.location.reload(); }}>
            Recargar la página
          </button>
        </div>
      </div>
    );
  }
}
