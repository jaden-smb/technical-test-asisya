import { Link, Navigate, Route, Routes } from 'react-router';
import { Layout } from '../layout/Layout';
import { LoginPage } from '@/features/auth/LoginPage';
import { CategoriesPage } from '@/features/categories/CategoriesPage';
import { bulkGenerationRoutes } from '@/features/bulk-generation/bulkGenerationRoutes';
import { productRoutes } from '@/features/products/productRoutes';
import { useDocumentTitle } from '@/shared/hooks/useDocumentTitle';
import { ProtectedRoute } from './ProtectedRoute';

function NotFoundPage() {
  useDocumentTitle('Página no encontrada');
  return (
    <div className="page">
      <h1>Página no encontrada</h1>
      <p>
        <Link to="/products">Ir al listado de productos</Link>
      </p>
    </div>
  );
}

export function AppRoutes() {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />
      <Route element={<ProtectedRoute />}>
        <Route element={<Layout />}>
          <Route index element={<Navigate to="/products" replace />} />
          {productRoutes}
          {bulkGenerationRoutes}
          <Route path="/categories" element={<CategoriesPage />} />
          <Route path="*" element={<NotFoundPage />} />
        </Route>
      </Route>
    </Routes>
  );
}
