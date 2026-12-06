// How the UI signs people in.
//   entra: "Sign in with Microsoft" (Microsoft Entra ID). Used by the deployed site.
//   dev:   a role switcher that sends an X-Dev-Role header. The API only honours that
//          header when it runs in Development, so this cannot grant access in Azure.
export type AuthMode = 'entra' | 'dev';

export const AUTH_MODE: AuthMode =
  (import.meta.env.VITE_AUTH_MODE as AuthMode | undefined) ?? (import.meta.env.DEV ? 'dev' : 'entra');

// Not secrets: every single-page app ships these to the browser. They are still supplied
// at build time (.env.production, written by deploy.sh) rather than committed.
export const ENTRA_TENANT_ID: string = import.meta.env.VITE_ENTRA_TENANT_ID ?? '';
export const ENTRA_CLIENT_ID: string = import.meta.env.VITE_ENTRA_CLIENT_ID ?? '';

export const ENTRA_CONFIGURED = Boolean(ENTRA_TENANT_ID && ENTRA_CLIENT_ID);

/** The permission the API checks for on every signed-in request. */
export const API_SCOPE = `api://${ENTRA_CLIENT_ID}/access_as_user`;

export type DevRole = 'Guest' | 'Viewer' | 'Manager';
export const DEV_ROLES: DevRole[] = ['Guest', 'Viewer', 'Manager'];
