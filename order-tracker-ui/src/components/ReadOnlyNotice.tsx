import { useAuth } from '../auth/useAuth';

/** Shown in place of a form the current visitor is not allowed to use. */
export default function ReadOnlyNotice({ action, needs = 'Manager' }: { action: string; needs?: 'Manager' | 'Viewer' }) {
  const { me } = useAuth();

  return (
    <p className="rounded-lg border border-slate-200 bg-white px-4 py-3 text-sm text-slate-600">
      {me.isAuthenticated
        ? `Your account can't ${action}. That needs the ${needs} role.`
        : needs === 'Viewer'
          ? `Sign in to ${action}.`
          : `You're browsing as a guest, so this page is read-only. Sign in as a Manager to ${action}.`}
    </p>
  );
}
