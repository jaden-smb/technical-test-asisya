import { BrowserRouter } from 'react-router';
import { AuthProvider } from '@/features/auth/session/AuthProvider';
import { AppRoutes } from './router/AppRoutes';
import { ErrorBoundary } from './ErrorBoundary';

export function App() {
  return (
    <ErrorBoundary>
      <BrowserRouter>
        <AuthProvider>
          <AppRoutes />
        </AuthProvider>
      </BrowserRouter>
    </ErrorBoundary>
  );
}
