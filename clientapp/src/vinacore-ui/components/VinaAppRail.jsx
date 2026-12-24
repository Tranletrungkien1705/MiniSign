import React, { useEffect, useRef, useState } from 'react';
import { useVinaI18n } from '../i18n/VinaI18nProvider.jsx';
import {
  resolveSmartAppUrl,
  resolvePreferredSsoUiOrigin,
  probeAndCacheVercelFirst,
} from '../config/appEdgeRouter.js';

const ICON_PATHS = {
  SSO: 'M12 2L3 7v6c0 5.55 3.84 10.74 9 12 5.16-1.26 9-6.45 9-12V7l-9-5zm0 6a3 3 0 110 6 3 3 0 010-6zm0 8c-2.67 0-5.33 1.34-6 2.67A8.96 8.96 0 0012 21a8.96 8.96 0 006-2.33C17.33 17.34 14.67 16 12 16z',
  CSKH: 'M12 2a9 9 0 00-9 9v4a3 3 0 003 3h2v-6H6v-1a6 6 0 1112 0v1h-2v6h2a3 3 0 003-3v-4a9 9 0 00-9-9z',
  DMS: 'M5 11l1.5-4.5h11L19 11m-1.5 5a1.5 1.5 0 110-3 1.5 1.5 0 010 3m-11 0a1.5 1.5 0 110-3 1.5 1.5 0 010 3M18.92 6.01C18.72 5.42 18.16 5 17.5 5h-11c-.66 0-1.21.42-1.42 1.01L3 12v8a1 1 0 001 1h1a1 1 0 001-1v-1h12v1a1 1 0 001 1h1a1 1 0 001-1v-8l-2.08-5.99z',
  SERVICE: 'M22.7 19l-9.1-9.1c.9-2.3.4-5-1.5-6.9-2-2-5-2.4-7.4-1.3L9 6 6 9 1.6 4.7C.4 7.1.9 10.1 2.9 12.1c1.9 1.9 4.6 2.4 6.9 1.5l9.1 9.1c.4.4 1 .4 1.4 0l2.3-2.3c.5-.4.5-1.1.1-1.4z',
  WMS: 'M20 6h-4V4c0-1.1-.9-2-2-2h-4c-1.1 0-2 .9-2 2v2H4c-1.1 0-2 .9-2 2v11c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2zM10 4h4v2h-4V4zm10 15H4V8h16v11z',
  PARTS: 'M19.14 12.94c.04-.31.06-.63.06-.94s-.02-.63-.06-.94l2.03-1.58a.5.5 0 00.12-.64l-1.92-3.32a.5.5 0 00-.6-.22l-2.39.96a7.1 7.1 0 00-1.62-.94l-.36-2.54a.5.5 0 00-.5-.42h-3.84a.5.5 0 00-.5.42l-.36 2.54c-.59.24-1.13.56-1.62.94l-2.39-.96a.5.5 0 00-.6.22L2.7 8.84a.5.5 0 00.12.64l2.03 1.58c-.04.31-.06.63-.06.94s.02.63.06.94L2.82 14.52a.5.5 0 00-.12.64l1.92 3.32c.13.22.39.31.6.22l2.39-.96c.49.38 1.03.7 1.62.94l.36 2.54c.05.24.25.42.5.42h3.84c.25 0 .45-.18.5-.42l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.09.47 0 .6-.22l1.92-3.32a.5.5 0 00-.12-.64l-2.03-1.58zM12 15.5A3.5 3.5 0 1112 8.5a3.5 3.5 0 010 7z',
  INVOICE: 'M14 2H6a2 2 0 00-2 2v16a2 2 0 002 2h12a2 2 0 002-2V8l-6-6zm2 16H8v-2h8v2zm0-4H8v-2h8v2zm-3-5V3.5L18.5 9H13z',
  CONTRACT: 'M19 3H5a2 2 0 00-2 2v14a2 2 0 002 2h14a2 2 0 002-2V5a2 2 0 00-2-2zm-9 14l-4-4 1.41-1.41L10 14.17l6.59-6.59L18 9l-8 8z',
  FORM: 'M19 3h-4.18C14.4 1.84 13.3 1 12 1s-2.4.84-2.82 2H5a2 2 0 00-2 2v14a2 2 0 002 2h14a2 2 0 002-2V5a2 2 0 00-2-2zm-7 0a1 1 0 110 2 1 1 0 010-2zm2 14H7v-2h7v2zm3-4H7v-2h10v2zm0-4H7V7h10v2z',
  DROPSHIP: 'M20 8h-3V4H3c-1.1 0-2 .9-2 2v11h2a3 3 0 006 0h6a3 3 0 006 0h2v-5l-3-4zM6 18.5A1.5 1.5 0 116 15.5a1.5 1.5 0 010 3zm13.5-9l1.96 2.5H17V9.5h2.5zm-1.5 9a1.5 1.5 0 110-3 1.5 1.5 0 010 3z',
  ORG: 'M12 2a3 3 0 013 3c0 1.3-.84 2.4-2 2.82V11h5a2 2 0 012 2v2.18c1.16.42 2 1.52 2 2.82a3 3 0 11-6 0c0-1.3.84-2.4 2-2.82V13h-5v2.18c1.16.42 2 1.52 2 2.82a3 3 0 11-6 0c0-1.3.84-2.4 2-2.82V13H6v2.18c1.16.42 2 1.52 2 2.82a3 3 0 11-6 0c0-1.3.84-2.4 2-2.82V13a2 2 0 012-2h5V7.82A2.996 2.996 0 019 5a3 3 0 013-3z',
  BELL: 'M12 22a2 2 0 002-2h-4a2 2 0 002 2zm6-6v-5c0-3.07-1.63-5.64-4.5-6.32V4a1.5 1.5 0 00-3 0v.68C7.64 5.36 6 7.92 6 11v5l-2 2v1h16v-1l-2-2z',
};

