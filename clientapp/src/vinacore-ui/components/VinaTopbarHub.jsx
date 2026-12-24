import React, { useEffect, useRef, useState } from 'react';
import { useVinaI18n } from '../i18n/VinaI18nProvider.jsx';
import {
  normalizeVinaAppSlug,
  detectCurrentVinaAppSlug,
  resolveSmartAppUrl,
  probeAndCacheVercelFirst,
  lazyPrewarmRenderApp,
  resolvePreferredSsoUiOrigin,
} from '../config/appEdgeRouter.js';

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
  return (typeof import.meta !== 'undefined' && import.meta.env?.VITE_SSO_ORIGIN) || 'https://vinacore-minisso.vercel.app';
}

function resolveMiniGateOrigin() {
  if (typeof window === 'undefined') return '';
  if (window.__VINACORE_CONFIG__?.miniGateBaseUrl) {
    return String(window.__VINACORE_CONFIG__.miniGateBaseUrl).replace(/\/+$/, '');
  }
  const h = window.location.hostname.toLowerCase();
  if (h.includes('minigate')) return '';
  const envOrigin = typeof import.meta !== 'undefined' ? import.meta.env?.VITE_MINIGATE_ORIGIN : '';
  return String(envOrigin || 'https://minigate-iskv.onrender.com').replace(/\/+$/, '');
}

function normalizeAppCodeSlug(raw) {
  return normalizeVinaAppSlug(raw);
}

function resolveCurrentAppSlug() {
  if (typeof window === 'undefined') return '';
  const cfgSlug = window.__VINACORE_CONFIG__?.appSlug || window.__VINACORE_CONFIG__?.appCode;
  if (cfgSlug) return String(cfgSlug).trim().toLowerCase();
  const host = window.location.hostname.toLowerCase();
  if (host.endsWith('.vercel.app')) {
    const sub = host.slice(0, -'.vercel.app'.length).replace(/^vinacore-/, '');
    return sub.split('-')[0].toLowerCase();
  }
  if (host.endsWith('.onrender.com')) {
    const sub = host.slice(0, -'.onrender.com'.length);
    return sub.split('-')[0].toLowerCase();
  }
  return '';
}

function resolvePreferredAppUrl(app) {
  return resolveSmartAppUrl(app);
}

function resolvePortalUiUrl() {
  const origin = resolvePreferredSsoUiOrigin();
  return origin ? `${origin}/portal` : '/portal';
}

function extractSessionRoles(session) {
  const raw = [];
  const pushVal = (v) => {
    if (!v) return;
    if (Array.isArray(v)) {
      v.forEach(pushVal);
    } else if (typeof v === 'string') {
      v.split(/[,;]/).forEach((s) => {
        const clean = s.trim();
        if (clean) raw.push(clean);
      });
    }
  };
  pushVal(session?.roles);
  pushVal(session?.role);
  pushVal(session?.user?.roles);
  pushVal(session?.user?.role);
  return Array.from(new Set(raw));
}

function extractSessionEmail(session) {
  return String(
    session?.user?.email ||
    session?.email ||
    session?.user?.username ||
    session?.user?.userName ||
    ''
  ).trim();
}

function isPrivilegedFallbackRole(roles) {
  return roles.some((r) => /^(admin|superadmin)$/i.test(String(r).trim()));
}

const TOPBAR_HUB_CSS = `
.vc-tb-btn {
  display: inline-flex; align-items: center; justify-content: center; gap: 6px;
  height: 36px; min-width: 36px; padding: 0 11px;
  border: 1px solid var(--vc-line, #e2e8f0); border-radius: 9px;
  background: #ffffff; color: var(--vc-ink, #0f172a);
  font-family: inherit; font-size: 13px; font-weight: 600; line-height: 1;
  cursor: pointer; text-decoration: none; box-sizing: border-box;
  transition: background .15s, border-color .15s, color .15s;
}
.vc-tb-btn:hover, .vc-tb-btn.is-open {
  background: var(--vc-brand-soft);
  border-color: var(--vc-brand-border);
  color: var(--vc-brand);
}
.vc-tb-btn-label { white-space: nowrap; }
.vc-tb-icon { width: 36px; padding: 0; position: relative; }
.vc-tb-badge {
  position: absolute; top: -5px; right: -5px; min-width: 18px; height: 18px; padding: 0 5px;
  border-radius: 999px; background: #dc2626; color: #ffffff;
  font-size: 10.5px; font-weight: 700; box-sizing: border-box;
  display: inline-flex; align-items: center; justify-content: center; border: 2px solid #ffffff;
}
.vc-pop {
  position: absolute; top: calc(100% + 8px); z-index: 1350;
  width: min(460px, 92vw); max-width: calc(100vw - 24px);
  background: #ffffff; border: 1px solid #e2e8f0; border-radius: 14px;
  box-shadow: 0 20px 50px rgba(15, 23, 42, 0.18);
  padding: 12px; box-sizing: border-box; color: #0f172a; text-align: left;
}
.vc-pop-left { left: 0; }
.vc-pop-right { right: 0; width: min(380px, 92vw); }
.vc-pop-head {
  display: flex; align-items: center; justify-content: space-between; gap: 8px;
  margin-bottom: 10px; font-size: 13px; color: #0f172a;
}
.vc-pop-head strong { font-weight: 700; color: #0f172a; }
.vc-pop-tabs {
  display: flex; gap: 4px; padding: 3px; margin-bottom: 10px;
  border-radius: 9px; background: #f1f5f9; border: 1px solid #e2e8f0;
}
.vc-pop-tab {
  flex: 1; border: none; background: transparent; border-radius: 7px; padding: 5px 8px;
  font: inherit; font-size: 11.5px; font-weight: 600; color: #475569; cursor: pointer;
  transition: background .15s, color .15s, box-shadow .15s;
}
.vc-pop-tab:hover { color: #0f172a; }
.vc-pop-tab.is-active {
  background: #ffffff; color: var(--vc-brand);
  box-shadow: 0 1px 2px rgba(15, 23, 42, 0.08);
}
.vc-pop-link {
  display: inline-flex; align-items: center; gap: 3px; border: none; background: none;
  padding: 4px 0; font: inherit; font-size: 12px; font-weight: 700;
  color: var(--vc-brand); cursor: pointer; text-decoration: none; white-space: nowrap;
}
.vc-pop-link:hover { text-decoration: underline; }
.vc-pop-search { position: relative; margin-bottom: 10px; }
.vc-pop-search svg {
  position: absolute; left: 10px; top: 50%; transform: translateY(-50%);
  color: #64748b; pointer-events: none;
}
.vc-pop-search input {
  width: 100%; box-sizing: border-box; padding: 7px 10px 7px 34px; min-height: 36px;
  font-family: inherit; font-size: 13px; color: #0f172a;
  border: 1px solid #e2e8f0; border-radius: 8px; background: #f8fafc; outline: none;
}
.vc-pop-search input:focus {
  border-color: var(--vc-brand); background: #ffffff;
  box-shadow: 0 0 0 3px color-mix(in srgb, var(--vc-brand) 14%, transparent);
}
.vc-pop-grid {
  display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 8px;
  max-height: 340px; overflow-y: auto; padding: 1px;
}
.vc-pop-app {
  display: flex; flex-direction: column; gap: 2px; padding: 9px 10px;
  border-radius: 9px; border: 1px solid #e2e8f0; background: #f8fafc;
  min-width: 0; text-decoration: none; box-sizing: border-box;
  transition: border-color .15s, background .15s, transform .15s, box-shadow .15s;
}
.vc-pop-app:hover {
  border-color: var(--vc-brand); background: #ffffff;
  transform: translateY(-1px); box-shadow: 0 4px 12px rgba(15, 23, 42, 0.08);
}
.vc-pop-app-name {
  font-size: 12.5px; font-weight: 700; color: var(--vc-brand);
  white-space: nowrap; overflow: hidden; text-overflow: ellipsis; line-height: 1.35;
}
.vc-pop-app-cat {
  font-size: 11px; color: #64748b;
  white-space: nowrap; overflow: hidden; text-overflow: ellipsis; line-height: 1.3;
}
.vc-pop-list { display: flex; flex-direction: column; gap: 8px; max-height: 320px; overflow-y: auto; }
.vc-pop-notif {
  display: block; padding: 9px 11px; border-radius: 9px;
  border: 1px solid #e2e8f0; background: #ffffff; color: #0f172a; text-decoration: none;
}
.vc-pop-notif.unread { background: var(--vc-brand-soft); border-color: var(--vc-brand-border); }
.vc-pop-notif-title { font-size: 12.5px; font-weight: 700; color: #0f172a; }
.vc-pop-notif-desc { font-size: 11.5px; color: #475569; margin-top: 2px; }
.vc-pop-empty {
  grid-column: 1 / -1; text-align: center; color: #64748b; font-size: 12.5px; padding: 16px;
}
@media (max-width: 480px) {
  .vc-pop-grid { grid-template-columns: 1fr; }
}
`;

