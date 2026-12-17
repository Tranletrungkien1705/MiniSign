import React, { useEffect, useState } from 'react';
import { VinaEffectsBackdrop } from '../effects/VinaEffects.jsx';

export function VinaMobileDrawer({
  open,
  onClose,
  brandTitle = 'VinaCore',
  navItems = [],
  activeKey,
  onSelect,
  footerSlot = null,
  children
}) {
  useEffect(() => {
    if (!open) return undefined;
    const onKeyDown = (e) => {
      if (e.key === 'Escape') onClose?.();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open, onClose]);

  const handleNavClick = (item) => {
    onSelect?.(item);
    onClose?.();
  };

  return (
    <>
      {open ? (
        <div
          className="vc-mobile-backdrop mobile-nav-backdrop"
          onClick={onClose}
          aria-hidden="true"
        />
      ) : null}
      <aside
        className={`vc-sidebar ${open ? 'mobile-open' : ''}`}
        aria-label="Thanh điều hướng chính"
      >
        <div className="vc-sidebar-header">
          <span className="vc-sidebar-brand">{brandTitle}</span>
          <button
            type="button"
            className="vc-sidebar-close"
            onClick={onClose}
            aria-label="Đóng menu"
          >
            ✕
          </button>
        </div>

        <nav className="vc-sidebar-nav">
          {children
            ? children
            : navItems.map((item) => {
                const key = item.key ?? item.id ?? item.label;
                const isActive = activeKey === key;
                return (
                  <button
                    key={key}
                    type="button"
                    className={`vc-nav-item ${isActive ? 'active' : ''}`}
                    onClick={() => handleNavClick(item)}
                  >
                    {item.icon ? <span>{item.icon}</span> : null}
                    <span>{item.label}</span>
                  </button>
                );
              })}
        </nav>

        {footerSlot ? <div style={{ padding: '12px' }}>{footerSlot}</div> : null}
      </aside>
    </>
  );
}

export function VinaAppShell({
  brandTitle = 'VinaCore',
  pageTitle = '',
  navItems = [],
  activeKey,
  onSelect,
  topbarActions = null,
  sidebarFooter = null,
  children
}) {
  const [mobileNavOpen, setMobileNavOpen] = useState(false);

  return (
    <div className="vc-shell">
      <VinaEffectsBackdrop mode="global" />
      <VinaMobileDrawer
        open={mobileNavOpen}
        onClose={() => setMobileNavOpen(false)}
        brandTitle={brandTitle}
        navItems={navItems}
        activeKey={activeKey}
        onSelect={onSelect}
        footerSlot={sidebarFooter}
      />
      <div className="vc-main-wrap">
        <header className="vc-topbar">
          <div className="vc-topbar-left">
            <button
              type="button"
              className="vc-hamburger-btn"
              onClick={() => setMobileNavOpen((prev) => !prev)}
              aria-label="Mở menu"
              aria-expanded={mobileNavOpen}
            >
              ☰
            </button>
            <div className="vc-topbar-title">{pageTitle || brandTitle}</div>
          </div>
          {topbarActions ? <div className="vc-export-bar">{topbarActions}</div> : null}
        </header>
        <main className="vc-main-content">{children}</main>
      </div>
    </div>
  );
}
