import { useEffect, useRef } from 'react';
import { NavLink, Outlet, useLocation } from 'react-router';
import { useAuth } from '@/features/auth/session/useAuth';
import { BrandMark } from '@/shared/components/BrandMark';

const navigation = [
  { to: '/products', label: 'Productos', end: true },
  { to: '/products/generate', label: 'Generación masiva', end: false },
  { to: '/categories', label: 'Categorías', end: true },
];

export function Layout() {
  const { session, logout } = useAuth();
  const { pathname } = useLocation();
  const firstRender = useRef(true);

  useEffect(() => {
    if (firstRender.current) {
      firstRender.current = false;
      return;
    }
    const heading = document.querySelector<HTMLElement>('#main-content h1');
    if (heading) {
      heading.tabIndex = -1;
      heading.focus();
    }
  }, [pathname]);

  return (
    <>
      <a className="skip-link" href="#main-content">
        Saltar al contenido
      </a>
      <header className="app-header">
        <div className="app-header-inner">
          <span className="brand">
            <BrandMark />
            Gestión de productos
          </span>
          <nav aria-label="Principal" className="app-nav">
            <ul className="nav-list">
              {navigation.map((item) => (
                <li key={item.to}>
                  <NavLink to={item.to} end={item.end} className={({ isActive }) => (isActive ? 'nav-link active' : 'nav-link')}>
                    {item.label}
                  </NavLink>
                </li>
              ))}
            </ul>
          </nav>
          <div className="user-menu">
            <span className="muted" aria-label="Usuario actual">
              {session?.username}
            </span>
            <button type="button" className="button small quiet" onClick={logout}>
              Cerrar sesión
            </button>
          </div>
        </div>
      </header>
      <main id="main-content" className="app-main" tabIndex={-1}>
        <Outlet />
      </main>
    </>
  );
}
