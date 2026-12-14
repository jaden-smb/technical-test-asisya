import axios, { type InternalAxiosRequestConfig } from 'axios';
import { httpClient } from '@/shared/api/httpClient';
import { LOGIN_PATH } from '../authApi';
import { tokenStorage } from './tokenStorage';

let unauthorizedHandler: (() => void) | null = null;

export function setUnauthorizedHandler(handler: (() => void) | null): void {
  unauthorizedHandler = handler;
}

export function attachAuthorizationHeader(config: InternalAxiosRequestConfig): InternalAxiosRequestConfig {
  const session = tokenStorage.read();
  if (session) {
    config.headers.Authorization = `Bearer ${session.accessToken}`;
  }
  return config;
}

export function handleResponseError(error: unknown): Promise<never> {
  if (axios.isAxiosError(error) && error.response?.status === 401 && error.config?.url !== LOGIN_PATH) {
    const session = tokenStorage.read();
    if (session && error.config?.headers.get('Authorization') === `Bearer ${session.accessToken}`) {
      unauthorizedHandler?.();
    }
  }
  return Promise.reject(error instanceof Error ? error : new Error(String(error)));
}

httpClient.interceptors.request.use(attachAuthorizationHeader);
httpClient.interceptors.response.use((response) => response, handleResponseError);
