import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import {
  VinaKpiStrip,
  VinaListToolbar,
  VinaSavedViewsBar,
  VinaFloatingBulkBar,
  VinaAuditDiffDrawer,
  VinaEmptyState,
  VinaSkeletonTable,
} from '../vinacore-ui'

const APP_CODE = 'MiniSign'
const A4_W = 595
const A4_H = 842

const LTV_STATUS_META = {
  ValidLongTerm: { label: 'PAdES-LTV Verified', short: 'Đạt chuẩn LTV', bg: '#dcfce7', color: '#166534', border: '#86efac' },
  PendingLtvSeal: { label: 'Chờ đóng dấu LTV', short: 'Chờ đóng dấu', bg: '#fef3c7', color: '#92400e', border: '#fcd34d' },
  NeedsReverify: { label: 'Cần tái xác thực CRL', short: 'Cần tái xác thực', bg: '#fee2e2', color: '#991b1b', border: '#fca5a5' },
}

const FIELD_TYPES = [
  {
    key: 'Signature',
    label: 'Chữ ký số',
    defaultW: 180,
    defaultH: 70,
    bg: 'rgba(37, 99, 235, 0.13)',
    border: '#2563eb',
    text: '#1e3a8a',
    badgeBg: '#2563eb',
  },
  {
    key: 'CompanyStamp',
    label: 'Con dấu công ty',
    defaultW: 118,
    defaultH: 96,
    bg: 'rgba(220, 38, 38, 0.11)',
    border: '#dc2626',
    text: '#991b1b',
    badgeBg: '#dc2626',
  },
  {
    key: 'SignDate',
    label: 'Ngày ký',
    defaultW: 134,
    defaultH: 38,
    bg: 'rgba(217, 119, 6, 0.14)',
    border: '#d97706',
    text: '#92400e',
    badgeBg: '#d97706',
  },
  {
    key: 'Initial',
    label: 'Chữ ký nháy',
    defaultW: 90,
    defaultH: 44,
    bg: 'rgba(124, 58, 237, 0.13)',
    border: '#7c3aed',
    text: '#5b21b6',
    badgeBg: '#7c3aed',
  },
  {
    key: 'Text',
    label: 'Trường văn bản',
    defaultW: 168,
    defaultH: 34,
    bg: 'rgba(15, 118, 110, 0.12)',
    border: '#0f766e',
    text: '#115e59',
    badgeBg: '#0f766e',
  },
  {
    key: 'TaxStamp',
    label: 'Con dấu Thuế',
    defaultW: 114,
    defaultH: 90,
    bg: 'rgba(185, 28, 28, 0.11)',
    border: '#b91c1c',
    text: '#7f1d1d',
    badgeBg: '#b91c1c',
  },
]

const FIELD_TYPE_MAP = {
  ...Object.fromEntries(FIELD_TYPES.map((t) => [t.key, t])),
  Stamp: FIELD_TYPES[1],
  Date: FIELD_TYPES[2],
}

const SIGNER_ROLE_OPTIONS = [
  'Tổng Giám đốc',
  'Chủ tịch HĐQT',
  'Kế toán trưởng',
  'Pháp chế',
  'Văn thư đóng dấu',
  'Giám đốc CNTT',
  'Giám đốc Nhân sự',
  'Đối tác Bên B',
  'Người lao động',
  'Thư ký HĐQT',
]

const TSA_AUTHORITIES = [
  'VNPT-CA TSA (RFC 3161)',
  'Viettel-CA TSA (RFC 3161)',
  'FPT-CA TSA (RFC 3161)',
  'BKAV-CA TSA (RFC 3161)',
]

const DIFF_FIELD_LABELS = {
  fieldCount: 'Số lượng ô chữ ký',
  ltvStatus: 'Trạng thái chuỗi LTV',
  profileStandard: 'Chuẩn chữ ký điện tử',
  documentSha256: 'Mã băm SHA-256 tài liệu',
  coordinatesSummary: 'Chi tiết tọa độ các ô ký (pt)',
  tsaAuthority: 'Đơn vị cấp dấu thời gian TSA',
  tsaSerialNumber: 'Số serial RFC 3161 TSA',
  tsaTokenHash: 'Mã băm Token TSA',
  ocspStatus: 'Trạng thái OCSP Responder',
  crlSnapshotDateUtc: 'Thời điểm chụp CRL Snapshot',
  complianceRef: 'Căn cứ pháp lý',
  updatedAtUtc: 'Thời điểm cập nhật (UTC)',
}

function fmtDateVi(iso) {
  if (!iso) return '—'
  try {
    return new Date(iso).toLocaleString('vi-VN', {
      day: '2-digit',
      month: '2-digit',
      year: 'numeric',
      hour: '2-digit',
      minute: '2-digit',
    })
  } catch {
    return iso
  }
}

function shortHash(hash, len = 16) {
  if (!hash) return '—'
  if (hash.length <= len + 6) return hash
  return `${hash.slice(0, len)}…${hash.slice(-6)}`
}

function wrapTextLines(text, maxChars = 66) {
  const words = String(text || '').split(/\s+/).filter(Boolean)
  const lines = []
  let line = ''
  for (const w of words) {
    if ((line + ' ' + w).trim().length > maxChars) {
      if (line) lines.push(line)
      line = w
    } else {
      line = (line + ' ' + w).trim()
    }
  }
  if (line) lines.push(line)
  return lines.slice(0, 6)
}

function parseAuditEntries(raw) {
  if (Array.isArray(raw)) return raw
  try {
    const parsed = JSON.parse(raw || '[]')
    return Array.isArray(parsed) ? parsed : []
  } catch {
    return []
  }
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
  try { data = text ? JSON.parse(text) : null } catch { data = { error: text } }
  if (!res.ok) throw new Error(data?.error || data?.message || `Lỗi HTTP ${res.status}`)
  return data
}

