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
 * Fallback double-click chi tiết dòng bảng toàn cục + Universal PDF Print Preview Modal (A4).
 */
export function VinaRowDetailHost() {
  const { t } = useVinaI18n();
  const [rowDetail, setRowDetail] = useState(null);
  const [pdfPreview, setPdfPreview] = useState(null);
  const [pdfReady, setPdfReady] = useState(false);
  const iframeRef = useRef(null);
  const activePdfRef = useRef(null);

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

  if (!rowDetail && !pdfPreview) return null;

  return (
    <>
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
