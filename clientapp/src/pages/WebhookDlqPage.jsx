import React, { useCallback, useEffect, useMemo, useState } from 'react'
import { api } from '../api'
import {
  VinaKpiStrip,
  VinaListToolbar,
  VinaSavedViewsBar,
  VinaFloatingBulkBar,
  VinaAuditDiffDrawer,
  VinaEmptyState,
  VinaSkeletonTable,
  useVinaPageExport,
} from '../vinacore-ui'

const APP_CODE = 'MiniSign'
const PAGE_SUBTITLE = 'Giám sát sổ giao nhận webhook trình ký số, TSA & chứng thư số, xác thực chữ ký HMAC-SHA256 (X-VinaCore-Signature), kiểm tra kết nối endpoint và phát lại hàng đợi lỗi DLQ.'

const STATE_FILTER_CHIPS = [
  { key: 'all', label: 'Tất cả' },
  { key: 'delivered', label: 'Thành công (Delivered)' },
  { key: 'pending', label: 'Đang thử lại (Retrying)' },
  { key: 'dlq', label: 'Hàng đợi DLQ' },
]

const STATUS_META = {
  Delivered: { label: 'Thành công', bg: '#dcfce7', color: '#166534', border: '#86efac' },
  Retrying: { label: 'Đang thử lại', bg: '#fef3c7', color: '#92400e', border: '#fcd34d' },
  DLQ_Failed: { label: 'Hàng đợi DLQ', bg: '#fee2e2', color: '#991b1b', border: '#fca5a5' },
}

const EVENT_LABELS = {
  'envelope.signed': 'Người ký hoàn tất ký số hồ sơ',
  'envelope.completed': 'Hoàn tất toàn bộ luồng trình ký',
  'signer.otp.verified': 'Xác thực OTP người ký thành công',
  'cert.expiring_30d': 'Cảnh báo chứng thư số sắp hết hạn 30 ngày',
  'timestamp.tsa.anchored': 'Đóng dấu thời gian TSA RFC-3161',
}

const DIFF_FIELD_LABELS = {
  status: 'Trạng thái giao nhận',
  httpStatusCode: 'Mã phản hồi HTTP',
  retryCount: 'Số lần thử lại',
  latencyMs: 'Độ trễ phản hồi (ms)',
  signatureHeader: 'Chữ ký X-VinaCore-Signature',
  lastError: 'Chi tiết lỗi gần nhất',
  lastAttemptAtUtc: 'Thời điểm thực thi (UTC)',
  responsePayloadJson: 'Nội dung JSON phản hồi',
}

function fmtDateVi(iso) {
  if (!iso) return '—'
  try {
    return new Date(iso).toLocaleString('vi-VN', {
      day: '2-digit', month: '2-digit', year: 'numeric',
      hour: '2-digit', minute: '2-digit', second: '2-digit',
    })
  } catch {
    return iso
  }
}

function parseAttempts(jsonStr) {
  try {
    const arr = JSON.parse(jsonStr || '[]')
    return Array.isArray(arr) ? arr : []
  } catch {
    return []
  }
}

function prettyJson(raw) {
  if (!raw) return ''
  try {
    return JSON.stringify(JSON.parse(raw), null, 2)
  } catch {
    return String(raw)
  }
}

function getLatencyTone(ms) {
  const n = Number(ms || 0)
  if (n < 500) return { bg: '#ecfdf5', color: '#047857', border: '#a7f3d0', label: 'Nhanh' }
  if (n < 3000) return { bg: '#fffbeb', color: '#b45309', border: '#fde68a', label: 'Chậm' }
  return { bg: '#fef2f2', color: '#b91c1c', border: '#fecaca', label: 'Quá ngưỡng' }
}

function mapStateKeyToStatus(stateKey) {
  if (stateKey === 'delivered') return 'Delivered'
  if (stateKey === 'pending') return 'Retrying'
  if (stateKey === 'dlq') return 'DLQ_Failed'
  return 'all'
}

function mapStatusToStateKey(status) {
  if (status === 'Delivered') return 'delivered'
  if (status === 'Retrying') return 'pending'
  if (status === 'DLQ_Failed') return 'dlq'
  return 'all'
}

function buildAuditEntries(row) {
  if (!row) return []
  const attempts = parseAttempts(row.attemptHistoryJson)
  if (attempts.length >= 2) {
    const entries = []
    for (let i = attempts.length - 1; i >= 1; i -= 1) {
      const prev = attempts[i - 1]
      const curr = attempts[i]
      entries.push({
        id: `${row.id}-att-${curr.attemptNo}`,
        actionLabel: `Phát lại lần #${curr.attemptNo} (${prev.status} → ${curr.status})`,
        actor: curr.actor || 'Quản trị PKI MiniSign',
        actorRole: 'DLQ Replay',
        timestamp: curr.timestampUtc,
        note: curr.note || '',
        before: {
          status: prev.status,
          httpStatusCode: prev.httpStatusCode,
          retryCount: prev.attemptNo,
          latencyMs: prev.latencyMs,
          signatureHeader: prev.signatureHeader,
          lastError: prev.error || 'Không có lỗi',
          lastAttemptAtUtc: prev.timestampUtc,
          responsePayloadJson: prev.responseBody,
        },
        after: {
          status: curr.status,
          httpStatusCode: curr.httpStatusCode,
          retryCount: curr.attemptNo,
          latencyMs: curr.latencyMs,
          signatureHeader: curr.signatureHeader,
          lastError: curr.error || 'Không có lỗi',
          lastAttemptAtUtc: curr.timestampUtc,
          responsePayloadJson: curr.responseBody,
        },
      })
    }
    return entries
  }
  const first = attempts[0]
  return [
    {
      id: `${row.id}-initial`,
      actionLabel: `Lần gửi #${row.retryCount} (${row.status})`,
      actor: first?.actor || 'Sign-WebhookDispatcher',
      actorRole: 'Webhook Worker',
      timestamp: row.lastAttemptAtUtc,
      note: row.lastError || first?.note || 'Bản ghi gửi webhook gốc chưa qua phát lại',
      before: {
        status: 'Queued',
        httpStatusCode: 0,
        retryCount: Math.max(0, row.retryCount - 1),
        latencyMs: 0,
        signatureHeader: 'Chưa ký phát lại',
        lastError: '—',
        lastAttemptAtUtc: row.createdAtUtc,
        responsePayloadJson: row.requestPayloadJson,
      },
      after: {
        status: row.status,
        httpStatusCode: row.httpStatusCode,
        retryCount: row.retryCount,
        latencyMs: row.latencyMs,
        signatureHeader: row.signatureHeader,
        lastError: row.lastError || 'Không có lỗi',
        lastAttemptAtUtc: row.lastAttemptAtUtc,
        responsePayloadJson: row.responsePayloadJson,
      },
    },
  ]
}

async function reqJson(url, opts = {}) {
  const res = await fetch(url, {
    credentials: 'same-origin',
    ...opts,
    headers: {
      'Content-Type': 'application/json',
      ...(opts.headers || {}),
    },
    body: opts.body !== undefined ? JSON.stringify(opts.body) : undefined,
  })
  const text = await res.text()
  let data = null
  try {
    data = text ? JSON.parse(text) : null
  } catch {
    data = { error: text }
  }
  if (!res.ok) throw new Error(data?.error || data?.message || `Lỗi HTTP ${res.status}`)
  return data
}

