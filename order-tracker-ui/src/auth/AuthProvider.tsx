import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { api, setAuthHeaderProvider } from '../api/client';
import { AUTH_MODE, DEV_ROLES, ENTRA_CONFIGURED, type DevRole } from './authConfig';
import { AuthContext, GUEST, type AuthState } from './useAuth';
import type { Me } from '../types';

const DEV_ROLE_KEY = 'orderTracker.devRole';

function storedDevRole(): DevRole {
  const saved = localStorage.getItem(DEV_ROLE_KEY) as DevRole | null;
  return saved && DEV_ROLES.includes(saved) ? saved : 'Manager';
}

export default function AuthProvider({ children }: { children: ReactNode }) {
  const [ready, setReady] = useState(false);
  const [me, setMe] = useState<Me>(GUEST);
  const [error, setError] = useState('');
  const [devRole, setDevRoleState] = useState<DevRole>(storedDevRole);

  useEffect(() => {
    let cancelled = false;

    async function start() {
      let signedIn: boolean;

      if (AUTH_MODE === 'dev') {
        setAuthHeaderProvider(async (): Promise<Record<string, string>> =>
          devRole === 'Guest' ? {} : { 'X-Dev-Role': devRole });
        signedIn = devRole !== 'Guest';
      } else if (ENTRA_CONFIGURED) {
        // Loaded on demand so local development never downloads the sign-in library.
        const msal = await import('./msal');
        setAuthHeaderProvider(async (): Promise<Record<string, string>> => {
          const token = await msal.getAccessToken();
          return token ? { Authorization: `Bearer ${token}` } : {};
        });
        signedIn = (await msal.initMsal()) !== null;
      } else {
        signedIn = false;
      }

      // Guests skip the round trip, so the first page is not held up by a cold start.
      const who = signedIn ? await api.getMe() : GUEST;
      if (!cancelled) {
        setMe(who);
        setError('');
        setReady(true);
      }
    }

    start().catch((e: unknown) => {
      if (cancelled) return;
      setMe(GUEST);
      setError(e instanceof Error ? e.message : 'Could not confirm your access.');
      setReady(true);
    });

    return () => { cancelled = true; };
  }, [devRole]);

  const setDevRole = useCallback((role: DevRole) => {
    localStorage.setItem(DEV_ROLE_KEY, role);
    setReady(false);
    setDevRoleState(role);
  }, []);

  const signIn = useCallback(() => {
    import('./msal').then(m => m.signIn()).catch((e: unknown) =>
      setError(e instanceof Error ? e.message : 'Sign-in failed.'));
  }, []);

  const signOut = useCallback(() => {
    import('./msal').then(m => m.signOut()).catch((e: unknown) =>
      setError(e instanceof Error ? e.message : 'Sign-out failed.'));
  }, []);

  const state = useMemo<AuthState>(() => ({
    mode: AUTH_MODE,
    ready,
    me,
    error,
    canSignIn: AUTH_MODE === 'entra' && ENTRA_CONFIGURED,
    signIn,
    signOut,
    devRole,
    setDevRole,
  }), [ready, me, error, signIn, signOut, devRole, setDevRole]);

  return <AuthContext.Provider value={state}>{children}</AuthContext.Provider>;
}
