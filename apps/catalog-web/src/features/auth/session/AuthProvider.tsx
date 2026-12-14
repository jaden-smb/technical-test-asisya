import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { authApi } from '../authApi';
import { setUnauthorizedHandler } from './authInterceptors';
import { SESSION_STORAGE_KEY, tokenStorage, type StoredSession } from './tokenStorage';
import { AuthContext, type AuthContextValue } from './authContext';

export function AuthProvider({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<StoredSession | null>(() => tokenStorage.read());
  const [sessionExpired, setSessionExpired] = useState(false);

  const endSession = useCallback((expired: boolean) => {
    tokenStorage.clear();
    setSession(null);
    setSessionExpired(expired);
  }, []);

  const logout = useCallback(() => {
    endSession(false);
  }, [endSession]);

  const login = useCallback(async (username: string, password: string) => {
    const response = await authApi.login({ username, password });
    const next: StoredSession = { accessToken: response.accessToken, expiresAt: response.expiresAt, username: username.trim() };
    tokenStorage.write(next);
    setSession(next);
    setSessionExpired(false);
  }, []);

  useEffect(() => {
    setUnauthorizedHandler(() => {
      endSession(true);
    });
    return () => {
      setUnauthorizedHandler(null);
    };
  }, [endSession]);

  useEffect(() => {
    if (!session) return undefined;
    const remaining = Math.max(Date.parse(session.expiresAt) - Date.now(), 0);
    const timer = setTimeout(() => {
      endSession(true);
    }, remaining);
    return () => {
      clearTimeout(timer);
    };
  }, [session, endSession]);

  useEffect(() => {
    const onStorage = (event: StorageEvent) => {
      if (event.key === SESSION_STORAGE_KEY) setSession(tokenStorage.read());
    };
    window.addEventListener('storage', onStorage);
    return () => {
      window.removeEventListener('storage', onStorage);
    };
  }, []);

  const value = useMemo<AuthContextValue>(
    () => ({ session, isAuthenticated: session !== null, sessionExpired, login, logout }),
    [session, sessionExpired, login, logout],
  );

  return <AuthContext value={value}>{children}</AuthContext>;
}
