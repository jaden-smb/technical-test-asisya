import { useDocumentTitle } from '@/shared/hooks/useDocumentTitle';
import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import { Navigate, useLocation, useNavigate } from 'react-router';
import { useAuth } from './session/useAuth';
import { Alert } from '@/shared/components/Alert';
import { BrandMark } from '@/shared/components/BrandMark';
import { FieldError } from '@/shared/components/FieldError';
import { fieldA11y } from '@/shared/utils/fieldA11y';
import { getErrorMessage } from '@/shared/api/apiErrors';
import { loginSchema, type LoginFormValues } from './loginSchema';
import axios from 'axios';

export function LoginPage() {
  useDocumentTitle('Iniciar sesión');
  const { isAuthenticated, sessionExpired, login } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const [submitError, setSubmitError] = useState<string | null>(null);
  const from = (location.state as { from?: string } | null)?.from ?? '/products';

  const {
    register,
    handleSubmit,
    formState: { errors, isSubmitting },
  } = useForm<LoginFormValues>({ resolver: zodResolver(loginSchema), defaultValues: { username: '', password: '' } });

  if (isAuthenticated) {
    return <Navigate to={from} replace />;
  }

  const onSubmit = async (values: LoginFormValues) => {
    setSubmitError(null);
    try {
      await login(values.username, values.password);
      await navigate(from, { replace: true });
    } catch (error) {
      setSubmitError(
        axios.isAxiosError(error) && error.response?.status === 401
          ? 'Usuario o contraseña incorrectos.'
          : getErrorMessage(error),
      );
    }
  };

  return (
    <main className="login-page">
      <section className="card login-card" aria-labelledby="login-title">
        <BrandMark />
        <h1 id="login-title">Gestión de productos</h1>
        <p className="muted">Inicia sesión para continuar.</p>

        {sessionExpired && !submitError && <Alert tone="info">Tu sesión expiró. Inicia sesión nuevamente.</Alert>}
        {submitError && <Alert>{submitError}</Alert>}

        <form onSubmit={handleSubmit(onSubmit)} noValidate className="form-stack">
          <div className="field">
            <label htmlFor="username">Usuario</label>
            <input type="text" autoComplete="username" {...fieldA11y('username', errors.username)} {...register('username')} />
            <FieldError id="username" error={errors.username} />
          </div>
          <div className="field">
            <label htmlFor="password">Contraseña</label>
            <input type="password" autoComplete="current-password" {...fieldA11y('password', errors.password)} {...register('password')} />
            <FieldError id="password" error={errors.password} />
          </div>
          <button type="submit" className="button primary" disabled={isSubmitting}>
            {isSubmitting ? 'Ingresando…' : 'Ingresar'}
          </button>
        </form>
      </section>
    </main>
  );
}
