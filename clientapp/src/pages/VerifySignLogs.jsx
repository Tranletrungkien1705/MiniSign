import React, { useEffect, useRef, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { api, fmtDate, fmtDateTime } from '../api'
import { Badge, Field, Flash, Icon, Pager, QrImg } from '../components/Ui'
import { SignaturePad } from '../components/SignaturePad'
import { SignLogDrawer } from './DashboardEnvelopes'
import { VinaImageLightbox, useVinaPageExport } from '../vinacore-ui/index.js'

const SIGN_MEDIA_SPLIT_RE = /(?:\r?\n|;\s*(?=https?:|data:|\/)|(?<!base64),\s*(?=https?:|data:|\/))/i

function splitSignMediaUrls(raw) {
  if (!raw) return []
  if (Array.isArray(raw)) return raw.map(x => String(x || '').trim()).filter(Boolean)
  const s = String(raw).trim()
  if (!s) return []
  return s.split(SIGN_MEDIA_SPLIT_RE).map(x => x.trim()).filter(Boolean)
}

function escapeSignSvg(str = '') {
  return String(str).replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;')
}

function buildSignSealSvgDataUrl(subject = 'MiniSign PKI', serial = '') {
  const s = escapeSignSvg(String(subject || 'MiniSign PKI').slice(0, 26))
  const sr = escapeSignSvg(String(serial || 'RSA-2048').slice(0, 20))
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="320" height="140" viewBox="0 0 320 140">
  <rect width="320" height="140" rx="12" fill="#ecfdf5" stroke="#059669" stroke-width="2"/>
  <rect x="12" y="12" width="296" height="116" rx="8" fill="#ffffff" stroke="#a7f3d0" stroke-dasharray="4 3"/>
  <text x="24" y="42" fill="#059669" font-family="Segoe UI, Arial, sans-serif" font-size="12" font-weight="700">✓ CHỮ KÝ SỐ HỢP LỆ · MINISIGN</text>
  <text x="24" y="72" fill="#0f172a" font-family="Segoe UI, Arial, sans-serif" font-size="14" font-weight="700">${s}</text>
  <text x="24" y="98" fill="#475569" font-family="Consolas, monospace" font-size="11.5">Serial: ${sr}</text>
</svg>`
  return `data:image/svg+xml;charset=utf-8,${encodeURIComponent(svg)}`
}

async function uploadSignMediaFile(file, title = 'minisign') {
  if (!file) throw new Error('Chưa chọn tệp.')
  const fd = new FormData()
  fd.append('file', file)
  fd.append('title', title || file.name)
  try {
    const res = await fetch('/api/v1/vina-media/upload', { method: 'POST', credentials: 'include', body: fd })
    if (res.ok) {
      const json = await res.json().catch(() => ({}))
      if (json?.url) {
        const mediaType = json.mediaType || (file.type.startsWith('video/') ? 'video' : file.type.includes('pdf') ? 'pdf' : 'image')
        return { url: json.url, mediaType }
      }
    }
  } catch (err) {
    console.warn('Upload media lên server thất bại, chuyển sang đọc tệp cục bộ:', err)
  }
  const dataUrl = await new Promise((resolve, reject) => {
    const reader = new FileReader()
    reader.onerror = () => reject(new Error('Không đọc được tệp.'))
    reader.onload = () => resolve(String(reader.result || ''))
    reader.readAsDataURL(file)
  })
  const mediaType = file.type.startsWith('video/') ? 'video' : (file.type.includes('pdf') || /\.pdf$/i.test(file.name)) ? 'pdf' : 'image'
  return { url: dataUrl, mediaType }
}

function SignInlineMediaBox({ title, subject, serial, storageKey }) {
  const [bundle, setBundle] = useState({ images: '', videos: '', pdfs: '' })
  const [busy, setBusy] = useState(false)
  const [uploadErr, setUploadErr] = useState('')
  const saving = useRef(null)

  useEffect(() => {
    let alive = true
    const local = () => { try { return JSON.parse(window.localStorage.getItem(storageKey) || 'null') } catch { return null } }
    setBundle(local() || { images: '', videos: '', pdfs: '' })
    api.mediaBundle(storageKey).then(({ data }) => {
      if (!alive) return
      if (data.found) { setBundle({ images: data.images, videos: data.videos, pdfs: data.pdfs }); return }
      const old = local() // tệp cũ chỉ có trong máy này: đưa lên máy chủ một lần
      if (old && (old.images || old.videos || old.pdfs)) return api.saveMediaBundle({ scope: storageKey, ...old })
    }).catch(err => { if (alive && err.status !== 401) setUploadErr(`Chưa đọc được tệp trên máy chủ: ${err.message}`) })
    return () => { alive = false }
  }, [storageKey])

  const updateBundle = (next) => {
    setBundle(next)
    try { window.localStorage.setItem(storageKey, JSON.stringify(next)) } catch (err) { console.warn('Không lưu được bản chép trong trình duyệt:', err) }
    clearTimeout(saving.current)
    saving.current = setTimeout(() => api.saveMediaBundle({ scope: storageKey, ...next }).then(() => setUploadErr('')).catch(err => setUploadErr(`Chưa lưu được lên máy chủ: ${err.message}. Máy khác sẽ chưa thấy tệp này.`)), 500)
  }

  const onFile = async (file) => {
    if (!file) return
    setBusy(true); setUploadErr('')
    try {
      const up = await uploadSignMediaFile(file, title || 'minisign-evidence')
      const next = { ...bundle }
      if (up.mediaType === 'video') next.videos = [...splitSignMediaUrls(bundle.videos), up.url].join('\n')
      else if (up.mediaType === 'pdf') next.pdfs = [...splitSignMediaUrls(bundle.pdfs), up.url].join('\n')
      else next.images = [...splitSignMediaUrls(bundle.images), up.url].join('\n')
      updateBundle(next)
    } catch (ex) {
      setUploadErr(ex?.message || 'Tải tệp thất bại.')
    } finally {
      setBusy(false)
    }
  }

  const imgs = splitSignMediaUrls(bundle.images)
  const vids = splitSignMediaUrls(bundle.videos)
  const pdfs = splitSignMediaUrls(bundle.pdfs)
  const fallbackThumb = buildSignSealSvgDataUrl(subject || title, serial)

  return (
    <div style={{ marginTop: 14, padding: 12, border: '1px solid var(--border)', borderRadius: 10, background: 'var(--surface-subtle, #f8fafc)' }}>
      <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8, flexWrap: 'wrap', gap: 8 }}>
        <strong style={{ fontSize: 13 }}>{title || 'Tài liệu PDF / Ảnh con dấu / Video eKYC xác thực'}</strong>
        <label className="btn ghost xs" style={{ cursor: 'pointer', margin: 0 }}>
          {busy ? 'Đang tải...' : '+ Tải Ảnh / Video / PDF'}
          <input
            type="file"
            accept="image/*,video/mp4,video/webm,application/pdf"
            style={{ display: 'none' }}
            disabled={busy}
            onChange={e => { const f = e.target.files?.[0]; e.target.value = ''; if (f) onFile(f) }}
          />
        </label>
      </div>
      {uploadErr && <div className="muted" style={{ color: 'var(--err)', fontSize: 12, marginBottom: 6 }}>{uploadErr}</div>}
      <div className="form-grid" style={{ marginBottom: 10 }}>
        <Field label="URL Ảnh con dấu / CCCD">
          <textarea rows={2} value={bundle.images} onChange={e => updateBundle({ ...bundle, images: e.target.value })} placeholder="https://... hoặc data:image/..." />
        </Field>
        <Field label="URL Video ký số / eKYC">
          <textarea rows={2} value={bundle.videos} onChange={e => updateBundle({ ...bundle, videos: e.target.value })} placeholder="https://...mp4 hoặc /api/v1/vina-media/file/..." />
        </Field>
        <Field label="URL Tài liệu PDF đã ký">
          <textarea rows={2} value={bundle.pdfs} onChange={e => updateBundle({ ...bundle, pdfs: e.target.value })} placeholder="https://...pdf" />
        </Field>
      </div>
      <div style={{ display: 'flex', flexWrap: 'wrap', gap: 10, alignItems: 'flex-start' }}>
        <img
          src={imgs[0] || fallbackThumb}
          alt={subject || 'Con dấu chứng thư'}
          style={{ width: 120, height: 64, objectFit: 'cover', borderRadius: 8, border: '1px solid var(--border)', background: '#fff' }}
          onError={(e) => { e.currentTarget.onerror = null; e.currentTarget.src = fallbackThumb }}
        />
        {imgs.slice(1, 5).map((u, idx) => (
          <img key={idx} src={u} alt={`Ảnh #${idx + 2}`} style={{ width: 96, height: 64, objectFit: 'cover', borderRadius: 8, border: '1px solid var(--border)', background: '#fff' }} onError={(e) => { e.currentTarget.onerror = null; e.currentTarget.src = fallbackThumb }} />
        ))}
        {vids.map((v, idx) => (
          <video key={idx} src={v} controls preload="metadata" style={{ width: 220, maxHeight: 130, borderRadius: 8, border: '1px solid var(--border)', background: '#0f172a' }} />
        ))}
        {pdfs.map((p, idx) => (
          <a key={idx} href={p} target="_blank" rel="noreferrer" className="btn ghost xs">📄 Tài liệu PDF #{idx + 1}</a>
        ))}
      </div>
    </div>
  )
}