function installTopbarHubCssOnce() {
  if (typeof document === 'undefined') return;
  if (document.getElementById('vc-topbar-hub-css')) return;
  const style = document.createElement('style');
  style.id = 'vc-topbar-hub-css';
  style.textContent = TOPBAR_HUB_CSS;
  document.head.appendChild(style);
}

/**
 * Nút chuyển ứng dụng dạng lưới (⊞ Ứng dụng) đặt trên Topbar — kiểm soát tập trung bởi MiniGate App-Access RBAC.
 * - Tài khoản công khai / chưa đăng nhập (/api/auth/session -> !authenticated): ẨN HOÀN TOÀN (return null).
 * - Đã đăng nhập: hỏi MiniGate (/api/v1/app-access/allowed-apps) với timeout 4s; fail-closed cho role thường,
 *   chỉ fallback khi user có role Admin/SuperAdmin; lọc chặt danh sách MiniSSO theo allowedAppSlugs.
 */
export function VinaAppSwitcherButton() {
  const { t } = useVinaI18n();
  const [open, setOpen] = useState(false);
  const [access, setAccess] = useState({
    ready: false,
    allowSwitcher: false,
    allowedAll: false,
    allowedAppSlugs: []
  });
  const [apps, setApps] = useState([]);
  const [appsLoaded, setAppsLoaded] = useState(false);
  const [q, setQ] = useState('');
  const wrapRef = useRef(null);
  const hoverPrewarmRef = useRef(null);

  useEffect(() => {
    installTopbarHubCssOnce();
    if (typeof window !== 'undefined' && window.location.hostname.endsWith('.vercel.app')) {
      const slug = detectCurrentVinaAppSlug(window.location.hostname);
      if (slug && slug !== 'minisso') {
        lazyPrewarmRenderApp(slug);
      }
    }
    return () => {
      if (hoverPrewarmRef.current) window.clearTimeout(hoverPrewarmRef.current);
    };
  }, []);

  useEffect(() => {
    let alive = true;
    const hideAll = () => {
      if (alive) {
        setAccess({ ready: true, allowSwitcher: false, allowedAll: false, allowedAppSlugs: [] });
      }
    };

    const resolveAccess = async () => {
      let session = null;
      try {
        const sRes = await fetch('/api/auth/session', { credentials: 'include' });
        if (!sRes.ok) {
          hideAll();
          return;
        }
        session = await sRes.json();
      } catch {
        hideAll();
        return;
      }

      // CRITICAL PUBLIC GATE: công khai / chưa đăng nhập tuyệt đối không render nút ⊞ Ứng dụng
      if (!session?.authenticated) {
        hideAll();
        return;
      }

      const email = extractSessionEmail(session);
      const roles = extractSessionRoles(session);
      const currentApp = resolveCurrentAppSlug();
      const miniGateOrigin = resolveMiniGateOrigin();

      // 1. Ưu tiên claim app_access ký trực tiếp từ JWT MiniSSO (0ms, không chờ MiniGate)
      const jwtApps = Array.isArray(session?.appAccess)
        ? session.appAccess.map((s) => normalizeAppCodeSlug(s)).filter(Boolean)
        : [];
      if (jwtApps.length > 0) {
        const isAll = jwtApps.includes('all') || isPrivilegedFallbackRole(roles);
        const nextAccess = {
          ready: true,
          allowSwitcher: isAll || jwtApps.length > 1,
          allowedAll: isAll,
          allowedAppSlugs: isAll ? ['*'] : jwtApps
        };
        if (alive) setAccess(nextAccess);
        return;
      }

      const cacheKey = `vc_app_access_v1:${email.toLowerCase()}:${roles.join(',').toLowerCase()}:${currentApp}`;
      try {
        const cachedRaw = sessionStorage.getItem(cacheKey);
        if (cachedRaw) {
          const cached = JSON.parse(cachedRaw);
          if (cached && Number(cached.exp || 0) > Date.now() && alive) {
            setAccess({
              ready: true,
              allowSwitcher: Boolean(cached.allowSwitcher),
              allowedAll: Boolean(cached.allowedAll),
              allowedAppSlugs: Array.isArray(cached.allowedAppSlugs) ? cached.allowedAppSlugs : []
            });
            return;
          }
        }
      } catch {}

      const params = new URLSearchParams();
      if (email) params.set('email', email);
      if (roles.length > 0) params.set('roles', roles.join(','));
      if (currentApp) params.set('currentApp', currentApp);

      const ctrl = typeof AbortController !== 'undefined' ? new AbortController() : null;
      const timer = ctrl ? window.setTimeout(() => ctrl.abort(), 10000) : null;
      try {
        const res = await fetch(`${miniGateOrigin}/api/v1/app-access/allowed-apps?${params.toString()}`, {
          credentials: miniGateOrigin ? 'omit' : 'include',
          signal: ctrl?.signal
        });
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
        const data = await res.json();
        if (!alive) return;
        const allowedAll = Boolean(data?.allowedAll);
        const slugs = Array.isArray(data?.allowedAppSlugs)
          ? data.allowedAppSlugs.map((s) => String(s || '').trim().toLowerCase()).filter(Boolean)
          : [];
        const hasMultipleApps = allowedAll || slugs.filter((s) => s !== '*').length > 1;
        const nextAccess = {
          ready: true,
          allowSwitcher: Boolean(data?.allowSwitcher) && hasMultipleApps,
          allowedAll,
          allowedAppSlugs: slugs
        };
        setAccess(nextAccess);
        try {
          sessionStorage.setItem(cacheKey, JSON.stringify({ ...nextAccess, exp: Date.now() + 5 * 60 * 1000 }));
        } catch {}
      } catch {
        if (!alive) return;
        // Fail-closed cho mọi role không phải Admin / SuperAdmin khi MiniGate không phản hồi
        if (isPrivilegedFallbackRole(roles)) {
          setAccess({ ready: true, allowSwitcher: true, allowedAll: true, allowedAppSlugs: ['*'] });
        } else {
          hideAll();
        }
      } finally {
        if (timer) window.clearTimeout(timer);
      }
    };

    resolveAccess();
    return () => { alive = false; };
  }, []);

  useEffect(() => {
    const onDown = (e) => {
      if (wrapRef.current && !wrapRef.current.contains(e.target)) setOpen(false);
    };
    document.addEventListener('mousedown', onDown);
    return () => document.removeEventListener('mousedown', onDown);
  }, []);

  useEffect(() => {
    if (!open || !access.allowSwitcher || appsLoaded) return;
    let alive = true;
    const base = resolveSsoOrigin();
    const vercelSsoBase = window.location.hostname.includes('minisso') ? '' : resolvePreferredSsoUiOrigin();
    const candidates = Array.from(new Set([vercelSsoBase, base, 'https://minisso-pw2f.onrender.com'].filter((v) => v !== undefined)));
    (async () => {
      let loaded = [];
      for (const origin of candidates) {
        try {
          const r = await fetch(`${origin}/api/v1/portal/apps`, { credentials: 'omit' });
          if (r.ok) {
            const list = await r.json();
            if (Array.isArray(list) && list.length > 0) {
              loaded = list;
              break;
            }
          }
        } catch {
          // try next fallback origin
        }
      }
      if (!alive) return;
      const allowedSet = new Set(access.allowedAppSlugs.map((s) => normalizeAppCodeSlug(s)));
      const permitted = access.allowedAll
        ? loaded
        : loaded.filter((a) => allowedSet.has(normalizeAppCodeSlug(a?.slug)));
      setApps(permitted);
      setAppsLoaded(true);
    })();
    return () => { alive = false; };
  }, [open, access.allowSwitcher, access.allowedAll, access.allowedAppSlugs, appsLoaded]);

  if (!access.ready || !access.allowSwitcher) return null;
  if (appsLoaded && apps.length <= 1) return null;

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
            {access.allowedAll && (
              <a
                className="vc-pop-link"
                href={resolvePortalUiUrl()}
                onMouseEnter={() => { probeAndCacheVercelFirst({ slug: 'minisso', renderUrl: 'https://minisso-pw2f.onrender.com' }); }}
                onClick={() => setOpen(false)}
              >
                {t('topbar.view_all', 'Xem tất cả')} <ArrowUpRightIcon />
              </a>
            )}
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
                href={resolvePreferredAppUrl(a)}
                target="_blank"
                rel="noopener noreferrer"
                onMouseEnter={() => {
                  probeAndCacheVercelFirst(a).then((res) => {
                    if (res?.fallback) {
                      setApps((prev) => prev.map((x) => (x.slug === a.slug ? { ...x, preferredHost: 'render' } : x)));
                    }
                  }).catch(() => {});
                  if (hoverPrewarmRef.current) window.clearTimeout(hoverPrewarmRef.current);
                  hoverPrewarmRef.current = window.setTimeout(() => lazyPrewarmRenderApp(a), 250);
                }}
                onMouseLeave={() => {
                  if (hoverPrewarmRef.current) window.clearTimeout(hoverPrewarmRef.current);
                }}
                onClick={() => { lazyPrewarmRenderApp(a); setOpen(false); }}
                className="vc-pop-app"
              >
                <span className="vc-pop-app-name">{a.name}</span>
                <span className="vc-pop-app-cat">{a.catLabel}</span>
              </a>
            ))}
            {filtered.length === 0 && (
              <div className="vc-pop-empty">
                {appsLoaded
                  ? t('portal.no_match', 'Không tìm thấy ứng dụng phù hợp.')
                  : t('common.loading', 'Đang tải danh sách ứng dụng...')}
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  );
}

