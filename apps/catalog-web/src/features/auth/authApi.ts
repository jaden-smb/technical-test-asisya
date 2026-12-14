import { httpClient } from '@/shared/api/httpClient';
import type { LoginRequest, LoginResponse } from './authTypes';

export const LOGIN_PATH = '/Auth/Login';

export const authApi = {
  async login(request: LoginRequest): Promise<LoginResponse> {
    const { data } = await httpClient.post<LoginResponse>(LOGIN_PATH, request);
    return data;
  },
};