function RailIcon({ name, size = 18 }) {
  const d = ICON_PATHS[name] || ICON_PATHS.SSO;
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
      <path d={d} />
    </svg>
  );
}

export const VINACORE_RAIL_APPS = [
  { key: 'SSO',      slug: 'minisso',       label: 'Cổng SSO & Tổ chức', short: 'Cổng SSO', url: 'https://vinacore-minisso.vercel.app/portal', renderUrl: 'https://minisso-pw2f.onrender.com', suffix: '/portal' },
  { key: 'CSKH',     slug: 'minicskh',      label: 'CSKH & eTicket · MiniCSKH', short: 'CSKH', url: 'https://vinacore-minicskh.vercel.app', renderUrl: 'https://minicskh-2afa.onrender.com' },
  { key: 'DMS',      slug: 'minidms',       label: 'Bán xe & Đại lý · MiniDMS', short: 'Bán xe', url: 'https://vinacore-minidms.vercel.app', renderUrl: 'https://minidms-v2.onrender.com' },
  { key: 'SERVICE',  slug: 'miniservice',   label: 'Dịch vụ Xưởng · MiniService', short: 'Xưởng', url: 'https://vinacore-miniservice.vercel.app', renderUrl: 'https://miniservice-ev12.onrender.com' },
  { key: 'WMS',      slug: 'miniwms',       label: 'Kho vận · MiniWMS', short: 'Kho vận', url: 'https://vinacore-miniwms.vercel.app', renderUrl: 'https://miniwms-iegk.onrender.com' },
  { key: 'PARTS',    slug: 'miniparts',     label: 'Phụ tùng · MiniParts', short: 'Phụ tùng', url: 'https://vinacore-miniparts.vercel.app', renderUrl: 'https://miniparts-yzv3.onrender.com' },
  { key: 'INVOICE',  slug: 'qinvoicelite',  label: 'Hóa đơn TT78 · QinvoiceLite', short: 'Hóa đơn', url: 'https://vinacore-qinvoicelite.vercel.app', renderUrl: 'https://qinvoicelite.onrender.com' },
  { key: 'CONTRACT', slug: 'minicontract',  label: 'Hợp đồng · MiniContract', short: 'Hợp đồng', url: 'https://vinacore-minicontract.vercel.app', renderUrl: 'https://minicontract-512u.onrender.com' },
  { key: 'FORM',     slug: 'miniform',      label: 'Phê duyệt · MiniForm', short: 'Phê duyệt', url: 'https://vinacore-miniform.vercel.app', renderUrl: 'https://miniform-v2.onrender.com' },
  { key: 'DROPSHIP', slug: 'dropshipopsvn', label: 'Dropship · DropshipOpsVN', short: 'Dropship', url: 'https://vinacore-dropshipopsvn.vercel.app', renderUrl: 'https://dropshipopsvn.onrender.com' },
];

const DEFAULT_NOTIFS = [];

