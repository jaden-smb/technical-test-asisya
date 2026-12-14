import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { Alert } from '@/shared/components/Alert';
import { FieldError } from '@/shared/components/FieldError';
import { fieldA11y } from '@/shared/utils/fieldA11y';
import { getErrorMessage, getFieldErrors } from '@/shared/api/apiErrors';
import type { Category } from '@/features/categories/categoryTypes';
import { productSchema, type ProductFormValues } from '../schemas/productSchema';

interface ProductFormProps {
  categories: Category[];
  defaultValues: ProductFormValues;
  submitLabel: string;
  onSubmit: (values: ProductFormValues) => Promise<void>;
  onCancel: () => void;
}

const FIELDS = Object.keys(productSchema.shape) as (keyof ProductFormValues)[];

export function ProductForm({ categories, defaultValues, submitLabel, onSubmit, onCancel }: ProductFormProps) {
  const [submitError, setSubmitError] = useState<string | null>(null);
  const {
    register,
    handleSubmit,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<ProductFormValues>({ resolver: zodResolver(productSchema), defaultValues });

  const submit = async (values: ProductFormValues) => {
    setSubmitError(null);
    try {
      await onSubmit(values);
    } catch (error) {
      const fieldErrors = getFieldErrors(error);
      for (const field of FIELDS) {
        const message = fieldErrors[field];
        if (message) setError(field, { type: 'server', message });
      }
      setSubmitError(getErrorMessage(error));
    }
  };

  return (
    <form onSubmit={handleSubmit(submit)} noValidate className="form-grid" aria-busy={isSubmitting}>
      {submitError && (
        <div className="span-2">
          <Alert>{submitError}</Alert>
        </div>
      )}

      <div className="field span-2">
        <label htmlFor="productName">Nombre del producto *</label>
        <input type="text" {...fieldA11y('productName', errors.productName)} {...register('productName')} />
        <FieldError id="productName" error={errors.productName} />
      </div>

      <div className="field">
        <label htmlFor="categoryId">Categoría *</label>
        <select {...fieldA11y('categoryId', errors.categoryId)} {...register('categoryId', { valueAsNumber: true })}>
          <option value={0}>Selecciona una categoría</option>
          {categories.map((category) => (
            <option key={category.categoryId} value={category.categoryId}>
              {category.categoryName}
            </option>
          ))}
        </select>
        <FieldError id="categoryId" error={errors.categoryId} />
      </div>

      <div className="field">
        <label htmlFor="quantityPerUnit">Cantidad por unidad</label>
        <input type="text" placeholder="1 unidad" {...fieldA11y('quantityPerUnit', errors.quantityPerUnit)} {...register('quantityPerUnit')} />
        <FieldError id="quantityPerUnit" error={errors.quantityPerUnit} />
      </div>

      <div className="field">
        <label htmlFor="unitPrice">Precio unitario (USD) *</label>
        <input type="number" inputMode="decimal" step="0.01" min="0" {...fieldA11y('unitPrice', errors.unitPrice)} {...register('unitPrice', { valueAsNumber: true })} />
        <FieldError id="unitPrice" error={errors.unitPrice} />
      </div>

      <div className="field">
        <label htmlFor="unitsInStock">Unidades en stock</label>
        <input type="number" inputMode="numeric" step="1" min="0" {...fieldA11y('unitsInStock', errors.unitsInStock)} {...register('unitsInStock', { valueAsNumber: true })} />
        <FieldError id="unitsInStock" error={errors.unitsInStock} />
      </div>

      <div className="field">
        <label htmlFor="unitsOnOrder">Unidades pedidas</label>
        <input type="number" inputMode="numeric" step="1" min="0" {...fieldA11y('unitsOnOrder', errors.unitsOnOrder)} {...register('unitsOnOrder', { valueAsNumber: true })} />
        <FieldError id="unitsOnOrder" error={errors.unitsOnOrder} />
      </div>

      <div className="field">
        <label htmlFor="reorderLevel">Nivel de reorden</label>
        <input type="number" inputMode="numeric" step="1" min="0" {...fieldA11y('reorderLevel', errors.reorderLevel)} {...register('reorderLevel', { valueAsNumber: true })} />
        <FieldError id="reorderLevel" error={errors.reorderLevel} />
      </div>

      <div className="field checkbox-field span-2">
        <input type="checkbox" id="discontinued" {...register('discontinued')} />
        <label htmlFor="discontinued">Producto descontinuado</label>
      </div>

      <div className="form-actions span-2">
        <button type="button" className="button" onClick={onCancel} disabled={isSubmitting}>
          Cancelar
        </button>
        <button type="submit" className="button primary" disabled={isSubmitting}>
          {isSubmitting ? 'Guardando…' : submitLabel}
        </button>
      </div>
    </form>
  );
}