/**
 * Mở hộp thoại Xem trước & In PDF chuẩn A4 toàn cục (qua VinaRowDetailHost).
 * Chấp nhận Blob hoặc URL (blob:/http:/relative). Tự động fallback tải trực tiếp nếu host chưa mount.
 */
export function openVinaPdfPreview(blobOrUrl, title = 'Xem trước tài liệu PDF', fileName = 'document.pdf', extra = {}) {
  if (typeof window === 'undefined' || !blobOrUrl) return false;
  const isBlob = typeof Blob !== 'undefined' && blobOrUrl instanceof Blob;
  const url = isBlob ? URL.createObjectURL(blobOrUrl) : String(blobOrUrl);
  const safeName = fileName || 'document.pdf';
  const safeTitle = title || safeName;
  const revokeOnClose = extra.revokeOnClose ?? isBlob;

  if (typeof window.__VINACORE_OPEN_PDF_PREVIEW__ === 'function') {
    window.__VINACORE_OPEN_PDF_PREVIEW__({
      url,
      title: safeTitle,
      fileName: safeName,
      onDownload: extra.onDownload,
      revokeOnClose
    });
    return true;
  }

  const a = document.createElement('a');
  a.href = url;
  a.download = safeName;
  document.body.appendChild(a);
  a.click();
  a.remove();
  if (revokeOnClose) {
    window.setTimeout(() => URL.revokeObjectURL(url), 1500);
  }
  return false;
}

