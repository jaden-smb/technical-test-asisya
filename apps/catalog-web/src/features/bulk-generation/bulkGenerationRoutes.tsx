import { Route } from 'react-router';
import { BulkGeneratePage } from './pages/BulkGeneratePage';
import { BulkJobDetailsPage } from './pages/BulkJobDetailsPage';
import { BulkJobsPage } from './pages/BulkJobsPage';

export const bulkGenerationRoutes = (
  <>
    <Route path="/products/generate" element={<BulkGeneratePage />} />
    <Route path="/products/generate/jobs" element={<BulkJobsPage />} />
    <Route path="/products/generate/jobs/:jobId" element={<BulkJobDetailsPage />} />
  </>
);
