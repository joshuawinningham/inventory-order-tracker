import { DEV_ROLES, type DevRole } from '../auth/authConfig';
import { useAuth } from '../auth/useAuth';

function MicrosoftLogo() {
  return (
    <svg viewBox="0 0 21 21" className="h-4 w-4" aria-hidden="true">
      <rect x="1" y="1" width="9" height="9" fill="#f25022" />
      <rect x="11" y="1" width="9" height="9" fill="#7fba00" />
      <rect x="1" y="11" width="9" height="9" fill="#00a4ef" />
      <rect x="11" y="11" width="9" height="9" fill="#ffb900" />
    </svg>
  );
}

/** Who is using the app, and the way to change that. Sits at the bottom of the sidebar. */
export default function AuthPanel() {
  const { mode, ready, me, error, canSignIn, signIn, signOut, devRole, setDevRole } = useAuth();

  const role = me.canManage ? 'Manager' : me.canView ? 'Viewer' : null;

  return (
    <div className="border-t border-slate-700 px-4 py-3 text-sm">
      {mode === 'dev' ? (
        <label className="block">
          <span className="block text-xs font-medium uppercase tracking-wide text-slate-400">Local dev role</span>
          <select
            value={devRole}
            onChange={e => setDevRole(e.target.value as DevRole)}
            className="mt-1 w-full rounded border border-slate-600 bg-slate-700 px-2 py-1.5 text-sm text-white"
          >
            {DEV_ROLES.map(r => <option key={r} value={r}>{r}</option>)}
          </select>
        </label>
      ) : !ready ? (
        <p className="text-slate-400">Checking sign-in...</p>
      ) : me.isAuthenticated ? (
        <div>
          <p className="truncate font-medium text-white" title={me.name ?? undefined}>{me.name}</p>
          <p className="mt-0.5 text-xs text-slate-300">
            {role
              ? <span className="rounded bg-slate-600 px-1.5 py-0.5 font-semibold text-white">{role}</span>
              : 'No role assigned (read-only)'}
          </p>
          <button onClick={signOut} className="mt-2 text-xs font-medium text-slate-300 underline hover:text-white">
            Sign out
          </button>
        </div>
      ) : (
        <div>
          <p className="text-xs text-slate-300">Browsing as a guest (read-only).</p>
          {canSignIn && (
            <button
              onClick={signIn}
              className="mt-2 flex w-full items-center justify-center gap-2 rounded bg-white px-3 py-2 text-sm font-semibold text-slate-800 hover:bg-slate-100"
            >
              <MicrosoftLogo />
              Sign in with Microsoft
            </button>
          )}
        </div>
      )}
      {error && <p className="mt-2 text-xs text-red-300">{error}</p>}
    </div>
  );
}
