import React, { useEffect, useMemo, useState } from 'react';

function isPlainObject(v) {
  return v !== null && typeof v === 'object' && !Array.isArray(v);
}

function formatDiffValue(val) {
  if (val === null || val === undefined || val === '') return '—';
  if (typeof val === 'boolean') return val ? 'Có (true)' : 'Không (false)';
  if (typeof val === 'number') return val.toLocaleString('vi-VN');
  if (typeof val === 'string') return val;
  try {
    return JSON.stringify(val);
  } catch {
    return String(val);
  }
}

function formatTimestampVi(ts) {
  if (!ts) return '—';
  try {
    const d = new Date(ts);
    if (Number.isNaN(d.getTime())) return String(ts);
    return d.toLocaleString('vi-VN', {
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
      hour: '2-digit',
      minute: '2-digit',
      second: '2-digit',
    });
  } catch {
    return String(ts);
  }
}

/**
 * Tính danh sách chênh lệch cấp trường (Before / After) giữa hai snapshot dữ liệu.
 */
export function computeVinaFieldDiffs(beforeObj, afterObj, fieldLabels = {}) {
  const b = isPlainObject(beforeObj) ? beforeObj : {};
  const a = isPlainObject(afterObj) ? afterObj : {};
  const keys = Array.from(new Set([...Object.keys(b), ...Object.keys(a)]));

  return keys.map((key) => {
    const beforeVal = b[key];
    const afterVal = a[key];
    const beforeStr = formatDiffValue(beforeVal);
    const afterStr = formatDiffValue(afterVal);
    const beforeRaw = JSON.stringify(beforeVal ?? null);
    const afterRaw = JSON.stringify(afterVal ?? null);

    let status = 'unchanged';
    if (beforeRaw !== afterRaw) {
      if ((beforeVal === undefined || beforeVal === null || beforeVal === '') && afterVal !== undefined && afterVal !== null && afterVal !== '') {
        status = 'added';
      } else if ((afterVal === undefined || afterVal === null || afterVal === '') && beforeVal !== undefined && beforeVal !== null && beforeVal !== '') {
        status = 'removed';
      } else {
        status = 'changed';
      }
    }

    return {
      key,
      label: fieldLabels[key] || key,
      beforeRaw: beforeVal,
      afterRaw: afterVal,
      beforeText: beforeStr,
      afterText: afterStr,
      status,
    };
  });
}

const STATUS_LABELS = {
  changed: 'Đã sửa',
  added: 'Thêm mới',
  removed: 'Đã xóa',
  unchanged: 'Giữ nguyên',
};

/**
 * VinaAuditDiffDrawer — Ngăn kéo trượt ngang xem nhật ký thay đổi chi tiết cấp trường (ERPNext/Odoo/Twenty).
 * Hỗ trợ xem trực tiếp 1 bản ghi (before/after) hoặc danh sách nhiều mốc lịch sử (entries[]),
 * làm nổi bật đỏ/xanh từng trường thay đổi, hiện người thao tác, thời gian và có JSON dự phòng.
 */
