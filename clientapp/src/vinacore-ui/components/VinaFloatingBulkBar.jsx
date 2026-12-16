import React, { useEffect } from 'react';

/**
 * VinaFloatingBulkBar — Thanh hành động hàng loạt nổi cuối màn hình (Twenty + Plane).
 * Hiệu ứng spring 60fps, tự đóng khi nhấn phím Esc, hiển thị số dòng đã chọn & các nút thao tác động.
 */
export function VinaFloatingBulkBar({
  selectedCount = 0,
  totalCount = null,
  unitLabel = 'dòng',
  actions = [],
  onClearSelection,
  onSelectAll = null,
  dismissOnEscape = true,
  className = '',
}) {
  const visible = selectedCount > 0;

  useEffect(() => {
    if (!visible || !dismissOnEscape || typeof onClearSelection !== 'function') return undefined;
    const onKeyDown = (e) => {
      if (e.key === 'Escape') {
        onClearSelection();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [visible, dismissOnEscape, onClearSelection]);

  if (!visible) return null;

  return (
    <div
      className={`vc-bulk-host ${className}`.trim()}
      role="region"
      aria-live="polite"
      aria-label={`Đã chọn ${selectedCount} ${unitLabel}`}
    >
      <div className="vc-bulk-bar">
        <div className="vc-bulk-summary">
          <span className="vc-bulk-badge tabular-nums">{selectedCount}</span>
          <span className="vc-bulk-text">
            Đã chọn <strong className="tabular-nums">{selectedCount}</strong> {unitLabel}
            {typeof totalCount === 'number' && totalCount > 0 ? (
              <span className="vc-bulk-total tabular-nums"> / {totalCount}</span>
            ) : null}
          </span>
          {typeof onSelectAll === 'function' && typeof totalCount === 'number' && selectedCount < totalCount && (
            <button type="button" className="vc-bulk-link" onClick={onSelectAll}>
              Chọn tất cả
            </button>
          )}
        </div>

        <div className="vc-bulk-divider" aria-hidden="true" />

        <div className="vc-bulk-actions">
          {actions.map((act, idx) => {
            const variant = act.variant || 'default';
            const cls =
              variant === 'primary'
                ? 'vc-bulk-btn is-primary'
                : variant === 'danger'
                  ? 'vc-bulk-btn is-danger'
                  : 'vc-bulk-btn';
            return (
              <button
                key={act.key || act.label || idx}
                type="button"
                className={cls}
                disabled={Boolean(act.disabled || act.loading)}
                onClick={() => act.onClick && act.onClick()}
                title={act.title || act.label}
              >
                {act.icon ? <span className="vc-bulk-btn-ico" aria-hidden="true">{act.icon}</span> : null}
                <span>{act.loading ? (act.loadingLabel || 'Đang xử lý...') : act.label}</span>
              </button>
            );
          })}
        </div>

        {typeof onClearSelection === 'function' && (
          <button
            type="button"
            className="vc-bulk-clear"
            onClick={onClearSelection}
            title="Bỏ chọn tất cả (Esc)"
            aria-label="Bỏ chọn tất cả"
          >
            <span>Bỏ chọn</span>
            <kbd className="vc-bulk-kbd">Esc</kbd>
          </button>
        )}
      </div>
    </div>
  );
}
