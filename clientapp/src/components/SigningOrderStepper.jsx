import React, { useEffect, useMemo, useState } from 'react'
import { api, fmtDateTime } from '../api'
import { Badge, Icon } from './Ui'

const ROLE_OPTIONS = [
  { value: 'Approver', label: 'Người duyệt (Approver)' },
  { value: 'Signer', label: 'Người ký (Signer)' },
  { value: 'CC', label: 'Nhận bản sao (CC)' }
]

const ROLE_BADGE = {
  Approver: { text: 'Phê duyệt', css: 'info' },
  Signer: { text: 'Ký số', css: 'primary' },
  CC: { text: 'CC', css: 'secondary' }
}

const DEFAULT_STAGE_GUIDE = [
  'Người duyệt',
  'Pháp chế',
  'Khách hàng',
  'Đóng dấu'
]

export function SigningOrderStepper({ envelope, onChanged, onFlash, compact = false }) {
  const [routingMode, setRoutingMode] = useState(envelope?.routingMode || 'Sequential')
  const [autoRemindHours, setAutoRemindHours] = useState(envelope?.autoRemindHours || 24)
  const [rows, setRows] = useState([])
  const [editing, setEditing] = useState(false)
  const [saving, setSaving] = useState(false)
  const [reminding, setReminding] = useState(false)
  const [reminderLogs, setReminderLogs] = useState([])
  const [showSettings, setShowSettings] = useState(false)

  useEffect(() => {
    if (!envelope) return
    setRoutingMode(envelope.routingMode || 'Sequential')
    setAutoRemindHours(envelope.autoRemindHours || 24)
    setRows((envelope.signers || []).map((s, idx) => ({
      recipientId: s.id,
      routingOrder: s.routingOrder || s.stepOrder || (idx + 1),
      role: s.role || 'Signer',
      roleName: s.roleName || 'Người ký',
      signerName: s.signerName,
      signerEmail: s.signerEmail,
      status: s.status,
      statusText: s.statusText,
      statusCss: s.statusCss,
      reminderCount: s.reminderCount || 0,
      lastRemindedAtUtc: s.lastRemindedAtUtc || s.lastRemindedAt,
      signedAt: s.signedAt
    })))
  }, [envelope])

  useEffect(() => {
    if (!envelope?.id) return
    api.envelopeReminders(envelope.id)
      .then(r => setReminderLogs(Array.isArray(r.data) ? r.data : []))
      .catch(() => setReminderLogs([]))
  }, [envelope?.id, envelope?.signers])

  const groupedStages = useMemo(() => {
    const sorted = [...rows].sort((a, b) => (a.routingOrder - b.routingOrder) || (a.recipientId - b.recipientId))
    if (routingMode === 'Parallel') {
      return [{ order: 1, title: 'Ký đồng thời (Parallel)', items: sorted }]
    }
    const map = new Map()
    for (const r of sorted) {
      const k = r.routingOrder || 1
      if (!map.has(k)) map.set(k, [])
      map.get(k).push(r)
    }
    return Array.from(map.entries()).map(([order, items]) => ({
      order,
      title: `Chặng #${order}`,
      items
    }))
  }, [rows, routingMode])

  const canModifyOrder = envelope && (envelope.status === 0 || envelope.status === 1)
  const pendingActionable = rows.filter(r => r.status === 1 && r.role !== 'CC')

  const moveRow = (idx, dir) => {
    const target = idx + dir
    if (target < 0 || target >= rows.length) return
    const next = [...rows]
    const curOrder = next[idx].routingOrder
    next[idx] = { ...next[idx], routingOrder: next[target].routingOrder }
    next[target] = { ...next[target], routingOrder: curOrder }
    const swap = next[idx]
    next[idx] = next[target]
    next[target] = swap
    setRows(next.map((r, i) => ({ ...r, routingOrder: r.routingOrder || (i + 1) })))
  }

  const updateRow = (idx, patch) => {
    setRows(prev => prev.map((r, i) => (i === idx ? { ...r, ...patch } : r)))
  }

  const saveRouting = async () => {
    if (!envelope?.id) return
    setSaving(true)
    try {
      const payload = {
        routingMode,
        autoRemindHours: Number(autoRemindHours || 24),
        recipients: rows.map(r => ({
          recipientId: r.recipientId,
          role: r.role,
          routingOrder: Number(r.routingOrder || 1),
          roleName: r.roleName
        }))
      }
      const r = await api.updateRoutingOrder(envelope.id, payload)
      onFlash?.(true, r.data?.msg || `Đã cập nhật thứ tự ký (${routingMode}).`)
      setEditing(false)
      await onChanged?.()
    } catch (ex) {
      onFlash?.(false, ex.message || 'Không lưu được cấu hình thứ tự ký.')
    } finally {
      setSaving(false)
    }
  }

  const triggerRemindPending = async () => {
    if (!envelope?.id) return
    setReminding(true)
    try {
      const r = await api.remindPending(envelope.id, { channel: 'Email' })
      const cnt = r.data?.remindedCount ?? pendingActionable.length
      onFlash?.(true, `Đã gửi nhắc ký tới ${cnt} người ký chưa hoàn tất ở lượt hiện tại.`)
      await onChanged?.()
    } catch (ex) {
      onFlash?.(false, ex.message || 'Gửi nhắc ký thất bại.')
    } finally {
      setReminding(false)
    }
  }

  if (!envelope) return null

  return (
    <div style={{ marginTop: 10 }}>
      <div className="row" style={{ justifyContent: 'space-between', marginBottom: 10, gap: 8 }}>
        <div className="row" style={{ gap: 6 }}>
          <span className={`badge ${routingMode === 'Parallel' ? 'info' : 'primary'}`}>
            {routingMode === 'Parallel' ? 'Song song (Parallel)' : 'Tuần tự (Sequential)'}
          </span>
          <span className="muted" style={{ fontSize: 12 }}>
            {routingMode === 'Sequential'
              ? 'Chặn người ký sau cho tới khi người có thứ tự nhỏ hơn hoàn tất'
              : 'Các bên Signer / Approver ký đồng thời không phụ thuộc thứ tự'}
          </span>
        </div>

        <div className="row" style={{ gap: 6 }}>
          {envelope.status === 1 && (
            <button
              type="button"
              className="btn warning xs"
              disabled={reminding || pendingActionable.length === 0}
              onClick={triggerRemindPending}
              title="Gửi nhắc cho các người ký chưa hoàn tất ở lượt hiện tại"
            >
              <Icon name="bell" size={12} /> {reminding ? 'Đang nhắc...' : 'Nhắc người ký chưa hoàn tất'}
            </button>
          )}
          {!compact && canModifyOrder && (
            <button
              type="button"
              className={`btn xs ${editing ? 'gray' : 'ghost'}`}
              onClick={() => setEditing(v => !v)}
            >
              <Icon name="edit" size={12} /> {editing ? 'Đóng chỉnh sửa' : 'Điều chỉnh thứ tự & Vai trò'}
            </button>
          )}
          {!compact && (
            <button
              type="button"
              className="btn ghost xs"
              onClick={() => setShowSettings(v => !v)}
            >
              {showSettings ? 'Ẩn cài đặt nhắc' : `Cấu hình nhắc (${autoRemindHours}h)`}
            </button>
          )}
        </div>
      </div>

      {/* Visual Stepper */}
      <div className="stepper" aria-label="Tiến trình thứ tự ký">
        {groupedStages.map((stage, sIdx) => (
          <React.Fragment key={`${stage.order}-${sIdx}`}>
            <div className="signing-stage-group">
              <div className="signing-stage-tag">
                {routingMode === 'Parallel' ? 'Song song' : `Bước #${stage.order}`}
              </div>
              <div className="signing-stage-cards">
                {stage.items.map((s) => {
                  const rb = ROLE_BADGE[s.role] || ROLE_BADGE.Signer
                  const stateCls = s.status === 2 ? 'done' : s.status === 1 ? 'active' : s.status === 3 ? 'err' : ''
                  return (
                    <div key={s.recipientId} className={`step-node ${stateCls}`} style={{ minWidth: 145 }}>
                      <div className="step-dot">
                        {s.status === 2 ? '✓' : s.status === 3 ? '✕' : s.role === 'CC' ? 'CC' : s.routingOrder}
                      </div>
                      <div style={{ marginLeft: 7, minWidth: 0 }}>
                        <div className="step-label" style={{ marginLeft: 0 }}>
                          {s.signerName}
                        </div>
                        <div className="row" style={{ gap: 4, marginTop: 2 }}>
                          <Badge text={rb.text} css={rb.css} />
                          {s.reminderCount > 0 && (
                            <span className="pill" style={{ fontSize: 10, padding: '1px 5px' }}>
                              Nhắc ×{s.reminderCount}
                            </span>
                          )}
                        </div>
                      </div>
                    </div>
                  )
                })}
              </div>
            </div>
            {sIdx < groupedStages.length - 1 && (
              <div className="step-line" style={{ maxWidth: 42 }} aria-hidden="true" />
            )}
          </React.Fragment>
        ))}
      </div>

      {/* Standard 4-stage enterprise reference bar */}
      <div className="muted" style={{ fontSize: 11, marginTop: -6, marginBottom: 8 }}>
        Chuẩn luồng doanh nghiệp: {DEFAULT_STAGE_GUIDE.join(' → ')}
      </div>

      {/* Inline Routing Mode & Reorder Editor */}
      {editing && canModifyOrder && (
        <div className="card" style={{ background: 'var(--surface-subtle)', marginTop: 10, marginBottom: 10, padding: 12 }}>
          <div className="row" style={{ justifyContent: 'space-between', marginBottom: 10 }}>
            <div>
              <strong style={{ fontSize: 13 }}>Điều chỉnh Chế độ Định tuyến &amp; Thứ tự Người ký</strong>
              <div className="muted" style={{ fontSize: 11.5 }}>
                Có thể gộp nhiều người cùng số thứ tự để ký song song trong một chặng hoặc chuyển toàn bộ sang Parallel.
              </div>
            </div>
            <div className="row" style={{ gap: 6 }}>
              <button
                type="button"
                className={`btn xs ${routingMode === 'Sequential' ? '' : 'ghost'}`}
                onClick={() => setRoutingMode('Sequential')}
              >
                Tuần tự (Sequential)
              </button>
              <button
                type="button"
                className={`btn xs ${routingMode === 'Parallel' ? '' : 'ghost'}`}
                onClick={() => setRoutingMode('Parallel')}
              >
                Song song (Parallel)
              </button>
            </div>
          </div>

          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>Thứ tự</th>
                  <th>Người nhận</th>
                  <th>Vai trò (Role)</th>
                  <th>Nhãn chức danh</th>
                  <th>Trạng thái</th>
                  <th className="right">Sắp xếp</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((r, idx) => (
                  <tr key={r.recipientId}>
                    <td style={{ width: 84 }}>
                      <input
                        type="number"
                        min={1}
                        max={20}
                        disabled={r.status === 2}
                        value={r.routingOrder}
                        onChange={e => updateRow(idx, { routingOrder: Number(e.target.value) || 1 })}
                        style={{ width: 64, padding: '4px 6px', fontSize: 12 }}
                      />
                    </td>
                    <td>
                      <strong>{r.signerName}</strong>
                      <div className="muted" style={{ fontSize: 11 }}>{r.signerEmail || '—'}</div>
                    </td>
                    <td style={{ minWidth: 165 }}>
                      <select
                        disabled={r.status === 2}
                        value={r.role}
                        onChange={e => updateRow(idx, { role: e.target.value })}
                        style={{ padding: '4px 6px', fontSize: 12 }}
                      >
                        {ROLE_OPTIONS.map(opt => (
                          <option key={opt.value} value={opt.value}>{opt.label}</option>
                        ))}
                      </select>
                    </td>
                    <td>
                      <input
                        disabled={r.status === 2}
                        value={r.roleName}
                        onChange={e => updateRow(idx, { roleName: e.target.value })}
                        style={{ padding: '4px 6px', fontSize: 12 }}
                      />
                    </td>
                    <td><Badge text={r.statusText} css={r.statusCss} /></td>
                    <td className="right" style={{ whiteSpace: 'nowrap' }}>
                      <div className="row" style={{ justifyContent: 'flex-end', gap: 4, flexWrap: 'nowrap' }}>
                        <button type="button" className="btn ghost xs" disabled={idx === 0 || r.status === 2} onClick={() => moveRow(idx, -1)}>↑</button>
                        <button type="button" className="btn ghost xs" disabled={idx === rows.length - 1 || r.status === 2} onClick={() => moveRow(idx, 1)}>↓</button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <div className="row" style={{ justifyContent: 'flex-end', marginTop: 10 }}>
            <button type="button" className="btn gray sm" onClick={() => setEditing(false)}>Hủy</button>
            <button type="button" className="btn sm" disabled={saving} onClick={saveRouting}>
              <Icon name="check" size={14} /> {saving ? 'Đang lưu...' : 'Lưu thứ tự ký'}
            </button>
          </div>
        </div>
      )}

      {/* SignerReminderSettings */}
      {showSettings && (
        <div className="card" style={{ background: '#fffbeb', borderColor: '#fde68a', marginTop: 10, marginBottom: 10, padding: 12 }}>
          <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
            <div>
              <strong style={{ fontSize: 13, color: '#92400e' }}>Cài đặt Nhắc người ký tự động (SignerReminderSettings)</strong>
              <div className="muted" style={{ fontSize: 11.5 }}>
                Worker tự động nhắc nếu người ký ở lượt hiện tại chưa ký sau chu kỳ cấu hình.
              </div>
            </div>
            <div className="row" style={{ gap: 8 }}>
              <label style={{ margin: 0, fontSize: 12 }}>Chu kỳ nhắc (giờ):</label>
              <input
                type="number"
                min={1}
                max={168}
                value={autoRemindHours}
                onChange={e => setAutoRemindHours(Number(e.target.value) || 24)}
                style={{ width: 80, padding: '4px 8px', fontSize: 12 }}
              />
              {canModifyOrder && (
                <button type="button" className="btn sm" disabled={saving} onClick={saveRouting}>
                  Lưu chu kỳ
                </button>
              )}
            </div>
          </div>
          {reminderLogs.length > 0 && (
            <div style={{ fontSize: 11.5, color: '#78350f' }}>
              Lần nhắc gần nhất: <strong>{fmtDateTime(reminderLogs[0].sentAtUtc)}</strong> → {reminderLogs[0].signerName} ({reminderLogs[0].channel})
            </div>
          )}
        </div>
      )}
    </div>
  )
}
