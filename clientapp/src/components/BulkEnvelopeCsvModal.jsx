import React, { useEffect, useMemo, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, fmtDateTime } from '../api'
import { Badge, Field, Flash, Icon, Modal } from './Ui'

const SAMPLE_HR_CSV = `HoTen,Email,MaNV,ChucDanh,PhongBan,MucLuong,Role
Nguyễn Văn An,an.nv@dongdo.vn,NV-2026-01,Kỹ sư Phần mềm,Khối Công nghệ,32000000,Signer
Trần Thị Bình,binh.tt@dongdo.vn,NV-2026-02,Chuyên viên C&B,Phòng Nhân sự,24000000,Signer
Lê Minh Cường,cuong.lm@dongdo.vn,NV-2026-03,Trưởng nhóm Kinh doanh,Kinh doanh Miền Bắc,38000000,Signer`

const SAMPLE_DEALER_CSV = `HoTen,Email,TenDaiLy,MaSoThue,HanMuc,KhuVuc,Role
Phạm Hoàng Long,long.ph@hyundaigiaiphong.vn,Đại lý Hyundai Giải Phóng,0106677889,15000000000,Hà Nội,Signer
Vũ Ngọc Mai,mai.vn@vietlog.vn,Công ty Logistics VietLog,0312556677,8500000000,TP.HCM,Signer`

function splitCsvLine(line) {
  const out = []
  let cur = ''
  let q = false
  for (let i = 0; i < line.length; i++) {
    const ch = line[i]
    if (ch === '"') {
      if (q && line[i + 1] === '"') { cur += '"'; i++ }
      else q = !q
    } else if (ch === ',' && !q) {
      out.push(cur.trim()); cur = ''
    } else {
      cur += ch
    }
  }
  out.push(cur.trim())
  return out
}

function parseCsvText(raw) {
  const lines = String(raw || '').replace(/\r\n/g, '\n').replace(/\r/g, '\n').split('\n').map(l => l.trim()).filter(Boolean)
  if (lines.length < 2) return []
  const headers = splitCsvLine(lines[0])
  return lines.slice(1).map((ln, idx) => {
    const cols = splitCsvLine(ln)
    const fields = {}
    headers.forEach((h, i) => { fields[h] = cols[i] ?? '' })
    return {
      rowIndex: idx + 1,
      signerName: fields.HoTen || fields.SignerName || fields.Name || cols[0] || '',
      signerEmail: fields.Email || fields.SignerEmail || cols[1] || '',
      role: fields.Role || fields.VaiTro || 'Signer',
      fields
    }
  }).filter(r => r.signerName)
}

