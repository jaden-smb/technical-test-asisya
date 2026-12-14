import axios from 'axios';
import type { ProblemDetails } from '../types/api';

export function isCancellation(error: unknown): boolean {
  return axios.isCancel(error) || (error instanceof DOMException && error.name === 'AbortError');
}

export function getProblem(error: unknown): ProblemDetails | null {
  if (!axios.isAxiosError(error)) return null;
  const data: unknown = error.response?.data;
  return typeof data === 'object' && data !== null ? data : null;
}

const statusMessages: Record<number, string> = {
  400: 'La solicitud contiene datos no válidos.',
  401: 'Tu sesión no es válida. Inicia sesión nuevamente.',
  403: 'No tienes permisos para realizar esta acción.',
  404: 'El recurso solicitado no existe.',
  409: 'La operación entra en conflicto con el estado actual de los datos.',
  412: 'Otro usuario modificó el producto. Recarga la página antes de volver a aplicar tus cambios.',
  429: 'Demasiadas solicitudes. Espera un momento e inténtalo de nuevo.',
};

export function getErrorMessage(error: unknown, fallback = 'Ocurrió un error inesperado. Inténtalo de nuevo.'): string {
  if (!axios.isAxiosError(error)) return fallback;
  const status = error.response?.status;
  if (status === undefined && (error.code === 'ECONNABORTED' || error.code === 'ETIMEDOUT')) {
    return 'El servidor tardó demasiado en responder. Inténtalo de nuevo.';
  }
  if (status === undefined) return 'No se pudo conectar con el servidor.';
  const base = statusMessages[status] ?? fallback;
  const detail = getProblem(error)?.detail;
  return status === 409 && detail ? `${base} ${detail}` : base;
}

export function getFieldErrors(error: unknown): Record<string, string> {
  const errors = getProblem(error)?.errors ?? {};
  const result: Record<string, string> = {};
  for (const [field, messages] of Object.entries(errors)) {
    const first = messages[0];
    if (first) result[field] = first;
  }
  return result;
}