/**
 * Thanh App Rail dọc chuẩn SkyCS (78px, xanh đậm #00703c) có Icon SVG + Nhãn tiếng Việt rõ ràng + Chuông Thông báo + Logo Công ty + Avatar User.
 */
export function VinaAppRail({
  activeKey = '',
  userInitial = 'U',
  userAvatarUrl = '',
  userName = '',
  userEmail = '',
  userRole = '',
  companyLogoUrl = '',
  companyName = 'VinaCore Group',
  notifications = null,
  onAvatarClick = null,
}) {
  const { t } = useVinaI18n();
  const [avatarErr, setAvatarErr] = useState(false);
  const [logoErr, setLogoErr] = useState(false);
  const [notifOpen, setNotifOpen] = useState(false);
  const [sessionOpen, setSessionOpen] = useState(false);
  const [liveNotifs, setLiveNotifs] = useState(null);
  const [dbUrlMap, setDbUrlMap] = useState(() => {
    try {
      const raw = window.sessionStorage.getItem('vc_rail_db_urls_v1');
      if (raw) {
        const parsed = JSON.parse(raw);
        if (parsed && parsed.ts && Date.now() - parsed.ts < 300000 && parsed.map) return parsed.map;
      }
    } catch {}
    return {};
  });
  const [autoAvatar, setAutoAvatar] = useState('');
  const [autoUser, setAutoUser] = useState({ name: '', email: '', role: '' });
  const [readIds, setReadIds] = useState(() => {
    try {
      const raw = window.localStorage.getItem('vc_rail_read_notifs');
      return new Set(raw ? JSON.parse(raw) : []);
    } catch {
      return new Set();
    }
  });
  const [rowDetail, setRowDetail] = useState(null);
  const popRef = useRef(null);

  const markRead = (ids) => {
    setReadIds((prev) => {
      const next = new Set(prev);
      ids.forEach((id) => next.add(id));
      try { window.localStorage.setItem('vc_rail_read_notifs', JSON.stringify(Array.from(next).slice(-100))); } catch {}
      return next;
    });
  };

  // Auto-fetch live notifications from MiniSSO & hydrate user avatar/profile if not passed explicitly
  useEffect(() => {
    let alive = true;
    const isLocal = window.location.hostname === '127.0.0.1' || window.location.hostname === 'localhost';
    const isSsoHost = window.location.hostname.includes('minisso') || (isLocal && window.location.port === '5099');
    const ssoOrigin = resolvePreferredSsoUiOrigin();
    const appsApiUrl = isSsoHost ? '/api/v1/portal/apps' : `${ssoOrigin}/api/v1/portal/apps`;
    if (Object.keys(dbUrlMap).length === 0) {
      fetch(appsApiUrl, { credentials: 'omit' })
        .then((r) => (r.ok ? r.json() : null))
        .then((list) => {
          if (!alive || !Array.isArray(list)) return;
          const nextMap = {};
          list.forEach((item) => {
            if (item?.slug && item?.url) nextMap[String(item.slug).toLowerCase()] = String(item.url).replace(/\/+$/, '');
          });
          if (Object.keys(nextMap).length > 0) {
            setDbUrlMap(nextMap);
            try { window.sessionStorage.setItem('vc_rail_db_urls_v1', JSON.stringify({ ts: Date.now(), map: nextMap })); } catch {}
          }
        })
        .catch(() => {});
    }
    if (!notifications) {
      const ssoOrigin = resolvePreferredSsoUiOrigin();
      const feedUrl = (window.location.hostname.includes('minisso') || isLocal && window.location.port === '5099')
        ? '/api/v1/notifications/feed'
        : `${ssoOrigin}/api/v1/notifications/feed`;
      fetch(feedUrl, { credentials: 'omit' })
        .then((r) => (r.ok ? r.json() : null))
        .then((data) => {
          if (!alive || !data) return;
          const items = Array.isArray(data) ? data : (Array.isArray(data.items) ? data.items : null);
          if (items && items.length > 0) setLiveNotifs(items);
        })
        .catch(() => {});
    }
    if (!userAvatarUrl || !userEmail) {
      fetch('/api/auth/me', { credentials: 'include' })
        .then((r) => (r.ok ? r.json() : null))
        .then((d) => {
          if (!alive || !d) return;
          const u = d.user || d;
          const pic = u.avatarUrl || u.picture || d.avatarUrl || d.picture || '';
          if (pic && !userAvatarUrl) setAutoAvatar(pic);
          if (!userEmail && (u.email || d.email)) {
            setAutoUser({
              name: u.fullName || u.name || d.name || '',
              email: u.email || d.email || '',
              role: Array.isArray(u.roles) ? u.roles[0] : (u.role || ''),
            });
          }
        })
        .catch(() => {});
    }
    return () => { alive = false; };
  }, [notifications, userAvatarUrl, userEmail]);

  const effectiveAvatar = userAvatarUrl || autoAvatar;
  const effectiveName = userName || autoUser.name || 'Tài khoản VinaCore';
  const effectiveEmail = userEmail || autoUser.email || 'Xác thực tập trung qua MiniSSO';
  const effectiveRole = userRole || autoUser.role || '';
  const notifList = (Array.isArray(notifications) && notifications.length > 0)
    ? notifications
    : (Array.isArray(liveNotifs) && liveNotifs.length > 0 ? liveNotifs : DEFAULT_NOTIFS);
  const unreadCount = notifList.filter((n) => !readIds.has(n.id)).length;
  const appCount = Object.keys(dbUrlMap).length || VINACORE_RAIL_APPS.length;
  const effectiveLogo = companyLogoUrl || `${resolvePreferredSsoUiOrigin()}/api/v1/media/branding`;

  // Universal fallback: double-clicking ANY data table row on ANY of the 39 apps opens a clean detail modal
  // if the page did not already open its own custom modal/drawer.
  useEffect(() => {
    const countDialogs = () =>
      document.querySelectorAll('[role="dialog"], .modal, .modal-backdrop, .drawer, .vc-drawer, .vc-modal').length;

    const onDblClick = (e) => {
      const target = e.target;
      if (!target || typeof target.closest !== 'function') return;
      if (target.closest('button, a, input, select, textarea, [role="dialog"], .modal, .drawer, .vc-rail-popover')) return;
      const tr = target.closest('tbody tr');
      if (!tr) return;
      const tds = Array.from(tr.querySelectorAll('td'));
      if (tds.length === 0 || (tds.length === 1 && tds[0].hasAttribute('colspan'))) return;

      const beforeDialogs = countDialogs();
      const beforeUrl = window.location.href;
      const table = tr.closest('table');
      const headers = table
        ? Array.from(table.querySelectorAll('thead th')).map((th, i) => (th.innerText || '').trim() || `Cột ${i + 1}`)
        : [];
      const firstImg = tr.querySelector('img');
      const imgSrc = firstImg?.getAttribute('src') || '';
      const fields = tds
        .map((td, idx) => {
          const label = headers[idx] || `Thông tin ${idx + 1}`;
          if (/^(#|stt|thao tác|hành động|actions?)$/i.test(label)) return null;
          const val = (td.innerText || '').trim();
          if (!val || val === '—' || val === '-') return null;
          return { label, value: val };
        })
        .filter(Boolean);

      if (fields.length === 0) return;
      window.setTimeout(() => {
        if (window.location.href !== beforeUrl) return;
        if (countDialogs() > beforeDialogs) return;
        setRowDetail({ title: fields[0]?.value || 'Chi tiết bản ghi', imgSrc, fields });
      }, 70);
    };

    // Bắt ở pha capture: đếm hộp thoại trước khi màn của app kịp mở hộp của nó.
    document.addEventListener('dblclick', onDblClick, true);
    return () => document.removeEventListener('dblclick', onDblClick, true);
  }, []);

  useEffect(() => {
    const onDocClick = (e) => {
      if (popRef.current && !popRef.current.contains(e.target)) {
        setNotifOpen(false);
        setSessionOpen(false);
      }
    };
    document.addEventListener('mousedown', onDocClick);
    return () => document.removeEventListener('mousedown', onDocClick);
  }, []);

  return (
    <aside ref={popRef} className="vc-skycs-rail" aria-label="Thanh chuyển nhanh hệ sinh thái VinaCore">
      <div className="vc-skycs-rail-apps">
        <a
          className="vc-skycs-rail-logo"
          href={`${resolvePreferredSsoUiOrigin() || ''}/portal`}
          title={`${companyName} · ${t('rail.portal', 'Cổng')} ${appCount} ${t('rail.apps', 'Ứng dụng')}`}
          aria-label={companyName}
        >
          {effectiveLogo && !logoErr ? (
            <img
              src={effectiveLogo}
              alt={companyName}
              className="vc-skycs-rail-logo-img"
              onError={() => setLogoErr(true)}
            />
          ) : (
            <span className="vc-skycs-rail-logo-badge">VC</span>
          )}
        </a>

        {VINACORE_RAIL_APPS.map((app) => {
          const isCurrent = String(activeKey).toUpperCase() === app.key;
          const dbBase = app.slug ? dbUrlMap[app.slug] : '';
          const preferredBase = resolveSmartAppUrl({ slug: app.slug, vercelUrl: app.url?.replace(/\/portal$/, ''), renderUrl: dbBase || app.renderUrl });
          const liveHref = preferredBase !== '#' ? `${preferredBase}${app.suffix || ''}` : app.url;
          const appLabel = t(`rail.app.${app.key}.label`, app.label);
          const appShort = t(`rail.app.${app.key}.short`, app.short);
          if (isCurrent) {
            return (
              <span key={app.key} className="vc-skycs-rail-btn active" title={appLabel} aria-current="page">
                <RailIcon name={app.key} size={18} />
                <span className="vc-skycs-rail-lbl">{appShort}</span>
              </span>
            );
          }
          return (
            <a key={app.key} className="vc-skycs-rail-btn" href={liveHref} title={appLabel} aria-label={appLabel}>
              <RailIcon name={app.key} size={18} />
              <span className="vc-skycs-rail-lbl">{appShort}</span>
            </a>
          );
        })}
      </div>

      <div className="vc-skycs-rail-foot">
        <button
          type="button"
          className="vc-skycs-rail-btn vc-skycs-rail-bell"
          title="Trung tâm Thông báo"
          aria-label="Trung tâm Thông báo"
          onClick={() => {
            setNotifOpen((v) => !v);
            setSessionOpen(false);
          }}
        >
          <RailIcon name="BELL" size={18} />
          <span className="vc-skycs-rail-lbl">Thông báo</span>
          {unreadCount > 0 && <span className="vc-skycs-bell-badge">{unreadCount > 9 ? '9+' : unreadCount}</span>}
        </button>

        <a
          className="vc-skycs-rail-btn"
          href={`${resolvePreferredSsoUiOrigin() || ''}/org-chart`}
          title="Sơ đồ Tổ chức & Logo Công ty (MiniSSO)"
          aria-label="Sơ đồ Tổ chức"
        >
          <RailIcon name="ORG" size={18} />
          <span className="vc-skycs-rail-lbl">Tổ chức</span>
        </a>

        <button
          type="button"
          className="vc-skycs-rail-avatar"
          onClick={() => {
            if (onAvatarClick) {
              onAvatarClick();
            } else {
              setSessionOpen((v) => !v);
              setNotifOpen(false);
            }
          }}
          title="Phiên đăng nhập & Hồ sơ MiniSSO"
        >
          {effectiveAvatar && !avatarErr ? (
            <img
              src={effectiveAvatar}
              alt={userInitial}
              style={{ width: '100%', height: '100%', borderRadius: '50%', objectFit: 'cover' }}
              onError={() => setAvatarErr(true)}
            />
          ) : userInitial}
        </button>
      </div>

      {notifOpen && (
        <div className="vc-rail-popover" role="dialog" aria-label="Thông báo hệ thống">
          <div className="vc-rail-pop-head">
            <div>
              <div className="vc-rail-pop-title">Thông báo hệ thống</div>
              <div className="vc-rail-pop-sub">{unreadCount} thông báo chưa đọc</div>
            </div>
            <button
              type="button"
              className="vc-rail-pop-link"
              onClick={() => markRead(notifList.map((n) => n.id))}
            >
              Đánh dấu đã đọc
            </button>
          </div>
          <div className="vc-rail-pop-list">
            {notifList.length === 0 && (
              <div className="vc-rail-notif-desc" style={{ padding: 16, textAlign: 'center' }}>
                {t('rail.noNotifs', 'Chưa có thông báo')}
              </div>
            )}
            {notifList.map((n) => (
              <a
                key={n.id}
                href={n.href || '#'}
                className={`vc-rail-notif-item ${readIds.has(n.id) ? 'read' : ''}`}
                onClick={() => markRead([n.id])}
              >
                <div className="vc-rail-notif-title">
                  <span>{n.title}</span>
                  <span className="vc-rail-notif-time">{n.time || ''}</span>
                </div>
                <div className="vc-rail-notif-desc">{n.desc}</div>
              </a>
            ))}
          </div>
        </div>
      )}

      {sessionOpen && (
        <div className="vc-rail-popover vc-rail-session-pop" role="dialog" aria-label="Phiên đăng nhập MiniSSO">
          <div className="vc-rail-session-hero">
            <div className="vc-rail-session-ava">
              {effectiveAvatar && !avatarErr ? (
                <img src={effectiveAvatar} alt={userInitial} onError={() => setAvatarErr(true)} />
              ) : (
                <span>{userInitial}</span>
              )}
            </div>
            <div className="vc-rail-session-meta">
              <div className="vc-rail-session-name">{effectiveName}</div>
              <div className="vc-rail-session-email">{effectiveEmail}</div>
              <div className="vc-rail-session-badges">
                <span className="vc-rail-badge-ok">● Phiên SSO đang hoạt động</span>
                {effectiveRole && <span className="vc-rail-badge-role">{effectiveRole}</span>}
              </div>
            </div>
          </div>
          <div className="vc-rail-session-info">
            <div><strong>Tổ chức:</strong> {companyName}</div>
            <div><strong>Cơ chế bảo vệ:</strong> Đăng nhập một lần (SSO) an toàn · Phiên 72h</div>
          </div>
          <div className="vc-rail-session-actions">
            <a className="vc-btn vc-btn-primary" href={`${resolvePreferredSsoUiOrigin() || ''}/users`}>Đổi ảnh đại diện & Hồ sơ</a>
            <a className="vc-btn" href={`${resolvePreferredSsoUiOrigin() || ''}/org-chart`}>Sơ đồ Tổ chức & Logo</a>
            <a className="vc-btn" href={`${resolvePreferredSsoUiOrigin() || ''}/portal`}>{`${t('rail.openPortal', 'Mở Cổng')} ${appCount} ${t('rail.apps', 'Ứng dụng')}`}</a>
          </div>
        </div>
      )}

      {rowDetail && (
        <div
          role="dialog"
          aria-modal="true"
          aria-label="Chi tiết bản ghi"
          onClick={() => setRowDetail(null)}
          style={{
            position: 'fixed', inset: 0, zIndex: 1400, background: 'rgba(15, 23, 42, 0.5)',
            display: 'flex', alignItems: 'center', justifyContent: 'center', padding: 16
          }}
        >
          <div
            onClick={(e) => e.stopPropagation()}
            style={{
              width: '100%', maxWidth: 580, maxHeight: '85vh', overflowY: 'auto',
              background: '#ffffff', color: '#0e223d', borderRadius: 14,
              border: '1px solid #e2e8f0', boxShadow: '0 20px 50px rgba(15,23,42,0.28)'
            }}
          >
            <div style={{
              display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 12,
              padding: '14px 18px', borderBottom: '1px solid #e2e8f0', background: '#f8fafc'
            }}>
              <div style={{ display: 'flex', alignItems: 'center', gap: 10, minWidth: 0 }}>
                {rowDetail.imgSrc && (
                  <img src={rowDetail.imgSrc} alt="" style={{ width: 42, height: 42, borderRadius: 8, objectFit: 'cover', border: '1px solid #e2e8f0' }} />
                )}
                <div style={{ minWidth: 0 }}>
                  <div style={{ fontSize: 11, fontWeight: 700, color: 'var(--vc-brand)', textTransform: 'uppercase' }}>Chi tiết bản ghi</div>
                  <div style={{ fontSize: 15, fontWeight: 800, color: '#0e223d', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                    {rowDetail.title}
                  </div>
                </div>
              </div>
              <button type="button" className="vc-btn" onClick={() => setRowDetail(null)}>Đóng</button>
            </div>
            <div style={{ padding: 18, display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(220px, 1fr))', gap: 12 }}>
              {rowDetail.fields.map((f, idx) => (
                <div key={idx} style={{ padding: '9px 12px', borderRadius: 8, background: '#f8fafc', border: '1px solid #e2e8f0' }}>
                  <div style={{ fontSize: 11, fontWeight: 700, color: '#64748b', marginBottom: 3 }}>{f.label}</div>
                  <div style={{ fontSize: 13, fontWeight: 600, color: '#0e223d', wordBreak: 'break-word' }}>{f.value}</div>
                </div>
              ))}
            </div>
          </div>
        </div>
      )}
    </aside>
  );
}
