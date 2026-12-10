import React, { useMemo, useState } from 'react';

const PHASE_META = {
  input:   { label: '1. Đầu vào',         accent: '#2563eb', soft: '#eff6ff', border: '#bfdbfe' },
  process: { label: '2. Xử lý nghiệp vụ', accent: '#00703c', soft: '#ecfdf5', border: '#a7f3d0' },
  approve: { label: '3. Phê duyệt & SLA', accent: '#d97706', soft: '#fffbeb', border: '#fde68a' },
  finance: { label: '4. Tài chính & Thuế',accent: '#059669', soft: '#ecfdf5', border: '#a7f3d0' },
  done:    { label: '5. Hoàn tất & BI',   accent: '#0f766e', soft: '#f0fdfa', border: '#99f6e4' },
};

/**
 * End-to-End Visual Business Process Pipeline Map (<VinaWorkflowMap />)
 * Default-open compact 2-row linear stepper (~120px height):
 *  - Row 1: Scannable step pills (B1 -> B2 -> B3 -> ... -> BN)
 *  - Row 2: 3-column linked context bar: [Bước trước đó] -> [Việc cần làm ở bước này] -> [Bước tiếp theo làm gì]
 * Plus 1-click expand for full role-filtered cards or collapse to 1-line bar.
 */
