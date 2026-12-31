import React, { useEffect, useRef, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { api, fmtDate, fmtDateTime } from '../api'
import { Badge, Field, Flash, Icon, Pager } from '../components/Ui'
import { SignaturePad } from '../components/SignaturePad'
import { SignLogDrawer } from './DashboardEnvelopes'
import { VinaImageLightbox, useVinaPageExport } from '../vinacore-ui/index.js'
import { createPublicVerifyFlow, publicVerifyPayload, publicVerifyResult, publicVerifyPrefill } from './publicVerifyState.mjs'
import './public-verify.css'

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

const publicVerifyFlow = createPublicVerifyFlow()
const emptyRsa = () => ({ serial: '', content: '', signature: '' })
const verifyOwner = () => window.location.pathname + window.location.search + window.location.hash

export function Verify() {
  const [sp] = useSearchParams()
  const urlOwner = verifyOwner()
  const [mode, setMode] = useState('lookup')
  const [query, setQuery] = useState(() => publicVerifyPrefill(sp))
  const [fileInfo, setFileInfo] = useState(null)
  const [drag, setDrag] = useState(false)
  const [hashing, setHashing] = useState(false)
  const [busy, setBusy] = useState(false)
  const [rsaForm, setRsaForm] = useState(emptyRsa)
  const [result, setResult] = useState(null)
  const [err, setErr] = useState('')
  const mounted = useRef(false)
  const fileInput = useRef(null)
  const flow = publicVerifyFlow

  // This public lookup is not an authoritative, tenant-scoped report.
  useVinaPageExport(null)

  const clear = () => {
    flow.invalidate()
    setResult(null)
    setErr('')
    setHashing(false)
    setDrag(false)
  }

  useEffect(() => {
    mounted.current = true
    const hide = () => { if (document.hidden) clear() }
    window.addEventListener('pagehide',clear)
    window.addEventListener('popstate',clear)
    window.addEventListener('hashchange',clear)
    window.addEventListener('vina:auth-changed',clear)
    window.addEventListener('sign:org-changed',clear)
    window.addEventListener('storage',clear)
    document.addEventListener('visibilitychange',hide)
    return () => {
      mounted.current = false
      flow.invalidate()
      window.removeEventListener('pagehide',clear)
      window.removeEventListener('popstate',clear)
      window.removeEventListener('hashchange',clear)
      window.removeEventListener('vina:auth-changed',clear)
      window.removeEventListener('sign:org-changed',clear)
      window.removeEventListener('storage',clear)
      document.removeEventListener('visibilitychange',hide)
    }
  }, [])

  useEffect(() => {
    clear()
    setMode('lookup')
    setQuery(publicVerifyPrefill(sp))
    setFileInfo(null)
    setRsaForm(emptyRsa())
  }, [urlOwner])

  const changeMode = (next) => {
    if (next === mode) return
    clear()
    setMode(next)
  }
  const changeQuery = (next) => { clear(); setFileInfo(null); setQuery(next) }
  const changeRsa = (key,next) => { clear(); setRsaForm(s => ({ ...s, [key]: next })) }
  const isCurrent = ticket => mounted.current && !document.hidden && flow.current(ticket,verifyOwner())

  const handleFile = async file => {
    if (!file || document.hidden) return
    clear()
    setFileInfo(null)
    setQuery('')
    const ticket = flow.capture(verifyOwner())
    setHashing(true)
    try {
      const hex = await sha256FileHex(file)
      if (!isCurrent(ticket)) return
      setFileInfo({ name: file.name, size: file.size, hash: hex })
      setQuery(hex)
    } catch {
      if (isCurrent(ticket)) setErr('Không tính được SHA-256 trên thiết bị. Hãy chọn lại tệp hoặc nhập mã băm.')
    } finally {
      if (isCurrent(ticket)) setHashing(false)
    }
  }

  const submit = async e => {
    e.preventDefault()
    if (hashing || busy || document.hidden || verifyOwner() !== urlOwner) return
    const payload = publicVerifyPayload(mode,query,rsaForm)
    if (!payload) { setErr('Hãy nhập mã cần tra cứu hoặc đủ thông tin kiểm tra RSA.'); return }
    const ticket = flow.begin(verifyOwner())
    if (!ticket) { setErr('Đang chờ yêu cầu trước. Không gửi thêm yêu cầu lúc này.'); return }
    setBusy(true); setErr(''); setResult(null)
    try {
      const response = await api.verifyPublic(payload,{ noReplay: true })
      if (isCurrent(ticket)) setResult({ ticket, value: publicVerifyResult(response.data,payload) })
    } catch {
      if (isCurrent(ticket)) setErr('Chưa nhận được kết quả xác định từ máy chủ. Không tự động gửi lại yêu cầu.')
    } finally {
      flow.finish(ticket)
      if (mounted.current) setBusy(false)
    }
  }

  const visible = result && isCurrent(result.ticket) ? result.value : null
  const canSubmit = !!publicVerifyPayload(mode,query,rsaForm) && !busy && !hashing
  return (
    <section className="public-verify" aria-labelledby="public-verify-title" data-no-row-detail="true">
      <header className="public-verify__intro">
        <span className="public-verify__mark" aria-hidden="true"><Icon name="shield" size={26}/></span>
        <div><h1 id="public-verify-title">Tra cứu tài liệu &amp; chữ ký số</h1><p>Đối chiếu mã hồ sơ, mã băm hoặc chữ ký RSA. Bạn chủ động quyết định khi gửi yêu cầu.</p></div>
      </header>
      <div className="public-verify__workspace">
        <section className="public-verify__entry" aria-label="Thông tin cần đối chiếu">
          <div className="public-verify__modes" role="group" aria-label="Phương thức kiểm tra">
            <button type="button" aria-pressed={mode === 'lookup'} onClick={() => changeMode('lookup')}>Tệp / Mã tra cứu</button>
            <button type="button" aria-pressed={mode === 'rsa'} onClick={() => changeMode('rsa')}>Chữ ký RSA</button>
          </div>
          <form className="public-verify__form" onSubmit={submit}>
            {mode === 'lookup' ? <>
              <div className={'public-verify__drop'+(drag?' is-drag':'')}
                onDragOver={e => { e.preventDefault(); setDrag(true) }}
                onDragLeave={() => setDrag(false)}
                onDrop={e => { e.preventDefault(); setDrag(false); handleFile(e.dataTransfer.files?.[0]) }}>
                <Icon name="upload" size={22}/>
                <strong>Tệp tài liệu của bạn</strong>
                <p>Kéo thả hoặc chọn tệp để tính SHA-256 tại thiết bị. Chưa gửi tệp hay mã băm lên máy chủ.</p>
                <input ref={fileInput} type="file" hidden onChange={e => { const f=e.target.files?.[0]; e.target.value=''; handleFile(f) }}/>
                <button type="button" className="public-verify__secondary" onClick={() => fileInput.current?.click()}>{hashing?'Đang tính mã băm…':'Chọn tệp'}</button>
              </div>
              {fileInfo && <div className="public-verify__file"><strong>{fileInfo.name}</strong><span>{fileInfo.size} byte · SHA-256 đã tính tại thiết bị</span></div>}
              <label htmlFor="public-verify-query">Mã hồ sơ, SHA-256 hoặc serial chứng thư</label>
              <input id="public-verify-query" autoComplete="off" spellCheck={false} value={query} onChange={e => changeQuery(e.target.value)} placeholder="Nhập mã cần đối chiếu" />
              <p className="public-verify__hint">Mã trong liên kết hoặc mã từ tệp chỉ điền sẵn. Nhấn Tra cứu để gửi.</p>
            </> : <>
              <label htmlFor="public-verify-serial">Serial chứng thư</label>
              <input id="public-verify-serial" autoComplete="off" spellCheck={false} value={rsaForm.serial} onChange={e => changeRsa('serial',e.target.value)} />
              <label htmlFor="public-verify-content">Nội dung gốc</label>
              <textarea id="public-verify-content" rows={4} value={rsaForm.content} onChange={e => changeRsa('content',e.target.value)} />
              <label htmlFor="public-verify-signature">Chữ ký Base64</label>
              <textarea id="public-verify-signature" rows={3} spellCheck={false} value={rsaForm.signature} onChange={e => changeRsa('signature',e.target.value)} />
              <p className="public-verify__hint">Chỉ kiểm tra RSA khi bạn đồng ý gửi serial, nội dung và chữ ký đã nhập.</p>
            </>}
            <button className="public-verify__primary" type="submit" disabled={!canSubmit}>
              {busy && <span className="public-verify__spinner" aria-hidden="true"/>}
              {busy?'Đang chờ máy chủ…':mode==='lookup'?'Tra cứu':'Kiểm tra RSA'}
            </button>
          </form>
        </section>
        <section className="public-verify__report" aria-label="Kết quả đối chiếu" aria-busy={busy}>
          <h2>Kết quả đối chiếu</h2>
          <div className="public-verify__outcome" data-kind={visible?.kind || 'idle'} role="status" aria-live="polite" aria-atomic="true">
            {err ? <><strong>Chưa có kết quả xác định</strong><p>{err}</p></>
              : busy ? <><strong>Đang chờ phản hồi</strong><p>Không cần gửi lại yêu cầu.</p></>
              : visible ? <><strong>{visible.title}</strong><p>{visible.detail}</p></>
              : <><strong>Chưa tra cứu</strong><p>Điền thông tin ở bên cạnh và chủ động gửi yêu cầu để xem phản hồi.</p></>}
          </div>
          <div className="public-verify__limits">
            <strong>Phạm vi kết quả</strong>
            <p>Đây là phản hồi từ hệ thống MiniSign theo dữ liệu hiện có, không phải xác nhận độc lập của CA, CRL hay giá trị pháp lý của chữ ký.</p>
            <p>Thông tin cá nhân, con dấu, QR và phiếu xác thực chưa hiển thị tại cổng công khai khi chưa xác minh phạm vi dữ liệu.</p>
          </div>
        </section>
      </div>
    </section>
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
