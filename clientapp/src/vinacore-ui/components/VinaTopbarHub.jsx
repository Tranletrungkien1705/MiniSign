import React, { useEffect, useRef, useState } from 'react';
import { useVinaI18n } from '../i18n/VinaI18nProvider.jsx';

const LayoutGridIcon = () => (
  <svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.85" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <rect width="7" height="7" x="3" y="3" rx="1" />
    <rect width="7" height="7" x="14" y="3" rx="1" />
    <rect width="7" height="7" x="14" y="14" rx="1" />
    <rect width="7" height="7" x="3" y="14" rx="1" />
  </svg>
);

const BellIcon = () => (
  <svg width="19" height="19" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.85" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9" />
    <path d="M10.3 21a1.94 1.94 0 0 0 3.4 0" />
  </svg>
);

const ArrowUpRightIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.85" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M7 7h10v10" />
    <path d="M7 17 17 7" />
  </svg>
);

const SearchIcon = () => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.85" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <circle cx="11" cy="11" r="8" />
    <path d="m21 21-4.3-4.3" />
  </svg>
);

function resolveSsoOrigin() {
  if (typeof window === 'undefined') return '';
  if (window.__VINACORE_CONFIG__?.ssoBaseUrl) return String(window.__VINACORE_CONFIG__.ssoBaseUrl).replace(/\/+$/, '');
  const h = window.location.hostname;
  const isLocalSso = (h === '127.0.0.1' || h === 'localhost') && window.location.port === '5099';
  if (h.includes('minisso') || isLocalSso) return '';
  return (typeof import.meta !== 'undefined' && import.meta.env?.VITE_SSO_ORIGIN) || 'https://minisso-pw2f.onrender.com';
}

/**
 * Nút chuyển ứng dụng dạng lưới (⊞ Ứng dụng) đặt trên Topbar — thay thế thanh dọc thứ 2 bên trái.
 * Đọc động danh sách ứng dụng từ DB MiniSSO (/api/v1/portal/apps).
 */
