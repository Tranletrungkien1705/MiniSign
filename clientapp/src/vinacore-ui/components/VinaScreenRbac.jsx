import React, { useCallback, useEffect, useMemo, useState } from 'react';
import { createPortal } from 'react-dom';
import { resolveSmartAppUrl } from '../config/appEdgeRouter.js';

const REPORT_KW = ['report', 'reports', 'bao-cao', 'baocao', 'báo cáo', 'bi', 'analytics', 'thong-ke'];
const FINANCE_KW = ['finance', 'payment', 'payments', 'accounting', 'reconcile', 'tài chính', 'thanh toán', 'kế toán', 'công nợ', 'bảo lãnh', 'thuế', 'vat', 'invoice', 'hóa đơn'];
const ADMIN_KW = ['admin', 'system', 'security', 'audit', 'rbac', 'settings', 'config', 'license', 'hệ thống', 'bảo mật', 'nhật ký', 'phân quyền', 'cấu hình', 'bản quyền', 'quản trị', 'users', 'người dùng'];
const MASTER_KW = ['master', 'masters', 'catalog', 'danh mục', 'danh-muc'];

const ACTION_DEFS = [
  { id: 'view', label: 'Xem' },
  { id: 'create', label: 'Tạo mới' },
  { id: 'edit', label: 'Chỉnh sửa' },
  { id: 'delete', label: 'Xóa' },
  { id: 'approve', label: 'Phê duyệt' },
  { id: 'export', label: 'Xuất Excel/PDF' },
];

const CATEGORY_DEFS = [
  { id: 'reports', label: 'Báo cáo & Thống kê' },
  { id: 'finance', label: 'Tài chính, Công nợ & Hóa đơn' },
  { id: 'masters', label: 'Danh mục dùng chung' },
  { id: 'admin_system', label: 'Quản trị hệ thống & An ninh' },
];

export function normalizeRbacPath(raw = '') {
  let clean = String(raw || '').trim();
  if (clean.startsWith('#')) clean = clean.slice(1);
  const qIdx = clean.indexOf('?');
  if (qIdx >= 0) clean = clean.slice(0, qIdx);
  clean = clean.replace(/\/+$/, '');
  return (clean || '/').toLowerCase();
}

function matchesAnyKw(text, kws) {
  const lower = String(text || '').toLowerCase();
  return kws.some((k) => lower.includes(k));
}

function pathMatchesRule(actual, rule) {
  const r = normalizeRbacPath(rule);
  if (r === '*') return true;
  if (r === '/') return actual === '/';
  return actual === r || actual.startsWith(`${r}/`);
}

function hasIgnoreCase(arr, val) {
  const v = String(val || '').toLowerCase();
  if (!v || !Array.isArray(arr)) return false;
  return arr.some((x) => String(x || '').toLowerCase() === v);
}

export function canUserAccessScreen(perms, group, item) {
  if (!perms || !perms.authenticated) return false;
  if (perms.isAdmin || perms.allowAll) return true;

  const normPath = normalizeRbacPath(item?.to || '');
  const gId = String(group?.id || '').trim();
  const gLabel = String(group?.label || '').trim();
  const sLabel = String(item?.label || '').trim();

  // Explicit denials always take precedence
  if (normPath && Array.isArray(perms.deniedPaths) && perms.deniedPaths.some((dp) => pathMatchesRule(normPath, dp))) {
    return false;
  }
  if (gId && hasIgnoreCase(perms.deniedGroups, gId)) {
    return false;
  }

  // Explicit grants override default strict categories
  if (normPath && Array.isArray(perms.allowedPaths) && perms.allowedPaths.some((ap) => pathMatchesRule(normPath, ap))) {
    return true;
  }
  if (gId && hasIgnoreCase(perms.allowedGroups, gId)) {
    return true;
  }

  // Home / overview always allowed for authenticated users
  if (normPath === '/' || normPath === '/dashboard') return true;
  if (!perms.strictMode) return true;

  const combined = `${gId} ${gLabel} ${normPath} ${sLabel}`.toLowerCase();
  const deniedCats = Array.isArray(perms.deniedCategories) ? perms.deniedCategories : [];
  if (hasIgnoreCase(deniedCats, 'reports') && matchesAnyKw(combined, REPORT_KW)) return false;
  if (hasIgnoreCase(deniedCats, 'admin_system') && matchesAnyKw(combined, ADMIN_KW)) return false;
  if (hasIgnoreCase(deniedCats, 'finance') && matchesAnyKw(combined, FINANCE_KW)) return false;
  if (hasIgnoreCase(deniedCats, 'masters') && matchesAnyKw(combined, MASTER_KW)) return false;

  return true;
}