export function VisualLtvSignPage() {
  const [envelopes, setEnvelopes] = useState([])
  const [summary, setSummary] = useState({
    total: 0,
    validLongTerm: 0,
    pendingSeal: 0,
    needsReverify: 0,
    totalFields: 0,
    complianceRatePct: 0,
  })
  const [profiles, setProfiles] = useState(['PAdES-LTV', 'XAdES-T'])
  const [loading, setLoading] = useState(true)
  const [flash, setFlash] = useState(null)

  const [q, setQ] = useState('')
  const [statusFilter, setStatusFilter] = useState('all')
  const [profileFilter, setProfileFilter] = useState('all')
  const [selectedIds, setSelectedIds] = useState([])
  const [batchBusy, setBatchBusy] = useState(false)

  // Active envelope studio state
  const [activeId, setActiveId] = useState('')
  const [activeEnvelope, setActiveEnvelope] = useState(null)
  const [fields, setFields] = useState([])
  const [fieldsLoading, setFieldsLoading] = useState(false)
  const [dirtyCoords, setDirtyCoords] = useState(false)
  const [currentPage, setCurrentPage] = useState(1)
  const [selectedFieldId, setSelectedFieldId] = useState('')
  const [snapGrid, setSnapGrid] = useState(true)

  const [sealProfile, setSealProfile] = useState('PAdES-LTV')
  const [sealTsa, setSealTsa] = useState(TSA_AUTHORITIES[0])
  const [saveBusy, setSaveBusy] = useState(false)
  const [sealBusy, setSealBusy] = useState(false)
  const [applyPdfBusy, setApplyPdfBusy] = useState(false)

  const [diffTarget, setDiffTarget] = useState(null)
  const [diffEntries, setDiffEntries] = useState([])

  // Pointer drag / resize refs
  const canvasRef = useRef(null)
  const interactionRef = useRef(null)
  const studioRef = useRef(null)

  const showNotice = useCallback((ok, text) => {
    setFlash({ ok, text })
  }, [])

  const loadEnvelopes = useCallback(async () => {
    setLoading(true)
    try {
      const sp = new URLSearchParams()
      if (q.trim()) sp.set('q', q.trim())
      if (statusFilter && statusFilter !== 'all') sp.set('status', statusFilter)
      if (profileFilter && profileFilter !== 'all') sp.set('profile', profileFilter)
      const qs = sp.toString() ? `?${sp.toString()}` : ''
      const data = await reqJson(`/api/v1/visual-ltv/envelopes${qs}`)
      const list = Array.isArray(data?.items) ? data.items : []
      setEnvelopes(list)
      if (data?.summary) setSummary(data.summary)
      if (Array.isArray(data?.profiles) && data.profiles.length > 0) setProfiles(data.profiles)
      setActiveId((prev) => {
        if (prev && list.some((x) => x.id === prev)) return prev
        return list[0]?.id || ''
      })
    } catch (err) {
      showNotice(false, err?.message || 'Không thể tải danh sách hồ sơ kéo thả chữ ký & LTV.')
    } finally {
      setLoading(false)
    }
  }, [q, statusFilter, profileFilter, showNotice])

  const loadEnvelopeFields = useCallback(async (envId) => {
    if (!envId) {
      setActiveEnvelope(null)
      setFields([])
      return
    }
    setFieldsLoading(true)
    try {
      const data = await reqJson(`/api/v1/visual-ltv/envelopes/${encodeURIComponent(envId)}/fields`)
      const env = data?.envelope || null
      const flds = Array.isArray(data?.fields) ? data.fields : []
      setActiveEnvelope(env)
      setFields(flds)
      setDirtyCoords(false)
      if (env) {
        setSealProfile(env.profileStandard || 'PAdES-LTV')
        setSealTsa(env.tsaAuthority || TSA_AUTHORITIES[0])
        const lastPageWithField = flds.length > 0 ? Math.max(...flds.map((x) => x.page || 1)) : 1
        setCurrentPage(Math.min(env.totalPages || 1, lastPageWithField))
      }
      setSelectedFieldId(flds[0]?.id || '')
    } catch (err) {
      showNotice(false, err?.message || 'Không thể tải danh sách ô chữ ký của hồ sơ.')
    } finally {
      setFieldsLoading(false)
    }
  }, [showNotice])

  useEffect(() => {
    loadEnvelopes()
  }, [loadEnvelopes])

  useEffect(() => {
    if (activeId) loadEnvelopeFields(activeId)
  }, [activeId, loadEnvelopeFields])

  const pageFields = useMemo(
    () => fields.filter((f) => Number(f.page) === Number(currentPage)),
    [fields, currentPage]
  )

  const selectedField = useMemo(
    () => fields.find((f) => f.id === selectedFieldId) || null,
    [fields, selectedFieldId]
  )

  const updateField = useCallback((id, patch) => {
    setFields((prev) => prev.map((f) => {
      if (f.id !== id) return f
      const next = { ...f, ...patch }
      next.width = Math.round(Math.min(360, Math.max(44, Number(next.width) || 120)) * 10) / 10
      next.height = Math.round(Math.min(180, Math.max(24, Number(next.height) || 44)) * 10) / 10
      next.x = Math.round(Math.min(A4_W - next.width, Math.max(0, Number(next.x) || 0)) * 10) / 10
      next.y = Math.round(Math.min(A4_H - next.height, Math.max(0, Number(next.y) || 0)) * 10) / 10
      return next
    }))
    setDirtyCoords(true)
  }, [])

  const addField = (fieldTypeKey) => {
    if (!activeEnvelope) return
    const meta = FIELD_TYPE_MAP[fieldTypeKey] || FIELD_TYPES[0]
    const offset = (pageFields.length % 5) * 18
    const newId = `fld-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`
    const newField = {
      id: newId,
      envelopeId: activeEnvelope.id,
      page: currentPage,
      x: Math.min(A4_W - meta.defaultW, 72 + offset),
      y: Math.min(A4_H - meta.defaultH, 520 + offset),
      width: meta.defaultW,
      height: meta.defaultH,
      signerRole: fieldTypeKey === 'CompanyStamp' ? 'Văn thư đóng dấu' : 'Tổng Giám đốc',
      signerName: fieldTypeKey === 'CompanyStamp' ? 'Văn thư Doanh nghiệp' : 'Lãnh đạo ký số',
      fieldType: meta.key,
      label: meta.label,
      required: true,
    }
    setFields((prev) => [...prev, newField])
    setSelectedFieldId(newId)
    setDirtyCoords(true)
  }

  const removeField = (id) => {
    setFields((prev) => prev.filter((f) => f.id !== id))
    if (selectedFieldId === id) setSelectedFieldId('')
    setDirtyCoords(true)
  }

  // Pointer drag and resize handlers (zero-iframe, mouse + touch)
  const startPointerInteraction = (e, field, mode) => {
    e.preventDefault()
    e.stopPropagation()
    const canvasEl = canvasRef.current
    if (!canvasEl) return
    const rect = canvasEl.getBoundingClientRect()
    if (!rect.width || !rect.height) return

    setSelectedFieldId(field.id)
    interactionRef.current = {
      id: field.id,
      mode, // 'move' | 'resize'
      startClientX: e.clientX,
      startClientY: e.clientY,
      startX: field.x,
      startY: field.y,
      startW: field.width,
      startH: field.height,
      scaleX: A4_W / rect.width,
      scaleY: A4_H / rect.height,
    }
    try { e.currentTarget.setPointerCapture(e.pointerId) } catch { /* ignore */ }
  }

  const handlePointerMove = (e) => {
    const st = interactionRef.current
    if (!st) return
    const dxPt = (e.clientX - st.startClientX) * st.scaleX
    const dyPt = (e.clientY - st.startClientY) * st.scaleY
    const snap = (v) => (snapGrid ? Math.round(v / 2) * 2 : Math.round(v * 10) / 10)

    if (st.mode === 'move') {
      const nextX = Math.min(A4_W - st.startW, Math.max(0, snap(st.startX + dxPt)))
      const nextY = Math.min(A4_H - st.startH, Math.max(0, snap(st.startY + dyPt)))
      setFields((prev) => prev.map((f) => (f.id === st.id ? { ...f, x: nextX, y: nextY } : f)))
      setDirtyCoords(true)
    } else if (st.mode === 'resize') {
      const maxW = Math.min(360, A4_W - st.startX)
      const maxH = Math.min(180, A4_H - st.startY)
      const nextW = Math.min(maxW, Math.max(44, snap(st.startW + dxPt)))
      const nextH = Math.min(maxH, Math.max(24, snap(st.startH + dyPt)))
      setFields((prev) => prev.map((f) => (f.id === st.id ? { ...f, width: nextW, height: nextH } : f)))
      setDirtyCoords(true)
    }
  }

  const endPointerInteraction = () => {
    interactionRef.current = null
  }

  const handleSaveFields = async () => {
    if (!activeEnvelope) return
    setSaveBusy(true)
    try {
      const res = await reqJson(`/api/v1/visual-ltv/envelopes/${encodeURIComponent(activeEnvelope.id)}/fields`, {
        method: 'PUT',
        body: {
          fields: fields.map((f) => ({
            id: f.id,
            page: Number(f.page),
            x: Number(f.x),
            y: Number(f.y),
            width: Number(f.width),
            height: Number(f.height),
            signerRole: f.signerRole,
            signerName: f.signerName,
            fieldType: f.fieldType,
            label: f.label,
            required: Boolean(f.required),
          })),
          note: `Lưu ${fields.length} ô chữ ký trên trình kéo thả trực quan A4`,
        },
      })
      if (res?.envelope) setActiveEnvelope(res.envelope)
      if (Array.isArray(res?.fields)) setFields(res.fields)
      setDirtyCoords(false)
      showNotice(true, res?.message || 'Đã lưu tọa độ các ô chữ ký thành công.')
      await loadEnvelopes()
    } catch (err) {
      showNotice(false, err?.message || 'Lưu tọa độ ô chữ ký thất bại.')
    } finally {
      setSaveBusy(false)
    }
  }

  const handleSealLtv = async (targetEnv = activeEnvelope) => {
    if (!targetEnv) return
    setSealBusy(true)
    try {
      if (targetEnv.id === activeEnvelope?.id && dirtyCoords) {
        await handleSaveFields()
      }
      const res = await reqJson(`/api/v1/visual-ltv/envelopes/${encodeURIComponent(targetEnv.id)}/seal-ltv`, {
        method: 'POST',
        body: {
          profileStandard: targetEnv.id === activeEnvelope?.id ? sealProfile : targetEnv.profileStandard,
          tsaAuthority: targetEnv.id === activeEnvelope?.id ? sealTsa : targetEnv.tsaAuthority,
        },
      })
      if (res?.envelope && targetEnv.id === activeEnvelope?.id) {
        setActiveEnvelope(res.envelope)
      }
      showNotice(true, res?.message || `Đã đóng dấu ${sealProfile} — PAdES-LTV Verified.`)
      await loadEnvelopes()
    } catch (err) {
      showNotice(false, err?.message || 'Đóng dấu TSA + LTV thất bại.')
    } finally {
      setSealBusy(false)
    }
  }

  const handleApplySignedFieldsPdf = async () => {
    if (!activeEnvelope) return
    setApplyPdfBusy(true)
    try {
      if (dirtyCoords) {
        await handleSaveFields()
      }
      const res = await reqJson(`/api/v1/envelopes/${encodeURIComponent(activeEnvelope.id)}/apply-signed-fields`, {
        method: 'POST',
        body: {
          signerName: selectedField?.signerName || 'Lãnh đạo ký số',
          signerRole: selectedField?.signerRole || 'Tổng Giám đốc',
          certSerial: activeEnvelope.certSerial,
          tsaAuthority: sealTsa,
          note: `Ghép ${fields.length} ô DocumentSignatureField vào PDF chuẩn PAdES-LTV`,
        },
      })
      if (res?.envelope) setActiveEnvelope(res.envelope)
      showNotice(true, res?.message || `Đã ghép chữ ký lên PDF (${res?.pdfSizeBytes || 0} bytes).`)
      if (res?.pdfBase64) {
        const raw = atob(res.pdfBase64)
        const bytes = new Uint8Array(raw.length)
        for (let i = 0; i < raw.length; i += 1) bytes[i] = raw.charCodeAt(i)
        const blob = new Blob([bytes], { type: 'application/pdf' })
        const url = URL.createObjectURL(blob)
        const a = document.createElement('a')
        a.href = url
        a.download = `${activeEnvelope.envelopeCode}-signed-fields.pdf`
        document.body.appendChild(a)
        a.click()
        document.body.removeChild(a)
        setTimeout(() => URL.revokeObjectURL(url), 1500)
      }
      await loadEnvelopes()
    } catch (err) {
      showNotice(false, err?.message || 'Ghép chữ ký lên PDF thất bại.')
    } finally {
      setApplyPdfBusy(false)
    }
  }

  const handleBatchVerifyLtv = async (idsToVerify = selectedIds) => {
    const targetIds = idsToVerify.length > 0
      ? idsToVerify
      : envelopes.map((x) => x.id)
    if (targetIds.length === 0) return
    setBatchBusy(true)
    try {
      const res = await reqJson('/api/v1/visual-ltv/envelopes/batch-verify-ltv', {
        method: 'POST',
        body: {
          ids: targetIds,
          note: `Tái xác thực hàng loạt ${targetIds.length} chuỗi LTV theo NĐ 23/2025/NĐ-CP`,
        },
      })
      showNotice(true, res?.message || `Đã tái xác thực thành công ${res?.verifiedCount || 0} chuỗi LTV.`)
      setSelectedIds([])
      await loadEnvelopes()
      if (activeId && targetIds.includes(activeId)) {
        await loadEnvelopeFields(activeId)
      }
    } catch (err) {
      showNotice(false, err?.message || 'Tái xác thực LTV hàng loạt thất bại.')
    } finally {
      setBatchBusy(false)
    }
  }

  const openAuditDrawer = (env) => {
    if (!env) return
    setDiffTarget(env)
    setDiffEntries(parseAuditEntries(env.fieldAuditHistoryJson))
  }

  const toggleSelect = (id) => {
    setSelectedIds((prev) => (prev.includes(id) ? prev.filter((x) => x !== id) : [...prev, id]))
  }

  const allChecked = envelopes.length > 0 && envelopes.every((x) => selectedIds.includes(x.id))
  const toggleSelectAll = () => {
    if (allChecked) setSelectedIds([])
    else setSelectedIds(envelopes.map((x) => x.id))
  }

  const selectNeedsAction = () => {
    const ids = envelopes.filter((x) => x.ltvStatus !== 'ValidLongTerm').map((x) => x.id)
    setSelectedIds(ids)
    if (ids.length === 0) showNotice(true, 'Tất cả hồ sơ hiện tại đều đã đạt chuẩn LTV dài hạn.')
  }

  const kpiItems = useMemo(() => [
    { key: 'all', label: 'Tổng hồ sơ LTV', value: summary.total, tone: 'brand', subtext: `${summary.totalFields} ô chữ ký đã đặt` },
    { key: 'ValidLongTerm', label: 'Đạt chuẩn LTV dài hạn', value: summary.validLongTerm, tone: 'ok', delta: `${summary.complianceRatePct}%`, deltaType: 'up', subtext: 'PAdES-LTV · XAdES-T' },
    { key: 'PendingLtvSeal', label: 'Chờ đóng dấu TSA + LTV', value: summary.pendingSeal, tone: 'warn', subtext: 'Đã đặt tọa độ A4' },
    { key: 'NeedsReverify', label: 'Cần tái xác thực CRL', value: summary.needsReverify, tone: 'danger', subtext: 'Cần làm mới OCSP/CRL' },
  ], [summary])

  const defaultViews = useMemo(() => [
    { id: 'pending-seal', name: 'Chờ đóng dấu TSA + LTV', filters: { status: 'PendingLtvSeal', profile: 'all', q: '' }, count: summary.pendingSeal },
    { id: 'needs-reverify', name: 'Cần tái xác thực CRL', filters: { status: 'NeedsReverify', profile: 'all', q: '' }, count: summary.needsReverify },
    { id: 'valid-pades', name: 'Đạt chuẩn PAdES-LTV', filters: { status: 'ValidLongTerm', profile: 'PAdES-LTV', q: '' } },
    { id: 'xades-xml', name: 'Chuẩn XML XAdES-T', filters: { status: 'all', profile: 'XAdES-T', q: '' } },
  ], [summary])

  const currentFilters = useMemo(
    () => ({ status: statusFilter, profile: profileFilter, q }),
    [statusFilter, profileFilter, q]
  )

  const pageCount = Math.max(1, activeEnvelope?.totalPages || 1)
  const previewLines = useMemo(
    () => wrapTextLines(activeEnvelope?.documentContentPreview || '', 64),
    [activeEnvelope?.documentContentPreview]
  )

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 14, maxWidth: '100%', overflowX: 'hidden' }}>
      {/* Header Banner */}
      <div className="card" style={{ padding: '14px 16px', marginBottom: 0 }}>
        <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 10 }}>
          <div style={{ minWidth: 0, flex: '1 1 320px' }}>
            <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 8 }}>
              <h2 style={{ margin: 0, fontSize: 18, fontWeight: 700 }}>
                Kéo thả Ô Chữ ký Trực quan &amp; Chuỗi Ký số Dài hạn LTV
              </h2>
              <span style={{ padding: '2px 8px', borderRadius: 999, fontSize: 11, fontWeight: 700, background: '#dbeafe', color: '#1d4ed8' }}>
                Luật GDĐT 2023 · NĐ 23/2025/NĐ-CP
              </span>
            </div>
            <div className="muted" style={{ fontSize: 13, marginTop: 4 }}>
              Đặt tọa độ ô chữ ký số, con dấu pháp nhân, ngày ký &amp; chữ ký nháy trực tiếp trên trang A4 (Canvas/SVG không dùng iframe) và đóng dấu thời gian RFC 3161 TSA + bằng chứng thu hồi OCSP/CRL chuẩn PAdES-LTV / XAdES-T.
            </div>
          </div>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
            <button type="button" className="btn ghost sm" onClick={selectNeedsAction}>
              Chọn hồ sơ cần xử lý ({summary.pendingSeal + summary.needsReverify})
            </button>
            <button
              type="button"
              className="btn sm"
              disabled={batchBusy || envelopes.length === 0}
              onClick={() => handleBatchVerifyLtv(selectedIds.length > 0 ? selectedIds : envelopes.map((x) => x.id))}
            >
              {batchBusy ? 'Đang tái xác thực...' : 'Tái xác thực chuỗi LTV'}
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
          <span>{flash.text}</span>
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

      {/* KPI Strip */}
      <VinaKpiStrip
        items={kpiItems}
        activeKey={statusFilter}
        loading={loading && envelopes.length === 0}
        onSelect={(key) => setStatusFilter(String(key))}
      />

      {/* Saved Views Bar */}
      <VinaSavedViewsBar
        appCode={APP_CODE}
        screenKey="visual-ltv"
        apiBaseUrl="/api/v1/saved-views"
        currentFilters={currentFilters}
        defaultViews={defaultViews}
        allLabel="Tất cả hồ sơ LTV"
        onApplyView={(f) => {
          setStatusFilter(f?.status || 'all')
          setProfileFilter(f?.profile || 'all')
          setQ(f?.q || '')
        }}
        onResetFilters={() => {
          setStatusFilter('all')
          setProfileFilter('all')
          setQ('')
        }}
      />

      {/* List Toolbar */}
      <VinaListToolbar
        searchValue={q}
        onSearchChange={setQ}
        searchPlaceholder="Tìm mã hồ sơ, tên văn bản, chứng thư số, mã băm SHA-256, TSA..."
        filters={[
          { key: 'all', label: 'Tất cả', count: summary.total, active: statusFilter === 'all', onClick: () => setStatusFilter('all') },
          { key: 'ValidLongTerm', label: 'Đạt chuẩn LTV', count: summary.validLongTerm, active: statusFilter === 'ValidLongTerm', onClick: () => setStatusFilter('ValidLongTerm') },
          { key: 'PendingLtvSeal', label: 'Chờ đóng dấu', count: summary.pendingSeal, active: statusFilter === 'PendingLtvSeal', onClick: () => setStatusFilter('PendingLtvSeal') },
          { key: 'NeedsReverify', label: 'Cần tái xác thực', count: summary.needsReverify, active: statusFilter === 'NeedsReverify', onClick: () => setStatusFilter('NeedsReverify') },
        ]}
        extra={
          <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 8 }}>
            <select
              aria-label="Lọc theo chuẩn ký số dài hạn"
              value={profileFilter}
              onChange={(e) => setProfileFilter(e.target.value)}
              style={{ padding: '7px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 13, background: '#fff', maxWidth: '100%' }}
            >
              <option value="all">Tất cả chuẩn (PAdES / XAdES)</option>
              {profiles.map((p) => (
                <option key={p} value={p}>{p}</option>
              ))}
            </select>
            <button type="button" className="btn ghost sm" onClick={loadEnvelopes} disabled={loading}>
              Làm mới
            </button>
          </div>
        }
        primaryAction={{
          label: 'Đóng dấu TSA + LTV',
          onClick: () => activeEnvelope && handleSealLtv(activeEnvelope),
        }}
      />

      {/* Envelopes Master Table */}
      <div className="card" style={{ padding: 0, overflow: 'hidden', marginBottom: 0 }}>
        {loading && envelopes.length === 0 ? (
          <div style={{ padding: 14 }}>
            <VinaSkeletonTable rows={5} columns={7} />
          </div>
        ) : envelopes.length === 0 ? (
          <VinaEmptyState
            title="Không tìm thấy hồ sơ ký số LTV phù hợp"
            description="Thử xóa bộ lọc tìm kiếm hoặc chuyển sang chế độ xem Tất cả hồ sơ LTV."
            action={{
              label: 'Đặt lại bộ lọc',
              onClick: () => { setQ(''); setStatusFilter('all'); setProfileFilter('all') },
            }}
          />
        ) : (
          <div style={{ width: '100%', maxWidth: '100%', overflowX: 'auto' }}>
            <table style={{ width: '100%', borderCollapse: 'collapse', fontSize: 13 }}>
              <thead>
                <tr style={{ background: '#f8fafc', borderBottom: '1px solid #e2e8f0', textAlign: 'left' }}>
                  <th style={{ padding: '10px 12px', width: 34 }}>
                    <input
                      type="checkbox"
                      aria-label="Chọn tất cả hồ sơ LTV"
                      checked={allChecked}
                      onChange={toggleSelectAll}
                    />
                  </th>
                  <th style={{ padding: '10px 12px' }}>Hồ sơ &amp; Văn bản</th>
                  <th style={{ padding: '10px 12px' }}>Chuẩn &amp; Ô ký</th>
                  <th style={{ padding: '10px 12px' }}>Trạng thái LTV</th>
                  <th style={{ padding: '10px 12px' }}>Bằng chứng TSA / OCSP / CRL</th>
                  <th style={{ padding: '10px 12px', textAlign: 'right' }}>Thao tác</th>
                </tr>
              </thead>
              <tbody>
                {envelopes.map((env) => {
                  const st = LTV_STATUS_META[env.ltvStatus] || { label: env.ltvStatus, bg: '#f1f5f9', color: '#334155', border: '#cbd5e1' }
                  const isActive = env.id === activeId
                  const checked = selectedIds.includes(env.id)
                  return (
                    <tr
                      key={env.id}
                      onClick={() => setActiveId(env.id)}
                      style={{
                        borderBottom: '1px solid #e2e8f0',
                        background: isActive ? '#eff6ff' : checked ? '#f8fafc' : '#fff',
                        cursor: 'pointer',
                      }}
                    >
                      <td style={{ padding: '10px 12px' }} onClick={(e) => e.stopPropagation()}>
                        <input
                          type="checkbox"
                          aria-label={`Chọn ${env.envelopeCode}`}
                          checked={checked}
                          onChange={() => toggleSelect(env.id)}
                        />
                      </td>
                      <td style={{ padding: '10px 12px', minWidth: 220 }}>
                        <div style={{ display: 'flex', alignItems: 'center', gap: 6, flexWrap: 'wrap' }}>
                          <span style={{ fontWeight: 700, fontFamily: 'monospace', color: '#0f172a' }}>{env.envelopeCode}</span>
                          <span style={{ fontSize: 11, padding: '1px 6px', borderRadius: 6, background: '#f1f5f9', color: '#475569' }}>
                            {env.documentType}
                          </span>
                        </div>
                        <div style={{ fontWeight: 600, color: '#1e293b', marginTop: 2 }}>{env.documentTitle}</div>
                        <div style={{ fontSize: 11, color: '#64748b', marginTop: 2 }}>{env.certSubject}</div>
                      </td>
                      <td style={{ padding: '10px 12px', whiteSpace: 'nowrap' }}>
                        <span style={{
                          display: 'inline-block',
                          padding: '2px 8px',
                          borderRadius: 6,
                          fontSize: 11,
                          fontWeight: 700,
                          fontFamily: 'monospace',
                          background: env.profileStandard === 'XAdES-T' ? '#ede9fe' : '#e0f2fe',
                          color: env.profileStandard === 'XAdES-T' ? '#5b21b6' : '#0369a1',
                        }}>
                          {env.profileStandard}
                        </span>
                        <div style={{ fontSize: 12, color: '#334155', marginTop: 4 }}>
                          <strong>{env.fieldCount}</strong> ô ký · {env.totalPages} trang
                        </div>
                      </td>
                      <td style={{ padding: '10px 12px', whiteSpace: 'nowrap' }}>
                        <span style={{
                          display: 'inline-flex',
                          alignItems: 'center',
                          padding: '3px 9px',
                          borderRadius: 999,
                          fontSize: 11,
                          fontWeight: 700,
                          background: st.bg,
                          color: st.color,
                          border: `1px solid ${st.border}`,
                        }}>
                          {st.label}
                        </span>
                        <div style={{ fontSize: 11, color: '#64748b', marginTop: 3 }}>
                          OCSP: <strong style={{ color: env.ocspStatus === 'Good' ? '#15803d' : '#b45309' }}>{env.ocspStatus}</strong>
                        </div>
                      </td>
                      <td style={{ padding: '10px 12px', minWidth: 210 }}>
                        <div style={{ fontSize: 11, fontFamily: 'monospace', color: '#334155' }} title={env.documentSha256}>
                          SHA-256: {shortHash(env.documentSha256, 12)}
                        </div>
                        <div style={{ fontSize: 11, color: '#475569', marginTop: 2 }}>
                          TSA: {env.tsaAuthority}
                        </div>
                        <div style={{ fontSize: 11, color: '#64748b', marginTop: 2 }}>
                          CRL: {fmtDateVi(env.crlSnapshotDateUtc)}
                        </div>
                      </td>
                      <td style={{ padding: '10px 12px', whiteSpace: 'nowrap', textAlign: 'right' }} onClick={(e) => e.stopPropagation()}>
                        <div style={{ display: 'inline-flex', gap: 6, flexWrap: 'wrap', justifyContent: 'flex-end' }}>
                          <button
                            type="button"
                            className="btn ghost sm"
                            onClick={() => {
                              setActiveId(env.id)
                              studioRef.current?.scrollIntoView({ behavior: 'smooth', block: 'start' })
                            }}
                          >
                            Thiết kế ô ký
                          </button>
                          <button type="button" className="btn ghost sm" onClick={() => openAuditDrawer(env)}>
                            Nhật ký Diff
                          </button>
                          <button
                            type="button"
                            className="btn sm"
                            disabled={sealBusy}
                            onClick={() => handleSealLtv(env)}
                          >
                            Đóng dấu LTV
                          </button>
                        </div>
                      </td>
                    </tr>
                  )
                })}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {/* Interactive Visual A4 Document Canvas Studio */}
      {activeEnvelope && (
        <div
          ref={studioRef}
          style={{
            display: 'grid',
            gridTemplateColumns: 'repeat(auto-fit, minmax(min(100%, 340px), 1fr))',
            gap: 14,
            alignItems: 'start',
            maxWidth: '100%',
          }}
        >
          {/* Left: Interactive A4 Visual Field Placer */}
          <div className="card" style={{ padding: 14, marginBottom: 0, minWidth: 0 }}>
            <div style={{ display: 'flex', flexWrap: 'wrap', justifyContent: 'space-between', alignItems: 'center', gap: 8, marginBottom: 10 }}>
              <div style={{ minWidth: 0 }}>
                <div style={{ fontSize: 11, fontWeight: 700, textTransform: 'uppercase', color: '#2563eb' }}>
                  Trình kéo thả tọa độ trực quan (PDF A4 · 595×842 pt)
                </div>
                <h3 style={{ margin: '2px 0 0', fontSize: 15 }}>
                  {activeEnvelope.envelopeCode} — {activeEnvelope.documentTitle}
                </h3>
              </div>
              {dirtyCoords && (
                <span style={{ padding: '3px 8px', borderRadius: 999, background: '#fef3c7', color: '#92400e', fontSize: 11, fontWeight: 700 }}>
                  Có thay đổi tọa độ chưa lưu
                </span>
              )}
            </div>

            {/* Field Palette */}
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6, marginBottom: 10, padding: '8px 10px', borderRadius: 10, background: '#f8fafc', border: '1px solid #e2e8f0' }}>
              <span style={{ fontSize: 12, fontWeight: 700, color: '#334155', alignSelf: 'center', marginRight: 4 }}>
                Thêm ô ký:
              </span>
              {FIELD_TYPES.map((ft) => (
                <button
                  key={ft.key}
                  type="button"
                  onClick={() => addField(ft.key)}
                  style={{
                    padding: '5px 10px',
                    borderRadius: 8,
                    border: `1px solid ${ft.border}`,
                    background: '#fff',
                    color: ft.text,
                    fontSize: 12,
                    fontWeight: 700,
                    cursor: 'pointer',
                  }}
                >
                  + {ft.label}
                </button>
              ))}
              <label style={{ marginLeft: 'auto', display: 'inline-flex', alignItems: 'center', gap: 5, fontSize: 12, color: '#475569', cursor: 'pointer' }}>
                <input type="checkbox" checked={snapGrid} onChange={(e) => setSnapGrid(e.target.checked)} />
                Bắt lưới 2pt
              </label>
            </div>

            {/* Page Switcher */}
            <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: 8, marginBottom: 10 }}>
              <div style={{ display: 'flex', flexWrap: 'wrap', gap: 6 }}>
                {Array.from({ length: pageCount }, (_, i) => i + 1).map((p) => {
                  const countOnPage = fields.filter((f) => Number(f.page) === p).length
                  const active = p === currentPage
                  return (
                    <button
                      key={p}
                      type="button"
                      onClick={() => setCurrentPage(p)}
                      style={{
                        padding: '5px 10px',
                        borderRadius: 8,
                        border: active ? '1px solid #2563eb' : '1px solid #cbd5e1',
                        background: active ? '#2563eb' : '#fff',
                        color: active ? '#fff' : '#334155',
                        fontSize: 12,
                        fontWeight: 700,
                        cursor: 'pointer',
                      }}
                    >
                      Trang {p} ({countOnPage})
                    </button>
                  )
                })}
              </div>
              <div style={{ fontSize: 12, color: '#64748b' }}>
                Kéo ô để di chuyển · Kéo góc dưới-phải để đổi kích thước
              </div>
            </div>

            {/* A4 Visual Document Sheet (SVG + HTML5 Interactive Overlay, Zero Iframe) */}
            <div style={{ display: 'flex', justifyContent: 'center', background: '#e2e8f0', padding: 12, borderRadius: 12, overflow: 'hidden' }}>
              <div
                ref={canvasRef}
                onClick={() => setSelectedFieldId('')}
                style={{
                  position: 'relative',
                  width: '100%',
                  maxWidth: 595,
                  aspectRatio: `${A4_W} / ${A4_H}`,
                  background: '#ffffff',
                  boxShadow: '0 10px 28px rgba(15, 23, 42, 0.18)',
                  borderRadius: 4,
                  overflow: 'hidden',
                  userSelect: 'none',
                }}
              >
                {/* Crisp Vector SVG A4 Document Representation */}
                <svg
                  viewBox={`0 0 ${A4_W} ${A4_H}`}
                  style={{ width: '100%', height: '100%', display: 'block', pointerEvents: 'none' }}
                  aria-label={`Bản xem trước trang ${currentPage} tài liệu ${activeEnvelope.documentTitle}`}
                >
                  <defs>
                    <pattern id="a4GridPattern" width="24" height="24" patternUnits="userSpaceOnUse">
                      <path d="M 24 0 L 0 0 0 24" fill="none" stroke="#f1f5f9" strokeWidth="1" />
                    </pattern>
                  </defs>
                  <rect x="0" y="0" width={A4_W} height={A4_H} fill="#ffffff" />
                  <rect x="0" y="0" width={A4_W} height={A4_H} fill="url(#a4GridPattern)" />

                  {/* Document Header */}
                  <rect x="36" y="34" width={A4_W - 72} height="68" rx="6" fill="#f8fafc" stroke="#cbd5e1" strokeWidth="1" />
                  <text x={A4_W / 2} y="56" textAnchor="middle" fontSize="11" fontWeight="700" fill="#0f172a">
                    CỘNG HÒA XÃ HỘI CHỦ NGHĨA VIỆT NAM
                  </text>
                  <text x={A4_W / 2} y="72" textAnchor="middle" fontSize="10" fontWeight="600" fill="#475569">
                    Độc lập - Tự do - Hạnh phúc
                  </text>
                  <line x1="230" y1="80" x2="365" y2="80" stroke="#94a3b8" strokeWidth="1" />
                  <text x="48" y="95" fontSize="9" fill="#64748b">
                    Số hồ sơ: {activeEnvelope.envelopeCode}
                  </text>
                  <text x={A4_W - 48} y="95" textAnchor="end" fontSize="9" fill="#64748b">
                    Trang {currentPage} / {pageCount}
                  </text>

                  {/* Document Title */}
                  <text x={A4_W / 2} y="136" textAnchor="middle" fontSize="14" fontWeight="700" fill="#0f172a">
                    {activeEnvelope.documentType.toUpperCase()}
                  </text>
                  <text x={A4_W / 2} y="156" textAnchor="middle" fontSize="11.5" fontWeight="600" fill="#1e293b">
                    {activeEnvelope.documentTitle.slice(0, 62)}
                  </text>
                  {activeEnvelope.documentTitle.length > 62 && (
                    <text x={A4_W / 2} y="172" textAnchor="middle" fontSize="11.5" fontWeight="600" fill="#1e293b">
                      {activeEnvelope.documentTitle.slice(62)}
                    </text>
                  )}

                  {/* Metadata Box */}
                  <rect x="44" y="190" width={A4_W - 88} height="66" rx="5" fill="#f8fafc" stroke="#e2e8f0" strokeWidth="1" />
                  <text x="56" y="210" fontSize="10" fill="#334155">
                    Chủ thể chứng thư số: {activeEnvelope.certSubject}
                  </text>
                  <text x="56" y="227" fontSize="9.5" fill="#475569" fontFamily="monospace">
                    SHA-256: {activeEnvelope.documentSha256.slice(0, 48)}…
                  </text>
                  <text x="56" y="244" fontSize="9.5" fill="#0369a1" fontWeight="600">
                    Chuẩn lưu trữ: {activeEnvelope.profileStandard} · {activeEnvelope.complianceRef}
                  </text>

                  {/* Body Content Lines */}
                  <text x="44" y="284" fontSize="11" fontWeight="700" fill="#0f172a">
                    NỘI DUNG TRÍCH YẾU TÀI LIỆU (TRANG {currentPage}):
                  </text>
                  {previewLines.map((ln, idx) => (
                    <text key={idx} x="44" y={306 + idx * 19} fontSize="10.5" fill="#334155">
                      {ln}
                    </text>
                  ))}

                  {/* Simulated Clause Skeleton Lines */}
                  {[0, 1, 2, 3, 4, 5].map((i) => (
                    <rect
                      key={i}
                      x="44"
                      y={438 + i * 20}
                      width={i % 3 === 2 ? 360 : 506}
                      height="7"
                      rx="3"
                      fill="#e2e8f0"
                    />
                  ))}

                  {/* Signature Zone Guide */}
                  <rect
                    x="40"
                    y="574"
                    width={A4_W - 80}
                    height="226"
                    rx="6"
                    fill="#f8fafc"
                    stroke="#cbd5e1"
                    strokeDasharray="5 4"
                    strokeWidth="1"
                  />
                  <text x="52" y="590" fontSize="9.5" fontWeight="700" fill="#64748b">
                    VÙNG ĐẶT Ô CHỮ KÝ SỐ, CON DẤU PHÁP NHÂN &amp; NGÀY KÝ (KÉO THẢ TỰ DO)
                  </text>

                  {/* LTV Verified Watermark */}
                  {activeEnvelope.ltvStatus === 'ValidLongTerm' && (
                    <g opacity="0.22" transform="translate(298, 420) rotate(-24)">
                      <rect x="-150" y="-26" width="300" height="52" rx="8" fill="none" stroke="#15803d" strokeWidth="3" />
                      <text x="0" y="-2" textAnchor="middle" fontSize="16" fontWeight="800" fill="#15803d">
                        {activeEnvelope.profileStandard} VERIFIED
                      </text>
                      <text x="0" y="16" textAnchor="middle" fontSize="10" fontWeight="700" fill="#15803d">
                        RFC 3161 TSA · OCSP GOOD · NĐ 23/2025
                      </text>
                    </g>
                  )}

                  {/* Footer */}
                  <line x1="40" y1="816" x2={A4_W - 40} y2="816" stroke="#e2e8f0" strokeWidth="1" />
                  <text x="44" y="830" fontSize="8.5" fill="#64748b">
                    MiniSign Visual Coordinate Engine · {activeEnvelope.tsaAuthority}
                  </text>
                  <text x={A4_W - 44} y="830" textAnchor="end" fontSize="8.5" fill="#64748b" fontFamily="monospace">
                    {activeEnvelope.tsaSerialNumber}
                  </text>
                </svg>

                {/* Draggable & Resizable Field Overlays */}
                {!fieldsLoading && pageFields.map((f) => {
                  const meta = FIELD_TYPE_MAP[f.fieldType] || FIELD_TYPES[0]
                  const isSel = f.id === selectedFieldId
                  return (
                    <div
                      key={f.id}
                      role="button"
                      tabIndex={0}
                      aria-label={`${meta.label} - ${f.signerRole}`}
                      onClick={(e) => { e.stopPropagation(); setSelectedFieldId(f.id) }}
                      onPointerDown={(e) => startPointerInteraction(e, f, 'move')}
                      onPointerMove={handlePointerMove}
                      onPointerUp={endPointerInteraction}
                      onPointerCancel={endPointerInteraction}
                      style={{
                        position: 'absolute',
                        left: `${(f.x / A4_W) * 100}%`,
                        top: `${(f.y / A4_H) * 100}%`,
                        width: `${(f.width / A4_W) * 100}%`,
                        height: `${(f.height / A4_H) * 100}%`,
                        background: meta.bg,
                        border: `${isSel ? 2 : 1.5}px ${isSel ? 'solid' : 'dashed'} ${meta.border}`,
                        borderRadius: f.fieldType === 'CompanyStamp' ? 12 : 6,
                        boxShadow: isSel ? '0 0 0 3px rgba(37, 99, 235, 0.25)' : 'none',
                        cursor: 'grab',
                        touchAction: 'none',
                        boxSizing: 'border-box',
                        display: 'flex',
                        flexDirection: 'column',
                        justifyContent: 'center',
                        alignItems: 'center',
                        padding: '2px 4px',
                        overflow: 'hidden',
                        textAlign: 'center',
                        zIndex: isSel ? 20 : 10,
                      }}
                    >
                      <span
                        style={{
                          position: 'absolute',
                          top: 1,
                          left: 2,
                          fontSize: 9,
                          fontWeight: 700,
                          color: '#fff',
                          background: meta.badgeBg,
                          padding: '0px 4px',
                          borderRadius: 4,
                          lineHeight: '14px',
                          maxWidth: '92%',
                          overflow: 'hidden',
                          textOverflow: 'ellipsis',
                          whiteSpace: 'nowrap',
                        }}
                      >
                        {meta.label}
                      </span>

                      {f.fieldType === 'CompanyStamp' || f.fieldType === 'Stamp' || f.fieldType === 'TaxStamp' ? (
                        <div style={{
                          width: '58%',
                          maxWidth: 54,
                          aspectRatio: '1 / 1',
                          borderRadius: '50%',
                          border: '2px double #dc2626',
                          display: 'grid',
                          placeItems: 'center',
                          fontSize: 8,
                          fontWeight: 800,
                          color: '#b91c1c',
                          marginTop: 8,
                          lineHeight: 1.1,
                        }}>
                          CON DẤU
                        </div>
                      ) : (
                        <div style={{ marginTop: 10, width: '100%', overflow: 'hidden' }}>
                          <div style={{ fontSize: 10, fontWeight: 700, color: meta.text, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                            {f.signerRole}
                          </div>
                          <div style={{ fontSize: 9, color: '#334155', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                            {f.label}
                          </div>
                        </div>
                      )}

                      {isSel && (
                        <span
                          style={{
                            position: 'absolute',
                            bottom: 1,
                            left: 2,
                            fontSize: 8,
                            fontFamily: 'monospace',
                            background: 'rgba(15, 23, 42, 0.8)',
                            color: '#fff',
                            padding: '0 3px',
                            borderRadius: 3,
                          }}
                        >
                          {Math.round(f.x)},{Math.round(f.y)} · {Math.round(f.width)}×{Math.round(f.height)}
                        </span>
                      )}

                      {/* Resize handle */}
                      <div
                        title="Kéo để thay đổi kích thước ô ký"
                        onPointerDown={(e) => startPointerInteraction(e, f, 'resize')}
                        onPointerMove={handlePointerMove}
                        onPointerUp={endPointerInteraction}
                        onPointerCancel={endPointerInteraction}
                        style={{
                          position: 'absolute',
                          right: 0,
                          bottom: 0,
                          width: 14,
                          height: 14,
                          background: meta.border,
                          borderTopLeftRadius: 4,
                          cursor: 'nwse-resize',
                          touchAction: 'none',
                        }}
                      />
                    </div>
                  )
                })}
              </div>
            </div>
          </div>

          {/* Right: Field Properties + LTV Cryptographic Sealing Panel */}
          <div style={{ display: 'flex', flexDirection: 'column', gap: 14, minWidth: 0 }}>
            {/* Action & Field Properties Card */}
            <div className="card" style={{ padding: 14, marginBottom: 0 }}>
              <div style={{ display: 'flex', flexWrap: 'wrap', justifyContent: 'space-between', alignItems: 'center', gap: 8, marginBottom: 10 }}>
                <h3 style={{ margin: 0, fontSize: 15 }}>Thuộc tính Ô ký &amp; Lưu Tọa độ</h3>
                <button
                  type="button"
                  className="btn sm"
                  disabled={saveBusy}
                  onClick={handleSaveFields}
                >
                  {saveBusy ? 'Đang lưu...' : 'Lưu tọa độ'}
                </button>
              </div>

              {selectedField ? (
                <div style={{ display: 'grid', gap: 10 }}>
                  <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(140px, 1fr))', gap: 8 }}>
                    <div>
                      <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 3 }}>Loại ô chữ ký</label>
                      <select
                        value={selectedField.fieldType}
                        onChange={(e) => updateField(selectedField.id, { fieldType: e.target.value })}
                        style={{ width: '100%', boxSizing: 'border-box', padding: '6px 8px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 12 }}
                      >
                        {FIELD_TYPES.map((ft) => (
                          <option key={ft.key} value={ft.key}>{ft.label}</option>
                        ))}
                      </select>
                    </div>
                    <div>
                      <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 3 }}>Vai trò người ký</label>
                      <select
                        value={SIGNER_ROLE_OPTIONS.includes(selectedField.signerRole) ? selectedField.signerRole : '__custom'}
                        onChange={(e) => {
                          if (e.target.value !== '__custom') updateField(selectedField.id, { signerRole: e.target.value })
                        }}
                        style={{ width: '100%', boxSizing: 'border-box', padding: '6px 8px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 12 }}
                      >
                        {SIGNER_ROLE_OPTIONS.map((r) => (
                          <option key={r} value={r}>{r}</option>
                        ))}
                        {!SIGNER_ROLE_OPTIONS.includes(selectedField.signerRole) && (
                          <option value="__custom">{selectedField.signerRole}</option>
                        )}
                      </select>
                    </div>
                  </div>

                  <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(140px, 1fr))', gap: 8 }}>
                    <div>
                      <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 3 }}>Họ tên người ký</label>
                      <input
                        type="text"
                        value={selectedField.signerName || ''}
                        onChange={(e) => updateField(selectedField.id, { signerName: e.target.value })}
                        style={{ width: '100%', boxSizing: 'border-box', padding: '6px 8px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 12 }}
                      />
                    </div>
                    <div>
                      <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 3 }}>Nhãn hiển thị</label>
                      <input
                        type="text"
                        value={selectedField.label || ''}
                        onChange={(e) => updateField(selectedField.id, { label: e.target.value })}
                        style={{ width: '100%', boxSizing: 'border-box', padding: '6px 8px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 12 }}
                      />
                    </div>
                  </div>

                  <div style={{ display: 'grid', gridTemplateColumns: 'repeat(5, minmax(0, 1fr))', gap: 6 }}>
                    <div>
                      <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 2 }}>Trang</label>
                      <input
                        type="number"
                        min={1}
                        max={pageCount}
                        value={selectedField.page}
                        onChange={(e) => {
                          const p = Math.min(pageCount, Math.max(1, Number(e.target.value) || 1))
                          updateField(selectedField.id, { page: p })
                          setCurrentPage(p)
                        }}
                        style={{ width: '100%', boxSizing: 'border-box', padding: '5px 6px', borderRadius: 6, border: '1px solid #cbd5e1', fontSize: 12 }}
                      />
                    </div>
                    <div>
                      <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 2 }}>X (pt)</label>
                      <input
                        type="number"
                        value={Math.round(selectedField.x)}
                        onChange={(e) => updateField(selectedField.id, { x: Number(e.target.value) })}
                        style={{ width: '100%', boxSizing: 'border-box', padding: '5px 6px', borderRadius: 6, border: '1px solid #cbd5e1', fontSize: 12 }}
                      />
                    </div>
                    <div>
                      <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 2 }}>Y (pt)</label>
                      <input
                        type="number"
                        value={Math.round(selectedField.y)}
                        onChange={(e) => updateField(selectedField.id, { y: Number(e.target.value) })}
                        style={{ width: '100%', boxSizing: 'border-box', padding: '5px 6px', borderRadius: 6, border: '1px solid #cbd5e1', fontSize: 12 }}
                      />
                    </div>
                    <div>
                      <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 2 }}>Rộng</label>
                      <input
                        type="number"
                        value={Math.round(selectedField.width)}
                        onChange={(e) => updateField(selectedField.id, { width: Number(e.target.value) })}
                        style={{ width: '100%', boxSizing: 'border-box', padding: '5px 6px', borderRadius: 6, border: '1px solid #cbd5e1', fontSize: 12 }}
                      />
                    </div>
                    <div>
                      <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 2 }}>Cao</label>
                      <input
                        type="number"
                        value={Math.round(selectedField.height)}
                        onChange={(e) => updateField(selectedField.id, { height: Number(e.target.value) })}
                        style={{ width: '100%', boxSizing: 'border-box', padding: '5px 6px', borderRadius: 6, border: '1px solid #cbd5e1', fontSize: 12 }}
                      />
                    </div>
                  </div>

                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 8 }}>
                    <label style={{ display: 'inline-flex', alignItems: 'center', gap: 6, fontSize: 12 }}>
                      <input
                        type="checkbox"
                        checked={Boolean(selectedField.required)}
                        onChange={(e) => updateField(selectedField.id, { required: e.target.checked })}
                      />
                      Bắt buộc ký trước khi niêm phong LTV
                    </label>
                    <button type="button" className="btn danger sm" onClick={() => removeField(selectedField.id)}>
                      Xóa ô ký
                    </button>
                  </div>
                  <div style={{ fontSize: 11, fontFamily: 'monospace', color: '#475569', background: '#f8fafc', padding: '5px 8px', borderRadius: 6, border: '1px solid #e2e8f0' }}>
                    Tỷ lệ PDF (0..1): PageNo={selectedField.page} · X={(Number(selectedField.x) / A4_W).toFixed(3)} · Y={(Number(selectedField.y) / A4_H).toFixed(3)} · W={(Number(selectedField.width) / A4_W).toFixed(3)} · H={(Number(selectedField.height) / A4_H).toFixed(3)}
                  </div>
                </div>
              ) : (
                <div className="muted" style={{ fontSize: 12, padding: '8px 0' }}>
                  Nhấp vào một ô chữ ký trên trang A4 hoặc chọn từ danh sách bên dưới để chỉnh tọa độ, vai trò người ký và kích thước.
                </div>
              )}

              {/* Compact Field List */}
              <div style={{ marginTop: 12, borderTop: '1px solid #e2e8f0', paddingTop: 10 }}>
                <div style={{ fontSize: 12, fontWeight: 700, marginBottom: 6 }}>
                  Danh sách ô ký trong hồ sơ ({fields.length})
                </div>
                <div style={{ display: 'flex', flexDirection: 'column', gap: 5, maxHeight: 165, overflowY: 'auto' }}>
                  {fields.map((f) => {
                    const meta = FIELD_TYPE_MAP[f.fieldType] || FIELD_TYPES[0]
                    const isSel = f.id === selectedFieldId
                    return (
                      <button
                        key={f.id}
                        type="button"
                        onClick={() => { setCurrentPage(f.page); setSelectedFieldId(f.id) }}
                        style={{
                          display: 'flex',
                          justifyContent: 'space-between',
                          alignItems: 'center',
                          gap: 8,
                          padding: '6px 8px',
                          borderRadius: 8,
                          border: isSel ? `1px solid ${meta.border}` : '1px solid #e2e8f0',
                          background: isSel ? meta.bg : '#f8fafc',
                          cursor: 'pointer',
                          textAlign: 'left',
                          fontSize: 12,
                        }}
                      >
                        <span style={{ overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                          <strong>T{f.page}</strong> · {meta.label} — {f.signerRole}
                        </span>
                        <span style={{ fontFamily: 'monospace', fontSize: 11, color: '#475569', whiteSpace: 'nowrap' }}>
                          ({Math.round(f.x)}, {Math.round(f.y)})
                        </span>
                      </button>
                    )
                  })}
                </div>
              </div>
            </div>

            {/* Cryptographic LTV Evidence Chain & Seal Panel */}
            <div className="card" style={{ padding: 14, marginBottom: 0 }}>
              <div style={{ display: 'flex', flexWrap: 'wrap', justifyContent: 'space-between', alignItems: 'center', gap: 8, marginBottom: 10 }}>
                <div>
                  <div style={{ fontSize: 11, fontWeight: 700, textTransform: 'uppercase', color: '#15803d' }}>
                    Chuỗi Bằng chứng Pháp lý Dài hạn
                  </div>
                  <h3 style={{ margin: '2px 0 0', fontSize: 15 }}>XAdES-T / PAdES-LTV (TSA + OCSP/CRL)</h3>
                </div>
                <button type="button" className="btn ghost sm" onClick={() => openAuditDrawer(activeEnvelope)}>
                  Đối chiếu Diff
                </button>
              </div>

              <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))', gap: 8, marginBottom: 10 }}>
                <div>
                  <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 3 }}>Chuẩn đóng dấu</label>
                  <select
                    value={sealProfile}
                    onChange={(e) => setSealProfile(e.target.value)}
                    style={{ width: '100%', boxSizing: 'border-box', padding: '6px 8px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 12 }}
                  >
                    <option value="PAdES-LTV">PAdES-LTV (PDF Dài hạn)</option>
                    <option value="XAdES-T">XAdES-T (XML + TSA)</option>
                  </select>
                </div>
                <div>
                  <label style={{ display: 'block', fontSize: 11, fontWeight: 700, marginBottom: 3 }}>Tổ chức cấp dấu TSA (RFC 3161)</label>
                  <select
                    value={sealTsa}
                    onChange={(e) => setSealTsa(e.target.value)}
                    style={{ width: '100%', boxSizing: 'border-box', padding: '6px 8px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 12 }}
                  >
                    {TSA_AUTHORITIES.map((t) => (
                      <option key={t} value={t}>{t}</option>
                    ))}
                  </select>
                </div>
              </div>

              <div style={{ display: 'flex', flexDirection: 'column', gap: 8, marginBottom: 12 }}>
                <button
                  type="button"
                  className="btn"
                  disabled={sealBusy}
                  onClick={() => handleSealLtv(activeEnvelope)}
                  style={{ width: '100%', justifyContent: 'center' }}
                >
                  {sealBusy ? 'Đang đóng dấu mật mã học...' : 'Đóng dấu TSA + LTV (NĐ 23/2025)'}
                </button>
                <button
                  type="button"
                  className="btn ghost sm"
                  disabled={applyPdfBusy}
                  onClick={handleApplySignedFieldsPdf}
                  style={{ width: '100%', justifyContent: 'center' }}
                >
                  {applyPdfBusy ? 'Đang ghép chữ ký vào PDF...' : 'Ghép chữ ký lên PDF & Tải về (apply-signed-fields)'}
                </button>
              </div>

              <div style={{ display: 'grid', gap: 8, fontSize: 12, background: '#f8fafc', padding: 10, borderRadius: 10, border: '1px solid #e2e8f0' }}>
                <div>
                  <div style={{ fontSize: 11, color: '#64748b' }}>Mã băm SHA-256 Tài liệu + Tọa độ</div>
                  <div style={{ fontFamily: 'monospace', fontSize: 11, wordBreak: 'break-all', color: '#0f172a', fontWeight: 600 }}>
                    {activeEnvelope.documentSha256}
                  </div>
                </div>
                <div>
                  <div style={{ fontSize: 11, color: '#64748b' }}>Token Dấu thời gian RFC 3161 ({activeEnvelope.tsaSerialNumber})</div>
                  <div style={{ fontFamily: 'monospace', fontSize: 11, wordBreak: 'break-all', color: '#1e3a8a' }}>
                    {activeEnvelope.tsaTokenHash}
                  </div>
                  <div style={{ fontSize: 11, color: '#475569' }}>Thời điểm TSA: {fmtDateVi(activeEnvelope.tsaTimestampUtc)}</div>
                </div>
                <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(140px, 1fr))', gap: 8 }}>
                  <div style={{ background: '#fff', padding: 8, borderRadius: 8, border: '1px solid #e2e8f0' }}>
                    <div style={{ fontSize: 11, color: '#64748b' }}>Phản hồi OCSP</div>
                    <div style={{ fontWeight: 700, color: activeEnvelope.ocspStatus === 'Good' ? '#15803d' : '#b45309' }}>
                      {activeEnvelope.ocspStatus === 'Good' ? '✓ Good (Hợp lệ)' : activeEnvelope.ocspStatus}
                    </div>
                    <div style={{ fontSize: 10, color: '#64748b', wordBreak: 'break-all' }}>{activeEnvelope.ocspResponderUrl}</div>
                  </div>
                  <div style={{ background: '#fff', padding: 8, borderRadius: 8, border: '1px solid #e2e8f0' }}>
                    <div style={{ fontSize: 11, color: '#64748b' }}>CRL Snapshot ({activeEnvelope.crlIssuer})</div>
                    <div style={{ fontWeight: 700, color: '#0f172a' }}>{fmtDateVi(activeEnvelope.crlSnapshotDateUtc)}</div>
                    <div style={{ fontSize: 10, color: '#64748b' }}>Kế tiếp: {fmtDateVi(activeEnvelope.crlNextUpdateUtc)}</div>
                  </div>
                </div>
                <div style={{ fontSize: 11, color: '#166534', fontWeight: 700, paddingTop: 4, borderTop: '1px dashed #cbd5e1' }}>
                  Căn cứ pháp lý: {activeEnvelope.complianceRef}
                </div>
              </div>
            </div>
          </div>
        </div>
      )}

      {/* Floating Bulk Action Bar */}
      <VinaFloatingBulkBar
        selectedCount={selectedIds.length}
        totalCount={envelopes.length}
        unitLabel="hồ sơ LTV"
        onClearSelection={() => setSelectedIds([])}
        onSelectAll={() => setSelectedIds(envelopes.map((x) => x.id))}
        actions={[
          {
            key: 'batch-verify-ltv',
            label: 'Tái xác thực chuỗi LTV hàng loạt',
            loadingLabel: 'Đang xác thực...',
            variant: 'primary',
            loading: batchBusy,
            onClick: () => handleBatchVerifyLtv(selectedIds),
          },
          {
            key: 'select-pending',
            label: 'Chọn hồ sơ cần xử lý',
            onClick: selectNeedsAction,
          },
        ]}
      />

      {/* Audit Diff Drawer */}
      <VinaAuditDiffDrawer
        open={Boolean(diffTarget)}
        onClose={() => setDiffTarget(null)}
        title={diffTarget ? `Nhật ký Tọa độ & LTV · ${diffTarget.envelopeCode}` : 'Nhật ký Đối chiếu LTV'}
        subtitle={diffTarget ? `${diffTarget.documentTitle} (${diffTarget.profileStandard})` : ''}
        entries={diffEntries}
        fieldLabels={DIFF_FIELD_LABELS}
        initialChangedOnly={false}
      />
    </div>
  )
}

export default VisualLtvSignPage
