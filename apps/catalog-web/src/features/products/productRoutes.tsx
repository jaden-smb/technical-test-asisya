import { Route } from 'react-router';
import { ProductDetailsPage } from './pages/ProductDetailsPage';
import { ProductFormPage } from './pages/ProductFormPage';
import { ProductsPage } from './pages/ProductsPage';

export const productRoutes = (
  <>
    <Route path="/products" element={<ProductsPage />} />
    <Route path="/products/new" element={<ProductFormPage />} />
    <Route path="/products/:id" element={<ProductDetailsPage />} />
    <Route path="/products/:id/edit" element={<ProductFormPage />} />
  </>
);
