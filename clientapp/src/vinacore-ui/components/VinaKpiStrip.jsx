import React, { useEffect, useRef, useState } from 'react';
import { VinaCountUp } from '../effects/VinaEffects.jsx';

/**
 * VinaKpiStrip — Dải thẻ KPI điều hành hợp nhất chuẩn Tremor + shadcn-admin.
 * Hỗ trợ tabular-nums, trend badge tăng/giảm, click-to-filter, tự co giãn 1-4 cột không tràn ngang.
 */
export function VinaKpiStrip({
  items = [],
  activeKey = null,
  onSelect = null,
  loading = false,
  className = '',
}) {
  if (loading) {
    const placeholders = Math.max(3, Math.min(6, items.length || 4));
    return (
      <div className={`vc-kpi-strip ${className}`.trim()} aria-busy="true" aria-label="Đang tải chỉ số KPI">
        {Array.from({ length: placeholders }).map((_, idx) => (
          <div key={idx} className="vc-kpi-card is-skeleton">
            <div className="vc-skel-line" style={{ width: '55%', height: 12 }} />
            <div className="vc-skel-line" style={{ width: '70%', height: 26, marginTop: 10 }} />
            <div className="vc-skel-line" style={{ width: '42%', height: 11, marginTop: 10 }} />
          </div>
        ))}
      </div>
    );
  }

  return (
    <div className={`vc-kpi-strip ${className}`.trim()} role="region" aria-label="Chỉ số tổng quan">
      {items.map((item, idx) => {
        const key = item.key ?? item.label ?? idx;
        const isActive = Boolean(item.active) || (activeKey !== null && activeKey === key);
        const clickable = typeof item.onClick === 'function' || typeof onSelect === 'function';
        const tone = item.tone || 'brand';
        const deltaType = item.deltaType || (typeof item.delta === 'string' && item.delta.trim().startsWith('-') ? 'down' : 'up');

        const handleClick = () => {
          if (typeof item.onClick === 'function') item.onClick(item);
          else if (typeof onSelect === 'function') onSelect(key, item);
        };

        const Tag = clickable ? 'button' : 'div';
        return (
          <Tag
            key={key}
            type={clickable ? 'button' : undefined}
            className={`vc-kpi-card is-tone-${tone} ${clickable ? 'is-clickable' : ''} ${isActive ? 'is-active' : ''}`}
            onClick={clickable ? handleClick : undefined}
            aria-pressed={clickable ? isActive : undefined}
          >
            <div className="vc-kpi-top">
              <span className="vc-kpi-label">{item.label}</span>
              {item.icon ? <span className="vc-kpi-icon" aria-hidden="true">{item.icon}</span> : null}
            </div>
            <div className="vc-kpi-val tabular-nums">
              <VinaCountUp value={item.value} />
            </div>
            {(item.delta || item.subtext) && (
              <div className="vc-kpi-foot">
                {item.delta ? (
                  <span className={`vc-kpi-delta is-${deltaType} tabular-nums`}>
                    {deltaType === 'up' ? '▲ ' : deltaType === 'down' ? '▼ ' : ''}
                    {item.delta}
                  </span>
                ) : null}
                {item.subtext ? <span className="vc-kpi-sub">{item.subtext}</span> : null}
              </div>
            )}
          </Tag>
        );
      })}
    </div>
  );
}

/**
 * VinaListToolbar — Thanh công cụ tiêu chuẩn mọi màn hình danh sách / Kanban / Lịch.
 * Gồm ô tìm kiếm debounce mượt, filter pills, chuyển chế độ xem (Danh sách / Kanban / Lịch), slot mở rộng và nút CTA chính.
 */
