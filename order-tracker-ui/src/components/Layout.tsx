import { NavLink, Outlet } from 'react-router-dom';
import { useAuth } from '../auth/useAuth';
import AuthPanel from './AuthPanel';
import WakingBanner from './WakingBanner';

const links = [
  { to: '/', label: 'Dashboard' },
  { to: '/products', label: 'Products' },
  { to: '/orders', label: 'Orders' },
  { to: '/data', label: 'Import / Export' },
];

export default function Layout() {
  const { ready, me } = useAuth();

  // Pages load their data once, on mount. Remounting them when the visitor's access
  // changes (sign-in, sign-out, dev role switch) refetches with the right permissions.
  const accessKey = `${me.isAuthenticated}:${me.roles.join(',')}`;

  return (
    <div className="flex h-screen flex-col md:flex-row">
      <nav className="shrink-0 bg-slate-800 text-white md:flex md:w-56 md:flex-col">
        <div className="px-4 py-3 text-lg font-bold tracking-tight md:py-5">
          Order Tracker
        </div>
        <ul className="flex gap-1 overflow-x-auto px-2 pb-2 md:flex-1 md:flex-col md:pb-0">
          {links.map((l) => (
            <li key={l.to}>
              <NavLink
                to={l.to}
                end={l.to === '/'}
                className={({ isActive }) =>
                  `block whitespace-nowrap rounded px-3 py-2 text-sm font-medium transition ${
                    isActive
                      ? 'bg-slate-700 text-white'
                      : 'text-slate-300 hover:bg-slate-700 hover:text-white'
                  }`
                }
              >
                {l.label}
              </NavLink>
            </li>
          ))}
        </ul>
        <AuthPanel />
      </nav>
      <main className="flex-1 overflow-auto bg-slate-50 p-4 md:p-6">
        <WakingBanner />
        {ready ? <Outlet key={accessKey} /> : <p className="text-slate-500">Loading...</p>}
      </main>
    </div>
  );
}
