import { createContext, useContext } from 'react';
import type { AuthMode, DevRole } from './authConfig';
import type { Me } from '../types';

export const GUEST: Me = { isAuthenticated: false, name: null, roles: [], canView: false, canManage: false };

export interface AuthState {
  mode: AuthMode;
  /** False until we know whether someone is signed in. */
  ready: boolean;
  /** Who the API says the caller is. The API enforces this; the UI only reflects it. */
  me: Me;
  /** Set when the role could not be confirmed with the API. */
  error: string;
  /** False when the site was built without an Entra app registration. */
  canSignIn: boolean;
  signIn: () => void;
  signOut: () => void;
  devRole: DevRole;
  setDevRole: (role: DevRole) => void;
}

export const AuthContext = createContext<AuthState | null>(null);

export function useAuth(): AuthState {
  const state = useContext(AuthContext);
  if (!state) throw new Error('useAuth must be used inside <AuthProvider>');
  return state;
}
