import { useSyncExternalStore } from 'react';
import { isWaking, subscribe } from '../api/activity';

/** Explains a slow first load instead of leaving the visitor looking at "Loading...". */
export default function WakingBanner() {
  const waking = useSyncExternalStore(subscribe, isWaking);
  if (!waking) return null;

  return (
    <div role="status" className="mb-4 flex items-start gap-3 rounded-lg border border-amber-200 bg-amber-50 px-4 py-3 text-sm text-amber-900">
      <span className="mt-0.5 inline-block h-4 w-4 shrink-0 animate-spin rounded-full border-2 border-amber-300 border-t-amber-700" aria-hidden="true" />
      <p>
        <span className="font-semibold">Waking up the demo.</span>{' '}
        The API and its database switch off when nobody is using them, so the first visit after a
        quiet spell can take up to a minute. This page will fill in by itself.
      </p>
    </div>
  );
}
