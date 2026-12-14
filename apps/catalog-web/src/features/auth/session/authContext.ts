import { createContext } from 'react';
import type { StoredSession } from './tokenStorage';

export interface AuthContextValue {
  session: StoredSession | null;
  isAuthenticated: boolean;
  sessionExpired: boolean;
  login: (username: string, password: string) => Promise<void>;
  logout: () => void;
}

export const AuthContext = createContext<AuthContextValue | null>(null);