/**
 * Chuông thông báo gọn trên Topbar.
 * Mặc định hiển thị thông báo thuộc riêng hệ thống hiện tại (/api/v1/notifications/feed same-origin);
 * cho phép chuyển tab sang "Toàn hệ sinh thái" (MiniSSO) theo nhu cầu.
 */
export function VinaNotifBell() {
  const { t } = useVinaI18n();
  const [open, setOpen] = useState(false);
  const [tab, setTab] = useState('app');
  const [appItems, setAppItems] = useState([]);
  const [available, setAvailable] = useState(true);
  const [ecoItems, setEcoItems] = useState([]);
  const [ecoLoaded, setEcoLoaded] = useState(false);
  const [ecoLoading, setEcoLoading] = useState(false);
  const [readIds, setReadIds] = useState(() => {
    try {
      const raw = window.localStorage.getItem('vc_rail_read_notifs');
      return new Set(raw ? JSON.parse(raw) : []);
    } catch { return new Set(); }
  });
  const wrapRef = useRef(null);
  const hostScope = typeof window !== 'undefined' ? window.location.host : 'local';

  useEffect(() => {
    installTopbarHubCssOnce();
  }, []);

  useEffect(() => {
    const onDown = (e) => {
      if (wrapRef.current && !wrapRef.current.contains(e.target)) setOpen(false);
    };
    document.addEventListener('mousedown', onDown);
    return () => document.removeEventListener('mousedown', onDown);
  }, []);

  // Tải thông báo nội bộ của đúng ứng dụng hiện tại (same-origin, không rò rỉ thông báo MiniSSO)
  useEffect(() => {
    let alive = true;
    fetch('/api/v1/notifications/feed', { credentials: 'include' })
      .then((r) => (r.ok ? r.json() : null))
      .then((d) => {
        if (!alive || !d) return;
        setAvailable(d.available !== false);
        const list = Array.isArray(d) ? d : (Array.isArray(d.items) ? d.items : []);
        setAppItems(list);
      })
      .catch(() => {});
    return () => { alive = false; };
  }, []);

  // Chỉ tải thông báo toàn hệ sinh thái (MiniSSO) khi người dùng chủ động chuyển sang tab Toàn hệ sinh thái
  useEffect(() => {
    if (!open || tab !== 'ecosystem' || ecoLoaded) return;
    let alive = true;
    setEcoLoading(true);
    const base = resolveSsoOrigin();
    fetch(`${base}/api/v1/notifications/feed`, { credentials: base ? 'omit' : 'include' })
      .then((r) => (r.ok ? r.json() : null))
      .then((d) => {
        if (!alive) return;
        const list = d ? (Array.isArray(d) ? d : (Array.isArray(d.items) ? d.items : [])) : [];
        setEcoItems(list);
        setEcoLoaded(true);
      })
      .catch(() => {
        if (alive) setEcoLoaded(true);
      })
      .finally(() => {
        if (alive) setEcoLoading(false);
      });
    return () => { alive = false; };
  }, [open, tab, ecoLoaded]);

  const scopeKey = (scope, id) => (scope === 'app' ? `app:${hostScope}:${id}` : `eco:${id}`);
  const activeItems = tab === 'app' ? appItems : ecoItems;
  const appUnread = appItems.filter((n) => !readIds.has(scopeKey('app', n.id)) && !readIds.has(n.id)).length;
  const activeUnread = activeItems.filter((n) => !readIds.has(scopeKey(tab, n.id)) && !readIds.has(n.id)).length;

  const markAllRead = () => {
    const next = new Set(readIds);
    activeItems.forEach((n) => next.add(scopeKey(tab, n.id)));
    setReadIds(next);
    try { window.localStorage.setItem('vc_rail_read_notifs', JSON.stringify(Array.from(next).slice(-150))); } catch {}
  };

  if (!available) return null;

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
        {appUnread > 0 && (
          <span className="vc-tb-badge">{appUnread > 9 ? '9+' : appUnread}</span>
        )}
      </button>

      {open && (
        <div
          role="dialog"
          aria-label={t('topbar.notifications_title', 'Thông báo hệ thống')}
          className="vc-pop vc-pop-right"
        >
          <div className="vc-pop-head">
            <strong>{t('topbar.notifications', 'Thông báo')} ({activeItems.length})</strong>
            {activeUnread > 0 && (
              <button type="button" className="vc-pop-link" onClick={markAllRead}>
                {t('topbar.mark_read', 'Đánh dấu đã đọc')}
              </button>
            )}
          </div>
          <div className="vc-pop-tabs" role="tablist" aria-label={t('topbar.notifications_title', 'Thông báo hệ thống')}>
            <button
              type="button"
              role="tab"
              aria-selected={tab === 'app'}
              onClick={() => setTab('app')}
              className={`vc-pop-tab${tab === 'app' ? ' is-active' : ''}`}
            >
              {t('topbar.notif_this_app', 'Hệ thống này')}
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={tab === 'ecosystem'}
              onClick={() => setTab('ecosystem')}
              className={`vc-pop-tab${tab === 'ecosystem' ? ' is-active' : ''}`}
            >
              {t('topbar.notif_ecosystem', 'Toàn hệ sinh thái')}
            </button>
          </div>
          <div className="vc-pop-list">
            {tab === 'ecosystem' && ecoLoading ? (
              <div className="vc-pop-empty">Đang tải thông báo...</div>
            ) : activeItems.length === 0 ? (
              <div className="vc-pop-empty">
                {tab === 'app'
                  ? t('topbar.no_app_notifications', 'Chưa có thông báo mới trong hệ thống này.')
                  : t('topbar.no_notifications', 'Chưa có thông báo mới.')}
              </div>
            ) : activeItems.map((n) => {
              const isRead = readIds.has(scopeKey(tab, n.id)) || readIds.has(n.id);
              return (
                <a
                  key={`${tab}-${n.id}`}
                  href={n.href || '#'}
                  onClick={() => setOpen(false)}
                  className={`vc-pop-notif${isRead ? '' : ' unread'}`}
                >
                  <div className="vc-pop-notif-title">{n.title}</div>
                  {n.desc && <div className="vc-pop-notif-desc">{n.desc}</div>}
                </a>
              );
            })}
          </div>
        </div>
      )}
    </div>
  );
}

/**
 * Mở hộp thoại Phóng to ảnh / QR / Barcode / Con dấu / Sơ đồ SVG toàn cục (qua VinaRowDetailHost).
 */