export function VinaAuditDiffDrawer({
  open = false,
  onClose,
  title = 'Lịch sử thay đổi dữ liệu',
  subtitle = '',
  actor = '',
  actorRole = '',
  timestamp = '',
  actionLabel = 'Cập nhật',
  before = null,
  after = null,
  entries = null,
  fieldLabels = {},
  initialChangedOnly = true,
  className = '',
}) {
  const [selectedIdx, setSelectedIdx] = useState(0);
  const [changedOnly, setChangedOnly] = useState(initialChangedOnly);
  const [showRawJson, setShowRawJson] = useState(false);

  const normalizedEntries = useMemo(() => {
    if (Array.isArray(entries) && entries.length > 0) {
      return entries.map((e, idx) => ({
        id: e.id || `entry_${idx}`,
        actionLabel: e.actionLabel || e.action || 'Cập nhật',
        actor: e.actor || e.actorName || e.actorEmail || 'Hệ thống',
        actorRole: e.actorRole || e.role || '',
        timestamp: e.timestamp || e.createdAtUtc || e.at || '',
        note: e.note || e.reason || '',
        before: e.before ?? e.oldValues ?? null,
        after: e.after ?? e.newValues ?? null,
      }));
    }
    return [
      {
        id: 'single',
        actionLabel,
        actor: actor || 'Hệ thống',
        actorRole,
        timestamp,
        note: '',
        before,
        after,
      },
    ];
  }, [entries, actionLabel, actor, actorRole, timestamp, before, after]);

  useEffect(() => {
    setSelectedIdx(0);
  }, [open, entries]);

  useEffect(() => {
    if (!open || typeof onClose !== 'function') return undefined;
    const onKeyDown = (e) => {
      if (e.key === 'Escape') onClose();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open, onClose]);

  const activeEntry = normalizedEntries[Math.min(selectedIdx, normalizedEntries.length - 1)] || normalizedEntries[0];

  const allDiffs = useMemo(
    () => computeVinaFieldDiffs(activeEntry?.before, activeEntry?.after, fieldLabels),
    [activeEntry, fieldLabels]
  );

  const changedCount = useMemo(
    () => allDiffs.filter((d) => d.status !== 'unchanged').length,
    [allDiffs]
  );

  const visibleDiffs = useMemo(
    () => (changedOnly ? allDiffs.filter((d) => d.status !== 'unchanged') : allDiffs),
    [allDiffs, changedOnly]
  );

  if (!open) return null;

  return (
    <div
      className={`vc-diff-backdrop ${className}`.trim()}
      role="dialog"
      aria-modal="true"
      aria-label={title}
      onClick={() => onClose && onClose()}
    >
      <aside className="vc-diff-drawer" onClick={(e) => e.stopPropagation()}>
        <header className="vc-diff-head">
          <div className="vc-diff-head-meta">
            <span className="vc-diff-eyebrow">Nhật ký kiểm toán (Audit Trail)</span>
            <h2 className="vc-diff-title">{title}</h2>
            {subtitle ? <div className="vc-diff-sub">{subtitle}</div> : null}
          </div>
          <button
            type="button"
            className="vc-diff-close"
            onClick={() => onClose && onClose()}
            aria-label="Đóng ngăn kéo lịch sử"
          >
            ✕
          </button>
        </header>

        {normalizedEntries.length > 1 && (
          <div className="vc-diff-timeline" role="tablist" aria-label="Các phiên bản thay đổi">
            {normalizedEntries.map((item, idx) => (
              <button
                key={item.id}
                type="button"
                role="tab"
                aria-selected={idx === selectedIdx}
                className={`vc-diff-ver-btn ${idx === selectedIdx ? 'is-active' : ''}`}
                onClick={() => setSelectedIdx(idx)}
              >
                <span className="vc-diff-ver-act">{item.actionLabel}</span>
                <span className="vc-diff-ver-meta">
                  {item.actor} · {formatTimestampVi(item.timestamp)}
                </span>
              </button>
            ))}
          </div>
        )}

        <div className="vc-diff-actor-card">
          <div className="vc-diff-actor-row">
            <span className="vc-diff-action-pill">{activeEntry.actionLabel}</span>
            <span className="vc-diff-actor-name">{activeEntry.actor}</span>
            {activeEntry.actorRole ? <span className="vc-diff-role-pill">{activeEntry.actorRole}</span> : null}
          </div>
          <div className="vc-diff-actor-time tabular-nums">
            Thời điểm: <strong>{formatTimestampVi(activeEntry.timestamp)}</strong>
            {' · '}
            <strong className="tabular-nums">{changedCount}</strong> / {allDiffs.length} trường thay đổi
          </div>
          {activeEntry.note ? <div className="vc-diff-note">Ghi chú: {activeEntry.note}</div> : null}
        </div>

        <div className="vc-diff-controls">
          <label className="vc-diff-toggle">
            <input
              type="checkbox"
              checked={changedOnly}
              onChange={(e) => setChangedOnly(e.target.checked)}
            />
            <span>Chỉ hiện trường thay đổi ({changedCount})</span>
          </label>
          <button
            type="button"
            className={`vc-diff-json-btn ${showRawJson ? 'is-active' : ''}`}
            onClick={() => setShowRawJson((v) => !v)}
          >
            {showRawJson ? 'Xem dạng bảng Diff' : 'Xem JSON gốc'}
          </button>
        </div>

        <div className="vc-diff-body">
          {showRawJson ? (
            <div className="vc-diff-json-grid">
              <div className="vc-diff-json-pane is-before">
                <div className="vc-diff-json-lbl">Trước thay đổi (Before)</div>
                <pre>{JSON.stringify(activeEntry.before ?? {}, null, 2)}</pre>
              </div>
              <div className="vc-diff-json-pane is-after">
                <div className="vc-diff-json-lbl">Sau thay đổi (After)</div>
                <pre>{JSON.stringify(activeEntry.after ?? {}, null, 2)}</pre>
              </div>
            </div>
          ) : visibleDiffs.length === 0 ? (
            <div className="vc-diff-empty">
              Không có trường nào thay đổi giữa phiên bản trước và sau.
            </div>
          ) : (
            <div className="vc-diff-list">
              {visibleDiffs.map((row) => (
                <div key={row.key} className={`vc-diff-row is-${row.status}`}>
                  <div className="vc-diff-row-top">
                    <span className="vc-diff-field-label">{row.label}</span>
                    <span className={`vc-diff-status-badge is-${row.status}`}>
                      {STATUS_LABELS[row.status]}
                    </span>
                  </div>
                  <div className="vc-diff-values">
                    <div className="vc-diff-val is-old">
                      <span className="vc-diff-val-tag">Trước</span>
                      <span className="vc-diff-val-txt">{row.beforeText}</span>
                    </div>
                    <div className="vc-diff-arrow" aria-hidden="true">→</div>
                    <div className="vc-diff-val is-new">
                      <span className="vc-diff-val-tag">Sau</span>
                      <span className="vc-diff-val-txt">{row.afterText}</span>
                    </div>
                  </div>
                </div>
              ))}
            </div>
          )}
        </div>

        <footer className="vc-diff-foot">
          <span className="vc-diff-foot-hint">Nhấn Esc để đóng · Bản ghi kiểm toán bất biến</span>
          <button type="button" className="vc-diff-foot-btn" onClick={() => onClose && onClose()}>
            Đóng
          </button>
        </footer>
      </aside>
    </div>
  );
}