async function sha256FileHex(file) {
  const buf = await file.arrayBuffer()
  const hashBuf = await crypto.subtle.digest('SHA-256', buf)
  return Array.from(new Uint8Array(hashBuf)).map(b => b.toString(16).padStart(2, '0')).join('')
}

export function Verify() {
  const [sp] = useSearchParams()
  const [mode, setMode] = useState('lookup') // lookup | rsa
  const [query, setQuery] = useState(sp.get('code') || sp.get('serial') || sp.get('hash') || '')
  const [fileInfo, setFileInfo] = useState(null)
  const [drag, setDrag] = useState(false)

  const [rsaForm, setRsaForm] = useState({ serial: '', content: '', signature: '' })
  const [res, setRes] = useState(null)
  const [err, setErr] = useState('')
  const [certSealLightbox, setCertSealLightbox] = useState(null)

  const runPublicVerify = async (overrideQuery) => {
    setErr('')
    const q = (overrideQuery ?? query).trim()
    if (!q) { setErr('Vui lòng nhập SHA-256 Hash, Mã hồ sơ hoặc Serial chứng thư, hoặc thả tệp tài liệu.'); return }
    try {
      const r = await api.verifyPublic({ query: q })
      setRes(r.data)
    } catch (e) { setErr(e.message) }
  }

  const runRsaVerify = async () => {
    setErr('')
    try {
      const r = await api.verifyPublic({ serial: rsaForm.serial, content: rsaForm.content, signature: rsaForm.signature })
      setRes(r.data)
    } catch (e) { setErr(e.message) }
  }

  useEffect(() => {
    const initial = sp.get('code') || sp.get('serial') || sp.get('hash')
    if (initial) runPublicVerify(initial)
  }, [])

  const handleFile = async (file) => {
    if (!file) return
    try {
      const hex = await sha256FileHex(file)
      setFileInfo({ name: file.name, size: file.size, hash: hex })
      setQuery(hex)
      await runPublicVerify(hex)
    } catch (e) { setErr(`Không tính được SHA-256 của tệp: ${e.message}`) }
  }

  const verdictStyle = res?.valid
    ? { border: 'var(--ok)', color: 'var(--ok)', title: 'HỢP LỆ — ĐÁNG TIN CẬY' }
    : { border: 'var(--err)', color: 'var(--err)', title: `KHÔNG HỢP LỆ (${res?.verdictCode || 'INVALID'})` }

  const exportVerifyTable = (type) => {
    if (type === 'pdf' && (res?.matchedEnvelope || res?.certificate)) {
      return api.exportVerifyReportPdf({
        code: res.matchedEnvelope?.code,
        serial: res.certificate?.serial,
        q: query
      })
    }
    const rows = []
    if (res?.certificate) {
      rows.push(['Chứng thư số', res.certificate.subject, res.certificate.serial, res.certificate.statusText, `${fmtDate(res.certificate.notBefore)} - ${fmtDate(res.certificate.notAfter)}`])
    }
    if (res?.matchedEnvelope) {
      rows.push(['Hồ sơ trình ký', res.matchedEnvelope.docName, res.matchedEnvelope.code, res.matchedEnvelope.statusText, res.matchedEnvelope.contentHash])
    }
    if (rows.length === 0) {
      rows.push(['Tra cứu công khai', query || 'Chưa có truy vấn', '—', 'Sẵn sàng kiểm chứng SHA-256 / CRL', fmtDateTime(new Date().toISOString())])
    }
    const payload = {
      title: 'Cổng Xác thực Chữ ký số & Chứng thư RSA',
      fileName: `minisign-xac-thuc.${type}`,
      headers: ['Phân loại', 'Tên tài liệu / Chủ thể', 'Mã / Serial', 'Trạng thái', 'Chi tiết SHA-256 / Hiệu lực'],
      rows
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  useVinaPageExport({
    title: 'Cổng Xác thực Chữ ký số Công khai',
    onExportExcel: () => exportVerifyTable('xlsx'),
    onExportPdf: () => exportVerifyTable('pdf')
  }, [res, query])

  return (
    <>
      <div className="card">
        <div className="card-header">
          <div>
            <h1 className="card-title">Cổng Xác thực Công khai (Hash / Hồ sơ / Chứng thư RSA)</h1>
            <div className="muted">Tính SHA-256 ngay trên trình duyệt (Web Crypto API) · Kiểm tra chuỗi chứng thư, thu hồi CRL &amp; hạn hiệu lực</div>
          </div>
          <div className="tabs" style={{ marginBottom: 0 }}>
            <button type="button" className={`tab-btn ${mode === 'lookup' ? 'active' : ''}`} onClick={() => setMode('lookup')}>Tra cứu File / Hash / Mã HS</button>
            <button type="button" className={`tab-btn ${mode === 'rsa' ? 'active' : ''}`} onClick={() => setMode('rsa')}>Xác thực Chữ ký RSA Base64</button>
          </div>
        </div>

        {err && <Flash msg={{ ok: false, text: err }} />}

        {mode === 'lookup' ? (
          <>
            <div
              className={`dropzone ${drag ? 'drag' : ''}`}
              onDragOver={e => { e.preventDefault(); setDrag(true) }}
              onDragLeave={() => setDrag(false)}
              onDrop={e => { e.preventDefault(); setDrag(false); handleFile(e.dataTransfer.files?.[0]) }}
              onClick={() => document.getElementById('verify-file-input')?.click()}
            >
              <input id="verify-file-input" type="file" style={{ display: 'none' }} onChange={e => handleFile(e.target.files?.[0])} />
              <div className="row" style={{ justifyContent: 'center', marginBottom: 6 }}>
                <Icon name="upload" size={20} />
                <strong>Kéo &amp; thả tệp PDF / XML / Văn bản vào đây hoặc bấm để chọn tệp</strong>
              </div>
              <div className="muted">Tệp được băm SHA-256 trực tiếp trên trình duyệt — dữ liệu gốc không rời khỏi thiết bị</div>
              {fileInfo && (
                <div className="pill" style={{ marginTop: 8 }}>
                  {fileInfo.name} ({fileInfo.size} B) → <span className="mono">{fileInfo.hash}</span>
                </div>
              )}
            </div>

            <div className="row" style={{ marginTop: 14, alignItems: 'flex-end' }}>
              <Field label="Hoặc nhập SHA-256 Hash / Mã hồ sơ (HS-...) / Số Serial chứng thư *">
                <input placeholder="VD: HS-2026-DS01 hoặc vnptca202601aabbcc01 hoặc mã băm 64 ký tự hex..." value={query} onChange={e => setQuery(e.target.value)}
                  onKeyDown={e => e.key === 'Enter' && runPublicVerify()} />
              </Field>
              <button type="button" className="btn sm" onClick={() => runPublicVerify()}><Icon name="shield" size={14} /> Kiểm tra ngay</button>
            </div>

            <div className="row" style={{ marginTop: 10 }}>
              <span className="muted">Kiểm tra nhanh:</span>
              <button type="button" className="btn ghost xs" onClick={() => { setQuery('HS-2026-DS01'); runPublicVerify('HS-2026-DS01') }}>HS-2026-DS01 (Hợp lệ)</button>
              <button type="button" className="btn ghost xs" onClick={() => { setQuery('HS-2026-DS05'); runPublicVerify('HS-2026-DS05') }}>HS-2026-DS05 (Đang ký 3 bước)</button>
              <button type="button" className="btn ghost xs" onClick={() => { setQuery('bkavca2026079988776607'); runPublicVerify('bkavca2026079988776607') }}>bkavca...07 (Đã thu hồi)</button>
            </div>
          </>
        ) : (
          <>
            <div className="form-grid" style={{ marginBottom: 10 }}>
              <Field label="Serial chứng thư *"><input placeholder="VD: 54c0ffee1234abcd5678" value={rsaForm.serial} onChange={e => setRsaForm({ ...rsaForm, serial: e.target.value })} /></Field>
            </div>
            <Field label="Nội dung tài liệu gốc *"><textarea rows={3} value={rsaForm.content} onChange={e => setRsaForm({ ...rsaForm, content: e.target.value })} /></Field>
            <div style={{ marginTop: 10 }}>
              <Field label="Chữ ký Base64 *"><textarea rows={3} value={rsaForm.signature} onChange={e => setRsaForm({ ...rsaForm, signature: e.target.value })} /></Field>
            </div>
            <div style={{ marginTop: 12 }}>
              <button type="button" className="btn sm" onClick={runRsaVerify}><Icon name="shield" size={14} /> Kiểm tra chữ ký RSA</button>
            </div>
          </>
        )}
      </div>

      {res && (
        <div className="card" style={{ borderLeft: `5px solid ${verdictStyle.border}` }}>
          <div className="card-header">
            <div>
              <h2 style={{ margin: 0, color: verdictStyle.color }}>{verdictStyle.title}</h2>
              <div style={{ marginTop: 4 }}>{res.msg}</div>
            </div>
            <div className="row">
              {res.qrPayload && <QrImg text={res.qrPayload} size={76} />}
              {(res.matchedEnvelope || res.certificate) && (
                <button type="button" className="btn ghost sm" onClick={() => api.exportVerifyReportPdf({
                  code: res.matchedEnvelope?.code,
                  serial: res.certificate?.serial,
                  q: query
                }).catch(e => setErr(e.message))}>
                  <Icon name="printer" size={14} /> In Phiếu Xác thực (PDF)
                </button>
              )}
            </div>
          </div>

          {res.certificate && (
            <>
              <div className="section-h" style={{ marginTop: 0 }}>Thông tin Chứng thư số (CA) &amp; Mẫu Con dấu</div>
              <div className="row" style={{ alignItems: 'stretch', gap: 14, marginBottom: 14 }}>
                <div className="dl" style={{ flex: 1, marginBottom: 0 }}>
                  <div className="dl-item"><span className="k">Chủ thể (CN)</span><span className="v">{res.certificate.subject}</span></div>
                  <div className="dl-item"><span className="k">Nhà cung cấp CA</span><span className="v">{res.certificate.providerName}</span></div>
                  <div className="dl-item"><span className="k">Serial</span><span className="v mono">{res.certificate.serial}</span></div>
                  <div className="dl-item"><span className="k">Trạng thái CTS</span><span className="v"><Badge text={res.certificate.statusText} css={res.certificate.statusCss} /></span></div>
                  <div className="dl-item"><span className="k">Hiệu lực</span><span className="v tnum">{fmtDate(res.certificate.notBefore)} – {fmtDate(res.certificate.notAfter)}</span></div>
                  {res.signedAt && <div className="dl-item"><span className="k">Thời điểm ký</span><span className="v tnum">{fmtDateTime(res.signedAt)}</span></div>}
                </div>
                {res.certificate.sealPreviewUrl && (
                  <button
                    type="button"
                    className="cert-seal-thumb-btn"
                    style={{ width: 220, height: 'auto', minHeight: 100, padding: 6 }}
                    title="Bấm để xem ảnh con dấu chứng thư phóng to"
                    onClick={() => setCertSealLightbox({
                      src: res.certificate.sealPreviewUrl,
                      title: res.certificate.subject,
                      subtitle: `${res.certificate.providerName} · Serial: ${res.certificate.serial} · ${res.certificate.statusText}`
                    })}
                  >
                    <img
                      src={res.certificate.sealPreviewUrl || buildSignSealSvgDataUrl(res.certificate.subject, res.certificate.serial)}
                      alt={`Con dấu ${res.certificate.subject}`}
                      className="cert-seal-thumb-img"
                      onError={(e) => { e.currentTarget.onerror = null; e.currentTarget.src = buildSignSealSvgDataUrl(res.certificate.subject, res.certificate.serial) }}
                    />
                    <span className="cert-seal-thumb-zoom"><Icon name="zoom-in" size={16} /></span>
                  </button>
                )}
              </div>
              <VinaImageLightbox
                open={!!certSealLightbox}
                src={certSealLightbox?.src || ''}
                title={certSealLightbox?.title || 'Ảnh chứng thư số'}
                subtitle={certSealLightbox?.subtitle || ''}
                onClose={() => setCertSealLightbox(null)}
              />
            </>
          )}

          {res.matchedEnvelope && (
            <>
              <div className="section-h">Hồ sơ trình ký khớp &amp; Chuỗi chứng thư người ký ({res.signerChain?.length || 0})</div>
              <div className="dl">
                <div className="dl-item"><span className="k">Mã hồ sơ</span><span className="v mono">{res.matchedEnvelope.code}</span></div>
                <div className="dl-item"><span className="k">Tài liệu</span><span className="v">{res.matchedEnvelope.docName}</span></div>
                <div className="dl-item"><span className="k">Giai đoạn / Trạng thái</span><span className="v">{res.matchedEnvelope.workflowStageText} ({res.matchedEnvelope.statusText})</span></div>
                <div className="dl-item" style={{ gridColumn: '1 / -1' }}><span className="k">SHA-256 Content Hash</span><span className="v mono" style={{ fontSize: 12 }}>{res.matchedEnvelope.contentHash}</span></div>
              </div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>Bước</th><th>Người ký / Vai trò</th><th>Chứng thư &amp; Nhà cung cấp</th><th>Trạng thái CTS</th><th>Trạng thái ký</th><th>Thời gian</th></tr></thead>
                  <tbody>
                    {(res.signerChain || []).map(s => (
                      <tr key={s.id}>
                        <td className="tnum">#{s.stepOrder}</td>
                        <td><strong>{s.signerName}</strong><div className="muted" style={{ fontSize: 11 }}>{s.roleName} · {s.signerEmail}</div></td>
                        <td><div className="cell-ellipsis">{s.certSubject}</div><div className="mono muted" style={{ fontSize: 11 }}>{s.certSerial} ({s.certProvider})</div></td>
                        <td><Badge text={s.certStatus} css={s.certStatusCss} /></td>
                        <td><Badge text={s.statusText} css={s.statusCss} /></td>
                        <td className="tnum muted">{s.signedAt ? fmtDateTime(s.signedAt) : '—'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </>
          )}

          {res.matchedLogs?.length > 0 && (
            <>
              <div className="section-h">Nhật ký ký số đối chiếu ({res.matchedLogs.length})</div>
              <div className="table-wrap">
                <table>
                  <thead><tr><th>Tài liệu</th><th>Người ký / Chủ thể</th><th>Serial</th><th>Thao tác</th><th>Thời điểm</th></tr></thead>
                  <tbody>
                    {res.matchedLogs.map(l => (
                      <tr key={l.id}>
                        <td>{l.docName}</td>
                        <td>{l.signerName || l.certSubject}</td>
                        <td className="mono">{l.certSerial}</td>
                        <td><span className="pill">{l.actionType}</span></td>
                        <td className="tnum muted">{fmtDateTime(l.createdAt)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </>
          )}
          <SignInlineMediaBox
            title="Hồ sơ Ảnh / Video eKYC / Tài liệu PDF đối chứng xác thực"
            subject={res.certificate?.subject || res.matchedEnvelope?.docName || 'Xác thực PKI'}
            serial={res.certificate?.serial || query || 'VERIFY'}
            storageKey={`minisign_verify_media:${res.matchedEnvelope?.code || res.certificate?.serial || 'public'}`}
          />
        </div>
      )}
    </>
  )
}

export function Sign() {
  const nav = useNavigate()
  const [sp] = useSearchParams()
  const [certs, setCerts] = useState([])
  const [f, setF] = useState({ certId: sp.get('certId') || '', docName: 'hopdong_dichvu.pdf', content: 'Hợp đồng cung ứng dịch vụ ký số & xác thực điện tử MiniSign năm 2026.' })
  const [drawnSig, setDrawnSig] = useState('')
  const [savingToCert, setSavingToCert] = useState(false)
  const [flashMsg, setFlashMsg] = useState(null)
  const [lightbox, setLightbox] = useState(null)
  const [res, setRes] = useState(null)
  const [err, setErr] = useState(null)
  const [usbStatus, setUsbStatus] = useState({ state: 'idle', text: 'Sẵn sàng dò PKCS#11 Local Agent tại http://127.0.0.1:18443/pkcs11/sign', sessionCode: '', digestBase64: '' })
  const [usbBusy, setUsbBusy] = useState(false)

  const loadCerts = async () => {
    try {
      const r = await api.certs()
      const usable = (r.data || []).filter(c => c.usable)
      setCerts(usable)
      setF(s => (!s.certId && usable[0] ? { ...s, certId: String(usable[0].id) } : s))
    } catch (e) { setErr(e.message) }
  }

  useEffect(() => { loadCerts() }, [])

  const activeCert = certs.find(c => String(c.id) === String(f.certId)) || certs[0] || null

  const doSign = async () => {
    try {
      const r = await api.sign({ certId: Number(f.certId), docName: f.docName, content: f.content })
      setRes({ ...r.data, drawnSignature: drawnSig || activeCert?.sealPreviewUrl || '', certSubject: activeCert?.subject || '' })
      setErr(null)
    } catch (e) { setErr(e.message); setRes(null) }
  }

  const doUsbTokenSign = async () => {
    if (!f.certId) return
    setUsbBusy(true)
    setErr(null)
    setUsbStatus({ state: 'probing', text: 'Bước 1/3: Đang băm SHA-256 Digest & dò PKCS#11 Agent tại http://127.0.0.1:18443/pkcs11/sign ...', sessionCode: '', digestBase64: '' })
    try {
      const prep = await api.usbPrepareDigest({
        certificateId: Number(f.certId),
        docName: f.docName,
        sourceContent: f.content,
        xmlOrPdfMode: f.docName.toLowerCase().endsWith('.pdf') ? 'PDF' : 'XML',
        bridgeTransport: 'HTTP',
        bridgeEndpoint: 'http://127.0.0.1:18443/pkcs11/sign'
      })
      const session = prep.data.session
      const digestBase64 = prep.data.digestBase64
      const sessionCode = session.sessionCode || session.SessionCode
      const hashHex = session.hashHex || session.HashHex

      // Probe local PKCS#11 Agent at 127.0.0.1:18443/pkcs11/sign
      let agentSignature = null
      try {
        const ctrl = new AbortController()
        const timer = setTimeout(() => ctrl.abort(), 1400)
        const localRes = await fetch('http://127.0.0.1:18443/pkcs11/sign', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            sessionCode,
            certSerial: activeCert?.serial,
            digestBase64,
            digestInfoBase64: session.digestInfoBase64 || session.DigestInfoBase64,
            algorithm: 'SHA256withRSA'
          }),
          signal: ctrl.signal
        })
        clearTimeout(timer)
        if (localRes.ok) {
          const agentJson = await localRes.json().catch(() => ({}))
          agentSignature = agentJson.signatureBase64 || agentJson.pkcs7Base64 || agentJson.signature || null
        }
      } catch {
        agentSignature = null
      }

      if (agentSignature) {
        const fin = await api.usbFinalizeSignature({
          sessionCode,
          signatureBase64: agentSignature,
          useServerFallback: false
        })
        const s = fin.data.session
        setUsbStatus({ state: 'connected', text: `Đã ký thành công qua USB Token PKCS#11 Agent (127.0.0.1:18443) · Phiên ${sessionCode}.`, sessionCode, digestBase64 })
        setRes({
          serial: s.certSerial || activeCert?.serial,
          algo: 'PKCS#11 USB Token (SHA256withRSA)',
          hash: s.hashHex || hashHex,
          signature: s.clientSignedHashBase64 || agentSignature,
          drawnSignature: drawnSig || activeCert?.sealPreviewUrl || '',
          certSubject: activeCert?.subject || ''
        })
      } else {
        // Agent unreachable -> clearly display status and execute instant Server HSM + Signature Pad fallback
        setUsbStatus({
          state: 'fallback',
          text: `Không thấy PKCS#11 Agent tại http://127.0.0.1:18443/pkcs11/sign — Đã tự động chuyển mượt sang Server HSM + Chữ ký tay (Phiên ${sessionCode}).`,
          sessionCode,
          digestBase64
        })
        const fin = await api.usbFinalizeSignature({
          sessionCode,
          useServerFallback: true
        })
        const s = fin.data.session
        setRes({
          serial: s.certSerial || activeCert?.serial,
          algo: 'Server HSM Fallback (PKCS#11 Bridge)',
          hash: s.hashHex || hashHex,
          signature: s.clientSignedHashBase64,
          drawnSignature: drawnSig || activeCert?.sealPreviewUrl || '',
          certSubject: activeCert?.subject || ''
        })
      }
    } catch (e) {
      setUsbStatus({ state: 'error', text: `Lỗi phiên USB Token: ${e.message}`, sessionCode: '', digestBase64: '' })
      setErr(e.message)
    } finally {
      setUsbBusy(false)
    }
  }

  const saveDrawnToCert = async () => {
    if (!activeCert || !drawnSig) return
    setSavingToCert(true)
    setFlashMsg(null)
    try {
      await api.updateCert(activeCert.id, {
        subject: activeCert.subject,
        providerName: activeCert.providerName,
        taxCode: activeCert.taxCode,
        sealImageUrl: drawnSig
      })
      setFlashMsg({ ok: true, text: `Đã lưu mẫu chữ ký tay mực đen vào chứng thư "${activeCert.subject}".` })
      await loadCerts()
    } catch (e) {
      setFlashMsg({ ok: false, text: e.message })
    } finally {
      setSavingToCert(false)
    }
  }

  const exportSignScreen = (type) => {
    const rows = res
      ? [[f.docName, res.serial, res.algo || 'SHA256withRSA', res.hash, res.signature?.slice(0, 40) + '...']]
      : certs.map(c => [c.subject, c.serial, c.providerName, `${fmtDate(c.notBefore)} - ${fmtDate(c.notAfter)}`, c.statusText])
    const payload = {
      title: res ? 'Kết quả Ký tài liệu SHA256withRSA' : 'Danh sách Chứng thư số Khả dụng cho Ký nhanh',
      fileName: `minisign-ky-truc-tiep.${type}`,
      headers: res
        ? ['Tài liệu', 'Serial CTS', 'Thuật toán', 'Mã băm SHA-256', 'Chữ ký Base64']
        : ['Chủ thể (CN)', 'Serial CTS', 'Nhà cung cấp CA', 'Hiệu lực', 'Trạng thái'],
      rows
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  useVinaPageExport({
    title: 'Cổng Ký tài liệu trực tiếp SHA256withRSA',
    onExportExcel: () => exportSignScreen('xlsx'),
    onExportPdf: () => exportSignScreen('pdf')
  }, [res, certs, f.docName])

  const stampPreviewSrc = drawnSig || activeCert?.sealPreviewUrl || ''

  return (
    <>
      <Flash msg={flashMsg} />
      <div className="sign-studio-grid">
        <div className="card" style={{ marginBottom: 0 }}>
          <div className="card-header">
            <div>
              <h1 className="card-title">Ký tài liệu trực tiếp (SHA256withRSA)</h1>
              <div className="muted">Chọn chứng thư số CA &amp; vẽ chữ ký tay trực tuyến trên bảng trắng mực đen</div>
            </div>
          </div>
          <div className="form-grid" style={{ marginBottom: 12 }}>
            <Field label="Chứng thư ký *">
              <select value={f.certId} onChange={e => setF({ ...f, certId: e.target.value })}>
                {certs.length === 0 && <option value="">-- Chưa có chứng thư số --</option>}
                {certs.map(c => <option key={c.id} value={c.id}>{c.subject} ({c.serial})</option>)}
              </select>
            </Field>
            <Field label="Tên tài liệu *">
              <input value={f.docName} onChange={e => setF({ ...f, docName: e.target.value })} />
            </Field>
          </div>
          <Field label="Nội dung tài liệu cần ký *">
            <textarea rows={5} value={f.content} onChange={e => setF({ ...f, content: e.target.value })} placeholder="Dán nội dung XML, JSON hoặc văn bản cần ký số…" />
          </Field>

          <div className="row" style={{ marginTop: 14, justifyContent: 'space-between', flexWrap: 'wrap', gap: 8 }}>
            <div className="row" style={{ gap: 8, flexWrap: 'wrap' }}>
              <button type="button" className="btn sm" onClick={doSign} disabled={!f.certId}><Icon name="pen" size={14} /> Ký số Server HSM</button>
              <button type="button" className="btn success sm" onClick={doUsbTokenSign} disabled={!f.certId || usbBusy}>
                <Icon name="key" size={14} /> {usbBusy ? 'Đang dò USB Token (18443)...' : 'Ký bằng USB Token (PKCS#11 Agent)'}
              </button>
              <button type="button" className="btn ghost sm" onClick={() => nav('/verify')}><Icon name="shield" size={14} /> Mở Cổng xác thực</button>
            </div>
            {drawnSig && activeCert && (
              <button type="button" className="btn ghost sm" disabled={savingToCert} onClick={saveDrawnToCert}>
                <Icon name="check" size={14} /> {savingToCert ? 'Đang lưu...' : 'Lưu chữ ký tay vào CTS'}
              </button>
            )}
          </div>

          <div style={{ marginTop: 12, padding: '10px 12px', borderRadius: 10, border: '1px solid var(--border)', background: 'var(--surface-subtle)' }}>
            <div className="row" style={{ justifyContent: 'space-between', marginBottom: 4 }}>
              <strong style={{ fontSize: 12.5 }}>Cầu nối USB Token PKCS#11 (127.0.0.1:18443) &amp; Dự phòng Server HSM</strong>
              <Badge
                text={usbStatus.state === 'connected' ? 'PKCS#11 ONLINE' : usbStatus.state === 'fallback' ? 'SERVER HSM FALLBACK' : usbStatus.state === 'probing' ? 'ĐANG DÒ AGENT' : 'SẴN SÀNG'}
                css={usbStatus.state === 'connected' ? 'success' : usbStatus.state === 'fallback' ? 'info' : usbStatus.state === 'error' ? 'danger' : 'secondary'}
              />
            </div>
            <div className="muted" style={{ fontSize: 12 }}>{usbStatus.text}</div>
            {usbStatus.digestBase64 && (
              <div className="mono muted" style={{ fontSize: 11, marginTop: 4 }}>SHA-256 Digest (Base64): {usbStatus.digestBase64}</div>
            )}
          </div>
        </div>

        <div className="card" style={{ marginBottom: 0 }}>
          <div className="card-header">
            <div>
              <h2 className="card-title">Bảng trắng ký tay trực tuyến (Chữ đen)</h2>
              <div className="muted">Viết chữ ký bằng chuột hoặc chạm màn hình — hiển thị nét đen trên nền trắng tinh</div>
            </div>
            <span className="badge primary">PNG nét đen</span>
          </div>

          <SignaturePad
            height={196}
            value={drawnSig}
            onChange={setDrawnSig}
            signerLabel={activeCert?.subject || 'Người ký MiniSign'}
            title="Bảng trắng vẽ chữ ký tay"
            subtitle="Mực đen (#0f172a) được chọn sẵn · Hỗ trợ chuột, trackpad & cảm ứng di động"
          />

          {activeCert && (
            <div className="sig-stamp-preview-card">
              <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
                <span style={{ fontSize: 12, fontWeight: 700, color: 'var(--brand)' }}>
                  Xem trước con dấu &amp; chữ ký hiển thị trên văn bản
                </span>
                {stampPreviewSrc && (
                  <button
                    type="button"
                    className="btn ghost xs"
                    onClick={() => setLightbox({
                      src: stampPreviewSrc,
                      title: drawnSig ? `Chữ ký tay — ${activeCert.subject}` : activeCert.subject,
                      subtitle: `Serial: ${activeCert.serial} · ${activeCert.providerName}`
                    })}
                  >
                    <Icon name="zoom-in" size={12} /> Xem phóng to
                  </button>
                )}
              </div>
              <div className="sig-stamp-preview-inner">
                <button
                  type="button"
                  className="sig-stamp-visual-btn"
                  onClick={() => stampPreviewSrc && setLightbox({
                    src: stampPreviewSrc,
                    title: drawnSig ? `Chữ ký tay — ${activeCert.subject}` : activeCert.subject,
                    subtitle: `Serial: ${activeCert.serial} · ${activeCert.providerName}`
                  })}
                  title="Bấm để xem ảnh chữ ký phóng to"
                >
                  {drawnSig ? (
                    <img src={drawnSig} alt="Chữ ký tay đã vẽ" className="sig-stamp-drawn-img" />
                  ) : (
                    <img
                      src={activeCert.sealPreviewUrl || `/api/v1/certs/${activeCert.id}/seal.svg`}
                      alt="Mẫu con dấu chứng thư"
                      className="sig-stamp-drawn-img"
                      onError={(e) => { e.currentTarget.onerror = null; e.currentTarget.src = buildSignSealSvgDataUrl(activeCert.subject, activeCert.serial) }}
                    />
                  )}
                </button>
                <div className="sig-stamp-meta">
                  <div className="sig-stamp-meta-badge">✓ Ký số điện tử hợp lệ</div>
                  <div style={{ fontWeight: 700, fontSize: 12.5, color: 'var(--text)' }}>{activeCert.subject}</div>
                  <div className="mono muted" style={{ fontSize: 11 }}>Serial: {activeCert.serial}</div>
                  <div className="muted" style={{ fontSize: 11 }}>CA: {activeCert.providerName} · {fmtDateTime(new Date().toISOString())}</div>
                </div>
              </div>
            </div>
          )}
          <SignInlineMediaBox
            title="Đính kèm Tài liệu PDF / Ảnh mẫu ký / Video eKYC phiên ký"
            subject={activeCert?.subject || f.docName}
            serial={activeCert?.serial || 'SIGN'}
            storageKey={`minisign_sign_media:${activeCert?.id || 'default'}`}
          />
        </div>
      </div>

      {err && <div style={{ marginTop: 14 }}><Flash msg={{ ok: false, text: err }} /></div>}
      {res && (
        <div className="card" style={{ marginTop: 16, borderLeft: '4px solid var(--ok)' }}>
          <div className="card-header"><h2 className="card-title" style={{ color: 'var(--ok)' }}>Đã ký số thành công</h2><Badge text={res.algo} css="success" /></div>
          <div className="row" style={{ alignItems: 'stretch', gap: 14 }}>
            <div className="dl" style={{ flex: 1, marginBottom: 0 }}>
              <div className="dl-item"><span className="k">Serial CTS</span><span className="v mono">{res.serial}</span></div>
              <div className="dl-item"><span className="k">SHA-256</span><span className="v mono" style={{ fontSize: 12 }}>{res.hash}</span></div>
              <div className="dl-item" style={{ gridColumn: '1 / -1' }}><span className="k">Chữ ký số (Base64)</span><span className="v mono" style={{ fontSize: 11.5 }}>{res.signature}</span></div>
            </div>
            {res.drawnSignature && (
              <button
                type="button"
                className="cert-seal-thumb-btn"
                style={{ width: 220, height: 'auto', minHeight: 110, padding: 8 }}
                onClick={() => setLightbox({
                  src: res.drawnSignature,
                  title: `Chữ ký văn bản ${f.docName}`,
                  subtitle: `Ký bởi ${res.certSubject || res.serial} · ${res.algo || 'SHA256withRSA'}`
                })}
                title="Bấm để xem ảnh chữ ký đã đóng"
              >
                <img src={res.drawnSignature} alt="Chữ ký đã đóng" className="cert-seal-thumb-img" />
                <span className="cert-seal-thumb-zoom"><Icon name="zoom-in" size={16} /></span>
              </button>
            )}
          </div>
        </div>
      )}

      <VinaImageLightbox
        open={!!lightbox}
        src={lightbox?.src || ''}
        title={lightbox?.title || 'Xem ảnh chữ ký'}
        subtitle={lightbox?.subtitle || ''}
        onClose={() => setLightbox(null)}
      />
    </>
  )
}

export function Logs() {
  const [paged, setPaged] = useState({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 })
  const [q, setQ] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(15)
  const [selected, setSelected] = useState(null)

  const load = (p = page, ps = pageSize) => api.signlogs({ q, page: p, pageSize: ps }).then(r => setPaged(r.data))
  useEffect(() => { load(page, pageSize) }, [page, pageSize])

  const exportTable = (type) => {
    const payload = {
      title: 'Nhật ký Ký số Toàn hệ thống',
      fileName: `minisign-nhat-ky-ky-so.${type}`,
      headers: ['Tài liệu', 'Chủ thể CTS', 'Serial CTS', 'Loại thao tác', 'SHA-256', 'Thời điểm'],
      rows: paged.items.map(l => [l.docName, l.cert, l.serial, l.actionType || 'Sign', l.hash, fmtDateTime(l.createdAt)])
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  useVinaPageExport({
    title: 'Nhật ký Ký số Toàn hệ thống',
    onExportExcel: () => exportTable('xlsx'),
    onExportPdf: () => exportTable('pdf')
  }, [paged.items])

  return (
    <>
      <div className="card">
        <div className="card-header">
          <h1 className="card-title">Nhật ký ký số toàn hệ thống</h1>
        </div>
        <div className="filter-bar">
          <div className="f-item" style={{ flex: 2 }}>
            <label>Tìm tài liệu / chủ thể / SHA-256 / mã hồ sơ</label>
            <input placeholder="VD: HopDong, HS-2026..." value={q} onChange={e => setQ(e.target.value)}
              onKeyDown={e => e.key === 'Enter' && (setPage(1), load(1, pageSize))} />
          </div>
          <button type="button" className="btn sm" onClick={() => { setPage(1); load(1, pageSize) }}><Icon name="search" size={14} /> Tìm</button>
        </div>
        <div className="table-wrap">
          <table>
            <thead><tr><th style={{ width: 64 }}>Con dấu</th><th>Tài liệu</th><th>Chủ thể</th><th>Serial CTS</th><th>Thao tác</th><th>SHA-256</th><th>Kích thước</th><th>Thời điểm</th><th></th></tr></thead>
            <tbody>
              {paged.items.map(l => (
                <tr key={l.id} className="clickable" onClick={() => setSelected(l)}>
                  <td>
                    <img
                      src={buildSignSealSvgDataUrl(l.cert || l.docName, l.serial)}
                      alt={l.cert || l.docName}
                      style={{ width: 52, height: 28, objectFit: 'cover', borderRadius: 4, border: '1px solid var(--border)', display: 'block' }}
                    />
                  </td>
                  <td><div className="cell-ellipsis"><strong>{l.docName}</strong></div></td>
                  <td><div className="cell-ellipsis">{l.cert}</div></td>
                  <td className="mono">{l.serial}</td>
                  <td><span className="pill">{l.actionType || 'Sign'}</span></td>
                  <td className="mono muted">{l.hash?.slice(0, 16)}…</td>
                  <td className="tnum">{l.contentLength} B</td>
                  <td className="muted tnum">{fmtDateTime(l.createdAt)}</td>
                  <td className="right"><span className="row-arrow">›</span></td>
                </tr>
              ))}
              {paged.items.length === 0 && <tr><td colSpan={9} className="muted" style={{ padding: 20 }}>Chưa có nhật ký nào.</td></tr>}
            </tbody>
          </table>
        </div>
        <Pager page={paged.page} pageSize={paged.pageSize} totalCount={paged.totalCount} totalPages={paged.totalPages}
          onPage={p => setPage(p)} onPageSize={ps => { setPageSize(ps); setPage(1) }} />
      </div>
      {selected && <SignLogDrawer log={selected} onClose={() => setSelected(null)} />}
    </>
  )
}