export function openVinaMediaZoom(opts) {
  if (typeof window === 'undefined' || !opts) return false;
  const payload = typeof opts === 'string' ? { src: opts } : opts;
  if (!payload.src) return false;
  if (typeof window.__VINACORE_OPEN_MEDIA_ZOOM__ === 'function') {
    window.__VINACORE_OPEN_MEDIA_ZOOM__(payload);
    return true;
  }
  return false;
}

function installSilentRefreshFetchOnce() {
  if (typeof window === 'undefined' || typeof window.fetch !== 'function') return;
  if (window.__VINACORE_SILENT_REFRESH_FETCH__) return;
  const nativeFetch = window.fetch.bind(window);
  let inFlightRefresh = null;

  const isSameOriginApi = (input) => {
    try {
      const rawUrl = typeof input === 'string' ? input : (input && typeof input.url === 'string' ? input.url : '');
      if (!rawUrl) return false;
      const u = new URL(rawUrl, window.location.origin);
      if (u.origin !== window.location.origin) return false;
      if (!u.pathname.startsWith('/api/')) return false;
      if (u.pathname.startsWith('/api/auth/')) return false;
      return true;
    } catch {
      return false;
    }
  };

  window.fetch = async (input, init) => {
    const resp = await nativeFetch(input, init);
    if (resp.status !== 401 || !isSameOriginApi(input)) return resp;
    if (init && init._vcRefreshRetried) return resp;
    if (typeof Request !== 'undefined' && input instanceof Request && input.bodyUsed) return resp;

    try {
      if (!inFlightRefresh) {
        inFlightRefresh = nativeFetch('/api/auth/refresh', {
          method: 'POST',
          credentials: 'include'
        })
          .then((r) => (r.ok ? r.json().catch(() => ({ refreshed: true })) : { refreshed: false }))
          .catch(() => ({ refreshed: false }))
          .finally(() => { inFlightRefresh = null; });
      }
      const refreshResult = await inFlightRefresh;
      if (!refreshResult || !refreshResult.refreshed) return resp;

      const retryInit = init ? { ...init, _vcRefreshRetried: true } : { _vcRefreshRetried: true };
      return await nativeFetch(input, retryInit);
    } catch {
      return resp;
    }
  };
  window.__VINACORE_SILENT_REFRESH_FETCH__ = true;
}

function serializeSvgToDataUrl(svgEl) {
  try {
    const clone = svgEl.cloneNode(true);
    if (!clone.getAttribute('xmlns')) clone.setAttribute('xmlns', 'http://www.w3.org/2000/svg');
    const rect = svgEl.getBoundingClientRect();
    if (!clone.getAttribute('viewBox') && rect.width > 0 && rect.height > 0) {
      clone.setAttribute('viewBox', `0 0 ${Math.round(rect.width)} ${Math.round(rect.height)}`);
    }
    if (!clone.getAttribute('width') && rect.width > 0) clone.setAttribute('width', String(Math.round(rect.width)));
    if (!clone.getAttribute('height') && rect.height > 0) clone.setAttribute('height', String(Math.round(rect.height)));
    const markup = new XMLSerializer().serializeToString(clone);
    return `data:image/svg+xml;charset=utf-8,${encodeURIComponent(markup)}`;
  } catch {
    return null;
  }
}

/**
 * Fallback double-click chi tiết dòng bảng toàn cục + Universal PDF Print Preview Modal (A4)
 * + Universal Click-to-Zoom Lightbox (QR / Barcode / Ảnh / Con dấu / Sơ đồ SVG)
 * + Silent Refresh Token 401 Interceptor.
 */
