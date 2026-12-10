import React, { useMemo, useState } from 'react';

const PHASE_META = {
  input:   { label: '1. Đầu vào',         accent: '#2563eb', soft: '#eff6ff', border: '#bfdbfe' },
  process: { label: '2. Xử lý nghiệp vụ', accent: '#4f46e5', soft: '#eef2ff', border: '#c7d2fe' },
  approve: { label: '3. Phê duyệt & SLA', accent: '#d97706', soft: '#fffbeb', border: '#fde68a' },
  finance: { label: '4. Tài chính & Thuế',accent: '#059669', soft: '#ecfdf5', border: '#a7f3d0' },
  done:    { label: '5. Hoàn tất & BI',   accent: '#0f766e', soft: '#f0fdfa', border: '#99f6e4' },
};

/**
 * End-to-End Visual Business Process Pipeline Map (<VinaWorkflowMap />)
 * Gives every VinaCore system an instant-comprehension visual flow (Bước 1 -> Bước 2 -> ... -> Bước N),
 * role filter pills, live pending counters, active stage highlight, and 1-click drill-down.
 * Fully responsive on Desktop (1440x900 horizontal flow) & Mobile (390x844 vertical stepper, 0px overflow).
 */
export function VinaWorkflowMap({
  title = 'Bản đồ Luồng Nghiệp vụ Đầu – Cuối',
  subtitle = 'Chọn vai trò hoặc bấm trực tiếp vào bất kỳ bước nào để mở đúng màn hình thao tác.',
  steps = [],
  activeStepId = null,
  onSelectStep = null,
  defaultCollapsed = true,
  compact = false,
}) {
  const storageKey = `vc_wf_collapsed_${String(title || 'default').slice(0, 48)}`;
  const [selectedRole, setSelectedRole] = useState('ALL');
  const [collapsed, setCollapsed] = useState(() => {
    try {
      const saved = window.localStorage.getItem(storageKey);
      if (saved === '0') return false;
      if (saved === '1') return true;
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

  const totalPending = useMemo(
    () =>
      steps.reduce((acc, s) => {
        const n = Number(s.pendingCount ?? s.count ?? 0);
        return acc + (Number.isFinite(n) && n > 0 && (s.status === 'warn' || s.status === 'danger' || s.pendingCount !== undefined) ? n : 0);
      }, 0),
    [steps]
  );

  const activeIndex = useMemo(
    () => visibleSteps.findIndex((s) => s.id === activeStepId || s.tabKey === activeStepId),
    [visibleSteps, activeStepId]
  );

  const activeStep = activeIndex >= 0 ? visibleSteps[activeIndex] : null;
  const prevStep = activeIndex > 0 ? visibleSteps[activeIndex - 1] : null;
  const nextStep = activeIndex >= 0 && activeIndex + 1 < visibleSteps.length ? visibleSteps[activeIndex + 1] : null;

  if (!steps || steps.length === 0) return null;

  return (
    <section className={`vc-wf-card ${compact ? 'vc-wf-compact' : ''} ${collapsed ? 'vc-wf-collapsed' : ''}`} aria-label={title}>
      <div className="vc-wf-header">
        <div className="vc-wf-title-wrap">
          <div className="vc-wf-eyebrow">
            <span className="vc-wf-dot" aria-hidden="true" />
            <span>LUỒNG NGHIỆP VỤ · {steps.length} BƯỚC</span>
            {activeStep && (
              <span className="vc-wf-active-pill">
                Đang ở B{activeStep.stepNo || activeIndex + 1}: {activeStep.title}
              </span>
            )}
            {totalPending > 0 && (
              <span className="vc-wf-pending-pill">{totalPending} việc đang chờ</span>
            )}
          </div>
          {!collapsed && <h2 className="vc-wf-title">{title}</h2>}
          {!collapsed && subtitle && <p className="vc-wf-subtitle">{subtitle}</p>}
        </div>

        <div className="vc-wf-header-actions">
          {prevStep && onSelectStep && (
            <button
              type="button"
              className="vc-wf-prev-btn"
              onClick={() => onSelectStep(prevStep)}
              title={`Quay lại bước trước: ${prevStep.title}`}
            >
              ← Bước trước: {prevStep.title}
            </button>
          )}
          {nextStep && onSelectStep && (
            <button
              type="button"
              className="vc-wf-next-btn"
              onClick={() => onSelectStep(nextStep)}
              title={`Chuyển sang bước tiếp theo: ${nextStep.title}`}
            >
              Bước tiếp theo: {nextStep.title} →
            </button>
          )}
          <button
            type="button"
            className="vc-wf-toggle-btn"
            onClick={toggleCollapsed}
            aria-expanded={!collapsed}
          >
            {collapsed ? 'Mở sơ đồ luồng ▾' : 'Thu gọn ▴'}
          </button>
        </div>
      </div>

      {!collapsed && (
        <>
          {roles.length > 2 && (
            <div className="vc-wf-roles" role="tablist" aria-label="Lọc luồng theo vai trò">
              {roles.map((r) => {
                const active = selectedRole === r;
                return (
                  <button
                    key={r}
                    type="button"
                    role="tab"
                    aria-selected={active}
                    className={`vc-wf-role-chip ${active ? 'active' : ''}`}
                    onClick={() => setSelectedRole(r)}
                  >
                    {r === 'ALL' ? `Tất cả vai trò (${steps.length})` : r}
                  </button>
                );
              })}
            </div>
          )}

          <div className="vc-wf-track">
            {visibleSteps.map((step, idx) => {
              const phase = PHASE_META[step.phase] || PHASE_META.process;
              const isActive = step.id === activeStepId || step.tabKey === activeStepId;
              const countVal = step.count ?? step.pendingCount;
              const hasCount = countVal !== undefined && countVal !== null && countVal !== '';
              const statusClass = step.status ? `vc-wf-status-${step.status}` : '';

              return (
                <React.Fragment key={step.id || step.title || idx}>
                  <button
                    type="button"
                    className={`vc-wf-step ${isActive ? 'active' : ''} ${statusClass}`}
                    style={{ '--wf-accent': phase.accent, '--wf-soft': phase.soft, '--wf-border': phase.border }}
                    onClick={() => onSelectStep?.(step)}
                  >
                    <div className="vc-wf-step-top">
                      <span className="vc-wf-step-no">B{step.stepNo || idx + 1}</span>
                      <span className="vc-wf-phase-tag">{step.phaseLabel || phase.label}</span>
                      {hasCount && (
                        <span className={`vc-wf-count ${step.status === 'danger' ? 'danger' : step.status === 'warn' ? 'warn' : ''}`}>
                          {countVal}{step.countLabel ? ` ${step.countLabel}` : ''}
                        </span>
                      )}
                    </div>

                    <div className="vc-wf-step-title">{step.title}</div>
                    {step.subtitle && <div className="vc-wf-step-desc">{step.subtitle}</div>}

                    <div className="vc-wf-step-links">
                      <span className="vc-wf-link-prev">
                        <strong>Trước:</strong> {idx > 0 ? visibleSteps[idx - 1].title : 'Khởi đầu quy trình'}
                      </span>
                      <span className="vc-wf-link-next">
                        <strong>Tiếp:</strong> {idx < visibleSteps.length - 1 ? visibleSteps[idx + 1].title : 'Hoàn tất quy trình'}
                      </span>
                    </div>

                    <div className="vc-wf-step-foot">
                      {step.role && <span className="vc-wf-owner">{step.role}</span>}
                      <span className="vc-wf-go">{isActive ? 'Đang mở' : 'Mở bước →'}</span>
                    </div>
                  </button>

                  {idx < visibleSteps.length - 1 && (
                    <div className="vc-wf-arrow" aria-hidden="true">
                      <span className="vc-wf-arrow-h">→</span>
                      <span className="vc-wf-arrow-v">↓</span>
                    </div>
                  )}
                </React.Fragment>
              );
            })}
          </div>
        </>
      )}
    </section>
  );
}
