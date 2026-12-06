import { useEffect, useState } from 'react';
import { api, errorMessage } from '../api/client';
import type { ProductDemandRow } from '../types';

const DAYS = 30;

/** Demand by product, computed in the database by the usp_ProductDemandReport procedure. */
export default function DemandReport() {
  const [rows, setRows] = useState<ProductDemandRow[] | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    api.getProductDemand(DAYS)
      .then(setRows)
      .catch((e: unknown) => setError(errorMessage(e, 'Failed to load the demand report')));
  }, []);

  const ordered = rows?.filter(r => r.unitsOrdered > 0) ?? [];

  return (
    <div className="mt-6 overflow-x-auto rounded-lg bg-white p-4 shadow-sm">
      <h2 className="text-sm font-semibold text-slate-500 uppercase">Product Demand, Last {DAYS} Days</h2>
      <p className="mb-3 mt-1 text-xs text-slate-500">
        Days of cover is how long current stock lasts at the rate it was ordered over the period.
      </p>
      {error ? (
        <p className="text-sm text-red-600">{error}</p>
      ) : rows === null ? (
        <p className="text-sm text-slate-500">Loading...</p>
      ) : ordered.length === 0 ? (
        <p className="text-sm text-slate-500">No orders in the last {DAYS} days.</p>
      ) : (
        <table className="min-w-full text-sm">
          <thead className="text-left text-xs font-semibold uppercase text-slate-400">
            <tr>
              <th className="pb-2 pr-4">Rank</th>
              <th className="pb-2 pr-4">Product</th>
              <th className="pb-2 pr-4 text-right">Orders</th>
              <th className="pb-2 pr-4 text-right">Units Ordered</th>
              <th className="pb-2 pr-4 text-right">Awaiting Shipment</th>
              <th className="pb-2 pr-4 text-right">On Hand</th>
              <th className="pb-2 text-right">Days of Cover</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-slate-100">
            {ordered.map(r => {
              const short = r.daysOfCover !== null && r.daysOfCover < DAYS;
              return (
                <tr key={r.productId}>
                  <td className="py-2 pr-4 text-slate-500">{r.demandRank}</td>
                  <td className="py-2 pr-4 font-medium">
                    {r.name} <span className="whitespace-nowrap font-normal text-slate-500">({r.sku})</span>
                  </td>
                  <td className="py-2 pr-4 text-right tabular-nums">{r.orderCount}</td>
                  <td className="py-2 pr-4 text-right tabular-nums">{r.unitsOrdered}</td>
                  <td className="py-2 pr-4 text-right tabular-nums">{r.unitsAwaitingShipment}</td>
                  <td className="py-2 pr-4 text-right tabular-nums">{r.quantityOnHand}</td>
                  <td className={`py-2 text-right tabular-nums ${short ? 'font-semibold text-red-600' : ''}`}>
                    {r.daysOfCover ?? '—'}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
    </div>
  );
}
