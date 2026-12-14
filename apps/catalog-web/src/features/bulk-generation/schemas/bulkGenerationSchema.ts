import { z } from 'zod';
import { formatNumber } from '@/shared/utils/format';
import type { GenerateProductsRequest } from '../types/bulkGenerationTypes';

export const MAX_COUNT = 100_000;
const MAX_CATEGORIES = 20;
const INT32_MIN = -2_147_483_648;
const INT32_MAX = 2_147_483_647;

export const bulkSchema = z.object({
  count: z
    .number({ error: 'Indica una cantidad.' })
    .int('Debe ser un número entero.')
    .min(1, 'Mínimo 1 producto.')
    .max(MAX_COUNT, `Máximo ${formatNumber(MAX_COUNT)} productos por solicitud.`),
  categoryIds: z
    .array(z.number())
    .min(1, 'Selecciona al menos una categoría.')
    .max(MAX_CATEGORIES, `Máximo ${MAX_CATEGORIES} categorías por solicitud.`),
  seed: z
    .number({ error: 'La semilla debe ser un número.' })
    .int('Debe ser un número entero.')
    .min(INT32_MIN, `Debe ser mayor o igual que ${formatNumber(INT32_MIN)}.`)
    .max(INT32_MAX, `Debe ser menor o igual que ${formatNumber(INT32_MAX)}.`)
    .optional(),
});

export type BulkFormValues = z.infer<typeof bulkSchema>;

export function toGenerateRequest(values: BulkFormValues): GenerateProductsRequest {
  return { count: values.count, categoryIds: values.categoryIds, seed: values.seed ?? null };
}
