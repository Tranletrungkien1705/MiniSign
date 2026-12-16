import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';

function stableSerialize(obj) {
  if (obj === null || obj === undefined) return 'null';
  if (typeof obj !== 'object') return JSON.stringify(obj);
  if (Array.isArray(obj)) return `[${obj.map(stableSerialize).join(',')}]`;
  const keys = Object.keys(obj).sort();
  return `{${keys.map((k) => `${JSON.stringify(k)}:${stableSerialize(obj[k])}`).join(',')}}`;
}

function makeStorageKey(appCode, screenKey) {
  const safeApp = String(appCode || 'vinacore').trim().toLowerCase().replace(/[^a-z0-9_-]/g, '_');
  const safeScreen = String(screenKey || 'default').trim().toLowerCase().replace(/[^a-z0-9_-]/g, '_');
  return `vc_saved_views_v2:${safeApp}:${safeScreen}`;
}

function readLocalViews(storageKey) {
  if (typeof window === 'undefined') return [];
  try {
    const raw = window.localStorage.getItem(storageKey);
    const parsed = raw ? JSON.parse(raw) : [];
    return Array.isArray(parsed) ? parsed : [];
  } catch {
    return [];
  }
}

function writeLocalViews(storageKey, list) {
  if (typeof window === 'undefined') return;
  try {
    window.localStorage.setItem(storageKey, JSON.stringify(list));
  } catch {
    // Storage quota or private browsing safeguard
  }
}

/**
 * VinaSavedViewsBar — Thanh bộ lọc & phân khúc đã lưu chuẩn Enterprise (Twenty + shadcn-admin).
 * Hỗ trợ tạo mới, áp dụng, ghim (pin), xóa; lưu bền vững theo appCode + screenKey trong localStorage
 * và tùy chọn đồng bộ về API backend (`/api/v1/saved-views` của VinaCore.Core hoặc callback tùy biến).
 */
