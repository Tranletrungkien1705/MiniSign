import React, { useEffect, useMemo, useRef, useState } from 'react';
import { VinaAppSwitcherButton } from './VinaTopbarHub.jsx';
import { VinaCrossAppIntegrationsButton } from './VinaCrossAppIntegrations.jsx';
import { VinaUniversalMediaButton } from './VinaUniversalMediaHub.jsx';
import { VinaEffectsBackdrop, VinaEffectsButton } from '../effects/VinaEffects.jsx';
import {
  VinaScreenAccessOverlay,
  VinaScreenRbacButton,
  canUserAccessScreen,
  useVinaScreenRbac,
} from './VinaScreenRbac.jsx';
import './vina-sky-topbar.css';
import '../styles/vinacore-responsive.css';
import '../smooth/vinaSmoothMotion.css';
import { installVinaSmoothRuntime } from '../smooth/vinaSmoothRuntime.js';

if (typeof window !== 'undefined' && typeof document !== 'undefined') {
  try { installVinaSmoothRuntime(); } catch (_err) { /* idempotent safeguard */ }
}

const MenuIcon = () => (
  <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <line x1="3" y1="6" x2="21" y2="6" />
    <line x1="3" y1="12" x2="21" y2="12" />
    <line x1="3" y1="18" x2="21" y2="18" />
  </svg>
);

const ChevronDownIcon = ({ className = '' }) => (
  <svg className={className} width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <polyline points="6 9 12 15 18 9" />
  </svg>
);

const MoreIcon = () => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <circle cx="5" cy="12" r="1.5" fill="currentColor" />
    <circle cx="12" cy="12" r="1.5" fill="currentColor" />
    <circle cx="19" cy="12" r="1.5" fill="currentColor" />
  </svg>
);

const CloseIcon = () => (
  <svg width="17" height="17" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <line x1="18" y1="6" x2="6" y2="18" />
    <line x1="6" y1="6" x2="18" y2="18" />
  </svg>
);

let measureCtx = null;
function estimateTabWidth(label, hasDropdown) {
  measureCtx ||= document.createElement('canvas').getContext('2d');
  measureCtx.font = "700 13.5px 'Be Vietnam Pro', system-ui, sans-serif";
  return Math.ceil(measureCtx.measureText(String(label || '').trim()).width) + (hasDropdown ? 44 : 26);
}

/** Khung thả xuống tràn mép nào thì đẩy vào mép đó. */
function keepInViewport(el) {
  if (!el) return;
  el.style.marginLeft = '';
  const { left, right } = el.getBoundingClientRect();
  const width = document.documentElement.clientWidth;
  const shift = left < 12 ? 12 - left : Math.min(0, width - 12 - right);
  if (shift) el.style.marginLeft = `${shift}px`;
}

function isItemActive(item, activeKey, activePath) {
  if (item.active === true) return true;
  if (activeKey && item.id && String(item.id) === String(activeKey)) return true;
  if (activePath && item.to) {
    const cleanAct = String(activePath).replace(/\/+$/, '') || '/';
    const cleanTo = String(item.to).replace(/\/+$/, '') || '/';
    if (item.end || cleanTo === '/') return cleanAct === cleanTo;
    return cleanAct === cleanTo || cleanAct.startsWith(`${cleanTo}/`);
  }
  return false;
}

/**
 * VinaSkyTopbar — Thanh điều hướng ngang chuẩn SkyCS (MiniCSKH Gold Standard) cho toàn hệ 40 App VinaCore.
 * - Hover mở Mega-Dropdown phẳng đa cột (có tìm nhanh màn hình), click tiêu đề nhóm KHÔNG rời màn đang mở.
 * - Priority+ ResizeObserver đo trực tiếp bề rộng thực tế (tự động đưa đúng nhóm tràn vào nút ...).
 * - Tích hợp sẵn nút ⊞ Ứng dụng góc trái cạnh logo & Drawer gọn sạch cho Mobile 390×844.
 */
