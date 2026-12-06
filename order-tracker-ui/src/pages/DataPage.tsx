import { useCallback, useEffect, useRef, useState } from 'react';
import { api, errorMessage, formatBytes, type ExportFilter } from '../api/client';
import { useAuth } from '../auth/useAuth';
import ReadOnlyNotice from '../components/ReadOnlyNotice';
import type { ExportFile, ImportBatch, ImportResult, OrderStatus } from '../types';

const STATUSES: OrderStatus[] = ['Pending', 'Processing', 'Shipped', 'Delivered'];

const card = 'rounded-lg bg-white p-4 shadow-sm';
const cardTitle = 'text-sm font-semibold text-slate-500 uppercase';
const smallButton = 'rounded bg-slate-200 px-3 py-1 text-xs font-medium text-slate-700 hover:bg-slate-300 disabled:opacity-50';
const primaryButton = 'rounded bg-blue-600 px-4 py-1.5 text-sm font-medium text-white hover:bg-blue-700 disabled:opacity-50';
const input = 'w-full rounded border border-slate-300 px-2 py-1.5 text-sm';

function signed(n: number): string {
  return n > 0 ? `+${n}` : `${n}`;
}

/** Start of the given local day, as the UTC instant the API filters on. */
function startOfDay(date: string, addDays = 0): string {
  const d = new Date(`${date}T00:00:00`);
  d.setDate(d.getDate() + addDays);
  return d.toISOString();
}

export default function DataPage() {
  const { me } = useAuth();

  return (
    <div className="max-w-5xl space-y-6">
      <div>
        <h1 className="text-2xl font-bold">Import / Export</h1>
        <p className="mt-1 text-sm text-slate-600">
          Load products and stock levels from a CSV file, and export orders to one. Every file is kept in Azure Blob Storage.
        </p>
      </div>

      {me.canManage ? <ImportCard /> : (
        <div className={card}>
          <h2 className={`${cardTitle} mb-3`}>Import Products and Stock Levels</h2>
          <ReadOnlyNotice action="import a product file" />
        </div>
      )}

      {me.canView ? (
        <>
          <ImportHistory />
          <ExportCard />
        </>
      ) : (
        <div className={card}>
          <h2 className={`${cardTitle} mb-3`}>Import History and Order Exports</h2>
          <ReadOnlyNotice action="see past imports and export orders" needs="Viewer" />
        </div>
      )}
    </div>
  );
}

// Lets the history table refresh after an import without lifting all the state up.
const IMPORTED_EVENT = 'order-tracker:imported';

