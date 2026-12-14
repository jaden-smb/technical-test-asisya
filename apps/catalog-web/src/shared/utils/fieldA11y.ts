import type { FieldError } from 'react-hook-form';

export function fieldA11y(id: string, error: Pick<FieldError, 'message'> | undefined) {
  return {
    id,
    'aria-invalid': error ? true : undefined,
    'aria-describedby': error ? `${id}-error` : undefined,
  } as const;
}
