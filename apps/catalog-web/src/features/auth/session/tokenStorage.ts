export const SESSION_STORAGE_KEY = 'asisya.session';

export interface StoredSession {
  accessToken: string;
  expiresAt: string;
  username: string;
}

function isStoredSession(value: unknown): value is StoredSession {
  if (typeof value !== 'object' || value === null) return false;
  const candidate = value as Record<string, unknown>;
  return (
    typeof candidate.accessToken === 'string' &&
    typeof candidate.expiresAt === 'string' &&
    typeof candidate.username === 'string' &&
    !Number.isNaN(Date.parse(candidate.expiresAt))
  );
}

export function isExpired(session: StoredSession, now: number = Date.now()): boolean {
  return Date.parse(session.expiresAt) <= now;
}

export const tokenStorage = {
  read(): StoredSession | null {
    const raw = localStorage.getItem(SESSION_STORAGE_KEY);
    if (!raw) return null;
    try {
      const parsed: unknown = JSON.parse(raw);
      if (isStoredSession(parsed) && !isExpired(parsed)) return parsed;
    } catch {
      // Corrupted value.
    }
    localStorage.removeItem(SESSION_STORAGE_KEY);
    return null;
  },

  write(session: StoredSession): void {
    localStorage.setItem(SESSION_STORAGE_KEY, JSON.stringify(session));
  },

  clear(): void {
    localStorage.removeItem(SESSION_STORAGE_KEY);
  },
};
