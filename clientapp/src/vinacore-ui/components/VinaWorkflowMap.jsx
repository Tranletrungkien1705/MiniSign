import React, { useMemo, useState } from 'react';

const PHASE_META = {
  input:   { label: 'Đầu vào',          accent: '#2563eb', soft: '#eff6ff', border: '#bfdbfe' },
  process: { label: 'Xử lý nghiệp vụ',  accent: 'var(--vc-brand)', soft: 'var(--vc-brand-soft)', border: 'var(--vc-brand-border)' },
  approve: { label: 'Phê duyệt',        accent: '#d97706', soft: '#fffbeb', border: '#fde68a' },
  finance: { label: 'Tài chính',        accent: '#059669', soft: '#ecfdf5', border: '#a7f3d0' },
  done:    { label: 'Hoàn tất & Báo cáo', accent: '#0f766e', soft: '#f0fdfa', border: '#99f6e4' },
};

/**
 * Luồng Nghiệp Vụ Trực Quan dạng dải mũi tên liên tiếp (Bước 1 -> Bước 2 -> ... -> Bước N).
 * - Gọn gàng, 1 hàng mũi tên nối tiếp rõ ràng, không hiện khối thừa "Bước trước / Bước tiếp" mặc định.
 * - Bấm trực tiếp vào từng bước để mở đúng màn hình thao tác.
 */
export function VinaWorkflowMap({
  title = 'Luồng Nghiệp vụ',
  subtitle = '',
  steps = [],
  activeStepId = null,
  onSelectStep = null,
  defaultCollapsed = false,
  compact = false,
}) {
  const storageKey = `vc_wf_arrow_${String(title || 'default').slice(0, 48)}`;
  const [selectedRole, setSelectedRole] = useState('ALL');
  const [collapsed, setCollapsed] = useState(() => {
    try {
      const saved = window.localStorage.getItem(storageKey);
      if (saved === '1') return true;
      if (saved === '0') return false;
    } catch {}
    return Boolean(defaultCollapsed);
  });

  const toggleCollapsed = () => {
    setCollapsed((prev) => {
      const next = !prev;
      try { window.localStorage.setItem(storageKey, next ? '1' : '0'); } catch {}
      return next;
    });
  };

  const roles = useMemo(() => {
    const set = new Set();
    for (const s of steps) {
      if (Array.isArray(s.roles)) {
        s.roles.forEach((r) => r && set.add(r));
      } else if (s.role) {
        String(s.role)
          .split(/[,/·]/)
          .map((x) => x.trim())
          .filter(Boolean)
          .forEach((r) => set.add(r));
      }
    }
    return ['ALL', ...Array.from(set)];
  }, [steps]);

  const visibleSteps = useMemo(() => {
    if (selectedRole === 'ALL') return steps;
    return steps.filter((s) => {
      if (Array.isArray(s.roles)) return s.roles.includes(selectedRole);
      return String(s.role || '').includes(selectedRole);
    });
  }, [steps, selectedRole]);

  const activeIndex = useMemo(() => {
    const idx = visibleSteps.findIndex((s) => s.id === activeStepId || s.tabKey === activeStepId);
    return idx >= 0 ? idx : 0;
  }, [visibleSteps, activeStepId]);

  if (!steps || steps.length === 0) return null;

  return (
    <section
      className={`vc-wf-card vc-wf-arrow-strip ${compact ? 'vc-wf-compact' : ''} ${collapsed ? 'vc-wf-collapsed' : ''}`}
      aria-label={title}
    >
      <div className="vc-wf-header">
        <div className="vc-wf-title-wrap">
          <div className="vc-wf-eyebrow">
            <span className="vc-wf-dot" aria-hidden="true" />
            <span>{/bước\)/i.test(title) ? title : `${title} (${steps.length} bước)`}</span>
          </div>
          {!collapsed && subtitle && <p className="vc-wf-subtitle">{subtitle}</p>}
        </div>

        <div className="vc-wf-header-actions">
          {!collapsed && roles.length > 2 && (
            <select
              className="vc-wf-role-select"
              value={selectedRole}
              onChange={(e) => setSelectedRole(e.target.value)}
              aria-label="Lọc luồng theo vai trò"
            >
              {roles.map((r) => (
                <option key={r} value={r}>
                  {r === 'ALL' ? `Tất cả vai trò (${steps.length})` : r}
                </option>
              ))}
            </select>
          )}
          <button
            type="button"
            className="vc-wf-toggle-btn"
            onClick={toggleCollapsed}
            aria-expanded={!collapsed}
          >
            {collapsed ? 'Hiện luồng ▾' : 'Thu gọn ▴'}
          </button>
        </div>
      </div>

      {!collapsed && (
        <div className="vc-wf-chain" role="navigation" aria-label="Các bước quy trình liên tiếp">
          {visibleSteps.map((step, idx) => {
            const phase = PHASE_META[step.phase] || PHASE_META.process;
            const isCurrent = idx === activeIndex;
            const isDone = idx < activeIndex;
            const countVal = step.count ?? step.pendingCount;
            const hasCount = countVal !== undefined && countVal !== null && countVal !== '' && Number(countVal) > 0;
            const failRoute = step.failRoute || step.onFail?.route;
            const failLabel = step.failLabel || step.onFail?.label || 'Thất bại / Xử lý lỗi';
            const passLabel = step.passLabel || step.onPass?.label;
            return (
              <React.Fragment key={step.id || step.title || idx}>
                <div className="vc-wf-step-col">
                  <button
                    type="button"
                    className={`vc-wf-chain-node ${isCurrent ? 'active' : ''} ${isDone ? 'done' : ''}`}
                    style={{ '--wf-accent': phase.accent }}
                    onClick={() => onSelectStep?.(step)}
                    title={step.subtitle || step.title}
                  >
                    <span className="vc-wf-chain-no">{step.stepNo || idx + 1}</span>
                    <span className="vc-wf-chain-body">
                      <span className="vc-wf-chain-title">{step.title}</span>
                      {step.subtitle && <span className="vc-wf-chain-sub">{step.subtitle}</span>}
                    </span>
                    {hasCount && <span className="vc-wf-chain-badge">{countVal}</span>}
                  </button>
                  {(passLabel || failRoute) && (
                    <div className="vc-wf-branch-row">
                      {passLabel && (
                        <button
                          type="button"
                          className="vc-wf-branch-pill is-pass"
                          onClick={() => onSelectStep?.({ ...step, route: step.onPass?.route || step.passRoute || step.route })}
                          title={`Khi Đạt: ${passLabel}`}
                        >
                          ✓ Đạt: {passLabel}
                        </button>
                      )}
                      {failRoute && (
                        <button
                          type="button"
                          className="vc-wf-branch-pill is-fail"
                          onClick={() => onSelectStep?.({ ...step, route: failRoute })}
                          title={`Khi Thất bại / Không đạt: chuyển sang ${failRoute}`}
                        >
                          ✕ Thất bại → {failLabel}
                        </button>
                      )}
                    </div>
                  )}
                </div>
                {idx < visibleSteps.length - 1 && (
                  <span className="vc-wf-chain-arrow" aria-hidden="true">→</span>
                )}
              </React.Fragment>
            );
          })}
        </div>
      )}
    </section>
  );
}