export function VinaAppSwitcherButton() {
  const { t } = useVinaI18n();
  const [open, setOpen] = useState(false);
  const [apps, setApps] = useState([]);
  const [q, setQ] = useState('');
  const wrapRef = useRef(null);

  useEffect(() => {
    const onDown = (e) => {
      if (wrapRef.current && !wrapRef.current.contains(e.target)) setOpen(false);
    };
    document.addEventListener('mousedown', onDown);
    return () => document.removeEventListener('mousedown', onDown);
  }, []);

  useEffect(() => {
    if (!open || apps.length > 0) return;
    const base = resolveSsoOrigin();
    fetch(`${base}/api/v1/portal/apps`, { credentials: 'omit' })
      .then((r) => (r.ok ? r.json() : []))
      .then((list) => { if (Array.isArray(list)) setApps(list); })
      .catch(() => {});
  }, [open, apps.length]);

  const filtered = q.trim()
    ? apps.filter((a) => `${a.name} ${a.catLabel} ${a.slug}`.toLowerCase().includes(q.trim().toLowerCase()))
    : apps;

  return (
    <div ref={wrapRef} style={{ position: 'relative', display: 'inline-flex' }}>
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        aria-expanded={open}
        title={t('portal.title', 'Cổng Ứng dụng VinaCore')}
        className={`vc-tb-btn vc-tb-apps${open ? ' is-open' : ''}`}
      >
        <LayoutGridIcon />
        <span className="vc-tb-btn-label">{t('common.apps', 'Ứng dụng')}</span>
      </button>

      {open && (
        <div
          role="dialog"
          aria-label={t('topbar.switch_app', 'Chuyển ứng dụng')}
          className="vc-pop vc-pop-left"
        >
          <div className="vc-pop-head">
            <strong>{t('topbar.ecosystem', 'Hệ sinh thái VinaCore')} ({apps.length})</strong>
            <a className="vc-pop-link" href={`${resolveSsoOrigin()}/portal`} onClick={() => setOpen(false)}>
              {t('topbar.view_all', 'Xem tất cả')} <ArrowUpRightIcon />
            </a>
          </div>
          <div className="vc-pop-search">
            <SearchIcon />
            <input
              type="text"
              value={q}
              onChange={(e) => setQ(e.target.value)}
              placeholder={t('topbar.search_apps', 'Tìm nhanh ứng dụng...')}
              aria-label={t('topbar.search_apps', 'Tìm nhanh ứng dụng...')}
            />
          </div>
          <div className="vc-pop-grid">
            {filtered.map((a) => (
              <a
                key={a.id || a.slug}
                href={a.url && /^https?:\/\//i.test(a.url) ? a.url : '#'}
                target="_blank"
                rel="noopener noreferrer"
                onClick={() => setOpen(false)}
                className="vc-pop-app"
              >
                <span className="vc-pop-app-name">{a.name}</span>
                <span className="vc-pop-app-cat">{a.catLabel}</span>
              </a>
            ))}
            {filtered.length === 0 && (
              <div className="vc-pop-empty">
                {t('portal.no_match', 'Không tìm thấy ứng dụng phù hợp.')}
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
}

/**
 * Chuông thông báo gọn trên Topbar, chỉ đọc dữ liệu thật từ /api/v1/notifications/feed.
 */
export function VinaNotifBell() {
  const { t } = useVinaI18n();
  const [open, setOpen] = useState(false);
  const [items, setItems] = useState([]);
  const [readIds, setReadIds] = useState(() => {
    try {
      const raw = window.localStorage.getItem('vc_rail_read_notifs');
      return new Set(raw ? JSON.parse(raw) : []);
    } catch { return new Set(); }
  });
  const wrapRef = useRef(null);

  useEffect(() => {
    const onDown = (e) => {
      if (wrapRef.current && !wrapRef.current.contains(e.target)) setOpen(false);
    };
    document.addEventListener('mousedown', onDown);
    return () => document.removeEventListener('mousedown', onDown);
  }, []);

  useEffect(() => {
    let alive = true;
    const base = resolveSsoOrigin();
    fetch(`${base}/api/v1/notifications/feed`, { credentials: 'omit' })
      .then((r) => (r.ok ? r.json() : null))
      .then((d) => {
        if (!alive || !d) return;
        const list = Array.isArray(d) ? d : (Array.isArray(d.items) ? d.items : []);
        setItems(list);
      })
      .catch(() => {});
    return () => { alive = false; };
  }, []);

  const unread = items.filter((n) => !readIds.has(n.id)).length;
  const markAllRead = () => {
    const next = new Set(readIds);
    items.forEach((n) => next.add(n.id));
    setReadIds(next);
    try { window.localStorage.setItem('vc_rail_read_notifs', JSON.stringify(Array.from(next).slice(-100))); } catch {}
  };

  return (
    <div ref={wrapRef} style={{ position: 'relative', display: 'inline-flex' }}>
      <button
        type="button"
        onClick={() => setOpen((v) => !v)}
        aria-label={t('topbar.notifications', 'Thông báo')}
        aria-expanded={open}
        className={`vc-tb-btn vc-tb-icon${open ? ' is-open' : ''}`}
      >
        <BellIcon />
        {unread > 0 && (
          <span className="vc-tb-badge">{unread > 9 ? '9+' : unread}</span>
        )}
      </button>

      {open && (
        <div
          role="dialog"
          aria-label={t('topbar.notifications_title', 'Thông báo hệ thống')}
          className="vc-pop vc-pop-right"
        >
          <div className="vc-pop-head">
            <strong>{t('topbar.notifications', 'Thông báo')} ({items.length})</strong>
            {unread > 0 && (
              <button type="button" className="vc-pop-link" onClick={markAllRead}>
                {t('topbar.mark_read', 'Đánh dấu đã đọc')}
              </button>
            )}
          </div>
          <div className="vc-pop-list">
            {items.length === 0 ? (
              <div className="vc-pop-empty">
                {t('topbar.no_notifications', 'Chưa có thông báo mới.')}
              </div>
            ) : items.map((n) => (
              <a
                key={n.id}
                href={n.href || '#'}
                onClick={() => setOpen(false)}
                className={`vc-pop-notif${readIds.has(n.id) ? '' : ' unread'}`}
              >
                <div className="vc-pop-notif-title">{n.title}</div>
                {n.desc && <div className="vc-pop-notif-desc">{n.desc}</div>}
              </a>
            ))}
          </div>
        </div>
      )}
    </div>
  );
}

/**
 * Fallback double-click chi tiết dòng bảng toàn cục (không phụ thuộc AppRail).
 */
export function VinaRowDetailHost() {
  const [rowDetail, setRowDetail] = useState(null);

  useEffect(() => {
    const countDialogs = () =>
      document.querySelectorAll('[role="dialog"], .modal, .modal-backdrop, .drawer, .vc-drawer, .vc-modal').length;
    const onDblClick = (e) => {
      const target = e.target;
      if (!target || typeof target.closest !== 'function') return;
      if (target.closest('button, a, input, select, textarea, [role="dialog"], .modal, .drawer')) return;
      const tr = target.closest('tbody tr');
      if (!tr) return;
      const tds = Array.from(tr.querySelectorAll('td'));
      if (tds.length === 0 || (tds.length === 1 && tds[0].hasAttribute('colspan'))) return;
      const beforeDialogs = countDialogs();
      const beforeUrl = window.location.href;
      const table = tr.closest('table');
      const headers = table ? Array.from(table.querySelectorAll('thead th')).map((th, i) => (th.innerText || '').trim() || `Cột ${i + 1}`) : [];
      const fields = tds.map((td, idx) => {
        const label = headers[idx] || `Thông tin ${idx + 1}`;
        if (/^(#|stt|thao tác|hành động|actions?)$/i.test(label)) return null;
        const val = (td.innerText || '').trim();
        return (!val || val === '—' || val === '-') ? null : { label, value: val };
      }).filter(Boolean);
      if (fields.length === 0) return;
      window.setTimeout(() => {
        if (window.location.href !== beforeUrl || countDialogs() > beforeDialogs) return;
        setRowDetail({ title: fields[0]?.value || 'Chi tiết bản ghi', fields });
      }, 120);
    };
    document.addEventListener('dblclick', onDblClick);
    return () => document.removeEventListener('dblclick', onDblClick);
  }, []);

  if (!rowDetail) return null;
  return (
    <div
      role="dialog"
      aria-modal="true"
      onClick={() => setRowDetail(null)}
      style={{ position: 'fixed', inset: 0, zIndex: 1400, background: 'rgba(15,23,42,0.45)', display: 'flex', alignItems: 'center', justifyContent: 'center', padding: 16 }}
    >
      <div onClick={(e) => e.stopPropagation()} style={{ width: 'min(540px, 100%)', background: '#fff', borderRadius: 12, padding: 18, boxShadow: '0 20px 50px rgba(15,23,42,0.22)' }}>
        <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 12 }}>
          <strong style={{ fontSize: 15, color: '#0f172a' }}>{rowDetail.title}</strong>
          <button type="button" onClick={() => setRowDetail(null)} style={{ border: '1px solid #cbd5e1', background: '#f8fafc', borderRadius: 8, padding: '4px 10px', cursor: 'pointer' }}>Đóng</button>
        </div>
        <div style={{ display: 'grid', gap: 8, maxHeight: '60vh', overflowY: 'auto' }}>
          {rowDetail.fields.map((f, i) => (
            <div key={i} style={{ display: 'flex', justifyContent: 'space-between', gap: 12, paddingBottom: 6, borderBottom: '1px solid #f1f5f9', fontSize: 13 }}>
              <span style={{ color: '#64748b', fontWeight: 600 }}>{f.label}</span>
              <span style={{ color: '#0f172a', textAlign: 'right', wordBreak: 'break-word' }}>{f.value}</span>
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}