export function LatencyBadge({ latencyMs }) {
  const ms = Number(latencyMs ?? 0)
  const tone = getLatencyTone(ms)
  return (
    <span
      title={`Độ trễ phản hồi: ${ms} ms (${tone.label})`}
      style={{
        display: 'inline-flex',
        alignItems: 'center',
        gap: 4,
        padding: '2px 7px',
        borderRadius: 999,
        fontSize: 11,
        fontWeight: 700,
        fontVariantNumeric: 'tabular-nums',
        background: tone.bg,
        color: tone.color,
        border: `1px solid ${tone.border}`,
        whiteSpace: 'nowrap',
      }}
    >
      <span>{ms.toLocaleString('vi-VN')} ms</span>
    </span>
  )
}

export function PayloadJsonViewer({
  title = 'JSON Payload',
  json = '',
  defaultCollapsed = false,
  maxHeight = 240,
}) {
  const [collapsed, setCollapsed] = useState(defaultCollapsed)
  const [copied, setCopied] = useState(false)

  const formatted = useMemo(() => prettyJson(json), [json])
  const byteSize = useMemo(() => {
    try {
      return new Blob([json || '']).size
    } catch {
      return (json || '').length
    }
  }, [json])

  const fieldCount = useMemo(() => {
    try {
      const parsed = JSON.parse(json || '{}')
      if (Array.isArray(parsed)) return parsed.length
      if (parsed && typeof parsed === 'object') return Object.keys(parsed).length
      return 0
    } catch {
      return 0
    }
  }, [json])

  const handleCopy = async () => {
    if (!formatted) return
    try {
      await navigator.clipboard.writeText(formatted)
      setCopied(true)
      setTimeout(() => setCopied(false), 1800)
    } catch {
      setCopied(false)
    }
  }

  return (
    <div
      style={{
        border: '1px solid #e2e8f0',
        borderRadius: 10,
        background: '#f8fafc',
        overflow: 'hidden',
        maxWidth: '100%',
      }}
    >
      <div
        style={{
          display: 'flex',
          flexWrap: 'wrap',
          alignItems: 'center',
          justifyContent: 'space-between',
          gap: 8,
          padding: '8px 12px',
          background: '#f1f5f9',
          borderBottom: collapsed ? 'none' : '1px solid #e2e8f0',
        }}
      >
        <div style={{ display: 'flex', alignItems: 'center', gap: 8, minWidth: 0, flexWrap: 'wrap' }}>
          <button
            type="button"
            className="btn ghost xs"
            onClick={() => setCollapsed((c) => !c)}
            aria-expanded={!collapsed}
          >
            {collapsed ? '▸ Mở rộng' : '▾ Thu gọn'}
          </button>
          <span style={{ fontSize: 12, fontWeight: 700, color: '#0f172a' }}>{title}</span>
          <span className="pill" style={{ fontSize: 10.5 }}>
            {fieldCount} trường · {byteSize} B
          </span>
        </div>
        <button
          type="button"
          className="btn ghost xs"
          onClick={handleCopy}
          disabled={!formatted}
        >
          {copied ? '✓ Đã sao chép' : 'Sao chép JSON'}
        </button>
      </div>

      {!collapsed && (
        <pre
          style={{
            margin: 0,
            padding: '10px 12px',
            maxHeight,
            overflowY: 'auto',
            overflowX: 'auto',
            background: '#0f172a',
            color: '#e2e8f0',
            fontFamily: "'JetBrains Mono', ui-monospace, Consolas, monospace",
            fontSize: 12,
            lineHeight: 1.5,
            whiteSpace: 'pre-wrap',
            wordBreak: 'break-word',
          }}
        >
          {formatted || '— Không có dữ liệu JSON —'}
        </pre>
      )}
    </div>
  )
}

export function WebhookReplayButton({
  loading = false,
  disabled = false,
  onClick,
  label = 'Phát lại',
  loadingLabel = 'Đang phát lại...',
  size = 'sm',
}) {
  return (
    <button
      type="button"
      className={`btn ${size}`.trim()}
      disabled={disabled || loading}
      onClick={onClick}
    >
      {loading ? loadingLabel : label}
    </button>
  )
}

export function BulkReplayBar({
  selectedCount = 0,
  totalCount = 0,
  batchBusy = false,
  onReplayBatch,
  onSelectDlq,
  onSelectAll,
  onClearSelection,
}) {
  return (
    <VinaFloatingBulkBar
      selectedCount={selectedCount}
      totalCount={totalCount}
      unitLabel="webhook"
      onClearSelection={onClearSelection}
      onSelectAll={onSelectAll}
      actions={[
        {
          key: 'batch-replay',
          label: 'Phát lại DLQ hàng loạt',
          loadingLabel: 'Đang phát lại...',
          variant: 'primary',
          loading: batchBusy,
          onClick: onReplayBatch,
        },
        {
          key: 'select-dlq',
          label: 'Chỉ chọn hàng đợi DLQ',
          onClick: onSelectDlq,
        },
      ]}
    />
  )
}

