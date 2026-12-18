import React, { useEffect, useMemo, useRef, useState } from 'react'
import { api } from '../api'
import { Icon } from './Ui'

const A4_W = 595
const A4_H = 842

const FIELD_TYPES = [
  { key: 'Signature', label: 'Chữ ký số', w: 176, h: 68 },
  { key: 'Initial', label: 'Chữ ký nháy', w: 88, h: 44 },
  { key: 'Date', label: 'Ngày ký', w: 132, h: 36 },
  { key: 'Text', label: 'Văn bản', w: 168, h: 34 },
  { key: 'TaxStamp', label: 'Con dấu Thuế', w: 114, h: 90 }
]

const RECIPIENT_COLORS = ['#2563eb', '#059669', '#d97706', '#7c3aed', '#dc2626', '#0891b2']

export function PdfFieldPlacer({ envelope, onFlash, onSaved }) {
  const [fields, setFields] = useState([])
  const [recipients, setRecipients] = useState([])
  const [selectedId, setSelectedId] = useState(null)
  const [activeRecipientId, setActiveRecipientId] = useState('')
  const [currentPage, setCurrentPage] = useState(1)
  const [totalPages, setTotalPages] = useState(2)
  const [loading, setLoading] = useState(false)
  const [saving, setSaving] = useState(false)
  const canvasRef = useRef(null)
  const dragRef = useRef(null)

  const load = async () => {
    if (!envelope?.id) return
    setLoading(true)
    try {
      const r = await api.getEnvelopeFields(envelope.id)
      const list = (r.data?.fields || []).map((f, i) => ({
        _cid: `fld-${f.id || i}-${Math.random().toString(36).slice(2, 6)}`,
        id: f.id,
        pageNumber: f.pageNumber || 1,
        x: Number(f.x || 0),
        y: Number(f.y || 0),
        width: Number(f.width || 176),
        height: Number(f.height || 68),
        fieldType: f.fieldType || 'Signature',
        recipientId: f.recipientId ? String(f.recipientId) : '',
        signerName: f.signerName || '',
        signerRole: f.signerRole || '',
        label: f.label || 'Chữ ký số',
        required: f.required !== false,
        textValue: f.textValue || ''
      }))
      const recs = (r.data?.recipients || []).length > 0
        ? r.data.recipients
        : (envelope.signers || []).map((s, idx) => ({
            recipientId: String(s.id),
            signerName: s.signerName,
            roleName: s.roleName,
            role: s.role || 'Signer',
            routingOrder: s.routingOrder || s.stepOrder || (idx + 1),
            color: RECIPIENT_COLORS[idx % RECIPIENT_COLORS.length]
          }))
      setFields(list)
      setRecipients(recs)
      setActiveRecipientId(prev => prev || String(recs[0]?.recipientId || ''))
      const maxP = Math.max(2, ...list.map(x => x.pageNumber || 1))
      setTotalPages(maxP)
      if (list[0]) setSelectedId(list[0]._cid)
    } catch (ex) {
      onFlash?.(false, ex.message || 'Không tải được tọa độ ô ký PDF.')
    } finally {
      setLoading(false)
    }
  }

  useEffect(() => {
    load()
  }, [envelope?.id])

  const colorForRecipient = (recId) => {
    const idx = recipients.findIndex(r => String(r.recipientId) === String(recId))
    return idx >= 0 ? (recipients[idx].color || RECIPIENT_COLORS[idx % RECIPIENT_COLORS.length]) : RECIPIENT_COLORS[0]
  }

  const pageFields = useMemo(
    () => fields.filter(f => Number(f.pageNumber) === Number(currentPage)),
    [fields, currentPage]
  )

  const selectedField = useMemo(
    () => fields.find(f => f._cid === selectedId) || null,
    [fields, selectedId]
  )

  const updateField = (_cid, patch) => {
    setFields(prev => prev.map(f => {
      if (f._cid !== _cid) return f
      const n = { ...f, ...patch }
      n.width = Math.round(Math.min(420, Math.max(36, Number(n.width) || 120)) * 10) / 10
      n.height = Math.round(Math.min(220, Math.max(22, Number(n.height) || 44)) * 10) / 10
      n.x = Math.round(Math.min(A4_W - n.width, Math.max(0, Number(n.x) || 0)) * 10) / 10
      n.y = Math.round(Math.min(A4_H - n.height, Math.max(0, Number(n.y) || 0)) * 10) / 10
      return n
    }))
  }

  const addField = (typeKey, xPt = null, yPt = null) => {
    const meta = FIELD_TYPES.find(t => t.key === typeKey) || FIELD_TYPES[0]
    const rec = recipients.find(r => String(r.recipientId) === String(activeRecipientId)) || recipients[0]
    const offset = (pageFields.length % 5) * 16
    const _cid = `fld-new-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`
    const x = xPt !== null ? Math.min(A4_W - meta.w, Math.max(0, xPt)) : Math.min(A4_W - meta.w, 64 + offset)
    const y = yPt !== null ? Math.min(A4_H - meta.h, Math.max(0, yPt)) : Math.min(A4_H - meta.h, 520 + offset)
    const nf = {
      _cid,
      pageNumber: currentPage,
      x: Math.round(x),
      y: Math.round(y),
      width: meta.w,
      height: meta.h,
      fieldType: meta.key,
      recipientId: rec ? String(rec.recipientId) : '',
      signerName: rec?.signerName || '',
      signerRole: rec?.roleName || '',
      label: `${meta.label}${rec ? ` (${rec.signerName})` : ''}`,
      required: true,
      textValue: ''
    }
    setFields(prev => [...prev, nf])
    setSelectedId(_cid)
  }

  const removeField = (_cid) => {
    setFields(prev => prev.filter(f => f._cid !== _cid))
    if (selectedId === _cid) setSelectedId(null)
  }

  const startDrag = (ev, f, mode) => {
    ev.preventDefault()
    ev.stopPropagation()
    const rect = canvasRef.current?.getBoundingClientRect()
    if (!rect || !rect.width || !rect.height) return
    setSelectedId(f._cid)
    dragRef.current = {
      _cid: f._cid,
      mode,
      startClientX: ev.clientX,
      startClientY: ev.clientY,
      startX: f.x,
      startY: f.y,
      startW: f.width,
      startH: f.height,
      scaleX: A4_W / rect.width,
      scaleY: A4_H / rect.height
    }
    try { ev.currentTarget.setPointerCapture(ev.pointerId) } catch { /* ignore */ }
  }

  const onDragMove = (ev) => {
    const st = dragRef.current
    if (!st) return
    const dx = (ev.clientX - st.startClientX) * st.scaleX
    const dy = (ev.clientY - st.startClientY) * st.scaleY
    const snap = (v) => Math.round(v / 2) * 2
    if (st.mode === 'move') {
      const nx = Math.min(A4_W - st.startW, Math.max(0, snap(st.startX + dx)))
      const ny = Math.min(A4_H - st.startH, Math.max(0, snap(st.startY + dy)))
      setFields(prev => prev.map(f => (f._cid === st._cid ? { ...f, x: nx, y: ny } : f)))
    } else {
      const nw = Math.min(Math.min(420, A4_W - st.startX), Math.max(36, snap(st.startW + dx)))
      const nh = Math.min(Math.min(220, A4_H - st.startY), Math.max(22, snap(st.startH + dy)))
      setFields(prev => prev.map(f => (f._cid === st._cid ? { ...f, width: nw, height: nh } : f)))
    }
  }

  const endDrag = () => { dragRef.current = null }

  const handleSave = async () => {
    if (!envelope?.id) return
    setSaving(true)
    try {
      const r = await api.saveEnvelopeFields(envelope.id, {
        fields: fields.map(f => ({
          pageNumber: f.pageNumber,
          x: f.x,
          y: f.y,
          width: f.width,
          height: f.height,
          fieldType: f.fieldType,
          recipientId: f.recipientId,
          label: f.label,
          required: f.required,
          signerName: f.signerName,
          signerRole: f.signerRole,
          textValue: f.textValue
        }))
      })
      onFlash?.(true, `Đã lưu ${r.data?.count ?? fields.length} ô chữ ký trên PDF.`)
      onSaved?.()
      await load()
    } catch (ex) {
      onFlash?.(false, ex.message || 'Không lưu được tọa độ ô ký PDF.')
    } finally {
      setSaving(false)
    }
  }

  return (
    <div className="card" style={{ marginBottom: 0 }}>
      <div className="card-header">
        <div>
          <h2 className="card-title">Đặt vị trí Ô Ký trên PDF (PdfFieldPlacer)</h2>
          <div className="muted">Kéo thả &amp; chỉnh kích thước các ô Signature / Initial / Date / Text / TaxStamp theo từng người nhận</div>
        </div>
        <button type="button" className="btn sm" disabled={saving || loading} onClick={handleSave}>
          <Icon name="check" size={14} /> {saving ? 'Đang lưu...' : `Lưu tọa độ (${fields.length})`}
        </button>
      </div>

      {/* Recipient Palette & Field Type Toolbar */}
      <div className="filter-bar" style={{ marginBottom: 12 }}>
        <div className="f-item" style={{ minWidth: 180 }}>
          <label>Người nhận đang chọn (Màu riêng)</label>
          <select value={activeRecipientId} onChange={e => setActiveRecipientId(e.target.value)}>
            {recipients.map(r => (
              <option key={r.recipientId} value={r.recipientId}>
                #{r.routingOrder} {r.signerName} ({r.role || 'Signer'})
              </option>
            ))}
          </select>
        </div>
        <div className="f-item" style={{ flex: 2, minWidth: 220 }}>
          <label>Thêm nhanh ô ký vào Trang {currentPage}</label>
          <div className="row" style={{ gap: 6 }}>
            {FIELD_TYPES.map(ft => (
              <button key={ft.key} type="button" className="btn ghost xs" onClick={() => addField(ft.key)}>
                + {ft.label}
              </button>
            ))}
          </div>
        </div>
      </div>

      {/* Recipient Color Legend */}
      <div className="row" style={{ gap: 8, marginBottom: 10 }}>
        {recipients.map(r => (
          <button
            key={r.recipientId}
            type="button"
            onClick={() => setActiveRecipientId(String(r.recipientId))}
            className="pill"
            style={{
              cursor: 'pointer',
              borderColor: String(activeRecipientId) === String(r.recipientId) ? r.color : '#e2e8f0',
              background: String(activeRecipientId) === String(r.recipientId) ? `${r.color}18` : '#f8fafc',
              color: '#0f172a'
            }}
          >
            <span style={{ width: 9, height: 9, borderRadius: '50%', background: r.color, display: 'inline-block' }} />
            #{r.routingOrder} {r.signerName}
          </button>
        ))}
      </div>

      <div className="pdf-placer-grid">
        {/* Interactive A4 Page Canvas */}
        <div style={{ minWidth: 0 }}>
          <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
            <div className="row" style={{ gap: 6 }}>
              {Array.from({ length: totalPages }, (_, i) => i + 1).map(p => (
                <button
                  key={p}
                  type="button"
                  className={`btn xs ${currentPage === p ? '' : 'ghost'}`}
                  onClick={() => setCurrentPage(p)}
                >
                  Trang {p}
                </button>
              ))}
              <button type="button" className="btn ghost xs" onClick={() => setTotalPages(p => Math.min(10, p + 1))}>
                + Thêm trang
              </button>
            </div>
            <span className="muted mono" style={{ fontSize: 11 }}>A4 · 595 × 842 pt</span>
          </div>

          <div
            ref={canvasRef}
            className="pdf-placer-canvas"
            onPointerMove={onDragMove}
            onPointerUp={endDrag}
            onPointerCancel={endDrag}
          >
            {/* Document Content Backdrop */}
            <div style={{ padding: '5% 6%', pointerEvents: 'none', color: '#334155', fontSize: 11, lineHeight: 1.5 }}>
              <div style={{ borderBottom: '2px solid #00703c', paddingBottom: 6, marginBottom: 10 }}>
                <div style={{ fontWeight: 800, fontSize: 12, color: '#00703c' }}>{envelope.code} · {envelope.category}</div>
                <div style={{ fontWeight: 800, fontSize: 13.5, color: '#0f172a' }}>{envelope.docName}</div>
              </div>
              {currentPage === 1 ? (
                <div style={{ whiteSpace: 'pre-wrap', opacity: 0.78 }}>{(envelope.content || '').slice(0, 620)}</div>
              ) : (
                <div className="muted">Trang {currentPage} — Vùng phụ lục &amp; ký số xác nhận</div>
              )}
            </div>

            {/* Draggable Field Boxes */}
            {pageFields.map(f => {
              const color = colorForRecipient(f.recipientId)
              const isSel = f._cid === selectedId
              const meta = FIELD_TYPES.find(t => t.key === f.fieldType) || FIELD_TYPES[0]
              return (
                <div
                  key={f._cid}
                  onPointerDown={ev => startDrag(ev, f, 'move')}
                  style={{
                    position: 'absolute',
                    left: `${(f.x / A4_W) * 100}%`,
                    top: `${(f.y / A4_H) * 100}%`,
                    width: `${(f.width / A4_W) * 100}%`,
                    height: `${(f.height / A4_H) * 100}%`,
                    border: `2px ${isSel ? 'solid' : 'dashed'} ${color}`,
                    background: `${color}20`,
                    borderRadius: 6,
                    cursor: 'move',
                    userSelect: 'none',
                    touchAction: 'none',
                    padding: 4,
                    display: 'flex',
                    flexDirection: 'column',
                    justifyContent: 'center',
                    alignItems: 'center',
                    textAlign: 'center',
                    zIndex: isSel ? 20 : 10,
                    overflow: 'hidden'
                  }}
                >
                  <span style={{
                    position: 'absolute', top: 1, left: 2, fontSize: 9, fontWeight: 700,
                    background: color, color: '#fff', padding: '0 4px', borderRadius: 3, lineHeight: '14px'
                  }}>
                    {meta.label}
                  </span>
                  <div style={{ fontSize: 10, fontWeight: 700, color: '#0f172a', marginTop: 10, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', maxWidth: '96%' }}>
                    {f.signerName || f.label}
                  </div>
                  <div
                    title="Kéo để đổi kích thước"
                    onPointerDown={ev => startDrag(ev, f, 'resize')}
                    style={{
                      position: 'absolute', right: 0, bottom: 0, width: 12, height: 12,
                      background: color, cursor: 'nwse-resize', borderTopLeftRadius: 3, touchAction: 'none'
                    }}
                  />
                </div>
              )
            })}
          </div>
        </div>

        {/* Field Inspector */}
        <div style={{ minWidth: 0, display: 'flex', flexDirection: 'column', gap: 10 }}>
          <div style={{ fontWeight: 700, fontSize: 13 }}>Thuộc tính Ô ký đang chọn</div>
          {selectedField ? (
            <div className="card" style={{ padding: 12, marginBottom: 0, background: 'var(--surface-subtle)' }}>
              <div style={{ display: 'grid', gap: 8 }}>
                <div>
                  <label>Loại ô</label>
                  <select value={selectedField.fieldType} onChange={e => updateField(selectedField._cid, { fieldType: e.target.value })}>
                    {FIELD_TYPES.map(ft => <option key={ft.key} value={ft.key}>{ft.label}</option>)}
                  </select>
                </div>
                <div>
                  <label>Gán cho Người nhận</label>
                  <select
                    value={selectedField.recipientId}
                    onChange={e => {
                      const rec = recipients.find(r => String(r.recipientId) === e.target.value)
                      updateField(selectedField._cid, {
                        recipientId: e.target.value,
                        signerName: rec?.signerName || '',
                        signerRole: rec?.roleName || ''
                      })
                    }}
                  >
                    {recipients.map(r => (
                      <option key={r.recipientId} value={r.recipientId}>#{r.routingOrder} {r.signerName}</option>
                    ))}
                  </select>
                </div>
                <div>
                  <label>Nhãn hiển thị</label>
                  <input value={selectedField.label} onChange={e => updateField(selectedField._cid, { label: e.target.value })} />
                </div>
                <div style={{ display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: 6 }}>
                  <div>
                    <label>X (pt)</label>
                    <input type="number" value={Math.round(selectedField.x)} onChange={e => updateField(selectedField._cid, { x: Number(e.target.value) })} />
                  </div>
                  <div>
                    <label>Y (pt)</label>
                    <input type="number" value={Math.round(selectedField.y)} onChange={e => updateField(selectedField._cid, { y: Number(e.target.value) })} />
                  </div>
                  <div>
                    <label>Rộng</label>
                    <input type="number" value={Math.round(selectedField.width)} onChange={e => updateField(selectedField._cid, { width: Number(e.target.value) })} />
                  </div>
                  <div>
                    <label>Cao</label>
                    <input type="number" value={Math.round(selectedField.height)} onChange={e => updateField(selectedField._cid, { height: Number(e.target.value) })} />
                  </div>
                </div>
                <div className="row" style={{ justifyContent: 'space-between' }}>
                  <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6, margin: 0 }}>
                    <input type="checkbox" checked={selectedField.required} onChange={e => updateField(selectedField._cid, { required: e.target.checked })} />
                    Bắt buộc
                  </label>
                  <button type="button" className="btn danger xs" onClick={() => removeField(selectedField._cid)}>Xóa ô</button>
                </div>
              </div>
            </div>
          ) : (
            <div className="muted" style={{ fontSize: 12 }}>Chọn hoặc thêm một ô ký để chỉnh tọa độ &amp; người ký.</div>
          )}

          <div style={{ fontWeight: 700, fontSize: 12.5, marginTop: 4 }}>Danh sách ô ký ({fields.length})</div>
          <div style={{ display: 'flex', flexDirection: 'column', gap: 5, maxHeight: 220, overflowY: 'auto' }}>
            {fields.map(f => {
              const c = colorForRecipient(f.recipientId)
              return (
                <button
                  key={f._cid}
                  type="button"
                  onClick={() => { setCurrentPage(f.pageNumber); setSelectedId(f._cid) }}
                  style={{
                    display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 6,
                    padding: '6px 8px', borderRadius: 7, textAlign: 'left', cursor: 'pointer', fontSize: 12,
                    border: f._cid === selectedId ? `1.5px solid ${c}` : '1px solid var(--border)',
                    background: f._cid === selectedId ? `${c}15` : '#fff'
                  }}
                >
                  <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                    <strong>T{f.pageNumber}</strong> · {f.fieldType} · {f.signerName || 'Chưa gán'}
                  </span>
                  <span className="mono muted" style={{ fontSize: 11 }}>({Math.round(f.x)},{Math.round(f.y)})</span>
                </button>
              )
            })}
            {fields.length === 0 && <div className="muted" style={{ fontSize: 12 }}>Chưa có ô chữ ký nào. Bấm nút "+ Chữ ký số" ở trên để đặt.</div>}
          </div>
        </div>
      </div>
    </div>
  )
}