export function VinaSkyTopbar({
  brandName = 'VinaCore',
  brandSub = '',
  brandMark = 'VC',
  brandIcon = null,
  onBrandClick = null,
  groups = [],
  activeKey = '',
  activePath = '',
  onNavigate = null,
  rightSlot = null,
  showAppSwitcher = true,
  appSwitcherProps = {},
  showMediaHub = false,
  mediaHubProps = {},
  extraBrandSlot = null,
  publicNav = false, // web công khai: khách chưa đăng nhập vẫn thấy menu
}) {
  const [openKey, setOpenKey] = useState(null);
  const [pinnedKey, setPinnedKey] = useState(null);
  const [groupFilter, setGroupFilter] = useState('');
  const [activeOverflowId, setActiveOverflowId] = useState('');
  const [visibleCount, setVisibleCount] = useState(groups.length || 8);
  const [mobileOpen, setMobileOpen] = useState(false);
  const [mobileExpanded, setMobileExpanded] = useState({});
  const { perms: rbacPerms } = useVinaScreenRbac();

  const topbarRef = useRef(null);
  const brandClusterRef = useRef(null);
  const rightControlsRef = useRef(null);
  const navRef = useRef(null);
  const hoverTimer = useRef(null);
  const pinnedKeyRef = useRef(null);

  const setPinned = (val) => {
    pinnedKeyRef.current = val;
    setPinnedKey(val);
  };

  const allNormalizedGroups = useMemo(() => {
    return (groups || [])
      .filter((g) => g && (g.items?.length > 0 || g.to || g.onClick))
      .map((g, idx) => {
        const id = g.id || g.key || `grp-${idx}`;
        const items = Array.isArray(g.items) && g.items.length > 0
          ? g.items
          : [{ id, label: g.label, to: g.to, onClick: g.onClick, end: g.end, badge: g.badge }];
        const isDirectSingle = Boolean(g.direct || (items.length === 1 && !g.forceDropdown && (!g.items || g.items.length === 0)));
        return { ...g, id, items, isDirectSingle };
      });
  }, [groups]);

  // Tự động lọc Nhóm màn hình & Màn hình theo Ma trận Phân quyền RBAC hiệu lực của user hiện tại
  const normalizedGroups = useMemo(() => {
    if (!rbacPerms || !rbacPerms.authenticated) {
      return publicNav ? allNormalizedGroups : [];
    }
    if (rbacPerms.isAdmin || rbacPerms.allowAll) {
      return allNormalizedGroups;
    }
    return allNormalizedGroups
      .map((g) => {
        const allowedItems = (g.items || []).filter((it) => canUserAccessScreen(rbacPerms, g, it));
        return { ...g, items: allowedItems };
      })
      .filter((g) => g.items.length > 0);
  }, [allNormalizedGroups, rbacPerms, publicNav]);

  // Priority+ ResizeObserver watching topbar, brandCluster (after AppSwitcher mounts), and rightControls
  useEffect(() => {
    const computeVisible = () => {
      if (typeof window === 'undefined' || window.innerWidth <= 1024) {
        setVisibleCount(normalizedGroups.length);
        return;
      }
      const totalW = topbarRef.current?.clientWidth || window.innerWidth;
      const leftW = brandClusterRef.current?.offsetWidth || 240;
      const rightW = rightControlsRef.current?.offsetWidth || 320;
      const available = Math.max(0, totalW - leftW - rightW - 72);

      const widths = normalizedGroups.map((g) => estimateTabWidth(g.label, !g.isDirectSingle));
      const totalNeeded = widths.reduce((a, b) => a + b, 0);
      if (available >= totalNeeded) {
        setVisibleCount(normalizedGroups.length);
        return;
      }
      let used = 46; // reserve room for ... button
      let count = 0;
      for (const w of widths) {
        if (used + w <= available) {
          used += w;
          count++;
        } else {
          break;
        }
      }
      setVisibleCount(Math.max(0, count));
    };

    computeVisible();
    const rafTimer = window.requestAnimationFrame(computeVisible);
    const postMountTimer = window.setTimeout(computeVisible, 120);
    const ro = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(computeVisible) : null;
    if (ro) {
      if (topbarRef.current) ro.observe(topbarRef.current);
      if (brandClusterRef.current) ro.observe(brandClusterRef.current);
      if (rightControlsRef.current) ro.observe(rightControlsRef.current);
    }
    const mo = typeof MutationObserver !== 'undefined' && rightControlsRef.current
      ? new MutationObserver(computeVisible)
      : null;
    if (mo && rightControlsRef.current) {
      mo.observe(rightControlsRef.current, { childList: true, subtree: true, characterData: true });
    }
    window.addEventListener('resize', computeVisible);
    return () => {
      window.cancelAnimationFrame(rafTimer);
      window.clearTimeout(postMountTimer);
      if (ro) ro.disconnect();
      if (mo) mo.disconnect();
      window.removeEventListener('resize', computeVisible);
    };
  }, [normalizedGroups, rbacPerms]);

  // Close menus on outside click or ESC
  useEffect(() => {
    const onDocDown = (e) => {
      if (navRef.current && !navRef.current.contains(e.target)) {
        if (hoverTimer.current) {
          window.clearTimeout(hoverTimer.current);
          hoverTimer.current = null;
        }
        pinnedKeyRef.current = null;
        setOpenKey(null);
        setPinnedKey(null);
        setGroupFilter('');
      }
    };
    const onKey = (e) => {
      if (e.key === 'Escape') {
        if (hoverTimer.current) {
          window.clearTimeout(hoverTimer.current);
          hoverTimer.current = null;
        }
        pinnedKeyRef.current = null;
        setOpenKey(null);
        setPinnedKey(null);
        setGroupFilter('');
        setMobileOpen(false);
      }
    };
    document.addEventListener('mousedown', onDocDown);
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('mousedown', onDocDown);
      document.removeEventListener('keydown', onKey);
    };
  }, []);

  const clearTimer = () => {
    if (hoverTimer.current) {
      window.clearTimeout(hoverTimer.current);
      hoverTimer.current = null;
    }
  };

  const closeMenus = () => {
    clearTimer();
    setPinned(null);
    setOpenKey(null);
    setGroupFilter('');
  };

  const handleEnter = (key) => {
    clearTimer();
    if (pinnedKeyRef.current && pinnedKeyRef.current !== key) {
      setPinned(null);
    }
    if (openKey !== key) setGroupFilter('');
    setOpenKey(key);
  };

  const handleLeave = (key) => {
    clearTimer();
    if (pinnedKeyRef.current === key) return;
    hoverTimer.current = window.setTimeout(() => {
      if (pinnedKeyRef.current === key) return;
      setOpenKey((cur) => (cur === key ? null : cur));
    }, 240);
  };

  const handleGroupClick = (g) => {
    clearTimer();
    if (g.isDirectSingle) {
      const single = g.items[0];
      if (single) triggerItem(single);
      return;
    }
    // Quy tắc chuẩn SkyCS: click tiêu đề nhóm KHÔNG rời màn đang mở — chỉ mở/ghim hoặc đóng dropdown
    if (pinnedKeyRef.current === g.id) {
      setPinned(null);
      setOpenKey(null);
    } else {
      setPinned(g.id);
      setOpenKey(g.id);
    }
  };

  const triggerItem = (item) => {
    closeMenus();
    setMobileOpen(false);
    if (typeof item.onClick === 'function') {
      item.onClick(item);
      return;
    }
    if (typeof onNavigate === 'function') {
      onNavigate(item);
      return;
    }
    if (item.to && typeof window !== 'undefined') {
      window.location.hash = item.to.startsWith('#') ? item.to : `#${item.to}`;
    }
  };

  const visibleGroups = normalizedGroups.slice(0, visibleCount);
  const overflowGroups = normalizedGroups.slice(visibleCount);
  const currentOverflowGroup = overflowGroups.find((g) => g.id === activeOverflowId) || overflowGroups[0] || null;

  const isGroupActive = (g) => g.items.some((it) => isItemActive(it, activeKey, activePath));

  const renderBrand = () => (
    <button
      type="button"
      className="vsky-brand"
      onClick={() => {
        if (typeof onBrandClick === 'function') onBrandClick();
        else if (normalizedGroups[0]?.items?.[0]) triggerItem(normalizedGroups[0].items[0]);
      }}
      title={`${brandName}${brandSub ? ` ${brandSub}` : ''}`}
    >
      <span className="vsky-brand-mark">{brandIcon || brandMark}</span>
      <span className="vsky-brand-name">
        {brandName}
        {brandSub ? <span className="vsky-brand-sub">{brandSub}</span> : null}
      </span>
    </button>
  );

  return (
    <>
      <header className="vsky-topbar" ref={topbarRef}>
        <div className="vsky-topbar-left">
          <div className="vsky-brand-cluster" ref={brandClusterRef}>
            <button
              type="button"
              className="vsky-hamburger"
              aria-label="Mở menu điều hướng"
              onClick={() => setMobileOpen(true)}
            >
              <MenuIcon />
            </button>
            {showAppSwitcher && <VinaAppSwitcherButton {...appSwitcherProps} />}
            {renderBrand()}
            {extraBrandSlot}
          </div>

          <nav className="vsky-nav" ref={navRef} aria-label="Điều hướng chính">
            {visibleGroups.map((g) => {
              const active = isGroupActive(g);
              const isOpen = openKey === g.id && !g.isDirectSingle;
              const q = groupFilter.trim().toLowerCase();
              const filtered = q
                ? g.items.filter((it) => String(it.label || '').toLowerCase().includes(q))
                : g.items;
              const twoCol = filtered.length >= 6;

              return (
                <div
                  key={g.id}
                  className="vsky-nav-group"
                  onMouseEnter={() => !g.isDirectSingle && handleEnter(g.id)}
                  onMouseLeave={() => !g.isDirectSingle && handleLeave(g.id)}
                >
                  <button
                    type="button"
                    className={`vsky-nav-tab${active ? ' active' : ''}${isOpen ? ' is-open' : ''}`}
                    aria-expanded={g.isDirectSingle ? undefined : isOpen}
                    onMouseEnter={() => !g.isDirectSingle && handleEnter(g.id)}
                    onClick={() => handleGroupClick(g)}
                  >
                    <span>{g.label}</span>
                    {!g.isDirectSingle && <ChevronDownIcon className="vsky-caret" />}
                  </button>

                  {isOpen && (
                    <div
                      ref={keepInViewport}
                      className={`vsky-dropdown${twoCol ? ' is-wide' : ''}`}
                      onMouseEnter={() => handleEnter(g.id)}
                    >
                      <div className="vsky-dd-title">
                        {g.label} ({g.items.length} màn hình)
                      </div>
                      {g.items.length >= 6 && (
                        <div className="vsky-dd-search">
                          <input
                            type="text"
                            value={groupFilter}
                            onChange={(e) => setGroupFilter(e.target.value)}
                            placeholder={`Tìm nhanh trong ${g.label.toLowerCase()}...`}
                            onClick={(e) => e.stopPropagation()}
                          />
                        </div>
                      )}
                      <div className={`vsky-dd-grid${twoCol ? ' two-col' : ''}`}>
                        {filtered.length === 0 ? (
                          <div style={{ padding: '10px 8px', fontSize: 12.5, color: '#64748b' }}>
                            Không tìm thấy màn hình phù hợp.
                          </div>
                        ) : (
                          filtered.map((it, i) => {
                            const itemAct = isItemActive(it, activeKey, activePath);
                            return (
                              <button
                                key={it.id || it.to || i}
                                type="button"
                                className={`vsky-dd-item${itemAct ? ' active' : ''}`}
                                onClick={() => triggerItem(it)}
                              >
                                <span className="vsky-dd-item-left">
                                  <span className="vsky-dd-dot" />
                                  <span className="vsky-dd-label">{it.label}</span>
                                </span>
                                {it.badge !== undefined && it.badge !== null && it.badge !== '' && (
                                  <span className="vsky-dd-badge">{it.badge}</span>
                                )}
                              </button>
                            );
                          })
                        )}
                      </div>
                    </div>
                  )}
                </div>
              );
            })}

            {overflowGroups.length > 0 && (
              <div
                className="vsky-nav-group"
                onMouseEnter={() => handleEnter('__overflow__')}
                onMouseLeave={() => handleLeave('__overflow__')}
              >
                <button
                  type="button"
                  className={`vsky-nav-tab vsky-nav-more-btn${overflowGroups.some(isGroupActive) ? ' active' : ''}${openKey === '__overflow__' ? ' is-open' : ''}`}
                  aria-label="Các nhóm màn hình khác"
                  aria-expanded={openKey === '__overflow__'}
                  onClick={() => {
                    clearTimer();
                    if (pinnedKeyRef.current === '__overflow__') {
                      setPinned(null);
                      setOpenKey(null);
                    } else {
                      setPinned('__overflow__');
                      setOpenKey('__overflow__');
                    }
                  }}
                >
                  <MoreIcon />
                </button>

                {openKey === '__overflow__' && (
                  <div
                    ref={keepInViewport}
                    className="vsky-dropdown vsky-dropdown-overflow"
                    onMouseEnter={() => handleEnter('__overflow__')}
                  >
                    <div className="vsky-overflow-col">
                      <div className="vsky-dd-title">Nhóm khác ({overflowGroups.length})</div>
                      <div style={{ display: 'flex', flexDirection: 'column', gap: 3, maxHeight: 390, overflowY: 'auto' }}>
                        {overflowGroups.map((og) => {
                          const selected = currentOverflowGroup?.id === og.id;
                          return (
                            <button
                              key={og.id}
                              type="button"
                              className={`vsky-overflow-btn${selected ? ' active' : ''}`}
                              onMouseEnter={() => setActiveOverflowId(og.id)}
                              onClick={() => {
                                if (og.isDirectSingle && og.items[0]) triggerItem(og.items[0]);
                                else setActiveOverflowId(og.id);
                              }}
                            >
                              <span className="vsky-dd-label">{og.label}</span>
                              <span className="vsky-overflow-count">{og.items.length}</span>
                            </button>
                          );
                        })}
                      </div>
                    </div>
                    <div className="vsky-overflow-col vsky-overflow-right">
                      {currentOverflowGroup && (
                        <>
                          <div className="vsky-dd-title">
                            {currentOverflowGroup.label} ({currentOverflowGroup.items.length})
                          </div>
                          <div className="vsky-dd-grid">
                            {currentOverflowGroup.items.map((it, i) => {
                              const itemAct = isItemActive(it, activeKey, activePath);
                              return (
                                <button
                                  key={it.id || it.to || i}
                                  type="button"
                                  className={`vsky-dd-item${itemAct ? ' active' : ''}`}
                                  onClick={() => triggerItem(it)}
                                >
                                  <span className="vsky-dd-item-left">
                                    <span className="vsky-dd-dot" />
                                    <span className="vsky-dd-label">{it.label}</span>
                                  </span>
                                  {it.badge !== undefined && it.badge !== null && it.badge !== '' && (
                                    <span className="vsky-dd-badge">{it.badge}</span>
                                  )}
                                </button>
                              );
                            })}
                          </div>
                        </>
                      )}
                    </div>
                  </div>
                )}
              </div>
            )}
          </nav>
        </div>

        <div className="vsky-topbar-right" ref={rightControlsRef}>
          {showMediaHub && <VinaUniversalMediaButton brandName={brandName} {...mediaHubProps} />}
          <VinaEffectsButton brandName={brandName} />
          <VinaCrossAppIntegrationsButton brandName={brandName} />
          <VinaScreenRbacButton perms={rbacPerms} brandName={brandName} allGroups={allNormalizedGroups} />
          {rightSlot}
        </div>
      </header>

      <VinaEffectsBackdrop mode="global" />

      <VinaScreenAccessOverlay
        perms={rbacPerms}
        allGroups={allNormalizedGroups}
        activePath={activePath}
        onGoHome={() => {
          if (typeof onBrandClick === 'function') onBrandClick();
          else if (typeof onNavigate === 'function') onNavigate({ to: '/' });
          else if (typeof window !== 'undefined') window.location.assign('/');
        }}
      />

      {mobileOpen && (
        <div
          className="vsky-drawer-backdrop"
          onClick={(e) => {
            if (e.target === e.currentTarget) setMobileOpen(false);
          }}
        >
          <aside className="vsky-drawer" aria-label="Menu di động">
            <div className="vsky-drawer-head">
              {renderBrand()}
              <button
                type="button"
                className="vsky-hamburger"
                style={{ display: 'inline-flex' }}
                aria-label="Đóng menu"
                onClick={() => setMobileOpen(false)}
              >
                <CloseIcon />
              </button>
            </div>
            <div className="vsky-drawer-body">
              {normalizedGroups.map((g) => {
                const act = isGroupActive(g);
                const expanded = mobileExpanded[g.id] ?? act;
                if (g.isDirectSingle && g.items[0]) {
                  const single = g.items[0];
                  return (
                    <div key={g.id} className="vsky-mob-group">
                      <button
                        type="button"
                        className={`vsky-mob-group-btn${act ? ' active' : ''}`}
                        onClick={() => triggerItem(single)}
                      >
                        <span>{g.label}</span>
                      </button>
                    </div>
                  );
                }
                return (
                  <div key={g.id} className="vsky-mob-group">
                    <button
                      type="button"
                      className={`vsky-mob-group-btn${act ? ' active' : ''}`}
                      onClick={() => setMobileExpanded((prev) => ({ ...prev, [g.id]: !expanded }))}
                    >
                      <span>{g.label}</span>
                      <ChevronDownIcon className={expanded ? 'vsky-caret is-open' : 'vsky-caret'} />
                    </button>
                    {expanded && (
                      <div className="vsky-mob-items">
                        {g.items.map((it, i) => {
                          const itemAct = isItemActive(it, activeKey, activePath);
                          return (
                            <button
                              key={it.id || it.to || i}
                              type="button"
                              className={`vsky-dd-item${itemAct ? ' active' : ''}`}
                              onClick={() => triggerItem(it)}
                            >
                              <span className="vsky-dd-item-left">
                                <span className="vsky-dd-dot" />
                                <span className="vsky-dd-label">{it.label}</span>
                              </span>
                              {it.badge !== undefined && it.badge !== null && it.badge !== '' && (
                                <span className="vsky-dd-badge">{it.badge}</span>
                              )}
                            </button>
                          );
                        })}
                      </div>
                    )}
                  </div>
                );
              })}
            </div>
          </aside>
        </div>
      )}
    </>
  );
}

export default VinaSkyTopbar;