export function WebhookDeliveryDrawer({
  open,
  deliveryId,
  initialRow,
  onClose,
  onReplay,
  onOpenHmac,
  onOpenDiff,
  replayingId,
}) {
  const [detail, setDetail] = useState(initialRow || null)
  const [loading, setLoading] = useState(false)
  const [loadError, setLoadError] = useState('')

  useEffect(() => {
    if (!open || !deliveryId) return undefined
    let active = true
    setDetail(initialRow || null)
    setLoadError('')
    setLoading(true)
    reqJson(`/api/v1/webhooks/deliveries/${encodeURIComponent(deliveryId)}`)
      .then((data) => {
        if (active) setDetail(data)
      })
      .catch((err) => {
        if (active) setLoadError(err?.message || 'Không tải được chi tiết bản ghi webhook.')
      })
      .finally(() => {
        if (active) setLoading(false)
      })
    return () => { active = false }
  }, [open, deliveryId, initialRow])

  useEffect(() => {
    if (!open) return undefined
    const onKey = (e) => {
      if (e.key === 'Escape') onClose?.()
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [open, onClose])

  if (!open) return null

  const row = detail?.item || detail || initialRow
  const st = STATUS_META[row?.status] || { label: row?.status || '—', bg: '#f1f5f9', color: '#334155', border: '#cbd5e1' }
  const attempts = Array.isArray(detail?.attempts) ? detail.attempts : parseAttempts(row?.attemptHistoryJson)

  return (
    <div
      role="dialog"
      aria-modal="true"
      aria-label="Chi tiết bản ghi Webhook & DLQ"
      onClick={onClose}
      style={{
        position: 'fixed',
        inset: 0,
        background: 'rgba(15, 23, 42, 0.5)',
        backdropFilter: 'blur(2px)',
        zIndex: 1200,
        display: 'flex',
        justifyContent: 'flex-end',
      }}
    >
      <aside
        onClick={(e) => e.stopPropagation()}
        style={{
          width: 'min(660px, 100vw)',
          maxWidth: '100vw',
          height: '100%',
          background: '#fff',
          boxShadow: '-12px 0 36px rgba(15, 23, 42, 0.2)',
          display: 'flex',
          flexDirection: 'column',
          overflow: 'hidden',
        }}
      >
        <div style={{ padding: '14px 18px', borderBottom: '1px solid #e2e8f0', display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', gap: 10, background: '#fafbfd' }}>
          <div style={{ minWidth: 0 }}>
            <div style={{ fontSize: 11, fontWeight: 700, textTransform: 'uppercase', color: '#00703c' }}>
              Thanh tra Giao nhận Webhook
            </div>
            <h3 style={{ margin: '2px 0 0', fontSize: 16, fontFamily: 'monospace' }}>
              {row?.deliveryCode || deliveryId}
            </h3>
            <div style={{ fontSize: 12, color: '#64748b', marginTop: 2, wordBreak: 'break-all' }}>
              {row?.eventType} · {row?.targetUrl}
            </div>
          </div>
          <button type="button" className="btn ghost sm" onClick={onClose}>Đóng</button>
        </div>

        <div style={{ padding: 18, overflowY: 'auto', flex: 1, display: 'flex', flexDirection: 'column', gap: 14 }}>
          {loading && !row && (
            <div className="muted">Đang tải chi tiết webhook...</div>
          )}
          {loadError && (
            <div className="flash err" role="alert"><span>{loadError}</span></div>
          )}

          {row && (
            <>
              <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 8 }}>
                <span
                  style={{
                    display: 'inline-flex',
                    alignItems: 'center',
                    padding: '3px 10px',
                    borderRadius: 999,
                    fontSize: 12,
                    fontWeight: 700,
                    background: st.bg,
                    color: st.color,
                    border: `1px solid ${st.border}`,
                  }}
                >
                  {st.label}
                </span>
                <span className={`badge ${row.httpStatusCode === 200 ? 'success' : 'danger'}`}>
                  HTTP {row.httpStatusCode}
                </span>
                <LatencyBadge latencyMs={row.latencyMs} />
                <span className="pill">
                  Thử {row.retryCount}/{row.maxRetries} lượt
                </span>
                {typeof detail?.hmacValid === 'boolean' && (
                  <span className={`badge ${detail.hmacValid ? 'success' : 'danger'}`}>
                    {detail.hmacValid ? '✓ HMAC-SHA256 hợp lệ' : '✕ HMAC không khớp'}
                  </span>
                )}
              </div>

              <div
                style={{
                  border: '1px solid #e2e8f0',
                  borderRadius: 10,
                  padding: 12,
                  background: '#f8fafc',
                  display: 'grid',
                  gap: 8,
                  fontSize: 12.5,
                }}
              >
                <div>
                  <span className="muted">Sự kiện: </span>
                  <strong>{row.eventType}</strong>
                  {EVENT_LABELS[row.eventType] ? ` — ${EVENT_LABELS[row.eventType]}` : ''}
                </div>
                <div style={{ wordBreak: 'break-all' }}>
                  <span className="muted">URL đích: </span>
                  <span className="mono">{row.targetUrl}</span>
                </div>
                <div style={{ wordBreak: 'break-all' }}>
                  <span className="muted">X-VinaCore-Signature: </span>
                  <span className="mono">{row.signatureHeader}</span>
                </div>
                <div>
                  <span className="muted">Cập nhật gần nhất: </span>
                  <span>{fmtDateVi(row.lastAttemptAtUtc)}</span>
                  {row.replayedAtUtc && (
                    <span style={{ marginLeft: 8, color: '#15803d', fontWeight: 600 }}>
                      (Đã phát lại lúc {fmtDateVi(row.replayedAtUtc)})
                    </span>
                  )}
                </div>
                {row.lastError && (
                  <div style={{ color: '#b91c1c', fontWeight: 600 }}>
                    Lỗi gần nhất: {row.lastError}
                  </div>
                )}
              </div>

              <PayloadJsonViewer
                title="Request Payload JSON (Nội dung sự kiện gửi đi)"
                json={row.requestPayloadJson}
                defaultCollapsed={false}
                maxHeight={220}
              />

              <PayloadJsonViewer
                title="Response Payload JSON (Phản hồi từ đối tác)"
                json={row.responsePayloadJson}
                defaultCollapsed={false}
                maxHeight={180}
              />

              <div>
                <div style={{ fontSize: 12.5, fontWeight: 700, marginBottom: 8, color: '#0f172a' }}>
                  Lịch sử các lần gửi ({attempts.length})
                </div>
                <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                  {attempts.slice().reverse().map((att, idx) => (
                    <div
                      key={`${att.attemptNo}-${idx}`}
                      style={{
                        border: '1px solid #e2e8f0',
                        borderRadius: 9,
                        padding: '10px 12px',
                        background: '#fff',
                        fontSize: 12,
                        display: 'grid',
                        gap: 4,
                      }}
                    >
                      <div style={{ display: 'flex', flexWrap: 'wrap', justifyContent: 'space-between', alignItems: 'center', gap: 6 }}>
                        <strong>Lần #{att.attemptNo} · {att.actor || 'WebhookDispatcher'}</strong>
                        <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                          <span className={`badge ${att.httpStatusCode === 200 ? 'success' : 'danger'}`}>
                            HTTP {att.httpStatusCode}
                          </span>
                          <LatencyBadge latencyMs={att.latencyMs} />
                        </div>
                      </div>
                      <div className="muted">{fmtDateVi(att.timestampUtc)}</div>
                      {att.note && <div>{att.note}</div>}
                      {att.error && <div style={{ color: '#b91c1c' }}>{att.error}</div>}
                    </div>
                  ))}
                </div>
              </div>
            </>
          )}
        </div>

        {row && (
          <div style={{ padding: '12px 18px', borderTop: '1px solid #e2e8f0', background: '#fafbfd', display: 'flex', flexWrap: 'wrap', justifyContent: 'space-between', gap: 8 }}>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
              <button type="button" className="btn ghost sm" onClick={() => onOpenHmac?.(row)}>
                Kiểm tra HMAC
              </button>
              <button type="button" className="btn ghost sm" onClick={() => onOpenDiff?.(row)}>
                So sánh Diff
              </button>
            </div>
            <WebhookReplayButton
              loading={replayingId === row.id}
              onClick={() => onReplay?.(row)}
              label="Phát lại ngay"
            />
          </div>
        )}
      </aside>
    </div>
  )
}

export function DlqInspectorPage() {
  const [items, setItems] = useState([])
  const [totalFiltered, setTotalFiltered] = useState(0)
  const [totalPages, setTotalPages] = useState(1)
  const [summary, setSummary] = useState({ total: 0, delivered: 0, pending: 0, retrying: 0, dlq: 0, dlqFailed: 0, avgLatencyMs: 0, successRatePct: 0 })
  const [eventTypes, setEventTypes] = useState([])
  const [defaultSecret, setDefaultSecret] = useState('')
  const [endpoints, setEndpoints] = useState([])
  const [endpointsLoading, setEndpointsLoading] = useState(true)
  const [pingingId, setPingingId] = useState('')
  const [lastPingResult, setLastPingResult] = useState(null)

  const [loading, setLoading] = useState(true)
  const [busyId, setBusyId] = useState('')
  const [batchBusy, setBatchBusy] = useState(false)
  const [flash, setFlash] = useState(null)

  const [q, setQ] = useState('')
  const [stateFilter, setStateFilter] = useState('all')
  const [eventFilter, setEventFilter] = useState('all')
  const [endpointFilter, setEndpointFilter] = useState('all')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [selectedIds, setSelectedIds] = useState([])
  const [expandedPayloadId, setExpandedPayloadId] = useState('')

  const [inspectorRow, setInspectorRow] = useState(null)
  const [diffTarget, setDiffTarget] = useState(null)

  const [hmacOpen, setHmacOpen] = useState(false)
  const [hmacRowCode, setHmacRowCode] = useState('')
  const [hmacPayload, setHmacPayload] = useState('')
  const [hmacSecret, setHmacSecret] = useState('')
  const [hmacSignature, setHmacSignature] = useState('')
  const [hmacResult, setHmacResult] = useState(null)
  const [hmacBusy, setHmacBusy] = useState(false)

  const showNotice = useCallback((ok, text) => {
    setFlash({ ok, text })
  }, [])

  const loadDeliveries = useCallback(async () => {
    setLoading(true)
    try {
      const sp = new URLSearchParams()
      if (q.trim()) sp.set('q', q.trim())
      if (stateFilter && stateFilter !== 'all') sp.set('state', stateFilter)
      if (eventFilter && eventFilter !== 'all') sp.set('eventType', eventFilter)
      if (endpointFilter && endpointFilter !== 'all') sp.set('endpointId', endpointFilter)
      sp.set('page', String(page))
      sp.set('pageSize', String(pageSize))
      const data = await reqJson(`/api/v1/webhooks/deliveries?${sp.toString()}`)
      setItems(Array.isArray(data?.items) ? data.items : [])
      setTotalFiltered(Number(data?.totalCount ?? data?.total ?? 0))
      setTotalPages(Math.max(1, Number(data?.totalPages ?? 1)))
      if (data?.summary) setSummary(data.summary)
      if (Array.isArray(data?.eventTypes)) setEventTypes(data.eventTypes)
      if (data?.defaultSecret) setDefaultSecret(data.defaultSecret)
    } catch (err) {
      showNotice(false, err?.message || 'Không thể tải Sổ Webhook & DLQ.')
    } finally {
      setLoading(false)
    }
  }, [q, stateFilter, eventFilter, endpointFilter, page, pageSize, showNotice])

  const loadEndpoints = useCallback(async () => {
    setEndpointsLoading(true)
    try {
      const data = await reqJson('/api/v1/webhooks/endpoints')
      setEndpoints(Array.isArray(data?.items) ? data.items : [])
    } catch (err) {
      showNotice(false, err?.message || 'Không thể tải danh sách điểm nhận Webhook.')
    } finally {
      setEndpointsLoading(false)
    }
  }, [showNotice])

  const refreshAll = useCallback(async () => {
    await Promise.all([loadDeliveries(), loadEndpoints()])
  }, [loadDeliveries, loadEndpoints])

  useEffect(() => {
    loadDeliveries()
  }, [loadDeliveries])

  useEffect(() => {
    loadEndpoints()
  }, [loadEndpoints])

  useEffect(() => {
    setPage(1)
  }, [q, stateFilter, eventFilter, endpointFilter, pageSize])

  const exportTable = useCallback((type) => {
    const payload = {
      title: 'Sổ Webhook & Hàng đợi DLQ MiniSign',
      fileName: `minisign-webhook-dlq.${type}`,
      headers: ['Mã Webhook', 'Sự kiện', 'Đích nhận', 'Trạng thái', 'HTTP', 'Độ trễ (ms)', 'Số lần thử', 'Cập nhật'],
      rows: items.map((r) => [
        r.deliveryCode,
        r.eventType,
        r.targetUrl,
        STATUS_META[r.status]?.label || r.status,
        `HTTP ${r.httpStatusCode}`,
        r.latencyMs,
        `${r.retryCount}/${r.maxRetries}`,
        fmtDateVi(r.lastAttemptAtUtc),
      ]),
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }, [items])

  useVinaPageExport({
    screenKey: 'webhook-dlq',
    title: 'Sổ Webhook & Hàng đợi DLQ',
    onExportExcel: () => exportTable('xlsx'),
    onExportPdf: () => exportTable('pdf'),
  })

  const openHmacForRow = (row) => {
    setHmacRowCode(row?.deliveryCode || 'Payload tùy chỉnh')
    setHmacPayload(row?.requestPayloadJson || '{"envelopeCode":"ENV-2026-0812","algo":"RSA-SHA256"}')
    setHmacSecret(defaultSecret || 'whsec_minisign_pki_hmac_2026')
    setHmacSignature(row?.signatureHeader || '')
    setHmacResult(null)
    setHmacOpen(true)
  }

  const runVerifyHmac = async (overridePayload, overrideSecret, overrideSig) => {
    setHmacBusy(true)
    try {
      const res = await reqJson('/api/v1/webhooks/verify-hmac', {
        method: 'POST',
        body: {
          payload: overridePayload ?? hmacPayload,
          secret: overrideSecret ?? hmacSecret,
          signature: overrideSig ?? hmacSignature,
        },
      })
      setHmacResult(res)
    } catch (err) {
      showNotice(false, err?.message || 'Lỗi kiểm tra chữ ký HMAC-SHA256.')
    } finally {
      setHmacBusy(false)
    }
  }

  const replayOne = async (row) => {
    setBusyId(row.id)
    try {
      const res = await reqJson(`/api/v1/webhooks/deliveries/${encodeURIComponent(row.id)}/replay`, {
        method: 'POST',
        body: { note: `Phát lại từ Sổ Webhook & DLQ (${row.status} → Delivered)` },
      })
      showNotice(true, res?.message || `Đã phát lại thành công ${row.deliveryCode}.`)
      setSelectedIds((prev) => prev.filter((x) => x !== row.id))
      await refreshAll()
      if (res?.item) {
        if (inspectorRow?.id === row.id) setInspectorRow(res.item)
        setDiffTarget(res.item)
      }
    } catch (err) {
      showNotice(false, err?.message || 'Phát lại webhook thất bại.')
    } finally {
      setBusyId('')
    }
  }

  const replayBatch = async () => {
    if (selectedIds.length === 0) return
    setBatchBusy(true)
    try {
      const res = await reqJson('/api/v1/webhooks/dlq/replay-batch', {
        method: 'POST',
        body: {
          ids: selectedIds,
          note: `Phát lại DLQ hàng loạt (${selectedIds.length} bản ghi)`,
        },
      })
      showNotice(true, res?.message || `Đã phát lại hàng loạt ${res?.replayedCount || selectedIds.length} bản ghi.`)
      setSelectedIds([])
      await refreshAll()
    } catch (err) {
      showNotice(false, err?.message || 'Phát lại hàng loạt thất bại.')
    } finally {
      setBatchBusy(false)
    }
  }

  const replayAllDlq = async () => {
    setBatchBusy(true)
    try {
      const res = await reqJson('/api/v1/webhooks/dlq/replay-batch', {
        method: 'POST',
        body: {
          allDlq: true,
          note: 'Phát lại toàn bộ hàng đợi DLQ MiniSign',
        },
      })
      showNotice(true, res?.message || `Đã phát lại ${res?.replayedCount || 0} bản ghi DLQ.`)
      setSelectedIds([])
      await refreshAll()
    } catch (err) {
      showNotice(false, err?.message || 'Phát lại toàn bộ DLQ thất bại.')
    } finally {
      setBatchBusy(false)
    }
  }

  const testPingEndpoint = async (ep) => {
    setPingingId(ep.id)
    try {
      const res = await reqJson(`/api/v1/webhooks/endpoints/${encodeURIComponent(ep.id)}/test-ping`, {
        method: 'POST',
        body: { eventType: 'webhook.test_ping' },
      })
      setLastPingResult(res)
      showNotice(Boolean(res?.ok), res?.message || `Test-ping tới ${ep.name} hoàn tất.`)
      await loadEndpoints()
    } catch (err) {
      showNotice(false, err?.message || `Test-ping endpoint ${ep.name} thất bại.`)
    } finally {
      setPingingId('')
    }
  }

  const toggleSelect = (id) => {
    setSelectedIds((prev) => (prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]))
  }

  const toggleSelectPage = () => {
    const pageIds = items.map((x) => x.id)
    const allChecked = pageIds.length > 0 && pageIds.every((id) => selectedIds.includes(id))
    if (allChecked) setSelectedIds((prev) => prev.filter((id) => !pageIds.includes(id)))
    else setSelectedIds((prev) => Array.from(new Set([...prev, ...pageIds])))
  }

  const selectAllDlqOnPage = async () => {
    try {
      const data = await reqJson('/api/v1/webhooks/deliveries?state=dlq&page=1&pageSize=100')
      const dlqIds = (data?.items || []).map((x) => x.id)
      setSelectedIds(dlqIds)
      if (dlqIds.length === 0) showNotice(true, 'Hiện không có bản ghi nào ở trạng thái Hàng đợi DLQ.')
    } catch (err) {
      showNotice(false, err?.message || 'Không thể lấy danh sách DLQ.')
    }
  }

  const kpiItems = useMemo(() => [
    { key: 'all', label: 'Tổng Webhook', value: summary.total, tone: 'brand', subtext: `Độ trễ TB ${summary.avgLatencyMs} ms` },
    { key: 'delivered', label: 'Thành công', value: summary.delivered, tone: 'ok', delta: `${summary.successRatePct}%`, deltaType: 'up', subtext: 'HTTP 200 OK' },
    { key: 'pending', label: 'Đang thử lại', value: summary.retrying ?? summary.pending, tone: 'warn', subtext: 'HTTP 502 / 504 backoff' },
    { key: 'dlq', label: 'Hàng đợi DLQ', value: summary.dlqFailed ?? summary.dlq, tone: 'danger', subtext: 'HTTP 408 / 500 cần phát lại' },
  ], [summary])

  const defaultViews = useMemo(() => [
    { id: 'dlq-queue', name: 'Hàng đợi DLQ cần xử lý', filters: { state: 'dlq', eventType: 'all', endpointId: 'all', q: '' }, count: summary.dlqFailed ?? summary.dlq },
    { id: 'retrying-5xx', name: 'Đang thử lại (502/504)', filters: { state: 'pending', eventType: 'all', endpointId: 'all', q: '' }, count: summary.retrying ?? summary.pending },
    { id: 'delivered-ok', name: 'Đã giao thành công', filters: { state: 'delivered', eventType: 'all', endpointId: 'all', q: '' }, count: summary.delivered },
    { id: 'tsa-anchored', name: 'Dấu thời gian TSA', filters: { state: 'all', eventType: 'timestamp.tsa.anchored', endpointId: 'all', q: '' } },
  ], [summary])

  const currentFilters = useMemo(
    () => ({ state: stateFilter, eventType: eventFilter, endpointId: endpointFilter, q }),
    [stateFilter, eventFilter, endpointFilter, q]
  )

  const pageAllChecked = items.length > 0 && items.every((x) => selectedIds.includes(x.id))
  const dlqCount = summary.dlqFailed ?? summary.dlq ?? 0

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 14, maxWidth: '100%', minWidth: 0, overflowX: 'hidden' }}>
      <div className="card" style={{ padding: '14px 16px', marginBottom: 0 }}>
        <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 10 }}>
          <div style={{ minWidth: 0, flex: '1 1 280px' }}>
            <h1 style={{ margin: 0, fontSize: 18, fontWeight: 700 }}>Sổ Webhook &amp; Thanh tra DLQ (HMAC-SHA256)</h1>
            <div className="muted" style={{ fontSize: 13, marginTop: 3 }}>{PAGE_SUBTITLE}</div>
          </div>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
            <button type="button" className="btn ghost sm" onClick={selectAllDlqOnPage}>
              Chọn tất cả DLQ ({dlqCount})
            </button>
            {dlqCount > 0 && (
              <button type="button" className="btn warning sm" disabled={batchBusy} onClick={replayAllDlq}>
                {batchBusy ? 'Đang phát lại...' : `Phát lại tất cả DLQ (${dlqCount})`}
              </button>
            )}
            <button type="button" className="btn sm" onClick={() => openHmacForRow(items[0])}>
              Kiểm tra chữ ký HMAC-SHA256
            </button>
          </div>
        </div>
      </div>

      {flash && (
        <div
          role="status"
          style={{
            padding: '10px 14px',
            borderRadius: 10,
            border: `1px solid ${flash.ok ? '#86efac' : '#fca5a5'}`,
            background: flash.ok ? '#f0fdf4' : '#fef2f2',
            color: flash.ok ? '#166534' : '#991b1b',
            display: 'flex',
            justifyContent: 'space-between',
            alignItems: 'center',
            gap: 10,
            fontSize: 13,
            fontWeight: 600,
          }}
        >
          <span style={{ wordBreak: 'break-word' }}>{flash.text}</span>
          <button
            type="button"
            onClick={() => setFlash(null)}
            style={{ border: 'none', background: 'transparent', cursor: 'pointer', color: 'inherit', fontWeight: 700, fontSize: 16 }}
            aria-label="Đóng thông báo"
          >
            ×
          </button>
        </div>
      )}

      <VinaKpiStrip
        items={kpiItems}
        activeKey={stateFilter}
        loading={loading && items.length === 0}
        onSelect={(key) => setStateFilter(String(key))}
      />

      <VinaSavedViewsBar
        appCode={APP_CODE}
        screenKey="webhook-dlq"
        apiBaseUrl="/api/v1/saved-views"
        currentFilters={currentFilters}
        defaultViews={defaultViews}
        allLabel="Tất cả sự kiện"
        onApplyView={(f) => {
          setStateFilter(f?.state || (f?.status ? mapStatusToStateKey(f.status) : 'all'))
          setEventFilter(f?.eventType || 'all')
          setEndpointFilter(f?.endpointId || 'all')
          setQ(f?.q || '')
        }}
        onResetFilters={() => {
          setStateFilter('all')
          setEventFilter('all')
          setEndpointFilter('all')
          setQ('')
        }}
      />

      <VinaListToolbar
        searchValue={q}
        onSearchChange={setQ}
        searchPlaceholder="Tìm mã webhook, loại sự kiện, URL đích, nội dung JSON..."
        filters={STATE_FILTER_CHIPS.map((chip) => ({
          key: chip.key,
          label: chip.label,
          count: chip.key === 'all'
            ? summary.total
            : chip.key === 'delivered'
              ? summary.delivered
              : chip.key === 'pending'
                ? (summary.retrying ?? summary.pending)
                : dlqCount,
          active: stateFilter === chip.key,
          onClick: () => setStateFilter(chip.key),
        }))}
        extra={
          <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 8, maxWidth: '100%' }}>
            <select
              aria-label="Lọc theo loại sự kiện webhook"
              value={eventFilter}
              onChange={(e) => setEventFilter(e.target.value)}
              style={{ width: 'auto', minWidth: 160, maxWidth: '100%', padding: '7px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 13, background: '#fff' }}
            >
              <option value="all">Tất cả loại sự kiện</option>
              {eventTypes.map((et) => (
                <option key={et} value={et}>{et}</option>
              ))}
            </select>
            <select
              aria-label="Lọc theo Endpoint"
              value={endpointFilter}
              onChange={(e) => setEndpointFilter(e.target.value)}
              style={{ width: 'auto', minWidth: 160, maxWidth: '100%', padding: '7px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 13, background: '#fff' }}
            >
              <option value="all">Tất cả Endpoint</option>
              {endpoints.map((ep) => (
                <option key={ep.id} value={ep.id}>{ep.name}</option>
              ))}
            </select>
            <button type="button" className="btn ghost sm" onClick={refreshAll} disabled={loading}>
              Làm mới
            </button>
          </div>
        }
        primaryAction={{
          label: 'Kiểm tra HMAC',
          onClick: () => openHmacForRow(items[0]),
        }}
      />

      <div className="card" style={{ padding: 0, overflow: 'hidden', marginBottom: 0 }}>
        {loading && items.length === 0 ? (
          <div style={{ padding: 14 }}>
            <VinaSkeletonTable rows={6} columns={7} />
          </div>
        ) : items.length === 0 ? (
          <VinaEmptyState
            title="Không tìm thấy bản ghi webhook phù hợp"
            description="Thử xóa từ khóa tìm kiếm hoặc chuyển sang chế độ xem Tất cả sự kiện."
            action={{
              label: 'Đặt lại bộ lọc',
              onClick: () => { setQ(''); setStateFilter('all'); setEventFilter('all'); setEndpointFilter('all') },
            }}
          />
        ) : (
          <div style={{ width: '100%', maxWidth: '100%', overflowX: 'auto' }}>
            <table style={{ width: '100%', borderCollapse: 'collapse', fontSize: 13 }}>
              <thead>
                <tr style={{ background: '#f8fafc', borderBottom: '1px solid #e2e8f0', textAlign: 'left' }}>
                  <th style={{ padding: '10px 12px', width: 36 }}>
                    <input
                      type="checkbox"
                      aria-label="Chọn tất cả trên trang"
                      checked={pageAllChecked}
                      onChange={toggleSelectPage}
                    />
                  </th>
                  <th style={{ padding: '10px 12px' }}>Mã Webhook &amp; Sự kiện</th>
                  <th style={{ padding: '10px 12px' }}>Đích nhận &amp; Chữ ký HMAC</th>
                  <th style={{ padding: '10px 12px' }}>Trạng thái</th>
                  <th style={{ padding: '10px 12px' }}>HTTP / Độ trễ</th>
                  <th style={{ padding: '10px 12px' }}>Số lần thử</th>
                  <th style={{ padding: '10px 12px' }}>Cập nhật gần nhất</th>
                  <th style={{ padding: '10px 12px', textAlign: 'right' }}>Thao tác</th>
                </tr>
              </thead>
              <tbody>
                {items.map((row) => {
                  const st = STATUS_META[row.status] || { label: row.status, bg: '#f1f5f9', color: '#334155', border: '#cbd5e1' }
                  const checked = selectedIds.includes(row.id)
                  const attemptsCount = parseAttempts(row.attemptHistoryJson).length
                  const isPayloadOpen = expandedPayloadId === row.id

                  return (
                    <React.Fragment key={row.id}>
                      <tr
                        style={{
                          borderBottom: isPayloadOpen ? 'none' : '1px solid #e2e8f0',
                          background: checked ? '#eff6ff' : '#fff',
                        }}
                      >
                        <td style={{ padding: '10px 12px' }}>
                          <input
                            type="checkbox"
                            aria-label={`Chọn ${row.deliveryCode}`}
                            checked={checked}
                            onChange={() => toggleSelect(row.id)}
                          />
                        </td>
                        <td style={{ padding: '10px 12px', minWidth: 205 }}>
                          <button
                            type="button"
                            onClick={() => setInspectorRow(row)}
                            style={{
                              background: 'none',
                              border: 'none',
                              padding: 0,
                              cursor: 'pointer',
                              fontWeight: 700,
                              fontFamily: 'monospace',
                              color: '#00703c',
                              textDecoration: 'underline',
                              fontSize: 13,
                            }}
                          >
                            {row.deliveryCode}
                          </button>
                          <div style={{ marginTop: 3 }}>
                            <span style={{ display: 'inline-block', padding: '2px 7px', borderRadius: 6, background: '#eef2ff', color: '#3730a3', fontSize: 11, fontFamily: 'monospace', fontWeight: 600 }}>
                              {row.eventType}
                            </span>
                          </div>
                          {EVENT_LABELS[row.eventType] && (
                            <div style={{ fontSize: 11, color: '#64748b', marginTop: 2 }}>{EVENT_LABELS[row.eventType]}</div>
                          )}
                        </td>
                        <td style={{ padding: '10px 12px', maxWidth: 270 }}>
                          <div style={{ fontFamily: 'monospace', fontSize: 12, color: '#1e293b', wordBreak: 'break-all' }}>{row.targetUrl}</div>
                          <div style={{ fontFamily: 'monospace', fontSize: 11, color: '#64748b', marginTop: 3 }} title={row.signatureHeader}>
                            X-VinaCore-Signature: {String(row.signatureHeader || '').slice(0, 26)}…
                          </div>
                          {row.lastError && (
                            <div style={{ fontSize: 11, color: '#b91c1c', marginTop: 3 }}>{row.lastError}</div>
                          )}
                        </td>
                        <td style={{ padding: '10px 12px', whiteSpace: 'nowrap' }}>
                          <span
                            style={{
                              display: 'inline-flex',
                              alignItems: 'center',
                              padding: '3px 9px',
                              borderRadius: 999,
                              fontSize: 12,
                              fontWeight: 700,
                              background: st.bg,
                              color: st.color,
                              border: `1px solid ${st.border}`,
                            }}
                          >
                            {st.label}
                          </span>
                        </td>
                        <td style={{ padding: '10px 12px', whiteSpace: 'nowrap', fontVariantNumeric: 'tabular-nums' }}>
                          <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'flex-start', gap: 4 }}>
                            <strong style={{ color: row.httpStatusCode === 200 ? '#15803d' : '#b91c1c' }}>
                              HTTP {row.httpStatusCode}
                            </strong>
                            <LatencyBadge latencyMs={row.latencyMs} />
                          </div>
                        </td>
                        <td style={{ padding: '10px 12px', whiteSpace: 'nowrap', fontVariantNumeric: 'tabular-nums' }}>
                          <strong>{row.retryCount}</strong> / {row.maxRetries}
                          <div style={{ fontSize: 11, color: '#64748b' }}>{attemptsCount} bản ghi thử</div>
                        </td>
                        <td style={{ padding: '10px 12px', whiteSpace: 'nowrap', fontSize: 12, color: '#475569' }}>
                          <div>{fmtDateVi(row.lastAttemptAtUtc)}</div>
                          {row.replayedAtUtc && (
                            <div style={{ fontSize: 11, color: '#15803d', fontWeight: 600 }}>Đã phát lại</div>
                          )}
                        </td>
                        <td style={{ padding: '10px 12px', whiteSpace: 'nowrap', textAlign: 'right' }}>
                          <div style={{ display: 'inline-flex', gap: 6, flexWrap: 'wrap', justifyContent: 'flex-end' }}>
                            <button
                              type="button"
                              className="btn ghost sm"
                              onClick={() => setExpandedPayloadId((cur) => (cur === row.id ? '' : row.id))}
                            >
                              {isPayloadOpen ? 'Ẩn JSON' : 'JSON'}
                            </button>
                            <button type="button" className="btn ghost sm" onClick={() => setInspectorRow(row)}>
                              Chi tiết
                            </button>
                            <button type="button" className="btn ghost sm" onClick={() => openHmacForRow(row)}>
                              HMAC
                            </button>
                            <button type="button" className="btn ghost sm" onClick={() => setDiffTarget(row)}>
                              Diff
                            </button>
                            <WebhookReplayButton
                              loading={busyId === row.id}
                              onClick={() => replayOne(row)}
                              label="Phát lại"
                            />
                          </div>
                        </td>
                      </tr>
                      {isPayloadOpen && (
                        <tr style={{ borderBottom: '1px solid #e2e8f0', background: '#f8fafc' }}>
                          <td colSpan={8} style={{ padding: '10px 14px' }}>
                            <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))', gap: 10 }}>
                              <PayloadJsonViewer title={`Request Payload · ${row.deliveryCode}`} json={row.requestPayloadJson} maxHeight={190} />
                              <PayloadJsonViewer title={`Response Payload · HTTP ${row.httpStatusCode}`} json={row.responsePayloadJson} maxHeight={190} />
                            </div>
                          </td>
                        </tr>
                      )}
                    </React.Fragment>
                  )
                })}
              </tbody>
            </table>
          </div>
        )}

        {totalFiltered > 0 && (
          <div
            style={{
              display: 'flex',
              flexWrap: 'wrap',
              justifyContent: 'space-between',
              alignItems: 'center',
              gap: 10,
              padding: '10px 14px',
              borderTop: '1px solid #e2e8f0',
              background: '#f8fafc',
              fontSize: 12,
            }}
          >
            <span>
              Trang <strong>{page}</strong> / <strong>{totalPages}</strong> · Tổng <strong>{totalFiltered}</strong> bản ghi
            </span>
            <div style={{ display: 'flex', alignItems: 'center', gap: 8, flexWrap: 'wrap' }}>
              <select
                aria-label="Số dòng mỗi trang"
                value={pageSize}
                onChange={(e) => setPageSize(Number(e.target.value))}
                style={{ width: 'auto', padding: '4px 8px', borderRadius: 6, border: '1px solid #cbd5e1', background: '#fff' }}
              >
                <option value={10}>10 dòng/trang</option>
                <option value={20}>20 dòng/trang</option>
                <option value={50}>50 dòng/trang</option>
              </select>
              <button type="button" className="btn ghost sm" disabled={page <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>
                Trước
              </button>
              <button type="button" className="btn ghost sm" disabled={page >= totalPages} onClick={() => setPage((p) => Math.min(totalPages, p + 1))}>
                Sau
              </button>
            </div>
          </div>
        )}
      </div>

      {/* Endpoint Registry & Test-Ping Section */}
      <div className="card" style={{ marginBottom: 0 }}>
        <div className="card-header">
          <div>
            <h2 className="card-title">Điểm nhận Webhook đã đăng ký &amp; Kiểm tra kết nối (Test Ping)</h2>
            <div className="muted">Kiểm tra bắt tay HTTP và ký xác thực HMAC-SHA256 trực tiếp tới từng endpoint đối tác.</div>
          </div>
          <button type="button" className="btn ghost sm" onClick={loadEndpoints} disabled={endpointsLoading}>
            {endpointsLoading ? 'Đang tải...' : 'Tải lại Endpoint'}
          </button>
        </div>

        {lastPingResult && (
          <div
            role="status"
            style={{
              marginBottom: 12,
              padding: '10px 12px',
              borderRadius: 10,
              border: `1px solid ${lastPingResult.ok ? '#86efac' : '#fca5a5'}`,
              background: lastPingResult.ok ? '#f0fdf4' : '#fef2f2',
              fontSize: 12.5,
              display: 'grid',
              gap: 6,
            }}
          >
            <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 8 }}>
              <strong style={{ color: lastPingResult.ok ? '#166534' : '#991b1b' }}>
                {lastPingResult.message}
              </strong>
              <div style={{ display: 'flex', alignItems: 'center', gap: 6 }}>
                <span className={`badge ${lastPingResult.httpStatusCode === 200 ? 'success' : 'danger'}`}>
                  HTTP {lastPingResult.httpStatusCode}
                </span>
                <LatencyBadge latencyMs={lastPingResult.latencyMs} />
                {lastPingResult.hmacVerified && (
                  <span className="badge success">HMAC-SHA256 Verified</span>
                )}
              </div>
            </div>
            <div className="mono muted" style={{ fontSize: 11.5, wordBreak: 'break-all' }}>
              {lastPingResult.headerName}: {lastPingResult.signatureHeader}
            </div>
          </div>
        )}

        <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(260px, 1fr))', gap: 12 }}>
          {endpoints.map((ep) => (
            <div
              key={ep.id}
              style={{
                border: '1px solid #e2e8f0',
                borderRadius: 12,
                padding: '12px 14px',
                background: '#fff',
                display: 'flex',
                flexDirection: 'column',
                gap: 8,
                minWidth: 0,
              }}
            >
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', gap: 8 }}>
                <div style={{ minWidth: 0 }}>
                  <div style={{ fontWeight: 700, fontSize: 13.5, color: '#0f172a' }}>{ep.name}</div>
                  <div className="mono muted" style={{ fontSize: 11.5, wordBreak: 'break-all', marginTop: 2 }}>{ep.targetUrl}</div>
                </div>
                <span className={`badge ${ep.lastPingOk === false ? 'danger' : 'success'}`}>
                  {ep.lastPingStatusCode ? `HTTP ${ep.lastPingStatusCode}` : 'Sẵn sàng'}
                </span>
              </div>

              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 4 }}>
                {(ep.subscribedEvents || []).map((ev) => (
                  <span key={ev} className="pill mono" style={{ fontSize: 10.5 }}>{ev}</span>
                ))}
              </div>

              <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 8, fontSize: 11.5, color: '#475569' }}>
                <span>
                  Tổng: <strong>{ep.stats?.totalDeliveries ?? 0}</strong> · DLQ: <strong style={{ color: '#b91c1c' }}>{ep.stats?.dlqCount ?? 0}</strong>
                </span>
                {typeof ep.lastPingLatencyMs === 'number' && (
                  <LatencyBadge latencyMs={ep.lastPingLatencyMs} />
                )}
              </div>

              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8, marginTop: 'auto', paddingTop: 6, borderTop: '1px solid #f1f5f9' }}>
                <span className="muted" style={{ fontSize: 11 }}>
                  {ep.lastPingAtUtc ? `Ping: ${fmtDateVi(ep.lastPingAtUtc)}` : 'Chưa ping'}
                </span>
                <button
                  type="button"
                  className="btn ghost sm"
                  disabled={pingingId === ep.id}
                  onClick={() => testPingEndpoint(ep)}
                >
                  {pingingId === ep.id ? 'Đang ping...' : 'Test Ping'}
                </button>
              </div>
            </div>
          ))}
        </div>
      </div>

      <BulkReplayBar
        selectedCount={selectedIds.length}
        totalCount={totalFiltered}
        batchBusy={batchBusy}
        onClearSelection={() => setSelectedIds([])}
        onSelectAll={() => setSelectedIds(items.map((x) => x.id))}
        onReplayBatch={replayBatch}
        onSelectDlq={selectAllDlqOnPage}
      />

      <WebhookDeliveryDrawer
        open={Boolean(inspectorRow)}
        deliveryId={inspectorRow?.id}
        initialRow={inspectorRow}
        onClose={() => setInspectorRow(null)}
        onReplay={replayOne}
        onOpenHmac={(row) => openHmacForRow(row)}
        onOpenDiff={(row) => setDiffTarget(row)}
        replayingId={busyId}
      />

      <VinaAuditDiffDrawer
        open={Boolean(diffTarget)}
        onClose={() => setDiffTarget(null)}
        title={diffTarget ? `Đối chiếu phát lại · ${diffTarget.deliveryCode}` : 'Đối chiếu phát lại Webhook'}
        subtitle={diffTarget ? `${diffTarget.eventType} → ${diffTarget.targetUrl}` : ''}
        entries={buildAuditEntries(diffTarget)}
        fieldLabels={DIFF_FIELD_LABELS}
        initialChangedOnly={false}
      />

      {hmacOpen && (
        <div
          role="dialog"
          aria-modal="true"
          aria-label="Bộ kiểm tra chữ ký HMAC-SHA256"
          onClick={() => setHmacOpen(false)}
          style={{
            position: 'fixed',
            inset: 0,
            background: 'rgba(15, 23, 42, 0.48)',
            zIndex: 1250,
            display: 'flex',
            justifyContent: 'flex-end',
          }}
        >
          <aside
            onClick={(e) => e.stopPropagation()}
            style={{
              width: 'min(540px, 100vw)',
              maxWidth: '100vw',
              height: '100%',
              background: '#fff',
              boxShadow: '-12px 0 32px rgba(15, 23, 42, 0.2)',
              display: 'flex',
              flexDirection: 'column',
              overflow: 'hidden',
            }}
          >
            <div style={{ padding: '14px 18px', borderBottom: '1px solid #e2e8f0', display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 10 }}>
              <div>
                <div style={{ fontSize: 11, fontWeight: 700, textTransform: 'uppercase', color: '#2563eb' }}>Xác thực mật mã học</div>
                <h3 style={{ margin: '2px 0 0', fontSize: 16 }}>Bộ kiểm tra chữ ký HMAC-SHA256</h3>
                <div style={{ fontSize: 12, color: '#64748b' }}>Bản ghi: {hmacRowCode}</div>
              </div>
              <button type="button" className="btn ghost sm" onClick={() => setHmacOpen(false)}>Đóng</button>
            </div>

            <div style={{ padding: 18, overflowY: 'auto', flex: 1, display: 'flex', flexDirection: 'column', gap: 12 }}>
              <div>
                <label style={{ display: 'block', fontSize: 12, fontWeight: 700, marginBottom: 4 }}>
                  Khóa bí mật ký Webhook (Signing Secret)
                </label>
                <input
                  type="text"
                  value={hmacSecret}
                  onChange={(e) => setHmacSecret(e.target.value)}
                  style={{ width: '100%', boxSizing: 'border-box', padding: '8px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontFamily: 'monospace', fontSize: 13 }}
                />
              </div>

              <div>
                <label style={{ display: 'block', fontSize: 12, fontWeight: 700, marginBottom: 4 }}>
                  Header chữ ký cần kiểm tra (X-VinaCore-Signature)
                </label>
                <input
                  type="text"
                  value={hmacSignature}
                  onChange={(e) => setHmacSignature(e.target.value)}
                  placeholder="sha256=..."
                  style={{ width: '100%', boxSizing: 'border-box', padding: '8px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontFamily: 'monospace', fontSize: 12 }}
                />
              </div>

              <div>
                <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 4 }}>
                  <label style={{ fontSize: 12, fontWeight: 700 }}>Nội dung JSON Payload gốc (Raw Body)</label>
                  <button
                    type="button"
                    className="btn ghost sm"
                    onClick={() => setHmacPayload((prev) => (prev.endsWith(' ') ? prev.trimEnd() : `${prev} `))}
                  >
                    Thử làm lệch 1 byte
                  </button>
                </div>
                <textarea
                  rows={7}
                  value={hmacPayload}
                  onChange={(e) => setHmacPayload(e.target.value)}
                  style={{ width: '100%', boxSizing: 'border-box', padding: '8px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontFamily: 'monospace', fontSize: 12 }}
                />
              </div>

              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
                <button type="button" className="btn sm" disabled={hmacBusy} onClick={() => runVerifyHmac()}>
                  {hmacBusy ? 'Đang tính toán...' : 'Xác thực chữ ký HMAC-SHA256'}
                </button>
                <button type="button" className="btn ghost sm" onClick={() => setHmacPayload(prettyJson(hmacPayload))}>
                  Định dạng JSON
                </button>
              </div>

              {hmacResult && (
                <div
                  role="status"
                  style={{
                    padding: 14,
                    borderRadius: 10,
                    border: `1px solid ${hmacResult.valid ? '#86efac' : '#fca5a5'}`,
                    background: hmacResult.valid ? '#f0fdf4' : '#fef2f2',
                    color: hmacResult.valid ? '#166534' : '#991b1b',
                    display: 'flex',
                    flexDirection: 'column',
                    gap: 8,
                    fontSize: 12,
                  }}
                >
                  <div style={{ fontWeight: 700, fontSize: 14 }}>
                    {hmacResult.valid ? '✓ HỢP LỆ — Chữ ký HMAC-SHA256 khớp tuyệt đối' : '✕ KHÔNG KHỚP — Phát hiện sai lệch chữ ký hoặc payload'}
                  </div>
                  <div>{hmacResult.message}</div>
                  <div style={{ fontFamily: 'monospace', wordBreak: 'break-all', background: 'rgba(255,255,255,0.75)', padding: 8, borderRadius: 6, color: '#0f172a' }}>
                    <div><strong>Thuật toán:</strong> {hmacResult.algorithm} ({hmacResult.payloadBytes} bytes)</div>
                    <div style={{ marginTop: 4 }}><strong>Chữ ký tính được:</strong> {hmacResult.computedSignature}</div>
                  </div>
                  {!hmacResult.valid && hmacResult.computedSignature && (
                    <button
                      type="button"
                      className="btn ghost sm"
                      onClick={() => {
                        setHmacSignature(hmacResult.computedSignature)
                        runVerifyHmac(hmacPayload, hmacSecret, hmacResult.computedSignature)
                      }}
                    >
                      Áp dụng chữ ký tính được &amp; kiểm tra lại
                    </button>
                  )}
                </div>
              )}
            </div>
          </aside>
        </div>
      )}
    </div>
  )
}

export function WebhookDlqPage(props) {
  return <DlqInspectorPage {...props} />
}

export default WebhookDlqPage