export function useVinaScreenRbac() {
  const [perms, setPerms] = useState(null);

  const load = useCallback(async () => {
    try {
      const resp = await fetch('/api/v1/rbac/my-permissions', {
        credentials: 'include',
        headers: { Accept: 'application/json' },
      });
      if (!resp.ok) return;
      const data = await resp.json();
      if (data && typeof data === 'object') setPerms(data);
    } catch {
      // Non-fatal fallback for static previews without backend
    }
  }, []);

  useEffect(() => {
    load();
    if (typeof window === 'undefined') return undefined;
    const onUpdated = () => load();
    let bc = null;
    try {
      if ('BroadcastChannel' in window) {
        bc = new BroadcastChannel('vc-rbac-sync');
        bc.onmessage = onUpdated;
      }
    } catch {}
    window.addEventListener('vinacore:rbac-updated', onUpdated);
    return () => {
      try { bc?.close(); } catch {}
      window.removeEventListener('vinacore:rbac-updated', onUpdated);
    };
  }, [load]);

  return { perms, reloadPerms: load };
}

const RBAC_CSS = `
.vrbac-btn {
  display: inline-flex; align-items: center; gap: 6px;
  height: 34px; padding: 0 11px; border-radius: 9px;
  border: 1px solid #cbd5e1; background: #ffffff; color: #0f172a;
  font-family: inherit; font-size: 12.5px; font-weight: 700;
  cursor: pointer; white-space: nowrap; transition: all .15s ease;
}
.vrbac-btn:hover { background: var(--vc-brand-soft); border-color: var(--vc-brand); color: var(--vc-brand); }
.vrbac-403-overlay {
  position: fixed; top: 56px; left: 0; right: 0; bottom: 0; z-index: 1200;
  background: #f3f6f5; display: flex; align-items: center; justify-content: center;
  padding: 24px; font-family: Inter, 'Be Vietnam Pro', system-ui, sans-serif;
}
.vrbac-403-card {
  width: 100%; max-width: 520px; background: #ffffff;
  border: 1px solid #fecaca; border-radius: 16px; padding: 28px 30px;
  box-shadow: 0 20px 44px rgba(15, 23, 42, 0.12); text-align: center;
}
.vrbac-403-badge {
  display: inline-flex; align-items: center; gap: 6px;
  background: #fef2f2; color: #dc2626; border: 1px solid #fecaca;
  padding: 4px 12px; border-radius: 999px; font-size: 12px; font-weight: 800; margin-bottom: 12px;
}
.vrbac-403-card h2 { margin: 0 0 8px; font-size: 20px; font-weight: 800; color: #0f172a; }
.vrbac-403-card p { margin: 0 0 16px; font-size: 13.5px; color: #475569; line-height: 1.55; }
.vrbac-403-meta {
  background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 10px;
  padding: 10px 14px; font-size: 12.5px; color: #334155; text-align: left; margin-bottom: 18px;
}
.vrbac-backdrop {
  position: fixed; inset: 0; background: rgba(15, 23, 42, 0.56);
  backdrop-filter: blur(4px); z-index: 2150; display: flex; justify-content: flex-end;
}
.vrbac-drawer {
  width: min(840px, 96vw); height: 100dvh; background: #ffffff;
  box-shadow: -16px 0 44px rgba(15, 23, 42, 0.22);
  display: flex; flex-direction: column; overflow: hidden;
  font-family: Inter, 'Be Vietnam Pro', system-ui, sans-serif; color: #0f172a;
}
.vrbac-drawer.is-fullpage {
  width: 100vw; max-width: 100vw; height: 100dvh; box-shadow: none;
}
.vrbac-head {
  padding: 14px 18px; border-bottom: 1px solid #e2e8f0;
  display: flex; align-items: center; justify-content: space-between; gap: 12px;
  background: linear-gradient(135deg, var(--vc-brand-soft) 0%, #ffffff 100%);
}
.vrbac-head h3 { margin: 0; font-size: 16px; font-weight: 800; }
.vrbac-head p { margin: 2px 0 0; font-size: 12px; color: #475569; }
.vrbac-tabs {
  display: flex; gap: 6px; padding: 10px 16px; border-bottom: 1px solid #e2e8f0;
  background: #f8fafc; flex-shrink: 0; overflow-x: auto;
}
.vrbac-tab {
  border: 1px solid #e2e8f0; background: #fff; color: #334155;
  padding: 7px 12px; border-radius: 9px; font-size: 12.5px; font-weight: 650;
  cursor: pointer; white-space: nowrap;
}
.vrbac-tab.active { background: var(--vc-brand); color: #fff; border-color: var(--vc-brand); }
.vrbac-body { flex: 1 1 auto; overflow-y: auto; padding: 16px 18px 24px; }
.vrbac-foot {
  padding: 12px 18px; border-top: 1px solid #e2e8f0; background: #f8fafc;
  display: flex; justify-content: space-between; align-items: center; gap: 10px; flex-wrap: wrap;
}
.vrbac-chip-row { display: flex; flex-wrap: wrap; gap: 6px; margin-bottom: 12px; }
.vrbac-chip {
  padding: 6px 11px; border-radius: 999px; border: 1px solid #cbd5e1;
  background: #fff; color: #334155; font-size: 12.5px; font-weight: 650; cursor: pointer;
}
.vrbac-chip.active { background: var(--vc-brand); color: #fff; border-color: var(--vc-brand); }
.vrbac-group-box {
  border: 1px solid #e2e8f0; border-radius: 12px; margin-bottom: 10px; overflow: hidden;
}
.vrbac-group-head {
  padding: 9px 12px; background: #f8fafc; display: flex; align-items: center;
  justify-content: space-between; gap: 8px; border-bottom: 1px solid #e2e8f0;
}
.vrbac-screen-grid {
  display: grid; grid-template-columns: repeat(auto-fill, minmax(220px, 1fr)); gap: 6px; padding: 10px 12px;
}
.vrbac-check {
  display: flex; align-items: center; gap: 7px; font-size: 12.5px; color: #1e293b;
  padding: 5px 8px; border-radius: 8px; cursor: pointer; background: #ffffff;
  border: 1px solid #f1f5f9;
}
.vrbac-check:hover { background: var(--vc-brand-soft); border-color: var(--vc-brand-border); }
.vrbac-check input { width: auto; accent-color: var(--vc-brand); margin: 0; }
.vrbac-primary {
  display: inline-flex; align-items: center; gap: 6px; padding: 8px 14px;
  border-radius: 9px; border: 1px solid var(--vc-brand); background: var(--vc-brand); color: #fff;
  font-size: 13px; font-weight: 700; cursor: pointer;
}
.vrbac-primary:disabled { opacity: 0.6; cursor: not-allowed; }
.vrbac-ghost {
  display: inline-flex; align-items: center; gap: 6px; padding: 8px 12px;
  border-radius: 9px; border: 1px solid #cbd5e1; background: #fff; color: #334155;
  font-size: 12.5px; font-weight: 650; cursor: pointer; text-decoration: none;
}
@media (max-width: 640px) { .vrbac-btn-label { display: none; } }
`;