export function VinaSavedViewsBar({
  appCode = 'vinacore',
  screenKey = 'default',
  currentFilters = {},
  onApplyView,
  onResetFilters = null,
  defaultViews = [],
  apiBaseUrl = '',
  onSyncSave = null,
  onSyncDelete = null,
  onSyncPin = null,
  maxViews = 12,
  allLabel = 'Tất cả',
  saveButtonLabel = 'Lưu bộ lọc',
  className = '',
}) {
  const storageKey = useMemo(() => makeStorageKey(appCode, screenKey), [appCode, screenKey]);
  const [userViews, setUserViews] = useState(() => readLocalViews(storageKey));
  const [activeId, setActiveId] = useState(null);
  const [creating, setCreating] = useState(false);
  const [draftName, setDraftName] = useState('');
  const [draftPinned, setDraftPinned] = useState(false);
  const [busy, setBusy] = useState(false);
  const [errorMsg, setErrorMsg] = useState('');
  const inputRef = useRef(null);

  // Reload local cache when appCode or screenKey changes
  useEffect(() => {
    setUserViews(readLocalViews(storageKey));
    setActiveId(null);
  }, [storageKey]);

  // Optional backend sync from VinaCore.Core MapVinaSavedViews()
  useEffect(() => {
    if (!apiBaseUrl) return undefined;
    let alive = true;
    const url = `${apiBaseUrl.replace(/\/+$/, '')}?appCode=${encodeURIComponent(appCode)}&screenKey=${encodeURIComponent(screenKey)}`;
    fetch(url, { credentials: 'include' })
      .then((r) => (r.ok ? r.json() : null))
      .then((data) => {
        if (!alive || !data) return;
        const items = Array.isArray(data) ? data : Array.isArray(data.items) ? data.items : null;
        if (!items) return;
        const normalized = items.map((v) => ({
          id: String(v.id),
          name: String(v.name || 'Bộ lọc'),
          filters: typeof v.filtersJson === 'string'
            ? (() => { try { return JSON.parse(v.filtersJson); } catch { return {}; } })()
            : (v.filters || {}),
          isPinned: Boolean(v.isPinned),
          createdAt: v.createdAtUtc || v.createdAt || new Date().toISOString(),
          source: 'server',
        }));
        setUserViews(normalized);
        writeLocalViews(storageKey, normalized);
      })
      .catch(() => {
        // Offline / unauthenticated fallback keeps localStorage working seamlessly
      });
    return () => { alive = false; };
  }, [apiBaseUrl, appCode, screenKey, storageKey]);

  useEffect(() => {
    if (creating && inputRef.current) {
      inputRef.current.focus();
    }
  }, [creating]);

  const currentSignature = useMemo(() => stableSerialize(currentFilters || {}), [currentFilters]);

  const hasActiveFilters = useMemo(() => {
    if (!currentFilters || typeof currentFilters !== 'object') return false;
    return Object.values(currentFilters).some((v) => {
      if (v === null || v === undefined || v === '' || v === 'all' || v === false) return false;
      if (Array.isArray(v)) return v.length > 0;
      return true;
    });
  }, [currentFilters]);

  const mergedViews = useMemo(() => {
    const builtIn = (Array.isArray(defaultViews) ? defaultViews : []).map((v, idx) => ({
      id: v.id || `builtin_${idx}`,
      name: v.name || `Chế độ ${idx + 1}`,
      filters: v.filters || {},
      isPinned: Boolean(v.isPinned ?? true),
      isBuiltIn: true,
      count: v.count,
    }));
    const sortedUser = [...userViews].sort((a, b) => {
      if (Boolean(b.isPinned) !== Boolean(a.isPinned)) return b.isPinned ? 1 : -1;
      return String(b.createdAt || '').localeCompare(String(a.createdAt || ''));
    });
    return [...builtIn, ...sortedUser];
  }, [defaultViews, userViews]);

  const persistLocal = useCallback(
    (next) => {
      const trimmed = next.slice(0, maxViews);
      setUserViews(trimmed);
      writeLocalViews(storageKey, trimmed);
    },
    [maxViews, storageKey]
  );

  const handleApply = (view) => {
    setActiveId(view.id);
    if (typeof onApplyView === 'function') {
      onApplyView(view.filters || {}, view);
    }
  };

  const handleReset = () => {
    setActiveId(null);
    if (typeof onResetFilters === 'function') {
      onResetFilters();
    } else if (typeof onApplyView === 'function') {
      onApplyView({}, null);
    }
  };

  const handleCreate = async (e) => {
    if (e) e.preventDefault();
    const cleanName = draftName.trim();
    if (!cleanName) {
      setErrorMsg('Vui lòng nhập tên bộ lọc.');
      return;
    }
    setErrorMsg('');
    setBusy(true);

    let newView = {
      id: `sv_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`,
      name: cleanName.slice(0, 60),
      filters: currentFilters || {},
      isPinned: draftPinned,
      createdAt: new Date().toISOString(),
      source: 'local',
    };

    try {
      if (apiBaseUrl) {
        const resp = await fetch(apiBaseUrl.replace(/\/+$/, ''), {
          method: 'POST',
          credentials: 'include',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            appCode,
            screenKey,
            name: newView.name,
            filtersJson: JSON.stringify(newView.filters),
            isPinned: newView.isPinned,
          }),
        });
        if (resp.ok) {
          const saved = await resp.json();
          if (saved?.id) {
            newView = { ...newView, id: String(saved.id), source: 'server' };
          }
        }
      }
      if (typeof onSyncSave === 'function') {
        const custom = await onSyncSave(newView);
        if (custom && custom.id) newView = { ...newView, ...custom };
      }
    } catch {
      // Keep local save resilient even if API is unavailable
    } finally {
      setBusy(false);
    }

    const next = [newView, ...userViews.filter((v) => v.name.toLowerCase() !== newView.name.toLowerCase())];
    persistLocal(next);
    setActiveId(newView.id);
    setDraftName('');
    setDraftPinned(false);
    setCreating(false);
  };

  const handleTogglePin = async (view, e) => {
    e.stopPropagation();
    if (view.isBuiltIn) return;
    const toggled = { ...view, isPinned: !view.isPinned };
    const next = userViews.map((v) => (v.id === view.id ? toggled : v));
    persistLocal(next);
    try {
      if (apiBaseUrl) {
        await fetch(`${apiBaseUrl.replace(/\/+$/, '')}/${encodeURIComponent(view.id)}/pin`, {
          method: 'PATCH',
          credentials: 'include',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ isPinned: toggled.isPinned }),
        });
      }
      if (typeof onSyncPin === 'function') await onSyncPin(toggled);
    } catch {
      // Non-blocking sync
    }
  };

  const handleDelete = async (view, e) => {
    e.stopPropagation();
    if (view.isBuiltIn) return;
    const next = userViews.filter((v) => v.id !== view.id);
    persistLocal(next);
    if (activeId === view.id) setActiveId(null);
    try {
      if (apiBaseUrl) {
        await fetch(`${apiBaseUrl.replace(/\/+$/, '')}/${encodeURIComponent(view.id)}`, {
          method: 'DELETE',
          credentials: 'include',
        });
      }
      if (typeof onSyncDelete === 'function') await onSyncDelete(view);
    } catch {
      // Non-blocking sync
    }
  };

  return (
    <div className={`vc-svb ${className}`.trim()} role="region" aria-label="Bộ lọc đã lưu">
      <div className="vc-svb-track">
        <button
          type="button"
          className={`vc-svb-chip ${!hasActiveFilters && !activeId ? 'is-active' : ''}`}
          onClick={handleReset}
        >
          <span>{allLabel}</span>
        </button>

        {mergedViews.map((view) => {
          const isMatched =
            activeId === view.id ||
            (hasActiveFilters && stableSerialize(view.filters || {}) === currentSignature);
          return (
            <div
              key={view.id}
              className={`vc-svb-chip-wrap ${isMatched ? 'is-active' : ''} ${view.isPinned ? 'is-pinned' : ''}`}
            >
              <button
                type="button"
                className="vc-svb-chip-main"
                onClick={() => handleApply(view)}
                title={`Áp dụng bộ lọc: ${view.name}`}
              >
                {view.isPinned && (
                  <span className="vc-svb-pin-dot" aria-hidden="true" title="Đã ghim">
                    ★
                  </span>
                )}
                <span className="vc-svb-chip-text">{view.name}</span>
                {typeof view.count === 'number' && (
                  <span className="vc-svb-count tabular-nums">{view.count}</span>
                )}
              </button>

              {!view.isBuiltIn && (
                <span className="vc-svb-chip-actions">
                  <button
                    type="button"
                    className="vc-svb-icon-btn"
                    onClick={(e) => handleTogglePin(view, e)}
                    title={view.isPinned ? 'Bỏ ghim bộ lọc' : 'Ghim lên đầu'}
                    aria-label={view.isPinned ? `Bỏ ghim ${view.name}` : `Ghim ${view.name}`}
                  >
                    {view.isPinned ? '★' : '☆'}
                  </button>
                  <button
                    type="button"
                    className="vc-svb-icon-btn is-danger"
                    onClick={(e) => handleDelete(view, e)}
                    title="Xóa bộ lọc đã lưu"
                    aria-label={`Xóa bộ lọc ${view.name}`}
                  >
                    ×
                  </button>
                </span>
              )}
            </div>
          );
        })}

        {!creating ? (
          <button
            type="button"
            className="vc-svb-add-btn"
            onClick={() => {
              setErrorMsg('');
              setCreating(true);
            }}
            title="Lưu trạng thái lọc hiện tại để dùng lại nhanh"
          >
            <svg width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.4" aria-hidden="true">
              <path d="M12 5v14M5 12h14" />
            </svg>
            <span>{saveButtonLabel}</span>
          </button>
        ) : (
          <form
            className="vc-svb-form"
            onSubmit={handleCreate}
            onKeyDown={(e) => {
              if (e.key === 'Escape') {
                setCreating(false);
                setErrorMsg('');
              }
            }}
          >
            <input
              ref={inputRef}
              type="text"
              className="vc-svb-input"
              value={draftName}
              onChange={(e) => {
                setDraftName(e.target.value);
                if (errorMsg) setErrorMsg('');
              }}
              placeholder="Tên bộ lọc (vd: Chờ duyệt hôm nay)..."
              maxLength={60}
              aria-label="Tên bộ lọc mới"
            />
            <label className="vc-svb-pin-check" title="Ghim bộ lọc lên đầu thanh">
              <input
                type="checkbox"
                checked={draftPinned}
                onChange={(e) => setDraftPinned(e.target.checked)}
              />
              <span>Ghim</span>
            </label>
            <button type="submit" className="vc-svb-save-btn" disabled={busy}>
              {busy ? 'Đang lưu...' : 'Lưu'}
            </button>
            <button
              type="button"
              className="vc-svb-cancel-btn"
              onClick={() => {
                setCreating(false);
                setErrorMsg('');
              }}
            >
              Hủy
            </button>
          </form>
        )}
      </div>

      {errorMsg && (
        <div className="vc-svb-err" role="alert">
          {errorMsg}
        </div>
      )}
    </div>
  );
}
