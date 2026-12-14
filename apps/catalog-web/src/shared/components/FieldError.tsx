import type { FieldError as HookFormFieldError } from 'react-hook-form';

type MaybeError = Pick<HookFormFieldError, 'message'> | undefined;

export function FieldError({ id, error }: { id: string; error: MaybeError }) {
  if (!error?.message) return null;
  return (
    <p id={`${id}-error`} className="field-error">
      {error.message}
    </p>
  );
}