export function VinaScreenAccessOverlay({ perms, allGroups = [], activePath = '', onGoHome = null }) {
  const [locTick, setLocTick] = useState(0);
  useEffect(() => {
    if (typeof window === 'undefined') return undefined;
    const bump = () => setLocTick((x) => x + 1);
    window.addEventListener('hashchange', bump);
    window.addEventListener('popstate', bump);
    return () => {
      window.removeEventListener('hashchange', bump);
      window.removeEventListener('popstate', bump);
    };
  }, []);

  const currentNorm = useMemo(() => {
    if (activePath) return normalizeRbacPath(activePath);
    if (typeof window === 'undefined') return '/';
    if (window.location.hash && window.location.hash.startsWith('#/')) {
      return normalizeRbacPath(window.location.hash.slice(1));
    }
    return normalizeRbacPath(window.location.pathname);
  }, [activePath, locTick]);

  const denial = useMemo(() => {
    if (!perms || !perms.authenticated || perms.isAdmin) return null;
    if (perms.appAllowed === false) {
      return {
        groupLabel: `Cô lập hệ thống (${perms.appCode || 'AppCode'})`,
        screenLabel: 'Tài khoản chưa được cấp quyền truy cập hệ thống này',
        path: currentNorm,
      };
    }
    if (perms.allowAll) return null;
    if (currentNorm === '/' || currentNorm === '/dashboard' || currentNorm.startsWith('/login') || currentNorm.startsWith('/sso-') || currentNorm.startsWith('/portal') || currentNorm.startsWith('/public-verify') || currentNorm.startsWith('/trace')) {
      return null;
    }

    // Match against all groups/items first
    for (const g of allGroups) {
      for (const it of (g.items || [])) {
        const itPath = normalizeRbacPath(it.to || '');
        if (!itPath || itPath === '/') continue;
        if (currentNorm === itPath || currentNorm.startsWith(`${itPath}/`)) {
          if (!canUserAccessScreen(perms, g, it)) {
            return { groupLabel: g.label, screenLabel: it.label, path: currentNorm };
          }
          return null;
        }
      }
    }

    // Fallback check even if route wasn't listed in topbarGroups (e.g., direct URL /reports, /finance, /masters, /audit)
    if (!canUserAccessScreen(perms, { id: '', label: '' }, { to: currentNorm, label: '' })) {
      return { groupLabel: 'Khu vực hạn chế', screenLabel: currentNorm, path: currentNorm };
    }
    return null;
  }, [perms, allGroups, currentNorm]);

  if (!denial) return null;

  return (
    <>
      <style>{RBAC_CSS}</style>
      <div className="vrbac-403-overlay" data-testid="vina-rbac-403-overlay" role="alert">
        <div className="vrbac-403-card">
          <div className="vrbac-403-badge">HTTP 403 · TRUY CẬP BỊ TỪ CHỐI</div>
          <h2>Bạn không có quyền truy cập màn hình này</h2>
          <p>
            Hệ thống Phân quyền Tập trung VinaCore đã chặn hiển thị dữ liệu vì vai trò hiện tại chưa được cấp quyền cho màn hình hoặc nhóm nghiệp vụ này.
          </p>
          <div className="vrbac-403-meta">
            <div><strong>Nhóm màn hình:</strong> {denial.groupLabel}</div>
            <div><strong>Màn hình yêu cầu:</strong> {denial.screenLabel}</div>
            <div><strong>Tài khoản:</strong> {perms.email || '—'}</div>
            <div><strong>Vai trò hiện tại:</strong> {(perms.roles || []).join(', ') || 'User'}</div>
          </div>
          <div style={{ display: 'flex', justifyContent: 'center', gap: 10, flexWrap: 'wrap' }}>
            <button
              type="button"
              className="vrbac-primary"
              onClick={() => {
                if (typeof onGoHome === 'function') onGoHome();
                else if (typeof window !== 'undefined') window.location.assign('/');
              }}
            >
              Quay về Trang chủ
            </button>
          </div>
        </div>
      </div>
    </>
  );
}

