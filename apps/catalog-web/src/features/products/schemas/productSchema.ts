import { z } from 'zod';
import type { ProductDetails, SaveProductRequest } from '../types/productTypes';

const MAX_PRICE = 9_999_999_999.99;
const MAX_INT = 2_147_483_647;

const wholeNumber = (label: string) =>
  z
    .number({ error: `${label} debe ser un número.` })
    .int(`${label} debe ser un número entero.`)
    .min(0, `${label} no puede ser negativo.`)
    .max(MAX_INT, `${label} es demasiado grande.`);

export const productSchema = z.object({
  productName: z.string().trim().min(1, 'El nombre es obligatorio.').max(100, 'Máximo 100 caracteres.'),
  categoryId: z.number({ error: 'Selecciona una categoría.' }).int().positive('Selecciona una categoría.'),
  quantityPerUnit: z.string().trim().max(50, 'Máximo 50 caracteres.'),
  unitPrice: z
    .number({ error: 'El precio debe ser un número.' })
    .min(0, 'El precio no puede ser negativo.')
    .max(MAX_PRICE, 'El precio es demasiado alto.')
    .refine((value) => Number(value.toFixed(2)) === value, 'Máximo 2 decimales.'),
  unitsInStock: wholeNumber('Las unidades en stock'),
  unitsOnOrder: wholeNumber('Las unidades pedidas'),
  reorderLevel: wholeNumber('El nivel de reorden'),
  discontinued: z.boolean(),
});

export type ProductFormValues = z.infer<typeof productSchema>;

export const emptyProductForm: ProductFormValues = {
  productName: '',
  categoryId: 0,
  quantityPerUnit: '',
  unitPrice: 0,
  unitsInStock: 0,
  unitsOnOrder: 0,
  reorderLevel: 0,
  discontinued: false,
};

export function toFormValues(product: ProductDetails): ProductFormValues {
  return {
    productName: product.productName,
    categoryId: product.category.categoryId,
    quantityPerUnit: product.quantityPerUnit ?? '',
    unitPrice: product.unitPrice,
    unitsInStock: product.unitsInStock,
    unitsOnOrder: product.unitsOnOrder,
    reorderLevel: product.reorderLevel,
    discontinued: product.discontinued,
  };
}

export function toSaveRequest(values: ProductFormValues): SaveProductRequest {
  return { ...values, quantityPerUnit: values.quantityPerUnit || null };
}