export function VinaRowDetailHost() {
  const { t } = useVinaI18n();
  const [rowDetail, setRowDetail] = useState(null);
  const [pdfPreview, setPdfPreview] = useState(null);
  const [pdfReady, setPdfReady] = useState(false);
  const [mediaZoom, setMediaZoom] = useState(null);
  const [zoomScale, setZoomScale] = useState(1);
  const [zoomRotate, setZoomRotate] = useState(0);
  const iframeRef = useRef(null);
  const activePdfRef = useRef(null);

  useEffect(() => {
    installSilentRefreshFetchOnce();
    if (typeof document !== 'undefined' && !document.getElementById('vc-universal-zoom-css')) {
      const style = document.createElement('style');
      style.id = 'vc-universal-zoom-css';
      style.textContent = [
        '[data-zoomable="1"], [data-zoomable="true"], [data-zoomable],',
        'img[src*="qr" i]:not([data-no-zoom="1"]), img[alt*="qr" i]:not([data-no-zoom="1"]),',
        'img[alt*="barcode" i]:not([data-no-zoom="1"]), img[alt*="mã vạch" i]:not([data-no-zoom="1"]),',
        'img.qr-thumb:not([data-no-zoom="1"]), .qr-svg-box svg:not([data-no-zoom="1"]),',
        'table img:not([data-no-zoom="1"]):not(.vc-no-zoom) { cursor: zoom-in; }'
      ].join('\n');
      document.head.appendChild(style);
    }
  }, []);

  const closeMediaZoom = () => {
    setMediaZoom(null);
    setZoomScale(1);
    setZoomRotate(0);
  };

  useEffect(() => {
    const openZoomHandler = (opts) => {
      if (!opts || !opts.src) return;
      setZoomScale(1);
      setZoomRotate(0);
      setMediaZoom({
        src: String(opts.src),
        title: opts.title || 'Xem phóng to',
        subtitle: opts.subtitle || '',
        kind: opts.kind || 'image', // 'qr' | 'barcode' | 'diagram' | 'seal' | 'image'
        downloadName: opts.downloadName || (opts.kind === 'diagram' ? 'diagram.svg' : 'vinacore-media.png')
      });
    };
    window.__VINACORE_OPEN_MEDIA_ZOOM__ = openZoomHandler;
    return () => {
      if (window.__VINACORE_OPEN_MEDIA_ZOOM__ === openZoomHandler) {
        delete window.__VINACORE_OPEN_MEDIA_ZOOM__;
      }
    };
  }, []);

  useEffect(() => {
    if (!mediaZoom) return undefined;
    const onKeyDown = (e) => {
      if (e.key === 'Escape') closeMediaZoom();
      else if (e.key === '+' || e.key === '=') setZoomScale((s) => Math.min(2.5, Number((s + 0.25).toFixed(2))));
      else if (e.key === '-') setZoomScale((s) => Math.max(0.5, Number((s - 0.25).toFixed(2))));
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [mediaZoom]);

  useEffect(() => {
    const countDialogs = () =>
      document.querySelectorAll('[role="dialog"], .modal, .modal-backdrop, .vc-lightbox, .qr-zoom-backdrop').length;
    const openIfNoCustomModal = (beforeDialogs, payload) => {
      window.setTimeout(() => {
        if (countDialogs() > beforeDialogs) return;
        setZoomScale(1);
        setZoomRotate(0);
        setMediaZoom(payload);
      }, 45);
    };

    const onGlobalClick = (e) => {
      if (e.defaultPrevented || e.button !== 0) return;
      const target = e.target;
      if (!target || typeof target.closest !== 'function') return;
      if (target.closest('[data-no-zoom="1"], [data-custom-zoom="1"], [data-vc-lightbox="1"], .qr-zoom-trigger')) return;

      const beforeDialogs = countDialogs();
      const img = target.closest('img');
      if (img) {
        if (img.classList.contains('vc-no-zoom') || img.closest('.vc-tb-avatar, .vc-brand-logo, .vc-sidebar-logo')) return;
        const src = img.currentSrc || img.getAttribute('src') || '';
        if (!src) return;
        const rect = img.getBoundingClientRect();
        const explicitZoom = img.hasAttribute('data-zoomable') || Boolean(img.closest('[data-zoomable]'));
        const metaText = `${src} ${img.alt || ''} ${img.title || ''} ${img.className || ''}`;
        const isQr = /\b(qr|qrcode|vietqr|totp)\b|\/qr\b|qr[_-]|tem qr|mã qr/i.test(metaText) || Boolean(img.closest('.qr-box, .qr-card, .qr-thumb-wrap, .qr-svg-box'));
        const isBarcode = /\b(barcode|code128|ean13)\b|mã vạch/i.test(metaText);
        const isSeal = /\b(seal|cert|signature|stamp)\b|con dấu|chữ ký|chứng thư/i.test(metaText);
        const insideInteractive = Boolean(img.closest('button, a'));
        if (insideInteractive && !explicitZoom && !isQr && !isBarcode) return;
        const maxDim = Math.max(rect.width, rect.height, img.naturalWidth || 0, img.naturalHeight || 0);
        if (!explicitZoom && !isQr && !isBarcode && maxDim < 40) return;

        const kind = isQr ? 'qr' : (isBarcode ? 'barcode' : (isSeal ? 'seal' : 'image'));
        const title = img.getAttribute('data-zoom-title') || img.title || img.alt || (
          kind === 'qr' ? 'Mã QR (Phóng to sẵn sàng quét)' :
          kind === 'barcode' ? 'Mã vạch (Phóng to sẵn sàng quét)' :
          kind === 'seal' ? 'Con dấu / Chữ ký số' : 'Ảnh phóng to'
        );
        const subtitle = img.getAttribute('data-zoom-subtitle') || '';
        openIfNoCustomModal(beforeDialogs, {
          src,
          title,
          subtitle,
          kind,
          downloadName: `${kind}-${Date.now()}.png`
        });
        return;
      }

      const svg = target.closest('svg');
      if (svg) {
        if (svg.closest('.recharts-wrapper') && !svg.hasAttribute('data-zoomable')) return;
        const explicitZoom = svg.hasAttribute('data-zoomable') || Boolean(svg.closest('[data-zoomable]'));
        const isQrBox = Boolean(svg.closest('.qr-svg-box, .qr-code, .qr-box, .barcode-box'));
        const isRoleImg = svg.getAttribute('role') === 'img';
        const rect = svg.getBoundingClientRect();
        const isLargeContentSvg = rect.width >= 88 && rect.height >= 88;
        if (!explicitZoom && !isQrBox && !(isRoleImg && isLargeContentSvg)) return;
        if (svg.closest('button, a') && !explicitZoom && !isQrBox) return;

        const dataUrl = serializeSvgToDataUrl(svg);
        if (!dataUrl) return;
        const kind = isQrBox ? 'qr' : 'diagram';
        const title = svg.getAttribute('data-zoom-title') || svg.getAttribute('aria-label') || (kind === 'qr' ? 'Mã QR (Phóng to)' : 'Sơ đồ / Biểu đồ phóng to');
        openIfNoCustomModal(beforeDialogs, {
          src: dataUrl,
          title,
          subtitle: svg.getAttribute('data-zoom-subtitle') || '',
          kind,
          downloadName: `${kind}-${Date.now()}.svg`
        });
      }
    };
    document.addEventListener('click', onGlobalClick);
    return () => document.removeEventListener('click', onGlobalClick);
  }, []);

  const closePdfPreview = () => {
    const current = activePdfRef.current;
    activePdfRef.current = null;
    setPdfReady(false);
    setPdfPreview(null);
    if (current?.revokeOnClose && current?.url && String(current.url).startsWith('blob:')) {
      window.setTimeout(() => {
        try { URL.revokeObjectURL(current.url); } catch {}
      }, 300);
    }
  };

  useEffect(() => {
    const openHandler = (opts) => {
      if (!opts || !opts.url) return;
      const prev = activePdfRef.current;
      if (prev?.revokeOnClose && prev?.url && prev.url !== opts.url && String(prev.url).startsWith('blob:')) {
        try { URL.revokeObjectURL(prev.url); } catch {}
      }
      const next = {
        url: String(opts.url),
        title: opts.title || opts.fileName || 'Xem trước tài liệu PDF',
        fileName: opts.fileName || 'document.pdf',
        onDownload: typeof opts.onDownload === 'function' ? opts.onDownload : null,
        revokeOnClose: Boolean(opts.revokeOnClose)
      };
      activePdfRef.current = next;
      setPdfReady(false);
      setPdfPreview(next);
    };
    window.__VINACORE_OPEN_PDF_PREVIEW__ = openHandler;
    return () => {
      if (window.__VINACORE_OPEN_PDF_PREVIEW__ === openHandler) {
        delete window.__VINACORE_OPEN_PDF_PREVIEW__;
      }
      const current = activePdfRef.current;
      if (current?.revokeOnClose && current?.url && String(current.url).startsWith('blob:')) {
        try { URL.revokeObjectURL(current.url); } catch {}
      }
    };
  }, []);

  useEffect(() => {
    if (!pdfPreview) return undefined;
    const onKeyDown = (e) => {
      if (e.key === 'Escape') closePdfPreview();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [pdfPreview]);

  useEffect(() => {
    const countDialogs = () =>
      document.querySelectorAll('[role="dialog"], .modal, .modal-backdrop, .drawer, .vc-drawer, .vc-modal').length;
    const onDblClick = (e) => {
      const target = e.target;
      if (!target || typeof target.closest !== 'function') return;
      if (target.closest('button, a, input, select, textarea, [role="dialog"], .modal, .drawer')) return;
      const tr = target.closest('tbody tr');
      if (!tr || !tr.isConnected || tr.closest('[data-no-row-detail="true"]')) return;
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
        if (!tr.isConnected || tr.closest('[data-no-row-detail="true"]') || window.location.href !== beforeUrl || countDialogs() > beforeDialogs) return;
        setRowDetail({ title: fields[0]?.value || 'Chi tiết bản ghi', fields });
      }, 120);
    };
    // Bắt ở pha capture: đếm hộp thoại trước khi màn của app kịp mở hộp của nó.
    document.addEventListener('dblclick', onDblClick, true);
    return () => document.removeEventListener('dblclick', onDblClick, true);
  }, []);

  const handlePrintPdf = () => {
    if (!pdfPreview) return;
    try {
      const win = iframeRef.current?.contentWindow;
      if (win && typeof win.print === 'function') {
        win.focus();
        win.print();
        return;
      }
    } catch {}
    window.open(pdfPreview.url, '_blank', 'noopener,noreferrer');
  };

  const handleDownloadPdf = () => {
    if (!pdfPreview) return;
    if (pdfPreview.onDownload) {
      pdfPreview.onDownload();
      return;
    }
    const a = document.createElement('a');
    a.href = pdfPreview.url;
    a.download = pdfPreview.fileName || 'document.pdf';
    document.body.appendChild(a);
    a.click();
    a.remove();
  };

  const handleDownloadMedia = () => {
    if (!mediaZoom?.src) return;
    const a = document.createElement('a');
    a.href = mediaZoom.src;
    a.download = mediaZoom.downloadName || 'vinacore-media.png';
    document.body.appendChild(a);
    a.click();
    a.remove();
  };

  if (!rowDetail && !pdfPreview && !mediaZoom) return null;

  return (
    <>
      {mediaZoom && (
        <div
          role="dialog"
          aria-modal="true"
          aria-label={mediaZoom.title}
          data-vc-lightbox="1"
          onClick={closeMediaZoom}
          style={{
            position: 'fixed',
            inset: 0,
            zIndex: 1500,
            background: 'rgba(15, 23, 42, 0.84)',
            backdropFilter: 'blur(4px)',
            display: 'flex',
            flexDirection: 'column',
            alignItems: 'center',
            justifyContent: 'center',
            padding: 16
          }}
        >
          <div
            onClick={(e) => e.stopPropagation()}
            style={{
              width: 'min(960px, 95vw)',
              maxHeight: '92vh',
              background: '#ffffff',
              borderRadius: 16,
              overflow: 'hidden',
              boxShadow: '0 24px 64px rgba(0, 0, 0, 0.45)',
              display: 'flex',
              flexDirection: 'column'
            }}
          >
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 10, padding: '12px 16px', borderBottom: '1px solid #e2e8f0', background: '#f8fafc', flexWrap: 'wrap' }}>
              <div style={{ minWidth: 0, flex: '1 1 200px' }}>
                <div style={{ fontSize: 15, fontWeight: 700, color: '#0f172a', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                  {mediaZoom.title}
                </div>
                <div style={{ fontSize: 12, color: '#64748b', marginTop: 2 }}>
                  {mediaZoom.subtitle || (
                    mediaZoom.kind === 'qr' ? 'Khung tương phản cao — Sẵn sàng quét bằng camera điện thoại' :
                    mediaZoom.kind === 'barcode' ? 'Mã vạch sắc nét — Sẵn sàng đọc bằng máy quét hoặc điện thoại' :
                    mediaZoom.kind === 'diagram' ? 'Sơ đồ / Biểu đồ độ nét cao — Dùng +/- để phóng to chi tiết' :
                    'Chế độ xem phóng to toàn màn hình (ESC để đóng)'
                  )}
                </div>
              </div>
              <div style={{ display: 'flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}>
                <button
                  type="button"
                  onClick={() => setZoomScale((s) => Math.max(0.5, Number((s - 0.25).toFixed(2))))}
                  style={{ border: '1px solid #cbd5e1', background: '#fff', color: '#0f172a', borderRadius: 8, padding: '5px 10px', fontSize: 12.5, fontWeight: 700, cursor: 'pointer' }}
                >
                  −
                </button>
                <span style={{ minWidth: 48, textAlign: 'center', fontSize: 12.5, fontWeight: 700, color: 'var(--vc-brand)' }}>
                  {Math.round(zoomScale * 100)}%
                </span>
                <button
                  type="button"
                  onClick={() => setZoomScale((s) => Math.min(2.5, Number((s + 0.25).toFixed(2))))}
                  style={{ border: '1px solid #cbd5e1', background: '#fff', color: '#0f172a', borderRadius: 8, padding: '5px 10px', fontSize: 12.5, fontWeight: 700, cursor: 'pointer' }}
                >
                  +
                </button>
                <button
                  type="button"
                  onClick={() => { setZoomScale(1); setZoomRotate(0); }}
                  style={{ border: '1px solid #cbd5e1', background: '#fff', color: '#334155', borderRadius: 8, padding: '5px 10px', fontSize: 12, fontWeight: 600, cursor: 'pointer' }}
                >
                  100%
                </button>
                {mediaZoom.kind !== 'qr' && (
                  <button
                    type="button"
                    onClick={() => setZoomRotate((r) => (r + 90) % 360)}
                    style={{ border: '1px solid #cbd5e1', background: '#fff', color: '#334155', borderRadius: 8, padding: '5px 10px', fontSize: 12, fontWeight: 600, cursor: 'pointer' }}
                  >
                    Xoay 90°
                  </button>
                )}
                <button
                  type="button"
                  onClick={handleDownloadMedia}
                  style={{ border: '1px solid var(--vc-brand)', background: 'var(--vc-brand-soft)', color: 'var(--vc-brand)', borderRadius: 8, padding: '5px 12px', fontSize: 12.5, fontWeight: 700, cursor: 'pointer' }}
                >
                  Tải xuống
                </button>
                <button
                  type="button"
                  onClick={closeMediaZoom}
                  style={{ border: '1px solid #cbd5e1', background: '#f1f5f9', color: '#0f172a', borderRadius: 8, padding: '5px 12px', fontSize: 12.5, fontWeight: 600, cursor: 'pointer' }}
                >
                  Đóng (ESC)
                </button>
              </div>
            </div>
            <div
              style={{
                flex: 1,
                minHeight: 360,
                maxHeight: '76vh',
                overflow: 'auto',
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'center',
                padding: 24,
                background: (mediaZoom.kind === 'qr' || mediaZoom.kind === 'barcode' || mediaZoom.kind === 'seal' || mediaZoom.kind === 'diagram')
                  ? '#f1f5f9'
                  : '#0f172a'
              }}
            >
              <div
                style={{
                  background: (mediaZoom.kind === 'qr' || mediaZoom.kind === 'barcode' || mediaZoom.kind === 'seal' || mediaZoom.kind === 'diagram')
                    ? '#ffffff'
                    : 'transparent',
                  padding: mediaZoom.kind === 'qr' ? 22 : (mediaZoom.kind === 'barcode' ? '20px 28px' : (mediaZoom.kind === 'seal' || mediaZoom.kind === 'diagram' ? 16 : 0)),
                  borderRadius: 14,
                  border: mediaZoom.kind === 'qr' ? '2px solid var(--vc-brand)' : (mediaZoom.kind === 'barcode' ? '1.5px solid #cbd5e1' : 'none'),
                  boxShadow: (mediaZoom.kind === 'qr' || mediaZoom.kind === 'barcode') ? '0 10px 30px rgba(15,23,42,0.12)' : 'none',
                  display: 'inline-flex',
                  alignItems: 'center',
                  justifyContent: 'center'
                }}
              >
                <img
                  src={mediaZoom.src}
                  alt={mediaZoom.title}
                  data-no-zoom="1"
                  style={{
                    display: 'block',
                    width: mediaZoom.kind === 'qr' ? Math.round(340 * zoomScale) : 'auto',
                    height: mediaZoom.kind === 'qr' ? Math.round(340 * zoomScale) : 'auto',
                    maxWidth: mediaZoom.kind === 'qr' ? 'none' : `${Math.round(860 * zoomScale)}px`,
                    maxHeight: mediaZoom.kind === 'qr' ? 'none' : `${Math.round(620 * zoomScale)}px`,
                    minWidth: mediaZoom.kind === 'barcode' ? `${Math.round(420 * zoomScale)}px` : undefined,
                    transform: zoomRotate ? `rotate(${zoomRotate}deg)` : undefined,
                    transition: 'transform 0.16s ease, width 0.16s ease',
                    imageRendering: (mediaZoom.kind === 'qr' || mediaZoom.kind === 'barcode') ? 'pixelated' : 'auto',
                    objectFit: 'contain'
                  }}
                />
              </div>
            </div>
          </div>
        </div>
      )}
      {rowDetail && (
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
      )}

      {pdfPreview && (
        <div
          role="dialog"
          aria-modal="true"
          aria-label={pdfPreview.title}
          onClick={closePdfPreview}
          style={{ position: 'fixed', inset: 0, zIndex: 1450, background: 'rgba(15,23,42,0.6)', backdropFilter: 'blur(3px)', display: 'flex', alignItems: 'center', justifyContent: 'center', padding: 14 }}
        >
          <div
            onClick={(e) => e.stopPropagation()}
            style={{ width: 'min(1040px, 96vw)', maxHeight: '92vh', background: '#ffffff', borderRadius: 14, overflow: 'hidden', boxShadow: '0 24px 60px rgba(15,23,42,0.35)', display: 'flex', flexDirection: 'column' }}
          >
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: 10, padding: '12px 16px', borderBottom: '1px solid #e2e8f0', background: '#f8fafc', flexWrap: 'wrap' }}>
              <div style={{ minWidth: 0, flex: '1 1 220px' }}>
                <div style={{ fontSize: 14.5, fontWeight: 700, color: '#0f172a', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                  {pdfPreview.title}
                </div>
                {pdfPreview.fileName && pdfPreview.fileName !== pdfPreview.title && (
                  <div style={{ fontSize: 11.5, color: '#64748b', whiteSpace: 'nowrap', overflow: 'hidden', textOverflow: 'ellipsis' }}>
                    {pdfPreview.fileName}
                  </div>
                )}
              </div>
              <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
                <span style={{ fontSize: 12, fontWeight: 600, color: pdfReady ? '#047857' : '#b45309', padding: '4px 8px', borderRadius: 6, background: pdfReady ? '#ecfdf5' : '#fffbeb', border: `1px solid ${pdfReady ? '#a7f3d0' : '#fde68a'}` }}>
                  {pdfReady ? '✓ Đã hiển thị bản xem trước' : '⏳ Đang hiển thị bản xem trước...'}
                </span>
                <button
                  type="button"
                  disabled={!pdfReady}
                  onClick={handlePrintPdf}
                  title={pdfReady ? 'In tài liệu PDF' : 'Vui lòng chờ PDF hiển thị xong trước khi in'}
                  style={{ border: '1px solid #047857', background: pdfReady ? '#047857' : '#94a3b8', color: '#ffffff', borderRadius: 8, padding: '6px 12px', fontSize: 12.5, fontWeight: 600, cursor: pdfReady ? 'pointer' : 'not-allowed' }}
                >
                  {t('topbar.pdf_print', 'In ngay')}
                </button>
                <button
                  type="button"
                  disabled={!pdfReady}
                  onClick={handleDownloadPdf}
                  title={pdfReady ? 'Tải tệp PDF về máy' : 'Phải xem trước PDF hoàn tất mới được tải về'}
                  style={{ border: '1px solid #047857', background: pdfReady ? '#ecfdf5' : '#f1f5f9', color: pdfReady ? '#047857' : '#94a3b8', borderRadius: 8, padding: '6px 12px', fontSize: 12.5, fontWeight: 700, cursor: pdfReady ? 'pointer' : 'not-allowed' }}
                >
                  {pdfReady ? t('topbar.pdf_download_ready', '✓ Tải .pdf') : t('topbar.pdf_wait_preview', 'Chờ xem trước...')}
                </button>
                <button
                  type="button"
                  onClick={closePdfPreview}
                  style={{ border: '1px solid #cbd5e1', background: '#f1f5f9', color: '#334155', borderRadius: 8, padding: '6px 12px', fontSize: 12.5, fontWeight: 600, cursor: 'pointer' }}
                >
                  {t('topbar.pdf_close', 'Đóng')}
                </button>
              </div>
            </div>
            <div style={{ flex: 1, minHeight: 0, background: '#525659', position: 'relative' }}>
              {React.createElement('iframe', {
                ref: iframeRef,
                src: pdfPreview.url,
                title: pdfPreview.title || 'Xem trước tài liệu PDF',
                onLoad: () => setPdfReady(true),
                style: { width: '100%', height: '76vh', border: 'none', background: '#525659', display: 'block' }
              })}
            </div>
          </div>
        </div>
      )}
    </>
  );
}