export function BulkEnvelopeCsvModal({ onClose, onDispatched }) {
  const nav = useNavigate()
  const [tab, setTab] = useState('dispatch')
  const [templates, setTemplates] = useState([])
  const [batches, setBatches] = useState([])
  const [templateId, setTemplateId] = useState('')
  const [routingMode, setRoutingMode] = useState('')
  const [csvText, setCsvText] = useState(SAMPLE_HR_CSV)
  const [busy, setBusy] = useState(false)
  const [err, setErr] = useState('')
  const [result, setResult] = useState(null)

  const loadData = async () => {
    try {
      const [rt, rb] = await Promise.all([api.templates(), api.bulkBatches()])
      const tList = rt.data || []
      setTemplates(tList)
      if (!templateId && tList[0]) {
        setTemplateId(String(tList[0].id))
        setRoutingMode(tList[0].defaultRoutingMode || 'Sequential')
      }
      setBatches(rb.data || [])
    } catch (ex) {
      setErr(ex.message || 'Không tải được danh sách mẫu hợp đồng.')
    }
  }

  useEffect(() => { loadData() }, [])

  const selectedTpl = useMemo(
    () => templates.find(t => String(t.id) === String(templateId)) || null,
    [templates, templateId]
  )

  const parsedRows = useMemo(() => parseCsvText(csvText), [csvText])

  const previewRows = useMemo(() => {
    if (!selectedTpl) return parsedRows
    return parsedRows.map(r => {
      let docName = selectedTpl.docNamePattern || 'HopDong_{{HoTen}}.pdf'
      Object.entries(r.fields || {}).forEach(([k, v]) => {
        docName = docName.replace(new RegExp(`\\{\\{${k}\\}\\}`, 'gi'), v || '')
      })
      return { ...r, previewDocName: docName }
    })
  }, [parsedRows, selectedTpl])

  const onFileUpload = async (ev) => {
    const file = ev.target.files?.[0]
    if (!file) return
    const text = await file.text()
    setCsvText(text)
    setResult(null)
  }

  const submitBulk = async () => {
    setErr('')
    if (!templateId) { setErr('Vui lòng chọn mẫu hợp đồng.'); return }
    if (parsedRows.length === 0) { setErr('CSV chưa có dòng người nhận hợp lệ.'); return }
    setBusy(true)
    try {
      const r = await api.bulkSendTemplate(templateId, {
        recipients: parsedRows.map(x => ({
          signerName: x.signerName,
          signerEmail: x.signerEmail,
          role: x.role,
          fields: x.fields
        })),
        routingMode: routingMode || selectedTpl?.defaultRoutingMode || 'Sequential',
        publishImmediately: true
      })
      setResult(r.data)
      await loadData()
      onDispatched?.(r.data)
    } catch (ex) {
      setErr(ex.message || 'Phát hành hàng loạt thất bại.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <Modal
      title="Gửi Hồ sơ Hàng loạt từ Mẫu & CSV (Bulk Envelope Send)"
      wide
      onClose={onClose}
      footer={
        <>
          <button type="button" className="btn gray sm" onClick={onClose}>Đóng</button>
          {tab === 'dispatch' && (
            <button type="button" className="btn sm" disabled={busy || parsedRows.length === 0} onClick={submitBulk}>
              <Icon name="send" size={14} /> {busy ? 'Đang phát hành...' : `Phát hành ${parsedRows.length} hồ sơ`}
            </button>
          )}
        </>
      }
    >
      <div className="tabs" style={{ marginBottom: 12 }}>
        <button type="button" className={`tab-btn ${tab === 'dispatch' ? 'active' : ''}`} onClick={() => setTab('dispatch')}>
          1. Nạp CSV &amp; Phát hành lô
        </button>
        <button type="button" className={`tab-btn ${tab === 'history' ? 'active' : ''}`} onClick={() => setTab('history')}>
          2. Lô đã gửi &amp; Theo dõi ({batches.length})
        </button>
      </div>

      {err && <Flash msg={{ ok: false, text: err }} />}

      {tab === 'dispatch' && (
        <>
          <div className="form-grid" style={{ marginBottom: 12 }}>
            <Field label="Chọn Mẫu hợp đồng / Biểu mẫu ký *">
              <select
                value={templateId}
                onChange={e => {
                  const id = e.target.value
                  setTemplateId(id)
                  const t = templates.find(x => String(x.id) === id)
                  if (t) setRoutingMode(t.defaultRoutingMode || 'Sequential')
                }}
              >
                {templates.map(t => (
                  <option key={t.id} value={t.id}>[{t.code}] {t.Name || t.name}</option>
                ))}
              </select>
            </Field>
            <Field label="Chế độ định tuyến áp dụng">
              <select value={routingMode} onChange={e => setRoutingMode(e.target.value)}>
                <option value="Sequential">Tuần tự (Sequential)</option>
                <option value="Parallel">Song song (Parallel)</option>
              </select>
            </Field>
          </div>

          {selectedTpl && (
            <div className="card" style={{ padding: 10, marginBottom: 12, background: 'var(--surface-subtle)' }}>
              <div className="row" style={{ justifyContent: 'space-between', marginBottom: 6 }}>
                <strong style={{ fontSize: 12.5 }}>Chuỗi vai trò trong mẫu ({(selectedTpl.roles || []).length} bước)</strong>
                <span className="pill">SLA {selectedTpl.slaHours}h</span>
              </div>
              <div className="row" style={{ gap: 6 }}>
                {(selectedTpl.roles || []).map((r, i) => (
                  <span key={i} className="badge primary">
                    #{r.routingOrder} {r.roleName} ({r.role})
                  </span>
                ))}
              </div>
            </div>
          )}

          <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
            <div className="row" style={{ gap: 6 }}>
              <button type="button" className="btn ghost xs" onClick={() => { setCsvText(SAMPLE_HR_CSV); setResult(null) }}>
                Nạp mẫu CSV Nhân sự (HR)
              </button>
              <button type="button" className="btn ghost xs" onClick={() => { setCsvText(SAMPLE_DEALER_CSV); setResult(null) }}>
                Nạp mẫu CSV Đại lý 3S
              </button>
            </div>
            <label className="btn ghost xs" style={{ margin: 0, cursor: 'pointer' }}>
              Tải lên tệp .CSV
              <input type="file" accept=".csv,text/csv" style={{ display: 'none' }} onChange={onFileUpload} />
            </label>
          </div>

          <Field label="Dữ liệu CSV (dòng đầu là tiêu đề cột, hỗ trợ biến {{HoTen}}, {{Email}}, {{MaNV}}...)">
            <textarea rows={4} className="mono" style={{ fontSize: 12 }} value={csvText} onChange={e => setCsvText(e.target.value)} />
          </Field>

          <div className="section-h">
            <span>Xem trước dữ liệu ánh xạ ({previewRows.length} hồ sơ sẽ tạo)</span>
          </div>
          <div className="table-wrap" style={{ maxHeight: 190, marginBottom: 12 }}>
            <table>
              <thead>
                <tr><th>#</th><th>Người nhận</th><th>Email</th><th>Vai trò</th><th>Tên tài liệu sinh tự động</th></tr>
              </thead>
              <tbody>
                {previewRows.map(r => (
                  <tr key={r.rowIndex}>
                    <td className="tnum">{r.rowIndex}</td>
                    <td><strong>{r.signerName}</strong></td>
                    <td className="mono" style={{ fontSize: 11.5 }}>{r.signerEmail || '—'}</td>
                    <td><Badge text={r.role} css="primary" /></td>
                    <td className="mono" style={{ fontSize: 11.5 }}>{r.previewDocName}</td>
                  </tr>
                ))}
                {previewRows.length === 0 && <tr><td colSpan={5} className="muted center">Không đọc được dòng CSV hợp lệ.</td></tr>}
              </tbody>
            </table>
          </div>

          {result && (
            <div className="flash ok" style={{ flexDirection: 'column', alignItems: 'flex-start', gap: 6 }}>
              <div>
                <strong>{result.batchCode}</strong> — Đã tạo thành công <strong>{result.successCount}/{result.totalCount}</strong> hồ sơ ({result.routingMode}).
              </div>
              <div className="row" style={{ gap: 6 }}>
                {(result.envelopes || []).slice(0, 6).map(env => (
                  <button
                    key={env.envelopeId}
                    type="button"
                    className="btn ghost xs"
                    onClick={() => { onClose(); nav(`/envelopes/${env.envelopeId}`) }}
                  >
                    {env.envelopeCode} ({env.recipientName}) →
                  </button>
                ))}
              </div>
            </div>
          )}
        </>
      )}

      {tab === 'history' && (
        <div className="table-wrap" style={{ maxHeight: 380 }}>
          <table>
            <thead>
              <tr><th>Mã lô</th><th>Mẫu áp dụng</th><th>Định tuyến</th><th>Thành công</th><th>Thời điểm</th><th>Hồ sơ trong lô</th></tr>
            </thead>
            <tbody>
              {batches.map(b => (
                <tr key={b.id}>
                  <td className="mono"><strong>{b.batchCode}</strong></td>
                  <td>{b.templateName}</td>
                  <td><Badge text={b.routingMode} css={b.routingMode === 'Parallel' ? 'info' : 'primary'} /></td>
                  <td className="tnum"><strong>{b.successCount}/{b.totalCount}</strong></td>
                  <td className="muted tnum" style={{ fontSize: 11.5 }}>{fmtDateTime(b.createdAtUtc)}</td>
                  <td>
                    <div className="row" style={{ gap: 4 }}>
                      {(b.items || []).slice(0, 4).map(it => (
                        <button
                          key={it.id}
                          type="button"
                          className="btn ghost xs"
                          onClick={() => { if (it.envelopeId) { onClose(); nav(`/envelopes/${it.envelopeId}`) } }}
                        >
                          {it.envelopeCode}
                        </button>
                      ))}
                    </div>
                  </td>
                </tr>
              ))}
              {batches.length === 0 && <tr><td colSpan={6} className="muted center" style={{ padding: 20 }}>Chưa có lô gửi hàng loạt CSV nào.</td></tr>}
            </tbody>
          </table>
        </div>
      )}
    </Modal>
  )
}
