import { useCallback, useEffect, useRef, useState } from 'react';
import { api, errorMessage, formatBytes } from '../api/client';
import { useAuth } from '../auth/useAuth';
import type { OrderAttachment } from '../types';

/** Files stored in Azure Blob Storage against one order: packing slips, proofs of delivery. */
export default function Attachments({ orderId }: { orderId: number }) {
  const { me } = useAuth();
  const [attachments, setAttachments] = useState<OrderAttachment[]>([]);
  const [loading, setLoading] = useState(me.canView);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const fileInput = useRef<HTMLInputElement>(null);

  const load = useCallback(async () => {
    try {
      setAttachments(await api.getAttachments(orderId));
    } catch (e: unknown) {
      setError(errorMessage(e, 'Failed to load attachments'));
    } finally {
      setLoading(false);
    }
  }, [orderId]);

  useEffect(() => {
    if (me.canView) load();
  }, [me.canView, load]);

  async function run(work: () => Promise<unknown>, failure: string) {
    setBusy(true);
    setError('');
    try {
      await work();
    } catch (e: unknown) {
      setError(errorMessage(e, failure));
    } finally {
      setBusy(false);
    }
  }

  function handleUpload(e: React.ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0];
    if (!file) return;
    run(async () => {
      await api.uploadAttachment(orderId, file);
      await load();
    }, 'Failed to upload the file').finally(() => {
      if (fileInput.current) fileInput.current.value = '';
    });
  }

  return (
    <div className="rounded-lg bg-white p-4 shadow-sm">
      <h2 className="text-sm font-semibold text-slate-500 uppercase mb-2">Attachments</h2>

      {!me.canView ? (
        <p className="text-sm text-slate-500">Sign in to see the files attached to this order.</p>
      ) : loading ? (
        <p className="text-sm text-slate-500">Loading...</p>
      ) : (
        <>
          {attachments.length === 0 ? (
            <p className="text-sm text-slate-500">No files attached.</p>
          ) : (
            <ul className="divide-y divide-slate-100 text-sm">
              {attachments.map(a => (
                <li key={a.id} className="flex flex-wrap items-center gap-x-3 gap-y-1 py-2">
                  <span className="min-w-0 flex-1 truncate font-medium" title={a.fileName}>{a.fileName}</span>
                  <span className="text-xs text-slate-500">
                    {formatBytes(a.sizeBytes)} · {a.uploadedBy} · {new Date(a.uploadedAt).toLocaleDateString()}
                  </span>
                  <button
                    disabled={busy}
                    onClick={() => run(() => api.downloadAttachment(orderId, a.id), 'Failed to download the file')}
                    className="rounded bg-slate-200 px-3 py-1 text-xs font-medium text-slate-700 hover:bg-slate-300 disabled:opacity-50"
                  >
                    Download
                  </button>
                  {me.canManage && (
                    <button
                      disabled={busy}
                      onClick={() => {
                        if (window.confirm(`Delete ${a.fileName}?`)) {
                          run(async () => { await api.deleteAttachment(orderId, a.id); await load(); }, 'Failed to delete the file');
                        }
                      }}
                      className="rounded bg-red-100 px-3 py-1 text-xs font-medium text-red-700 hover:bg-red-200 disabled:opacity-50"
                    >
                      Delete
                    </button>
                  )}
                </li>
              ))}
            </ul>
          )}

          {me.canManage && (
            <div className="mt-3">
              <label className="block text-xs font-medium text-slate-600 mb-1" htmlFor="attachment-file">
                Attach a file (PDF, PNG or JPEG, up to 5 MB)
              </label>
              <input
                id="attachment-file"
                ref={fileInput}
                type="file"
                accept="application/pdf,image/png,image/jpeg"
                disabled={busy}
                onChange={handleUpload}
                className="block w-full text-sm text-slate-600 file:mr-3 file:rounded file:border-0 file:bg-blue-600 file:px-3 file:py-1.5 file:text-sm file:font-medium file:text-white hover:file:bg-blue-700"
              />
            </div>
          )}
        </>
      )}

      {busy && <p className="mt-2 text-xs text-slate-500">Working...</p>}
      {error && <p className="mt-2 text-sm text-red-600">{error}</p>}
    </div>
  );
}