export function VinaScreenRbacButton({ perms, brandName = 'VinaCore', allGroups = [] }) {
  const [open, setOpen] = useState(false);
  useEffect(() => {
    if (!open) return undefined;
    const onKey = (e) => { if (e.key === 'Escape') setOpen(false); };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [open]);
  const [fullPage, setFullPage] = useState(true);
  const [tab, setTab] = useState('roles');
  const [policy, setPolicy] = useState(null);
  const [miniRbacUrl, setMiniRbacUrl] = useState(() =>
    resolveSmartAppUrl({ slug: 'minirbac', renderUrl: 'https://minirbac-0tip.onrender.com' })
  );
  const [selectedRole, setSelectedRole] = useState('Sales');
  const [newRoleName, setNewRoleName] = useState('');
  const [userEmailInput, setUserEmailInput] = useState('');
  const [selectedUserEmail, setSelectedUserEmail] = useState('');
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState(null);

  const loadMatrix = async () => {
    setBusy(true);
    setMsg(null);
    try {
      const resp = await fetch('/api/v1/rbac/screen-matrix', {
        credentials: 'include',
        headers: { Accept: 'application/json' },
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json?.message || json?.error || `HTTP ${resp.status}`);
      setPolicy(json.policy);
      if (json.miniRbacUrl) {
        setMiniRbacUrl(resolveSmartAppUrl({ slug: 'minirbac', renderUrl: json.miniRbacUrl }));
      }

      // Register live topbar groups so backend knows every screen in this app
      if (allGroups.length > 0) {
        fetch('/api/v1/rbac/register-screens', {
          method: 'POST',
          credentials: 'include',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            groups: allGroups.map((g) => ({
              id: g.id,
              label: g.label,
              items: (g.items || []).slice(0, 120).map((it) => ({
                id: String(it.id || it.to || it.label),
                label: String(it.label || ''),
                path: normalizeRbacPath(it.to || ''),
              })),
            })),
          }),
        }).catch(() => {});
      }
    } catch (ex) {
      setMsg({ ok: false, text: ex.message || 'Không tải được Ma trận Phân quyền.' });
    } finally {
      setBusy(false);
    }
  };

  if (!perms?.canManageRbac) return null;

  const roleGrant = policy?.roleGrants?.[selectedRole] || {
    displayName: selectedRole,
    allowAll: false,
    allowedGroups: [],
    deniedGroups: [],
    allowedPaths: [],
    deniedPaths: [],
    deniedCategories: ['reports', 'finance', 'admin_system', 'masters'],
    actions: ['view'],
  };

  const updateRoleGrant = (updater) => {
    setPolicy((prev) => {
      if (!prev) return prev;
      const cur = prev.roleGrants?.[selectedRole] || { ...roleGrant };
      const next = updater({ ...cur });
      return {
        ...prev,
        roleGrants: { ...(prev.roleGrants || {}), [selectedRole]: next },
      };
    });
  };

  const toggleGroupForGrant = (grantObj, groupId, grantFn, allow) => {
    const allowedG = new Set((grantObj.allowedGroups || []).map((x) => String(x)));
    const deniedG = new Set((grantObj.deniedGroups || []).map((x) => String(x)));
    if (allow) {
      allowedG.add(groupId);
      deniedG.delete(groupId);
    } else {
      deniedG.add(groupId);
      allowedG.delete(groupId);
    }
    grantFn((g) => ({ ...g, allowedGroups: Array.from(allowedG), deniedGroups: Array.from(deniedG) }));
  };

  const toggleScreenForGrant = (grantObj, path, grantFn, allow) => {
    const np = normalizeRbacPath(path);
    const allowedP = new Set((grantObj.allowedPaths || []).map(normalizeRbacPath));
    const deniedP = new Set((grantObj.deniedPaths || []).map(normalizeRbacPath));
    if (allow) {
      allowedP.add(np);
      deniedP.delete(np);
    } else {
      deniedP.add(np);
      allowedP.delete(np);
    }
    grantFn((g) => ({ ...g, allowedPaths: Array.from(allowedP), deniedPaths: Array.from(deniedP) }));
  };

  const previewPermsForGrant = (grantObj) => ({
    authenticated: true,
    isAdmin: Boolean(grantObj.allowAll),
    allowAll: Boolean(grantObj.allowAll),
    strictMode: policy?.strictMode ?? true,
    allowedGroups: grantObj.allowedGroups || [],
    deniedGroups: grantObj.deniedGroups || [],
    allowedPaths: grantObj.allowedPaths || [],
    deniedPaths: grantObj.deniedPaths || [],
    deniedCategories: grantObj.deniedCategories || [],
  });

  const saveMatrix = async () => {
    if (!policy) return;
    setBusy(true);
    setMsg(null);
    try {
      const resp = await fetch('/api/v1/rbac/screen-matrix', {
        method: 'PUT',
        credentials: 'include',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(policy),
      });
      const json = await resp.json();
      if (!resp.ok) throw new Error(json?.message || json?.error || `HTTP ${resp.status}`);
      setPolicy(json.policy);
      setMsg({ ok: true, text: `Đã lưu Ma trận Phân quyền (phiên bản v${json.policy?.version}). Hiệu lực ngay lập tức trên UI & API!` });
      if (typeof window !== 'undefined') {
        window.dispatchEvent(new CustomEvent('vinacore:rbac-updated'));
        try {
          if ('BroadcastChannel' in window) {
            const bc = new BroadcastChannel('vc-rbac-sync');
            bc.postMessage({ type: 'screen-matrix.saved', version: json.policy?.version });
            bc.close();
          }
        } catch {}
      }
    } catch (ex) {
      setMsg({ ok: false, text: ex.message || 'Lưu phân quyền thất bại.' });
    } finally {
      setBusy(false);
    }
  };

  const roleKeys = Object.keys(policy?.roleGrants || {}).filter((r) => r !== 'Admin' && r !== 'SuperAdmin');
  const userOverrideKeys = Object.keys(policy?.userOverrides || {});
  const curUserGrant = selectedUserEmail ? (policy?.userOverrides?.[selectedUserEmail] || {
    displayName: selectedUserEmail,
    allowAll: false,
    allowedGroups: [],
    deniedGroups: [],
    allowedPaths: [],
    deniedPaths: [],
    deniedCategories: [],
    actions: ['view'],
  }) : null;

  const updateUserGrant = (updater) => {
    if (!selectedUserEmail) return;
    setPolicy((prev) => {
      if (!prev) return prev;
      const cur = prev.userOverrides?.[selectedUserEmail] || { ...curUserGrant };
      const next = updater({ ...cur });
      return {
        ...prev,
        userOverrides: { ...(prev.userOverrides || {}), [selectedUserEmail]: next },
      };
    });
  };

  return (
    <>
      <style>{RBAC_CSS}</style>
      <button
        type="button"
        className="vrbac-btn"
        data-testid="vina-screen-rbac-btn"
        title={`Cấu hình Phân quyền Nhóm màn hình & Màn hình (${brandName})`}
        onClick={() => { setOpen(true); loadMatrix(); }}
      >
        <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z" />
          <path d="m9 12 2 2 4-4" />
        </svg>
        <span className="vrbac-btn-label">Phân quyền</span>
      </button>

      {open && (typeof document !== 'undefined' ? createPortal(
        <div className="vrbac-backdrop" onClick={(e) => { if (e.target === e.currentTarget) setOpen(false); }}>
          <aside className={`vrbac-drawer${fullPage ? ' is-fullpage' : ''}`} role="dialog" aria-modal="true" aria-label="Ma trận Phân quyền Màn hình">
            <div className="vrbac-head">
              <div>
                <h3>Phân quyền Nhóm màn hình &amp; Màn hình — {brandName}</h3>
                <p>Màn hình phân quyền chuyên biệt — chặn đồng bộ Menu Topbar, URL trực tiếp (HTTP 403) và tầng API Backend</p>
              </div>
              <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
                <button
                  type="button"
                  className="vrbac-ghost"
                  style={{ padding: '4px 10px' }}
                  onClick={() => setFullPage((v) => !v)}
                >
                  {fullPage ? 'Thu gọn bảng trượt' : 'Toàn màn hình'}
                </button>
                <a href={miniRbacUrl} target="_blank" rel="noreferrer" className="vrbac-ghost" style={{ padding: '4px 10px', textDecoration: 'none' }}>
                  Mở MiniRBAC ↗
                </a>
                <button type="button" className="vrbac-ghost" style={{ padding: '4px 10px' }} onClick={() => setOpen(false)}>Đóng</button>
              </div>
            </div>

            <div className="vrbac-tabs">
              <button type="button" className={`vrbac-tab${tab === 'roles' ? ' active' : ''}`} onClick={() => setTab('roles')}>1. Phân quyền theo Vai trò</button>
              <button type="button" className={`vrbac-tab${tab === 'users' ? ' active' : ''}`} onClick={() => setTab('users')}>2. Ngoại lệ theo Tài khoản ({userOverrideKeys.length})</button>
              <button type="button" className={`vrbac-tab${tab === 'settings' ? ' active' : ''}`} onClick={() => setTab('settings')}>3. Bảo mật &amp; MiniRBAC</button>
            </div>

            <div className="vrbac-body">
              {msg && (
                <div style={{
                  padding: '9px 12px', borderRadius: 10, marginBottom: 12, fontSize: 13,
                  background: msg.ok ? '#ecfdf5' : '#fef2f2',
                  border: `1px solid ${msg.ok ? '#a7f3d0' : '#fecaca'}`,
                  color: msg.ok ? '#065f46' : '#991b1b',
                }}>
                  {msg.text}
                </div>
              )}

              {!policy ? (
                <div style={{ color: '#64748b', fontSize: 13 }}>Đang tải Ma trận Phân quyền...</div>
              ) : tab === 'roles' ? (
                <div>
                  <div style={{ fontSize: 12, fontWeight: 700, color: '#475569', marginBottom: 6 }}>Chọn vai trò cần phân quyền (Admin / SuperAdmin luôn có toàn quyền):</div>
                  <div className="vrbac-chip-row">
                    {roleKeys.map((rk) => (
                      <button key={rk} type="button" className={`vrbac-chip${selectedRole === rk ? ' active' : ''}`} onClick={() => setSelectedRole(rk)}>
                        {rk}
                      </button>
                    ))}
                    <div style={{ display: 'inline-flex', gap: 4 }}>
                      <input
                        value={newRoleName}
                        onChange={(e) => setNewRoleName(e.target.value)}
                        placeholder="+ Thêm vai trò..."
                        style={{ width: 130, padding: '4px 8px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 12 }}
                      />
                      <button
                        type="button"
                        className="vrbac-ghost"
                        style={{ padding: '4px 8px' }}
                        onClick={() => {
                          const r = newRoleName.trim();
                          if (!r) return;
                          setPolicy((p) => ({
                            ...p,
                            roleGrants: {
                              ...(p.roleGrants || {}),
                              [r]: { displayName: r, allowAll: false, allowedGroups: [], deniedGroups: [], allowedPaths: [], deniedPaths: [], deniedCategories: ['reports', 'finance', 'admin_system', 'masters'], actions: ['view'] },
                            },
                          }));
                          setSelectedRole(r);
                          setNewRoleName('');
                        }}
                      >
                        Thêm
                      </button>
                    </div>
                  </div>

                  <div className="vrbac-group-box">
                    <div className="vrbac-group-head">
                      <strong style={{ fontSize: 13 }}>Quyền thao tác (Actions) cho vai trò &quot;{selectedRole}&quot;</strong>
                      <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6, fontSize: 12.5, fontWeight: 700, color: 'var(--vc-brand)', cursor: 'pointer' }}>
                        <input type="checkbox" style={{ width: 'auto' }} checked={Boolean(roleGrant.allowAll)} onChange={(e) => updateRoleGrant((g) => ({ ...g, allowAll: e.target.checked }))} />
                        Mở toàn quyền mọi màn hình
                      </label>
                    </div>
                    <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, padding: '10px 12px' }}>
                      {ACTION_DEFS.map((a) => {
                        const checked = (roleGrant.actions || []).includes(a.id);
                        return (
                          <label key={a.id} className="vrbac-check">
                            <input
                              type="checkbox"
                              checked={checked}
                              onChange={(e) => {
                                const set = new Set(roleGrant.actions || []);
                                if (e.target.checked) set.add(a.id); else set.delete(a.id);
                                updateRoleGrant((g) => ({ ...g, actions: Array.from(set) }));
                              }}
                            />
                            <span>{a.label}</span>
                          </label>
                        );
                      })}
                    </div>
                  </div>

                  <div className="vrbac-group-box">
                    <div className="vrbac-group-head">
                      <strong style={{ fontSize: 13 }}>Chặn mặc định theo Nhóm nghiệp vụ nhạy cảm (StrictMode)</strong>
                    </div>
                    <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, padding: '10px 12px' }}>
                      {CATEGORY_DEFS.map((cat) => {
                        const isDenied = hasIgnoreCase(roleGrant.deniedCategories, cat.id);
                        return (
                          <label key={cat.id} className="vrbac-check">
                            <input
                              type="checkbox"
                              checked={!isDenied}
                              onChange={(e) => {
                                const cur = new Set(roleGrant.deniedCategories || []);
                                if (e.target.checked) cur.delete(cat.id); else cur.add(cat.id);
                                updateRoleGrant((g) => ({ ...g, deniedCategories: Array.from(cur) }));
                              }}
                            />
                            <span>Cho phép: {cat.label}</span>
                          </label>
                        );
                      })}
                    </div>
                  </div>

                  <div style={{ fontSize: 12.5, fontWeight: 700, color: '#334155', margin: '12px 0 8px' }}>
                    Chi tiết Nhóm màn hình &amp; Màn hình thực tế trên {brandName} ({allGroups.length} nhóm):
                  </div>

                  {allGroups.map((g) => {
                    const pPreview = previewPermsForGrant(roleGrant);
                    const groupAllowed = (g.items || []).some((it) => canUserAccessScreen(pPreview, g, it));
                    return (
                      <div key={g.id} className="vrbac-group-box">
                        <div className="vrbac-group-head">
                          <label style={{ display: 'inline-flex', alignItems: 'center', gap: 8, fontWeight: 700, fontSize: 13, cursor: 'pointer' }}>
                            <input
                              type="checkbox"
                              style={{ width: 'auto', accentColor: 'var(--vc-brand)' }}
                              checked={groupAllowed}
                              onChange={(e) => toggleGroupForGrant(roleGrant, g.id, updateRoleGrant, e.target.checked)}
                            />
                            <span>{g.label} ({(g.items || []).length} màn hình)</span>
                          </label>
                          <span style={{ fontSize: 11.5, fontWeight: 700, color: groupAllowed ? '#059669' : '#dc2626' }}>
                            {groupAllowed ? 'Được phép' : 'Đã ẩn & chặn 403'}
                          </span>
                        </div>
                        <div className="vrbac-screen-grid">
                          {(g.items || []).slice(0, 30).map((it) => {
                            const itemAllowed = canUserAccessScreen(pPreview, g, it);
                            return (
                              <label key={it.id || it.to || it.label} className="vrbac-check">
                                <input
                                  type="checkbox"
                                  checked={itemAllowed}
                                  disabled={!it.to}
                                  onChange={(e) => it.to && toggleScreenForGrant(roleGrant, it.to, updateRoleGrant, e.target.checked)}
                                />
                                <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }} title={it.label}>{it.label}</span>
                              </label>
                            );
                          })}
                          {(g.items || []).length > 30 && (
                            <div style={{ fontSize: 11.5, color: '#64748b', padding: '5px 8px' }}>
                              +{(g.items || []).length - 30} màn hình khác (quản lý theo công tắc nhóm phía trên)
                            </div>
                          )}
                        </div>
                      </div>
                    );
                  })}
                </div>
              ) : tab === 'users' ? (
                <div>
                  <div style={{ display: 'flex', gap: 8, marginBottom: 12 }}>
                    <input
                      value={userEmailInput}
                      onChange={(e) => setUserEmailInput(e.target.value)}
                      placeholder="Nhập email user (vd: sales@minisso.dev) để cấp/thu hồi quyền riêng..."
                      style={{ flex: 1, padding: '8px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 13 }}
                    />
                    <button
                      type="button"
                      className="vrbac-primary"
                      onClick={() => {
                        const em = userEmailInput.trim().toLowerCase();
                        if (!em) return;
                        setPolicy((p) => ({
                          ...p,
                          userOverrides: {
                            ...(p.userOverrides || {}),
                            [em]: p.userOverrides?.[em] || { displayName: em, allowAll: false, allowedGroups: [], deniedGroups: [], allowedPaths: [], deniedPaths: [], deniedCategories: [], actions: ['view'] },
                          },
                        }));
                        setSelectedUserEmail(em);
                        setUserEmailInput('');
                      }}
                    >
                      Cấu hình user
                    </button>
                  </div>

                  {userOverrideKeys.length > 0 && (
                    <div className="vrbac-chip-row">
                      {userOverrideKeys.map((em) => (
                        <button key={em} type="button" className={`vrbac-chip${selectedUserEmail === em ? ' active' : ''}`} onClick={() => setSelectedUserEmail(em)}>
                          {em}
                        </button>
                      ))}
                    </div>
                  )}

                  {selectedUserEmail && curUserGrant ? (
                    <div>
                      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 10 }}>
                        <strong style={{ fontSize: 13.5 }}>Quyền riêng của: {selectedUserEmail}</strong>
                        <button
                          type="button"
                          className="vrbac-ghost"
                          style={{ color: '#dc2626', borderColor: '#fecaca' }}
                          onClick={() => {
                            setPolicy((p) => {
                              const next = { ...(p.userOverrides || {}) };
                              delete next[selectedUserEmail];
                              return { ...p, userOverrides: next };
                            });
                            setSelectedUserEmail('');
                          }}
                        >
                          Xóa ngoại lệ user này
                        </button>
                      </div>
                      {allGroups.map((g) => {
                        const granted = hasIgnoreCase(curUserGrant.allowedGroups, g.id);
                        const denied = hasIgnoreCase(curUserGrant.deniedGroups, g.id);
                        return (
                          <div key={g.id} className="vrbac-group-box">
                            <div className="vrbac-group-head">
                              <strong style={{ fontSize: 13 }}>{g.label}</strong>
                              <div style={{ display: 'flex', gap: 6 }}>
                                <button type="button" className={`vrbac-chip${granted ? ' active' : ''}`} onClick={() => toggleGroupForGrant(curUserGrant, g.id, updateUserGrant, true)}>Cấp riêng</button>
                                <button type="button" className="vrbac-chip" style={denied ? { background: '#dc2626', color: '#fff', borderColor: '#dc2626' } : undefined} onClick={() => toggleGroupForGrant(curUserGrant, g.id, updateUserGrant, false)}>Chặn riêng</button>
                              </div>
                            </div>
                          </div>
                        );
                      })}
                    </div>
                  ) : (
                    <div style={{ color: '#64748b', fontSize: 13 }}>
                      Nhập email tài khoản phía trên để cấp thêm hoặc chặn riêng một nhóm màn hình (ưu tiên cao hơn phân quyền theo vai trò).
                    </div>
                  )}
                </div>
              ) : (
                <div>
                  <div className="vrbac-group-box">
                    <div className="vrbac-group-head">
                      <strong style={{ fontSize: 13 }}>Chế độ Chặn Nghiêm Ngặt (Strict RBAC)</strong>
                    </div>
                    <div style={{ padding: 14 }}>
                      <label style={{ display: 'flex', alignItems: 'center', gap: 10, fontSize: 13.5, fontWeight: 600, cursor: 'pointer' }}>
                        <input
                          type="checkbox"
                          style={{ width: 'auto', accentColor: 'var(--vc-brand)' }}
                          checked={Boolean(policy.strictMode)}
                          onChange={(e) => setPolicy((p) => ({ ...p, strictMode: e.target.checked }))}
                        />
                        Bật StrictMode — Chặn mặc định Báo cáo, Tài chính, Danh mục, Hệ thống với user thường và trả HTTP 403 ở cả UI lẫn API
                      </label>
                      <p style={{ margin: '10px 0 0', fontSize: 12.5, color: '#475569' }}>
                        Cập nhật cuối: <b>{policy.updatedBy || 'system'}</b> · Phiên bản cấu hình: <b>v{policy.version}</b>
                      </p>
                    </div>
                  </div>
                  <div className="vrbac-group-box">
                    <div className="vrbac-group-head">
                      <strong style={{ fontSize: 13 }}>Quản trị Phân quyền Tập trung toàn hệ sinh thái (MiniRBAC)</strong>
                    </div>
                    <div style={{ padding: 14, display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 12, flexWrap: 'wrap' }}>
                      <span style={{ fontSize: 13, color: '#475569' }}>
                        Quản lý Ma trận Vai trò, SoD (Tách biệt trách nhiệm), Break-Glass và Nhật ký kiểm toán tập trung.
                      </span>
                      <a href={miniRbacUrl} target="_blank" rel="noreferrer" className="vrbac-ghost">
                        Mở MiniRBAC ↗
                      </a>
                    </div>
                  </div>
                </div>
              )}
            </div>

            <div className="vrbac-foot">
              <span style={{ fontSize: 12, color: '#64748b' }}>
                Quyền áp dụng tức thì cho cả Menu ngang, URL trực tiếp (403) và API Backend.
              </span>
              <div style={{ display: 'flex', gap: 8 }}>
                <button type="button" className="vrbac-ghost" onClick={() => setOpen(false)}>Đóng</button>
                <button type="button" className="vrbac-primary" disabled={busy || !policy} onClick={saveMatrix}>
                  {busy ? 'Đang lưu...' : 'Lưu phân quyền'}
                </button>
              </div>
            </div>
          </aside>
        </div>,
        document.body
      ) : null)}
    </>
  );
}