function ImportCard() {
  const fileInput = useRef<HTMLInputElement>(null);
  const [file, setFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState<ImportResult | null>(null);

  async function handleImport(e: React.FormEvent) {
    e.preventDefault();
    if (!file) return;
    setBusy(true);
    setError('');
    setResult(null);
    try {
      setResult(await api.importProducts(file));
      setFile(null);
      if (fileInput.current) fileInput.current.value = '';
      window.dispatchEvent(new Event(IMPORTED_EVENT));
    } catch (e: unknown) {
      setError(errorMessage(e, 'The import failed'));
    } finally {
      setBusy(false);
    }
  }

  async function download(work: () => Promise<unknown>) {
    setError('');
    try {
      await work();
    } catch (e: unknown) {
      setError(errorMessage(e, 'The download failed'));
    }
  }

  return (
    <div className={card}>
      <h2 className={cardTitle}>Import Products and Stock Levels</h2>
      <p className="mt-1 text-sm text-slate-600">
        One row per product, matched on SKU: a new SKU is added, an existing one has its stock level set.
        Every row is checked first. Good rows are applied together, and rows with problems are left out and listed below.
      </p>
      <p className="mt-1 text-xs text-slate-500">
        Columns: <code>Sku</code>, <code>QuantityOnHand</code>, and optionally <code>Name</code> and <code>ReorderThreshold</code>. Up to 5,000 rows and 1 MB.{' '}
        <button type="button" onClick={() => download(api.downloadImportTemplate)} className="font-medium text-blue-600 hover:underline">
          Download a template
        </button>
      </p>

      <form onSubmit={handleImport} className="mt-3 flex flex-col gap-3 sm:flex-row sm:items-center">
        <input
          ref={fileInput}
          type="file"
          accept=".csv,text/csv"
          aria-label="CSV file to import"
          onChange={e => setFile(e.target.files?.[0] ?? null)}
          className="block w-full text-sm text-slate-600 file:mr-3 file:rounded file:border-0 file:bg-slate-200 file:px-3 file:py-1.5 file:text-sm file:font-medium file:text-slate-700 hover:file:bg-slate-300"
        />
        <button type="submit" disabled={!file || busy} className={`${primaryButton} shrink-0`}>
          {busy ? 'Importing...' : 'Import'}
        </button>
      </form>

      {error && <p className="mt-3 text-sm text-red-600">{error}</p>}

      {result && (
        <div className="mt-4 border-t border-slate-100 pt-4">
          <p className="text-sm font-medium">
            {result.fileName}: {result.rejected === 0 ? 'every row was applied.' : `${result.rejected} of ${result.totalRows} rows were rejected.`}
          </p>

          <dl className="mt-3 grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-6">
            {[
              ['Rows read', result.totalRows],
              ['Added', result.inserted],
              ['Updated', result.updated],
              ['Unchanged', result.unchanged],
              ['Rejected', result.rejected],
              ['Net stock change', signed(result.netQuantityChange)],
            ].map(([label, value]) => (
              <div key={label} className={`rounded px-3 py-2 ${label === 'Rejected' && result.rejected > 0 ? 'bg-red-50' : 'bg-slate-50'}`}>
                <dt className="text-xs font-semibold uppercase text-slate-500">{label}</dt>
                <dd className={`mt-0.5 text-xl font-bold tabular-nums ${label === 'Rejected' && result.rejected > 0 ? 'text-red-600' : 'text-slate-900'}`}>{value}</dd>
              </div>
            ))}
          </dl>
          <p className="mt-2 text-xs text-slate-500">
            Check: {result.totalRows} rows read = {result.inserted} added + {result.updated} updated + {result.unchanged} unchanged + {result.rejected} rejected.
          </p>

          {result.errors.length > 0 && (
            <div className="mt-4">
              <div className="mb-2 flex items-center justify-between gap-3">
                <h3 className="text-sm font-semibold text-red-700">Rejected rows</h3>
                <button type="button" onClick={() => download(() => api.downloadImportFile(result.importId, 'rejected'))} className={smallButton}>
                  Download rejected rows
                </button>
              </div>
              <div className="max-h-64 overflow-auto rounded border border-red-100">
                <table className="min-w-full text-sm">
                  <thead className="bg-red-50 text-left text-xs font-semibold uppercase text-red-700">
                    <tr>
                      <th className="px-3 py-2">Row</th>
                      <th className="px-3 py-2">SKU</th>
                      <th className="px-3 py-2">Problem</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-red-50">
                    {result.errors.map(r => (
                      <tr key={r.row}>
                        <td className="px-3 py-1.5 tabular-nums">{r.row}</td>
                        <td className="whitespace-nowrap px-3 py-1.5 text-slate-600">{r.sku || '—'}</td>
                        <td className="px-3 py-1.5">{r.errors.join(' ')}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {result.applied.length > 0 && (
            <div className="mt-4">
              <h3 className="mb-2 text-sm font-semibold text-slate-700">Applied rows</h3>
              <div className="max-h-64 overflow-auto rounded border border-slate-100">
                <table className="min-w-full text-sm">
                  <thead className="bg-slate-50 text-left text-xs font-semibold uppercase text-slate-500">
                    <tr>
                      <th className="px-3 py-2">Row</th>
                      <th className="px-3 py-2">SKU</th>
                      <th className="px-3 py-2">Result</th>
                      <th className="px-3 py-2 text-right">Stock Before</th>
                      <th className="px-3 py-2 text-right">Stock After</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-100">
                    {result.applied.map(r => (
                      <tr key={r.row}>
                        <td className="px-3 py-1.5 tabular-nums">{r.row}</td>
                        <td className="whitespace-nowrap px-3 py-1.5 text-slate-600">{r.sku}</td>
                        <td className="px-3 py-1.5">{r.action}</td>
                        <td className="px-3 py-1.5 text-right tabular-nums">{r.previousQuantity ?? '—'}</td>
                        <td className="px-3 py-1.5 text-right tabular-nums">{r.newQuantity}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}
        </div>
      )}
    </div>
  );
}

function ImportHistory() {
  const [imports, setImports] = useState<ImportBatch[] | null>(null);
  const [error, setError] = useState('');

  const load = useCallback(() => {
    api.getImports()
      .then(list => { setImports(list); setError(''); })
      .catch((e: unknown) => setError(errorMessage(e, 'Failed to load the import history')));
  }, []);

  useEffect(() => {
    load();
    window.addEventListener(IMPORTED_EVENT, load);
    return () => window.removeEventListener(IMPORTED_EVENT, load);
  }, [load]);

  async function download(id: number, which: 'original' | 'rejected') {
    try {
      await api.downloadImportFile(id, which);
      setError('');
    } catch (e: unknown) {
      setError(errorMessage(e, 'The download failed'));
    }
  }

  return (
    <div className={card}>
      <h2 className={`${cardTitle} mb-3`}>Import History</h2>
      {error && <p className="mb-3 text-sm text-red-600">{error}</p>}
      {imports === null ? (
        !error && <p className="text-sm text-slate-500">Loading...</p>
      ) : imports.length === 0 ? (
        <p className="text-sm text-slate-500">Nothing has been imported yet.</p>
      ) : (
        <div className="overflow-x-auto">
          <table className="min-w-full text-sm">
            <thead className="text-left text-xs font-semibold uppercase text-slate-400">
              <tr>
                <th className="pb-2 pr-4">When</th>
                <th className="pb-2 pr-4">File</th>
                <th className="pb-2 pr-4">By</th>
                <th className="pb-2 pr-4 text-right">Rows</th>
                <th className="pb-2 pr-4 text-right">Added</th>
                <th className="pb-2 pr-4 text-right">Updated</th>
                <th className="pb-2 pr-4 text-right">Unchanged</th>
                <th className="pb-2 pr-4 text-right">Rejected</th>
                <th className="pb-2 pr-4 text-right">Net Stock</th>
                <th className="pb-2">Files</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-100">
              {imports.map(b => (
                <tr key={b.id}>
                  <td className="whitespace-nowrap py-2 pr-4 text-slate-600">{new Date(b.uploadedAt).toLocaleString()}</td>
                  <td className="py-2 pr-4 font-medium">{b.fileName}</td>
                  <td className="py-2 pr-4 text-slate-600">{b.uploadedBy}</td>
                  <td className="py-2 pr-4 text-right tabular-nums">{b.totalRows}</td>
                  <td className="py-2 pr-4 text-right tabular-nums">{b.insertedCount}</td>
                  <td className="py-2 pr-4 text-right tabular-nums">{b.updatedCount}</td>
                  <td className="py-2 pr-4 text-right tabular-nums">{b.unchangedCount}</td>
                  <td className={`py-2 pr-4 text-right tabular-nums ${b.rejectedCount > 0 ? 'font-semibold text-red-600' : ''}`}>{b.rejectedCount}</td>
                  <td className="py-2 pr-4 text-right tabular-nums">{signed(b.netQuantityChange)}</td>
                  <td className="whitespace-nowrap py-2 space-x-2">
                    <button onClick={() => download(b.id, 'original')} className={smallButton}>Original</button>
                    {b.rejectedCount > 0 && (
                      <button onClick={() => download(b.id, 'rejected')} className={smallButton}>Rejected</button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}

function ExportCard() {
  const [status, setStatus] = useState<OrderStatus | ''>('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [lastFile, setLastFile] = useState('');
  const [exports, setExports] = useState<ExportFile[] | null>(null);

  const load = useCallback(() => {
    api.getExports()
      .then(setExports)
      .catch((e: unknown) => setError(errorMessage(e, 'Failed to load recent exports')));
  }, []);

  useEffect(() => { load(); }, [load]);

  async function handleExport(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError('');
    setLastFile('');
    try {
      const filter: ExportFilter = {};
      if (status) filter.status = status;
      if (from) filter.from = startOfDay(from);
      // The "to" date is inclusive on screen; the API takes an exclusive end.
      if (to) filter.to = startOfDay(to, 1);
      setLastFile(await api.exportOrders(filter));
      load();
    } catch (e: unknown) {
      setError(errorMessage(e, 'The export failed'));
    } finally {
      setBusy(false);
    }
  }

  async function download(name: string) {
    try {
      await api.downloadExport(name);
      setError('');
    } catch (e: unknown) {
      setError(errorMessage(e, 'The download failed'));
    }
  }

  return (
    <div className={card}>
      <h2 className={cardTitle}>Export Orders</h2>
      <p className="mt-1 text-sm text-slate-600">
        A CSV file with one row per order line. Leave the filters empty to export every order.
      </p>

      <form onSubmit={handleExport} className="mt-3 grid grid-cols-2 items-end gap-3 md:grid-cols-4">
        <div>
          <label htmlFor="export-status" className="block text-xs font-medium text-slate-600 mb-1">Status</label>
          <select id="export-status" className={input} value={status} onChange={e => setStatus(e.target.value as OrderStatus | '')}>
            <option value="">All statuses</option>
            {STATUSES.map(s => <option key={s} value={s}>{s}</option>)}
          </select>
        </div>
        <div>
          <label htmlFor="export-from" className="block text-xs font-medium text-slate-600 mb-1">Created from</label>
          <input id="export-from" type="date" className={input} value={from} max={to || undefined} onChange={e => setFrom(e.target.value)} />
        </div>
        <div>
          <label htmlFor="export-to" className="block text-xs font-medium text-slate-600 mb-1">Created to</label>
          <input id="export-to" type="date" className={input} value={to} min={from || undefined} onChange={e => setTo(e.target.value)} />
        </div>
        <button type="submit" disabled={busy} className={primaryButton}>
          {busy ? 'Exporting...' : 'Export CSV'}
        </button>
      </form>

      {lastFile && <p className="mt-3 text-sm text-green-700">Saved {lastFile} to your downloads.</p>}
      {error && <p className="mt-3 text-sm text-red-600">{error}</p>}

      <h3 className="mt-5 mb-2 text-xs font-semibold uppercase text-slate-400">Recent exports</h3>
      {exports === null ? (
        !error && <p className="text-sm text-slate-500">Loading...</p>
      ) : exports.length === 0 ? (
        <p className="text-sm text-slate-500">No exports yet.</p>
      ) : (
        <ul className="divide-y divide-slate-100 text-sm">
          {exports.map(f => (
            <li key={f.name} className="flex flex-wrap items-center gap-x-3 gap-y-1 py-2">
              <span className="min-w-0 flex-1 truncate font-medium">{f.name.split('/').pop()}</span>
              <span className="text-xs text-slate-500">{formatBytes(f.sizeBytes)} · {new Date(f.createdAt).toLocaleString()}</span>
              <button onClick={() => download(f.name)} className={smallButton}>Download</button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