export function VinaListToolbar({
  searchValue = '',
  onSearchChange = null,
  searchPlaceholder = 'Tìm kiếm theo mã, tên, số điện thoại...',
  debounceMs = 180,
  filters = [],
  viewMode = null,
  viewModes = null,
  onViewModeChange = null,
  primaryAction = null,
  extra = null,
  className = '',
}) {
  const [localSearch, setLocalSearch] = useState(searchValue);
  const timerRef = useRef(null);

  useEffect(() => {
    setLocalSearch(searchValue);
  }, [searchValue]);

  useEffect(() => () => {
    if (timerRef.current) clearTimeout(timerRef.current);
  }, []);

  const handleInput = (nextVal) => {
    setLocalSearch(nextVal);
    if (typeof onSearchChange !== 'function') return;
    if (timerRef.current) clearTimeout(timerRef.current);
    if (debounceMs <= 0 || nextVal === '') {
      onSearchChange(nextVal);
      return;
    }
    timerRef.current = setTimeout(() => {
      onSearchChange(nextVal);
    }, debounceMs);
  };

  const resolvedViewModes = viewModes || [
    { key: 'list', label: 'Danh sách' },
    { key: 'kanban', label: 'Kanban' },
  ];

  return (
    <div className={`vc-ltoolbar ${className}`.trim()} role="search">
      <div className="vc-ltoolbar-left">
        {typeof onSearchChange === 'function' && (
          <div className="vc-ltoolbar-search">
            <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.2" aria-hidden="true">
              <circle cx="11" cy="11" r="8" />
              <path d="m21 21-4.3-4.3" />
            </svg>
            <input
              type="search"
              value={localSearch}
              onChange={(e) => handleInput(e.target.value)}
              placeholder={searchPlaceholder}
              aria-label={searchPlaceholder}
            />
            {localSearch && (
              <button
                type="button"
                className="vc-ltoolbar-clear"
                onClick={() => handleInput('')}
                aria-label="Xóa từ khóa tìm kiếm"
              >
                ×
              </button>
            )}
          </div>
        )}

        {Array.isArray(filters) && filters.length > 0 && (
          <div className="vc-ltoolbar-pills" role="group" aria-label="Bộ lọc nhanh">
            {filters.map((f, idx) => (
              <button
                key={f.key ?? f.label ?? idx}
                type="button"
                className={`vc-ltoolbar-pill ${f.active ? 'is-active' : ''}`}
                onClick={() => f.onClick && f.onClick(f)}
              >
                <span>{f.label}</span>
                {typeof f.count === 'number' && (
                  <span className="vc-ltoolbar-pill-cnt tabular-nums">{f.count}</span>
                )}
              </button>
            ))}
          </div>
        )}
      </div>

      <div className="vc-ltoolbar-right">
        {viewMode && typeof onViewModeChange === 'function' && (
          <div className="vc-ltoolbar-seg" role="group" aria-label="Chế độ hiển thị">
            {resolvedViewModes.map((m) => (
              <button
                key={m.key}
                type="button"
                className={`vc-ltoolbar-seg-btn ${viewMode === m.key ? 'is-active' : ''}`}
                onClick={() => onViewModeChange(m.key)}
              >
                {m.label}
              </button>
            ))}
          </div>
        )}

        {extra}

        {primaryAction && (
          <button
            type="button"
            className="vc-ltoolbar-cta"
            disabled={Boolean(primaryAction.disabled)}
            onClick={() => primaryAction.onClick && primaryAction.onClick()}
          >
            {primaryAction.icon ? <span aria-hidden="true">{primaryAction.icon}</span> : <span>+</span>}
            <span>{primaryAction.label || 'Thêm mới'}</span>
          </button>
        )}
      </div>
    </div>
  );
}

/**
 * VinaEmptyState — Trạng thái trống rõ ràng, thân thiện bằng tiếng Việt kèm nút thao tác chính/phụ.
 */
export function VinaEmptyState({
  title = 'Chưa có dữ liệu phù hợp',
  description = 'Thử thay đổi từ khóa tìm kiếm, đặt lại bộ lọc hoặc tạo mới bản ghi đầu tiên.',
  icon = null,
  action = null,
  secondaryAction = null,
  compact = false,
  className = '',
}) {
  return (
    <div className={`vc-empty ${compact ? 'is-compact' : ''} ${className}`.trim()} role="status">
      <div className="vc-empty-icon" aria-hidden="true">
        {icon || (
          <svg width="28" height="28" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8">
            <rect x="3" y="4" width="18" height="16" rx="3" />
            <path d="M3 10h18M9 15h6" />
          </svg>
        )}
      </div>
      <div className="vc-empty-title">{title}</div>
      {description ? <p className="vc-empty-desc">{description}</p> : null}
      {(action || secondaryAction) && (
        <div className="vc-empty-actions">
          {action && (
            <button
              type="button"
              className="vc-ltoolbar-cta"
              onClick={() => action.onClick && action.onClick()}
            >
              {action.label}
            </button>
          )}
          {secondaryAction && (
            <button
              type="button"
              className="vc-empty-sec-btn"
              onClick={() => secondaryAction.onClick && secondaryAction.onClick()}
            >
              {secondaryAction.label}
            </button>
          )}
        </div>
      )}
    </div>
  );
}

/**
 * VinaSkeletonTable — Khung xương bảng dữ liệu GPU shimmer chống giật bố cục (0 CLS).
 */
export function VinaSkeletonTable({
  rows = 6,
  columns = 5,
  showHeader = true,
  className = '',
}) {
  const safeRows = Math.max(1, Math.min(20, rows));
  const safeCols = Math.max(2, Math.min(10, columns));
  const widths = ['68%', '82%', '54%', '74%', '46%', '62%', '78%', '50%', '64%', '40%'];

  return (
    <div className={`vc-skel-table ${className}`.trim()} aria-busy="true" aria-label="Đang tải dữ liệu bảng">
      {showHeader && (
        <div
          className="vc-skel-row is-head"
          style={{ gridTemplateColumns: `repeat(${safeCols}, minmax(0, 1fr))` }}
        >
          {Array.from({ length: safeCols }).map((_, cIdx) => (
            <div key={cIdx} className="vc-skel-line" style={{ width: '58%', height: 11 }} />
          ))}
        </div>
      )}
      {Array.from({ length: safeRows }).map((_, rIdx) => (
        <div
          key={rIdx}
          className="vc-skel-row"
          style={{ gridTemplateColumns: `repeat(${safeCols}, minmax(0, 1fr))` }}
        >
          {Array.from({ length: safeCols }).map((__, cIdx) => (
            <div
              key={cIdx}
              className="vc-skel-line"
              style={{ width: widths[(rIdx + cIdx) % widths.length], height: 13 }}
            />
          ))}
        </div>
      ))}
    </div>
  );
}