export function VinaWorkflowMap({
  title = 'Luồng Nghiệp vụ Đầu – Cuối',
  subtitle = 'Bấm vào từng bước để mở đúng màn hình thao tác theo đúng trình tự nghiệp vụ.',
  steps = [],
  activeStepId = null,
  onSelectStep = null,
  defaultCollapsed = false,
  compact = false,
}) {
  const storageKey = `vc_wf_mode_${String(title || 'default').slice(0, 48)}`;
  const [selectedRole, setSelectedRole] = useState('ALL');
  // mode: 'linear' (default compact 2-row) | 'expanded' (full cards) | 'collapsed' (1-line)
  const [mode, setMode] = useState(() => {
    try {
      const saved = window.localStorage.getItem(storageKey);
      if (saved === 'linear' || saved === 'expanded' || saved === 'collapsed') return saved;
    } catch {}
    return defaultCollapsed ? 'collapsed' : 'linear';
  });

  const changeMode = (nextMode) => {
    setMode(nextMode);
    try { window.localStorage.setItem(storageKey, nextMode); } catch {}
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

  const activeIndex = useMemo(() => {
    const idx = visibleSteps.findIndex((s) => s.id === activeStepId || s.tabKey === activeStepId);
    return idx >= 0 ? idx : 0;
  }, [visibleSteps, activeStepId]);

  const activeStep = visibleSteps[activeIndex] || null;
  const prevStep = activeIndex > 0 ? visibleSteps[activeIndex - 1] : null;
  const nextStep = activeIndex + 1 < visibleSteps.length ? visibleSteps[activeIndex + 1] : null;

  if (!steps || steps.length === 0) return null;

  return (
    <section
      className={`vc-wf-card ${compact ? 'vc-wf-compact' : ''} vc-wf-mode-${mode}`}
      aria-label={title}
    >
      <div className="vc-wf-header">
        <div className="vc-wf-title-wrap">
          <div className="vc-wf-eyebrow">
            <span className="vc-wf-dot" aria-hidden="true" />
            <span>LUỒNG NGHIỆP VỤ · {steps.length} BƯỚC</span>
            {activeStep && (
              <span className="vc-wf-active-pill">
                B{activeStep.stepNo || activeIndex + 1}/{visibleSteps.length}: {activeStep.title}
              </span>
            )}
            {totalPending > 0 && (
              <span className="vc-wf-pending-pill">{totalPending} việc đang chờ</span>
            )}
          </div>
          {mode === 'expanded' && <h2 className="vc-wf-title">{title}</h2>}
          {mode === 'expanded' && subtitle && <p className="vc-wf-subtitle">{subtitle}</p>}
        </div>

        <div className="vc-wf-header-actions">
          {mode !== 'expanded' && (
            <button
              type="button"
              className="vc-wf-toggle-btn"
              onClick={() => changeMode('expanded')}
            >
              Xem chi tiết {steps.length} bước
            </button>
          )}
          {mode === 'collapsed' ? (
            <button
              type="button"
              className="vc-wf-next-btn"
              onClick={() => changeMode('linear')}
            >
              Mở luồng nghiệp vụ ▾
            </button>
          ) : (
            <button
              type="button"
              className="vc-wf-toggle-btn"
              onClick={() => changeMode(mode === 'expanded' ? 'linear' : 'collapsed')}
            >
              {mode === 'expanded' ? 'Chế độ gọn' : 'Thu gọn ▴'}
            </button>
          )}
        </div>
      </div>

      {/* Mode 1 (Default): Compact 2-Row Linear Stepper + 3-Column Prev -> Now -> Next */}
      {mode === 'linear' && activeStep && (
        <div className="vc-wf-linear-wrap">
          <div className="vc-wf-pill-rail" role="navigation" aria-label="Các bước quy trình">
            {visibleSteps.map((step, idx) => {
              const isCurrent = idx === activeIndex;
              const isDone = idx < activeIndex;
              const countVal = step.count ?? step.pendingCount;
              const hasCount = countVal !== undefined && countVal !== null && countVal !== '' && Number(countVal) > 0;
              return (
                <React.Fragment key={step.id || step.title || idx}>
                  <button
                    type="button"
                    className={`vc-wf-pill-step ${isCurrent ? 'active' : ''} ${isDone ? 'done' : ''}`}
                    onClick={() => onSelectStep?.(step)}
                    title={step.subtitle || step.title}
                  >
                    <span className="vc-wf-pill-no">B{step.stepNo || idx + 1}</span>
                    <span className="vc-wf-pill-label">{step.title}</span>
                    {hasCount && <span className="vc-wf-pill-badge">{countVal}</span>}
                  </button>
                  {idx < visibleSteps.length - 1 && (
                    <span className="vc-wf-pill-sep" aria-hidden="true">→</span>
                  )}
                </React.Fragment>
              );
            })}
          </div>

          <div className="vc-wf-trio">
            <div
              className={`vc-wf-trio-box vc-wf-trio-prev ${prevStep && onSelectStep ? 'clickable' : ''}`}
              onClick={() => prevStep && onSelectStep?.(prevStep)}
              role={prevStep && onSelectStep ? 'button' : undefined}
              tabIndex={prevStep && onSelectStep ? 0 : undefined}
            >
              <div className="vc-wf-trio-kicker">← BƯỚC TRƯỚC ĐÓ</div>
              <div className="vc-wf-trio-title">
                {prevStep ? `B${prevStep.stepNo || activeIndex}: ${prevStep.title}` : 'Điểm khởi đầu quy trình'}
              </div>
              <div className="vc-wf-trio-desc">
                {prevStep ? (prevStep.subtitle || 'Bấm để quay lại kiểm tra dữ liệu đầu vào.') : 'Đây là bước đầu tiên để tiếp nhận và khởi tạo dữ liệu.'}
              </div>
            </div>

            <div className="vc-wf-trio-box vc-wf-trio-now">
              <div className="vc-wf-trio-kicker">★ ĐANG THAO TÁC · BƯỚC {activeStep.stepNo || activeIndex + 1}/{visibleSteps.length}</div>
              <div className="vc-wf-trio-title">{activeStep.title}</div>
              <div className="vc-wf-trio-desc">
                {activeStep.subtitle || 'Thực hiện kiểm tra, cập nhật và hoàn tất nghiệp vụ tại màn hình bên dưới.'}
                {activeStep.role ? ` · Phụ trách: ${activeStep.role}` : ''}
              </div>
            </div>

            <div
              className={`vc-wf-trio-box vc-wf-trio-next ${nextStep && onSelectStep ? 'clickable' : ''}`}
              onClick={() => nextStep && onSelectStep?.(nextStep)}
              role={nextStep && onSelectStep ? 'button' : undefined}
              tabIndex={nextStep && onSelectStep ? 0 : undefined}
            >
              <div className="vc-wf-trio-kicker">BƯỚC TIẾP THEO LÀM GÌ →</div>
              <div className="vc-wf-trio-title">
                {nextStep ? `B${nextStep.stepNo || activeIndex + 2}: ${nextStep.title}` : 'Hoàn tất & Báo cáo tổng hợp'}
              </div>
              <div className="vc-wf-trio-desc">
                {nextStep ? (nextStep.subtitle || 'Bấm để chuyển thẳng sang màn hình xử lý tiếp theo.') : 'Quy trình đã đến chặng cuối — xuất báo cáo hoặc đối soát kết quả.'}
              </div>
            </div>
          </div>
        </div>
      )}

      {/* Mode 2: Full Expanded Cards with Role Filter + Prev/Next links */}
      {mode === 'expanded' && (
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
              const isActive = idx === activeIndex;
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
