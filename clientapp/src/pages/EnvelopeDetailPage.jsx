import React, { useEffect, useMemo, useState } from 'react'
import { useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { api, fmtDateTime } from '../api'
import { Badge, Field, Flash, Icon, QrImg } from '../components/Ui'
import { SignaturePad } from '../components/SignaturePad'
import { SigningOrderStepper } from '../components/SigningOrderStepper'
import { PdfFieldPlacer } from '../components/PdfFieldPlacer'
import { useVinaPageExport } from '../vinacore-ui/index.js'

export function EnvelopeDetailPage() {
  const { id } = useParams()
  const [sp] = useSearchParams()
  const nav = useNavigate()
  const isNewMode = !id || id === 'new'
  const editMode = isNewMode || sp.get('edit') === '1'

  const [e, setE] = useState(null)
  const [certs, setCerts] = useState([])
  const [contacts, setContacts] = useState([])
  const [logs, setLogs] = useState([])
  const [tsaStamps, setTsaStamps] = useState([])
  const [tab, setTab] = useState('signing')
  const [authMode, setAuthMode] = useState('otp')
  const [otp, setOtp] = useState('')
  const [confirmPin, setConfirmPin] = useState('')
  const [certId, setCertId] = useState('')
  const [usbStatus, setUsbStatus] = useState(null)
  const [usbCertInfo, setUsbCertInfo] = useState(null)
  const [handwrittenSig, setHandwrittenSig] = useState('')
  const [showSigPad, setShowSigPad] = useState(false)
  const [rejectReason, setRejectReason] = useState('')
  const [showReject, setShowReject] = useState(false)
  const [verifyRes, setVerifyRes] = useState(null)
  const [tsaBusy, setTsaBusy] = useState(false)
  const [msg, setMsg] = useState(null)
  const [err, setErr] = useState('')

  // Form state for /envelopes/new or edit mode
  const [docName, setDocName] = useState('HopDong_CungUng_2026.pdf')
  const [category, setCategory] = useState('Hợp đồng')
  const [routingMode, setRoutingMode] = useState('Sequential')
  const [slaHours, setSlaHours] = useState(72)
  const [content, setContent] = useState('Hợp đồng cung ứng dịch vụ ký số & xác thực điện tử doanh nghiệp năm 2026.')
  const [signers, setSigners] = useState([])
  const [saving, setSaving] = useState(false)

  const flash = (ok, text) => {
    setMsg({ ok, text })
    setTimeout(() => setMsg(cur => (cur?.text === text ? null : cur)), 5000)
  }

  const load = async () => {
    try {
      setErr('')
      const [rc, rct] = await Promise.all([
        api.certs(),
        api.contacts().catch(() => ({ data: [] }))
      ])
      const allCerts = rc.data || []
      const usable = allCerts.filter(c => c.usable)
      const contactList = rct.data?.items || rct.data || []
      setCerts(usable)
      setContacts(contactList)

      if (isNewMode) {
        setE(null)
        setSigners(prev => prev.length ? prev : [
          { signerName: 'Lê Quang Minh', signerEmail: 'minh.lq@vietnhattrade.vn', role: 'Approver', routingOrder: 1, roleName: 'Giám đốc', certificateId: String(usable[0]?.id || '') },
          { signerName: 'Trần Bảo Ngọc', signerEmail: 'ngoc.tb@vietnhattrade.vn', role: 'Signer', routingOrder: 2, roleName: 'Kế toán trưởng', certificateId: String(usable[1]?.id || usable[0]?.id || '') }
        ])
        return
      }

      const [re, rLogs, rTsa] = await Promise.all([
        api.envelope(id),
        api.signlogs().catch(() => ({ data: [] })),
        api.signgateTsaStamps({ page: 1, pageSize: 50 }).catch(() => ({ data: [] }))
      ])
      const env = re.data
      setE(env)
      const act = (env.signers || []).find(s => s.status === 1)
      if (act) setCertId(prev => prev || String(act.certificateId))

      const allLogs = rLogs.data?.items || rLogs.data || []
      setLogs(allLogs.filter(l => l.envelopeCode === env.code || l.docName === env.docName))

      const allTsa = rTsa.data?.items || rTsa.data || []
      setTsaStamps(allTsa.filter(t =>
        (env.contentHash && String(t.hashHex || t.documentHash || t.hash || '').toLowerCase() === String(env.contentHash).toLowerCase()) ||
        (env.code && String(t.requestCode || t.documentName || t.refCode || '').includes(env.code)) ||
        (env.docName && String(t.documentName || '').includes(env.docName))
      ))

      if (editMode) {
        setDocName(env.docName || '')
        setCategory(env.category || 'Hợp đồng')
        setRoutingMode(env.routingMode || 'Sequential')
        setSlaHours(env.slaHours || 72)
        setContent(env.content || '')
        setSigners((env.signers || []).map((s, idx) => ({
          signerName: s.signerName,
          signerEmail: s.signerEmail,
          role: s.role || 'Signer',
          routingOrder: s.routingOrder || s.stepOrder || (idx + 1),
          roleName: s.roleName || 'Người ký',
          certificateId: String(s.certificateId)
        })))
      }
    } catch (ex) {
      setErr(ex.message || 'Không tải được hồ sơ trình ký.')
    }
  }

  useEffect(() => { load() }, [id, editMode])

  useVinaPageExport({
    title: isNewMode ? 'Tạo Hồ sơ Trình ký mới' : (e ? `Hồ sơ ${e.code} — ${e.docName}` : 'Chi tiết Hồ sơ Trình ký'),
    onExportExcel: e ? () => api.exportTableExcel({
      title: `Hồ sơ Trình ký ${e.code} — ${e.docName}`,
      fileName: `minisign-${e.code}.xlsx`,
      headers: ['Bước', 'Người ký', 'Vai trò', 'Email', 'Serial CTS', 'Trạng thái', 'Nhắc ký', 'Thời gian ký'],
      rows: (e.signers || []).map(s => [`#${s.stepOrder}`, s.signerName, s.roleName, s.signerEmail || '', s.certSerial || '', s.statusText, s.reminderCount || 0, s.signedAt ? fmtDateTime(s.signedAt) : '—'])
    }) : undefined,
    onExportPdf: e ? () => api.exportEnvelopeCertificatePdf(e.id) : undefined
  }, [e, isNewMode])

  // --- New / Edit Mode Helpers ---
  const updateSigner = (idx, patch) => setSigners(prev => prev.map((s, i) => i === idx ? { ...s, ...patch } : s))
  const addSigner = () => setSigners(prev => [...prev, { signerName: '', signerEmail: '', role: 'Signer', routingOrder: prev.length + 1, roleName: `Người ký #${prev.length + 1}`, certificateId: String(certs[0]?.id || '') }])
  const removeSigner = (idx) => setSigners(prev => prev.length > 1 ? prev.filter((_, i) => i !== idx) : prev)
  const pickContact = (idx, contactId) => {
    const c = contacts.find(x => String(x.id) === String(contactId))
    if (!c) return
    updateSigner(idx, {
      signerName: c.fullName,
      signerEmail: c.email,
      roleName: c.jobTitle || c.contactGroup,
      certificateId: String(c.defaultCertificateId || certs[0]?.id || '')
    })
  }

  const saveEnvelope = async (isDraft) => {
    setSaving(true)
    try {
      const payload = {
        docName,
        category,
        routingMode,
        slaHours: Number(slaHours || 72),
        content,
        isDraft,
        signers: signers.map((s, idx) => ({
          ...s,
          role: s.role || 'Signer',
          routingOrder: Number(s.routingOrder || (idx + 1)),
          certificateId: Number(s.certificateId)
        }))
      }
      if (!isNewMode && e) {
        await api.updateEnvelope(e.id, payload)
        flash(true, 'Đã cập nhật hồ sơ trình ký.')
        nav(`/envelopes/${e.id}`, { replace: true })
      } else {
        const res = await api.createEnvelope(payload)
        const newId = res.data?.id || res.data?.envelope?.id
        flash(true, isDraft ? 'Đã lưu bản nháp hồ sơ trình ký.' : 'Đã phát hành hồ sơ trình ký.')
        if (newId) nav(`/envelopes/${newId}`, { replace: true })
        else nav('/envelopes')
      }
    } catch (ex) {
      flash(false, ex.message)
    } finally {
      setSaving(false)
    }
  }

  // --- Detail Signing Actions ---
  const activeSigner = e?.signers?.find(s => s.status === 1)

  const doSendOtp = async () => {
    try {
      const r = await api.sendEnvelopeOtp(e.id, activeSigner.id)
      const dest = r.data.maskedEmail ? ` tới ${r.data.maskedEmail}` : ''
      flash(true, `${r.data.msg}${dest}.`)
      await load()
    } catch (ex) { flash(false, ex.message) }
  }

  const doRemind = async () => {
    try {
      const r = await api.remindEnvelope(e.id)
      flash(true, r.data.msg)
      await load()
    } catch (ex) { flash(false, ex.message) }
  }

  const doPublish = async () => {
    try {
      const r = await api.publishEnvelope(e.id)
      flash(true, r.data.msg)
      await load()
    } catch (ex) { flash(false, ex.message) }
  }

  const doSign = async () => {
    try {
      const body = authMode === 'otp'
        ? { otp: otp.trim(), handwrittenSignature: handwrittenSig || undefined }
        : { authMode: 'cert', certificateId: Number(certId || activeSigner.certificateId), confirmPin: confirmPin.trim(), handwrittenSignature: handwrittenSig || undefined }
      const r = await api.signEnvelopeStep(e.id, activeSigner.id, body)
      flash(true, r.data.msg)
      setOtp('')
      setConfirmPin('')
      await load()
    } catch (ex) { flash(false, ex.message) }
  }

  const doCheckUsb = async () => {
    try {
      const r1 = await api.usbCheckApp({ networkID: 'DEMO', solutionCode: 'QCONTRACT' })
      setUsbStatus(r1.data)
      const targetCertId = Number(certId || activeSigner?.certificateId) || null
      const r2 = await api.usbReadCert({ certificateId: targetCertId })
      setUsbCertInfo(r2.data)
      flash(true, 'Đã kết nối USB Token PKCS#11 Bridge & đọc chứng thư số.')
    } catch (ex) { flash(false, ex.message) }
  }

  const doReject = async () => {
    try {
      const r = await api.rejectEnvelopeStep(e.id, activeSigner.id, rejectReason || 'Từ chối phê duyệt hồ sơ')
      flash(true, r.data.msg)
      setShowReject(false)
      await load()
    } catch (ex) { flash(false, ex.message) }
  }

  const doStampTsa = async () => {
    if (!e) return
    setTsaBusy(true)
    try {
      const r = await api.signgateTsaStamp({
        hashHex: e.contentHash,
        requestCode: e.code
      })
      flash(true, r.data?.msg || 'Đã đóng dấu thời gian RFC-3161 TSA thành công.')
      await load()
    } catch (ex) { flash(false, ex.message) }
    finally { setTsaBusy(false) }
  }

  const doVerifyIntegrity = async () => {
    if (!e) return
    try {
      const r = await api.verifyPublic({ envelopeCode: e.code, documentHash: e.contentHash, content: e.content })
      setVerifyRes(r.data)
      flash(true, 'Đã hoàn tất đối chiếu toàn vẹn mã băm & chữ ký số.')
    } catch (ex) { flash(false, ex.message) }
  }

  const doExpireCheck = async () => {
    try {
      const r = await api.expireOverdue()
      flash(true, r.data.msg)
      await load()
    } catch (ex) { flash(false, ex.message) }
  }

  // ===================== CREATE / EDIT FULL-PAGE STUDIO =====================
  if (editMode) {
    return (
      <>
        <Flash msg={msg} />
        <div className="card">
          <div className="card-header">
            <div>
              <div className="row" style={{ gap: 8, marginBottom: 6 }}>
                <button type="button" className="btn ghost xs" onClick={() => nav(e ? `/envelopes/${e.id}` : '/envelopes')}>
                  ← {e ? `Quay lại ${e.code}` : 'Danh sách Hồ sơ Trình ký'}
                </button>
                <span className="badge primary">{isNewMode ? 'Tạo mới toàn trang' : `Chỉnh sửa ${e?.code}`}</span>
              </div>
              <h1 className="card-title" style={{ fontSize: 19 }}>
                {isNewMode ? 'Khởi tạo Hồ sơ Trình ký Đa bước (1..N Người ký)' : `Chỉnh sửa Hồ sơ ${e?.code}`}
              </h1>
              <div className="muted">Thiết lập nội dung văn bản, chế độ định tuyến Sequential/Parallel, hạn SLA và chuỗi chứng thư số RSA</div>
            </div>
            <div className="row">
              <button type="button" className="btn gray sm" onClick={() => nav(e ? `/envelopes/${e.id}` : '/envelopes')}>Hủy</button>
              {isNewMode && <button type="button" className="btn ghost sm" disabled={saving} onClick={() => saveEnvelope(true)}>Lưu Nháp (Draft)</button>}
              <button type="button" className="btn sm" disabled={saving} onClick={() => saveEnvelope(false)}>
                <Icon name="send" size={14} /> {saving ? 'Đang lưu...' : (isNewMode ? 'Phát hành trình ký' : 'Lưu cập nhật')}
              </button>
            </div>
          </div>
        </div>

        <div className="env-create-grid">
          {/* Live Document Sheet Preview */}
          <div className="card" style={{ position: 'sticky', top: 72 }}>
            <div className="card-header">
              <h2 className="card-title">Bản xem trước Tài liệu &amp; Luồng ký</h2>
              <Badge text={routingMode} css={routingMode === 'Parallel' ? 'info' : 'primary'} />
            </div>
            <div style={{ background: '#ffffff', border: '1px solid var(--border-strong)', borderRadius: 10, padding: 20, minHeight: 360, boxShadow: 'var(--shadow-xs)' }}>
              <div style={{ display: 'flex', justifyContent: 'space-between', borderBottom: '2px solid var(--brand)', paddingBottom: 10, marginBottom: 14 }}>
                <div>
                  <div style={{ fontSize: 11, fontWeight: 700, textTransform: 'uppercase', color: 'var(--brand)' }}>{category}</div>
                  <div style={{ fontSize: 16, fontWeight: 800, marginTop: 2 }}>{docName || 'Chưa đặt tên tài liệu'}</div>
                </div>
                <span className="pill">SLA {slaHours}h</span>
              </div>
              <div style={{ whiteSpace: 'pre-wrap', fontSize: 13, lineHeight: 1.7, color: '#1e293b', minHeight: 140 }}>
                {content || 'Nhập nội dung văn bản ở khung bên phải...'}
              </div>
              <div style={{ borderTop: '1px dashed var(--border-strong)', marginTop: 18, paddingTop: 14 }}>
                <div style={{ fontSize: 11.5, fontWeight: 700, color: 'var(--text-muted)', marginBottom: 8 }}>VỊ TRÍ CHỮ KÝ SỐ DỰ KIẾN ({signers.length} BƯỚC)</div>
                <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(150px, 1fr))', gap: 10 }}>
                  {signers.map((s, idx) => (
                    <div key={idx} style={{ border: '1px dashed var(--brand-border)', borderRadius: 8, padding: 10, background: 'var(--brand-soft)' }}>
                      <div style={{ fontSize: 11, fontWeight: 700, color: 'var(--brand)' }}>Bước #{idx + 1} · {s.roleName || 'Người ký'}</div>
                      <div style={{ fontWeight: 700, marginTop: 4 }}>{s.signerName || '(Chưa nhập tên)'}</div>
                      <div className="muted" style={{ fontSize: 11 }}>{s.signerEmail || '—'}</div>
                    </div>
                  ))}
                </div>
              </div>
            </div>
          </div>

          {/* Right: Envelope Metadata + Signers */}
          <div className="card">
            <div className="card-header"><h2 className="card-title">1. Thông tin Tài liệu &amp; Quy tắc Luồng</h2></div>
            <div className="form-grid" style={{ marginBottom: 12 }}>
              <Field label="Tên tài liệu *"><input value={docName} onChange={ev => setDocName(ev.target.value)} /></Field>
              <Field label="Danh mục">
                <select value={category} onChange={ev => setCategory(ev.target.value)}>
                  <option>Hợp đồng</option><option>Hợp đồng đại lý</option><option>Đối chiếu công nợ</option><option>Biên bản nghiệm thu</option><option>Thỏa thuận bảo mật</option>
                </select>
              </Field>
              <Field label="Chế độ định tuyến">
                <select value={routingMode} onChange={ev => setRoutingMode(ev.target.value)}>
                  <option value="Sequential">Tuần tự (Sequential)</option>
                  <option value="Parallel">Song song (Parallel)</option>
                </select>
              </Field>
              <Field label="Hạn SLA (giờ)">
                <input type="number" min="1" max="720" value={slaHours} onChange={ev => setSlaHours(ev.target.value)} />
              </Field>
            </div>
            <Field label="Nội dung tài liệu gốc *">
              <textarea rows={5} value={content} onChange={ev => setContent(ev.target.value)} />
            </Field>

            <div className="section-h">
              <span>2. Chuỗi Người ký &amp; Chứng thư số RSA ({signers.length} bước)</span>
              <button type="button" className="btn ghost xs" onClick={addSigner}><Icon name="plus" size={12} /> Thêm bước ký</button>
            </div>
            {signers.map((s, idx) => (
              <div key={idx} className="card" style={{ padding: 12, marginBottom: 10, background: 'var(--surface-subtle)' }}>
                <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
                  <strong>Bước #{idx + 1}</strong>
                  <div className="row">
                    {contacts.length > 0 && (
                      <select style={{ width: 210, padding: '4px 8px', fontSize: 12 }} value="" onChange={ev => pickContact(idx, ev.target.value)}>
                        <option value="">Chọn nhanh từ Danh bạ...</option>
                        {contacts.map(c => <option key={c.id} value={c.id}>{c.fullName} ({c.contactGroup})</option>)}
                      </select>
                    )}
                    {signers.length > 1 && <button type="button" className="btn danger xs" onClick={() => removeSigner(idx)}>Xóa</button>}
                  </div>
                </div>
                <div className="form-grid">
                  <Field label="Họ tên *"><input value={s.signerName} onChange={ev => updateSigner(idx, { signerName: ev.target.value })} /></Field>
                  <Field label="Email"><input value={s.signerEmail} onChange={ev => updateSigner(idx, { signerEmail: ev.target.value })} /></Field>
                  <Field label="Phân loại vai trò">
                    <select value={s.role || 'Signer'} onChange={ev => updateSigner(idx, { role: ev.target.value })}>
                      <option value="Approver">Người duyệt (Approver)</option>
                      <option value="Signer">Người ký (Signer)</option>
                      <option value="CC">Nhận bản sao (CC)</option>
                    </select>
                  </Field>
                  <Field label="Thứ tự định tuyến">
                    <input type="number" min="1" max="20" value={s.routingOrder || (idx + 1)} onChange={ev => updateSigner(idx, { routingOrder: Number(ev.target.value) || 1 })} />
                  </Field>
                  <Field label="Chức danh hiển thị"><input value={s.roleName} onChange={ev => updateSigner(idx, { roleName: ev.target.value })} /></Field>
                  <Field label="Chứng thư RSA *">
                    <select value={s.certificateId} onChange={ev => updateSigner(idx, { certificateId: ev.target.value })}>
                      {certs.map(c => <option key={c.id} value={c.id}>{c.subject}</option>)}
                    </select>
                  </Field>
                </div>
              </div>
            ))}
          </div>
        </div>
      </>
    )
  }

  // ===================== DETAIL SPLIT WORKSPACE (/envelopes/:id) =====================
  if (err) {
    return (
      <div className="card">
        <Flash msg={{ ok: false, text: err }} />
        <button type="button" className="btn ghost sm" onClick={() => nav('/envelopes')}>← Quay lại Danh sách Hồ sơ</button>
      </div>
    )
  }
  if (!e) return <div className="card muted">Đang tải không gian làm việc hồ sơ trình ký...</div>

  const signedCount = (e.signers || []).filter(s => s.status === 2).length
  const totalReminders = (e.signers || []).reduce((acc, s) => acc + (s.reminderCount || 0), 0)
  const canEdit = e.status === 0 || (e.status === 1 && signedCount === 0)

  return (
    <>
      <Flash msg={msg} />
      {/* Top Workspace Header */}
      <div className="card">
        <div className="card-header" style={{ alignItems: 'flex-start' }}>
          <div>
            <div className="row" style={{ gap: 8, marginBottom: 6 }}>
              <button type="button" className="btn ghost xs" onClick={() => nav('/envelopes')}>← Danh sách Hồ sơ Trình ký</button>
              <span className="badge primary mono">{e.code}</span>
              <Badge text={e.workflowStageText} css={e.workflowStageCss} />
              <Badge text={e.statusText} css={e.statusCss} />
              <span className="pill">{e.routingMode} · {signedCount}/{(e.signers || []).length} đã ký</span>
            </div>
            <h1 className="card-title" style={{ fontSize: 19 }}>{e.docName}</h1>
            <div className="muted" style={{ marginTop: 2 }}>
              Danh mục: <strong>{e.category}</strong> · Tạo lúc: {fmtDateTime(e.createdAt)} · Hạn SLA: <strong>{e.expiresAt ? fmtDateTime(e.expiresAt) : `${e.slaHours}h từ khi phát hành`}</strong>
            </div>
          </div>
          <div className="row" style={{ gap: 6 }}>
            {e.status === 0 && <button type="button" className="btn success sm" onClick={doPublish}><Icon name="send" size={14} /> Phát hành hồ sơ</button>}
            {e.status === 1 && <button type="button" className="btn ghost sm" onClick={doRemind}><Icon name="bell" size={14} /> Gửi nhắc ký</button>}
            {canEdit && <button type="button" className="btn ghost sm" onClick={() => nav(`/envelopes/${e.id}?edit=1`)}><Icon name="edit" size={14} /> Chỉnh sửa / Ủy quyền</button>}
            <button type="button" className="btn sm" onClick={() => api.exportEnvelopeCertificatePdf(e.id)}>
              <Icon name="printer" size={14} /> Chứng nhận Ký số (PDF)
            </button>
          </div>
        </div>

        <SigningOrderStepper envelope={e} onChanged={load} onFlash={flash} />
      </div>

      {/* Split Workspace: Left Document Preview + Right 4 Tabs */}
      <div className="env-split-grid">
        {/* LEFT PANE: A4 Document Preview + Digital Signature Stamps + QR */}
        <div className="card env-preview-card">
          <div className="card-header">
            <div>
              <h2 className="card-title">Bản xem trước Tài liệu Ký số</h2>
              <div className="muted mono" style={{ fontSize: 11 }}>SHA-256: {e.contentHash?.slice(0, 32)}…</div>
            </div>
            <button type="button" className="btn ghost xs" onClick={doVerifyIntegrity}>
              <Icon name="shield" size={12} /> Kiểm tra toàn vẹn
            </button>
          </div>

          <div style={{ background: '#fff', border: '1px solid var(--border-strong)', borderRadius: 10, padding: 16, boxShadow: 'var(--shadow-xs)', overflow: 'hidden' }}>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'flex-start', flexWrap: 'wrap', gap: 12, borderBottom: '2px solid var(--brand)', paddingBottom: 12, marginBottom: 14 }}>
              <div style={{ minWidth: 0, flex: '1 1 180px' }}>
                <div style={{ fontSize: 11, fontWeight: 700, textTransform: 'uppercase', color: 'var(--brand)', letterSpacing: '0.04em' }}>
                  {e.category} · {e.code}
                </div>
                <div style={{ fontSize: 16, fontWeight: 800, color: '#0f172a', marginTop: 2, overflowWrap: 'anywhere' }}>{e.docName}</div>
                <div className="muted" style={{ fontSize: 11.5, marginTop: 3 }}>
                  Hoàn tất: {e.completedAt ? fmtDateTime(e.completedAt) : 'Đang trong quy trình ký số'}
                </div>
              </div>
              <QrImg text={`MINISIGN|ENV|${e.code}|${e.contentHash}`} size={76} title={`QR Xác thực ${e.code}`} />
            </div>

            <div style={{ whiteSpace: 'pre-wrap', fontSize: 13, lineHeight: 1.72, color: '#1e293b', minHeight: 150, padding: '8px 0' }}>
              {e.content}
            </div>

            {e.declineReason && (
              <div className="flash err" style={{ marginTop: 12 }}>Lý do từ chối: <strong>{e.declineReason}</strong></div>
            )}

            {/* Embedded Digital Signature Stamps */}
            <div style={{ borderTop: '1px dashed var(--border-strong)', marginTop: 16, paddingTop: 14 }}>
              <div style={{ fontSize: 11, fontWeight: 700, color: 'var(--text-muted)', textTransform: 'uppercase', marginBottom: 8 }}>
                Dấu chữ ký số &amp; Trạng thái các bên ({signedCount}/{(e.signers || []).length})
              </div>
              <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(175px, 1fr))', gap: 10 }}>
                {(e.signers || []).map(s => (
                  <div
                    key={s.id}
                    style={{
                      border: `1.5px ${s.status === 2 ? 'solid #059669' : s.status === 3 ? 'solid #dc2626' : 'dashed #cbd5e1'}`,
                      background: s.status === 2 ? '#ecfdf5' : s.status === 3 ? '#fef2f2' : '#f8fafc',
                      borderRadius: 9,
                      padding: 10
                    }}
                  >
                    <div className="row" style={{ justifyContent: 'space-between', marginBottom: 4 }}>
                      <span style={{ fontSize: 11, fontWeight: 700, color: s.status === 2 ? '#047857' : '#475569' }}>Bước #{s.stepOrder}</span>
                      <Badge text={s.statusText} css={s.statusCss} />
                    </div>
                    <div style={{ fontWeight: 700, fontSize: 12.5 }}>{s.signerName}</div>
                    <div className="muted" style={{ fontSize: 11 }}>{s.roleName}</div>
                    <div className="mono muted" style={{ fontSize: 10.5, marginTop: 4 }}>CTS: {s.certSerial || '—'}</div>
                    {s.signedAt && <div className="tnum" style={{ fontSize: 10.5, color: '#047857', marginTop: 2 }}>✓ Đã ký: {fmtDateTime(s.signedAt)}</div>}
                  </div>
                ))}
              </div>
            </div>
          </div>
        </div>

        {/* RIGHT PANE: 4 TABS */}
        <div style={{ minWidth: 0 }}>
          <div className="tabs">
            <button type="button" className={`tab-btn ${tab === 'signing' ? 'active' : ''}`} onClick={() => setTab('signing')}>
              1. Luồng &amp; Ký số
            </button>
            <button type="button" className={`tab-btn ${tab === 'logs' ? 'active' : ''}`} onClick={() => setTab('logs')}>
              2. Nhật ký ({logs.length})
            </button>
            <button type="button" className={`tab-btn ${tab === 'tsa' ? 'active' : ''}`} onClick={() => setTab('tsa')}>
              3. TSA &amp; QR
            </button>
            <button type="button" className={`tab-btn ${tab === 'sla' ? 'active' : ''}`} onClick={() => setTab('sla')}>
              4. Nhắc ký / SLA ({totalReminders})
            </button>
            <button type="button" className={`tab-btn ${tab === 'placer' ? 'active' : ''}`} onClick={() => setTab('placer')}>
              5. Tọa độ PDF (Placer)
            </button>
          </div>

          {/* TAB 1: Signing Workflow & OTP / HSM / USB / Handwritten */}
          {tab === 'signing' && (
            <div style={{ display: 'flex', flexDirection: 'column', gap: 14 }}>
              {activeSigner && e.status === 1 ? (
                <div className="card" style={{ background: 'var(--brand-soft)', borderColor: 'var(--brand-border)', marginBottom: 0 }}>
                  <div className="card-header">
                    <div>
                      <h2 className="card-title" style={{ color: 'var(--brand)' }}>
                        Thực hiện ký số — Bước #{activeSigner.stepOrder}: {activeSigner.signerName} ({activeSigner.roleName})
                      </h2>
                      <div className="muted">Chứng thư gán: <strong>{activeSigner.certSubject}</strong> (<span className="mono">{activeSigner.certSerial}</span>)</div>
                    </div>
                  </div>

                  <div className="tabs" style={{ marginBottom: 12 }}>
                    <button type="button" className={`tab-btn ${authMode === 'otp' ? 'active' : ''}`} onClick={() => setAuthMode('otp')}>OTP 6 số</button>
                    <button type="button" className={`tab-btn ${authMode === 'cert' ? 'active' : ''}`} onClick={() => setAuthMode('cert')}>HSM / Chứng thư &amp; PIN</button>
                    <button type="button" className={`tab-btn ${authMode === 'usb' ? 'active' : ''}`} onClick={() => setAuthMode('usb')}>USB Token PKCS#11</button>
                    <button type="button" className={`tab-btn ${showSigPad ? 'active' : ''}`} onClick={() => setShowSigPad(v => !v)}>
                      {showSigPad ? 'Ẩn chữ ký tay' : '+ Chữ ký tay'}
                    </button>
                  </div>

                  {showSigPad && (
                    <div style={{ marginBottom: 12 }}>
                      <SignaturePad
                        compact
                        height={155}
                        value={handwrittenSig}
                        onChange={setHandwrittenSig}
                        signerLabel={activeSigner.signerName}
                        title="Bảng trắng vẽ chữ ký tay đính kèm (Mực đen)"
                      />
                    </div>
                  )}

                  {authMode === 'otp' && (
                    <div className="row" style={{ alignItems: 'flex-end' }}>
                      <Field label="Mã OTP 6 chữ số">
                        <input placeholder="Nhập mã OTP gửi qua Email" value={otp} onChange={ev => setOtp(ev.target.value)} />
                      </Field>
                      <button type="button" className="btn ghost sm" onClick={doSendOtp}>Cấp mã OTP</button>
                      <button type="button" className="btn sm" onClick={doSign}><Icon name="pen" size={14} /> Ký xác thực OTP</button>
                      <button type="button" className="btn danger sm" onClick={() => setShowReject(s => !s)}>Từ chối</button>
                    </div>
                  )}

                  {authMode === 'cert' && (
                    <div className="row" style={{ alignItems: 'flex-end' }}>
                      <Field label="Chứng thư HSM">
                        <select value={certId} onChange={ev => setCertId(ev.target.value)}>
                          <option value={activeSigner.certificateId}>{activeSigner.certSubject}</option>
                          {certs.filter(c => c.id !== activeSigner.certificateId).map(c => <option key={c.id} value={c.id}>{c.subject}</option>)}
                        </select>
                      </Field>
                      <Field label="Mã PIN HSM (>=4 ký tự)">
                        <input type="password" placeholder="Nhập mã PIN" value={confirmPin} onChange={ev => setConfirmPin(ev.target.value)} />
                      </Field>
                      <button type="button" className="btn sm" onClick={doSign}><Icon name="pen" size={14} /> Ký HSM ngay</button>
                      <button type="button" className="btn danger sm" onClick={() => setShowReject(s => !s)}>Từ chối</button>
                    </div>
                  )}

                  {authMode === 'usb' && (
                    <div>
                      <div className="row" style={{ marginBottom: 10 }}>
                        <button type="button" className="btn ghost sm" onClick={doCheckUsb}><Icon name="key" size={14} /> Kiểm tra &amp; Đọc USB Token PKCS#11</button>
                        <button type="button" className="btn ghost sm" onClick={() => nav('/usb-token')}>Mở USB Token Studio →</button>
                      </div>
                      {usbStatus && (
                        <div className="flash ok" style={{ marginBottom: 10 }}>
                          <span>Bridge: <strong>{usbStatus.protocol || usbStatus.bridgeVersion || 'MiniSign-PKCS11'}</strong> · Slot: <span className="mono">{usbCertInfo?.data?.serialNumber || usbCertInfo?.serial || activeSigner.certSerial}</span></span>
                        </div>
                      )}
                      <div className="row" style={{ alignItems: 'flex-end' }}>
                        <Field label="Mã PIN USB Token">
                          <input type="password" placeholder="Nhập PIN thiết bị USB Token" value={confirmPin} onChange={ev => setConfirmPin(ev.target.value)} />
                        </Field>
                        <button type="button" className="btn sm" onClick={doSign}><Icon name="pen" size={14} /> Ký bằng USB Token</button>
                        <button type="button" className="btn danger sm" onClick={() => setShowReject(s => !s)}>Từ chối</button>
                      </div>
                    </div>
                  )}

                  {showReject && (
                    <div className="row" style={{ marginTop: 12, alignItems: 'flex-end' }}>
                      <Field label="Lý do từ chối ký *">
                        <input placeholder="Nhập lý do từ chối để trả lại người trình ký..." value={rejectReason} onChange={ev => setRejectReason(ev.target.value)} />
                      </Field>
                      <button type="button" className="btn danger sm" onClick={doReject}>Xác nhận từ chối</button>
                    </div>
                  )}
                </div>
              ) : (
                <div className="card" style={{ marginBottom: 0 }}>
                  <div className="muted">
                    {e.status === 0
                      ? 'Hồ sơ đang ở trạng thái Nháp (Draft). Bấm "Phát hành hồ sơ" ở góc trên để kích hoạt lượt ký đầu tiên.'
                      : e.status === 2
                        ? 'Hồ sơ đã hoàn tất 100% chữ ký số và khóa toàn vẹn SHA256withRSA.'
                        : 'Hồ sơ hiện không có lượt ký đang chờ xử lý.'}
                  </div>
                </div>
              )}

              <div className="card" style={{ marginBottom: 0 }}>
                <div className="card-header"><h2 className="card-title">Danh sách Người ký &amp; Tiến độ từng bước</h2></div>
                <div className="table-wrap">
                  <table>
                    <thead><tr><th>Bước</th><th>Người ký / Vai trò</th><th>Chứng thư</th><th>Trạng thái</th><th className="right">Thời gian ký</th></tr></thead>
                    <tbody>
                      {(e.signers || []).map(s => (
                        <tr key={s.id}>
                          <td className="tnum">#{s.stepOrder}</td>
                          <td><strong>{s.signerName}</strong><div className="muted" style={{ fontSize: 11 }}>{s.roleName} · {s.signerEmail || '—'}</div></td>
                          <td className="mono" style={{ fontSize: 11 }}>{s.certSerial}</td>
                          <td><Badge text={s.statusText} css={s.statusCss} /></td>
                          <td className="right muted tnum" style={{ fontSize: 11.5, whiteSpace: 'nowrap' }}>{s.signedAt ? fmtDateTime(s.signedAt) : '—'}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </div>
            </div>
          )}

          {/* TAB 2: SignLogs & RSA Hash */}
          {tab === 'logs' && (
            <div className="card">
              <div className="card-header">
                <div>
                  <h2 className="card-title">Nhật ký Chữ ký số (SignLogs &amp; RSA-2048 Hash)</h2>
                  <div className="muted">Mỗi lượt ký sinh ra bản ghi SHA256withRSA độc lập gắn với Serial chứng thư số</div>
                </div>
              </div>
              <div className="dl">
                <div className="dl-item" style={{ gridColumn: '1 / -1' }}>
                  <span className="k">Document SHA-256 Content Hash</span>
                  <span className="v mono" style={{ fontSize: 12, wordBreak: 'break-all' }}>{e.contentHash}</span>
                </div>
              </div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>Thời điểm</th><th>Chủ thể ký</th><th>Serial CTS</th><th>Phương thức</th><th>SHA-256 / Chữ ký</th></tr></thead>
                  <tbody>
                    {logs.map(l => (
                      <tr key={l.id}>
                        <td className="muted tnum" style={{ whiteSpace: 'nowrap' }}>{fmtDateTime(l.createdAt)}</td>
                        <td><strong>{l.cert || l.signerName}</strong></td>
                        <td className="mono" style={{ fontSize: 11.5 }}>{l.serial}</td>
                        <td><span className="pill">{l.actionType || 'Sign'} · {l.authMethod || 'RSA-2048'}</span></td>
                        <td className="mono muted" style={{ fontSize: 11 }}>
                          <div>Hash: {l.hash?.slice(0, 24)}…</div>
                          {l.signature && <div>Sig: {l.signature.slice(0, 24)}…</div>}
                        </td>
                      </tr>
                    ))}
                    {logs.length === 0 && <tr><td colSpan={5} className="muted" style={{ textAlign: 'center', padding: 20 }}>Chưa có bản ghi SignLog cho hồ sơ này.</td></tr>}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {/* TAB 3: TSA Timestamp & QR Verification */}
          {tab === 'tsa' && (
            <div className="card">
              <div className="card-header">
                <div>
                  <h2 className="card-title">Dấu thời gian RFC-3161 TSA &amp; Xác thực QR Công khai</h2>
                  <div className="muted">Cấp dấu thời gian tin cậy chống chối bỏ và xác thực toàn vẹn dữ liệu qua mã QR</div>
                </div>
                <div className="row">
                  <button type="button" className="btn ghost sm" onClick={doVerifyIntegrity}><Icon name="shield" size={14} /> Xác thực ngay</button>
                  <button type="button" className="btn sm" disabled={tsaBusy} onClick={doStampTsa}>
                    <Icon name="check" size={14} /> {tsaBusy ? 'Đang đóng dấu...' : 'Đóng dấu TSA RFC-3161'}
                  </button>
                </div>
              </div>

              <div className="row" style={{ gap: 16, alignItems: 'center', marginBottom: 14, padding: 12, borderRadius: 10, background: 'var(--surface-subtle)', border: '1px solid var(--border)' }}>
                <QrImg text={`MINISIGN|ENV|${e.code}|${e.contentHash}`} size={108} title={`QR Xác thực ${e.code}`} />
                <div style={{ flex: 1, minWidth: 200 }}>
                  <div style={{ fontWeight: 700, marginBottom: 4 }}>Payload Xác thực QR</div>
                  <div className="mono muted" style={{ fontSize: 11.5, wordBreak: 'break-all' }}>MINISIGN|ENV|{e.code}|{e.contentHash}</div>
                  {verifyRes && (
                    <div className="flash ok" style={{ marginTop: 10, marginBottom: 0 }}>
                      <span>Kết quả xác thực: <strong>{verifyRes.valid !== false ? 'HỢP LỆ / TOÀN VẸN' : 'CẢNH BÁO'}</strong> — {verifyRes.message || verifyRes.msg || 'Chữ ký khớp nội dung gốc.'}</span>
                    </div>
                  )}
                </div>
              </div>

              <div className="section-h">Lịch sử Dấu thời gian TSA ({tsaStamps.length})</div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>Mã TSA Token</th><th>Tài liệu</th><th>Thuật toán</th><th>Thời điểm đóng dấu</th><th>Trạng thái</th></tr></thead>
                  <tbody>
                    {tsaStamps.map((t, idx) => (
                      <tr key={t.id || idx}>
                        <td className="mono" style={{ fontWeight: 700 }}>{t.stampToken || t.tokenSerial || t.stampCode || `TSA-${t.id}`}</td>
                        <td>{t.requestCode || t.documentName || e.docName}</td>
                        <td className="mono">{t.digestAlgorithm || t.hashAlgorithm || 'SHA-256'}</td>
                        <td className="tnum muted">{fmtDateTime(t.genTimeUtc || t.stampedAt || t.createdAt)}</td>
                        <td><Badge text={t.status || 'Valid'} css="success" /></td>
                      </tr>
                    ))}
                    {tsaStamps.length === 0 && <tr><td colSpan={5} className="muted" style={{ textAlign: 'center', padding: 18 }}>Chưa có dấu TSA cho hồ sơ này. Bấm &quot;Đóng dấu TSA RFC-3161&quot; để cấp ngay.</td></tr>}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {/* TAB 4: Reminder History & SLA */}
          {tab === 'sla' && (
            <div className="card">
              <div className="card-header">
                <div>
                  <h2 className="card-title">Lịch sử Nhắc ký &amp; Giám sát Thời hạn SLA</h2>
                  <div className="muted">Theo dõi số lần gửi nhắc ký theo từng người ký và cảnh báo hồ sơ quá hạn</div>
                </div>
                <div className="row">
                  {e.status === 1 && (
                    <button
                      type="button"
                      className="btn warning sm"
                      onClick={async () => {
                        try {
                          const r = await api.remindPending(e.id, { channel: 'Email' })
                          flash(true, r.data?.msg || 'Đã gửi nhắc người ký chưa hoàn tất.')
                          await load()
                        } catch (ex) { flash(false, ex.message) }
                      }}
                    >
                      <Icon name="bell" size={14} /> Nhắc người ký chưa hoàn tất
                    </button>
                  )}
                  <button type="button" className="btn ghost sm" onClick={doExpireCheck}>Quét quá hạn SLA</button>
                </div>
              </div>

              <div className="dl">
                <div className="dl-item"><span className="k">Định mức SLA</span><span className="v tnum">{e.slaHours || 72} giờ</span></div>
                <div className="dl-item"><span className="k">Thời hạn hết hạn</span><span className="v tnum">{e.expiresAt ? fmtDateTime(e.expiresAt) : 'Chưa phát hành'}</span></div>
                <div className="dl-item"><span className="k">Tổng lượt nhắc ký</span><span className="v tnum">{totalReminders} lần</span></div>
                <div className="dl-item"><span className="k">Hoàn tất lúc</span><span className="v tnum">{e.completedAt ? fmtDateTime(e.completedAt) : 'Đang chờ'}</span></div>
              </div>

              <div className="table-wrap">
                <table>
                  <thead><tr><th>Bước</th><th>Người ký</th><th>Email nhận nhắc</th><th>Trạng thái</th><th className="right">Số lần nhắc</th><th>Thời điểm ký</th></tr></thead>
                  <tbody>
                    {(e.signers || []).map(s => (
                      <tr key={s.id}>
                        <td className="tnum">#{s.stepOrder}</td>
                        <td><strong>{s.signerName}</strong><div className="muted" style={{ fontSize: 11 }}>{s.roleName}</div></td>
                        <td className="mono" style={{ fontSize: 12 }}>{s.signerEmail || '—'}</td>
                        <td><Badge text={s.statusText} css={s.statusCss} /></td>
                        <td className="right tnum"><strong>{s.reminderCount || 0}</strong> lần</td>
                        <td className="muted tnum">{s.signedAt ? fmtDateTime(s.signedAt) : 'Chưa ký'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>
          )}

          {/* TAB 5: Interactive PDF Field Placer */}
          {tab === 'placer' && (
            <PdfFieldPlacer envelope={e} onFlash={flash} onSaved={load} />
          )}
        </div>
      </div>
    </>
  )
}
