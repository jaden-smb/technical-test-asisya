import axios from 'axios';

const apiBaseUrl = (import.meta.env.VITE_API_BASE_URL ?? '/api').replace(/\/+$/, '');

const REQUEST_TIMEOUT_MS = 30_000;

export const httpClient = axios.create({
  baseURL: apiBaseUrl,
  headers: { 'Content-Type': 'application/json' },
  timeout: REQUEST_TIMEOUT_MS,
});

export function resolveApiUrl(path: string): string {
  return `${apiBaseUrl}${path}`;
}
