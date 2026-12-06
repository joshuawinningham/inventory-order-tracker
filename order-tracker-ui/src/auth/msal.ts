import {
  InteractionRequiredAuthError,
  PublicClientApplication,
  type AccountInfo,
} from '@azure/msal-browser';
import { API_SCOPE, ENTRA_CLIENT_ID, ENTRA_TENANT_ID } from './authConfig';

// Authorization code flow with PKCE: the browser never holds a client secret.
const client = new PublicClientApplication({
  auth: {
    clientId: ENTRA_CLIENT_ID,
    // Single tenant: only accounts in this directory can sign in.
    authority: `https://login.microsoftonline.com/${ENTRA_TENANT_ID}`,
    redirectUri: window.location.origin,
    postLogoutRedirectUri: window.location.origin,
  },
  // Tokens live in sessionStorage, so closing the tab signs the browser out.
  cache: { cacheLocation: 'sessionStorage' },
});

let ready: Promise<AccountInfo | null> | undefined;

/** Finishes a sign-in that is returning from Microsoft and reports who is signed in. */
export function initMsal(): Promise<AccountInfo | null> {
  ready ??= (async () => {
    await client.initialize();
    const result = await client.handleRedirectPromise();
    const account = result?.account ?? client.getActiveAccount() ?? client.getAllAccounts()[0] ?? null;
    client.setActiveAccount(account);
    return account;
  })();
  return ready;
}

export async function signIn(): Promise<void> {
  await initMsal();
  await client.loginRedirect({ scopes: [API_SCOPE], prompt: 'select_account' });
}

export async function signOut(): Promise<void> {
  await initMsal();
  await client.logoutRedirect({ account: client.getActiveAccount() });
}

/** An access token for the API, renewed silently. Null means "treat as a guest". */
export async function getAccessToken(): Promise<string | null> {
  const account = await initMsal();
  if (!account) return null;
  try {
    const result = await client.acquireTokenSilent({ scopes: [API_SCOPE], account });
    return result.accessToken;
  } catch (e) {
    if (e instanceof InteractionRequiredAuthError) {
      // The session expired. Drop it so the UI offers "Sign in" again.
      client.setActiveAccount(null);
      ready = Promise.resolve(null);
      return null;
    }
    throw e;
  }
}
