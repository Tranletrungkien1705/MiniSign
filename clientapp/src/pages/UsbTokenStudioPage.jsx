import React, { useEffect, useState } from 'react'
import { api, fmtDateTime } from '../api'
import { Badge, Field, Flash, Icon, Pager } from '../components/Ui'

export function UsbTokenStudioPage() {
  const [certs, setCerts] = useState([])
  const [bridgeInfo, setBridgeInfo] = useState(null)
  const [localProbeMsg, setLocalProbeMsg] = useState('')
  const [readCertResult, setReadCertResult] = useState(null)

  const [form, setForm] = useState({
    certificateId: '',
    docName: 'HopDong_ThueXe_2026.xml',
    xmlOrPdfMode: 'XML',
    bridgeTransport: 'HTTP',
    sourceContent: '<HopDong><SoHD>HD-2026-USB-001</SoHD><BenA>Công ty CP Ô tô Đông Đô</BenA><TongTien>1250000000</TongTien></HopDong>'
  })
  const [prepared, setPrepared] = useState(null)
  const [clientSigB64, setClientSigB64] = useState('')
  const [sessions, setSessions] = useState({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 })
  const [q, setQ] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(15)
  const [flash, setFlash] = useState(null)

  const loadMeta = async () => {
    try {
      const [cs, app] = await Promise.all([
        api.certs(),
        api.usbCheckApp({ networkID: 'DEMO', orgID: '1001', mst: '0108998877', solutionCode: 'QCONTRACT' })
      ])
      const usable = (cs.data || []).filter(c => c.usable)
      setCerts(usable)
      if (usable[0]) setForm(s => ({ ...s, certificateId: s.certificateId || String(usable[0].id) }))
      setBridgeInfo(app.data)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const loadSessions = async (p = page, ps = pageSize, search = q) => {
    try {
      const r = await api.usbSessions({ q: search, page: p, pageSize: ps })
      setSessions(r.data)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  useEffect(() => { loadMeta() }, [])
  useEffect(() => { loadSessions(page, pageSize, q) }, [page, pageSize, q])

  const readTokenCert = async () => {
    try {
      const r = await api.usbReadCert({ certificateId: form.certificateId ? Number(form.certificateId) : null })
      setReadCertResult(r.data)
      setFlash({ ok: true, text: `Đã đọc chứng thư ${r.data?.data?.serialNumber || r.data?.Data?.SerialNumber || ''} qua PKCS#11 Bridge Reader.` })
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const probeLocalWindowsAgent = async () => {
    setLocalProbeMsg('Đang kiểm tra http://localhost:19898/api/Signature/CheckApp ...')
    try {
      const ctrl = new AbortController()
      const timer = setTimeout(() => ctrl.abort(), 1200)
      const res = await fetch('http://localhost:19898/api/Signature/CheckApp', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ NetworkID: 'DEMO', OrgID: '1001', MST: '0108998877', SolutionCode: 'QCONTRACT' }),
        signal: ctrl.signal
      })
      clearTimeout(timer)
      if (res.ok) setLocalProbeMsg('Kết nối thành công tới Agent USB Token cục bộ tại localhost:19898!')
      else setLocalProbeMsg(`Agent phản hồi HTTP ${res.status} — sẵn sàng dùng Server Fallback PKCS#1/XAdES.`)
    } catch {
      setLocalProbeMsg('Không tìm thấy phần mềm USB Token cục bộ trên máy trạm (localhost:19898) — Tự động chuyển sang chế độ Server RSA/XAdES Fallback.')
    }
  }

  const stepPrepareHash = async () => {
    try {
      const r = await api.usbPrepareHash({
        certificateId: form.certificateId ? Number(form.certificateId) : null,
        docName: form.docName,
        sourceContent: form.sourceContent,
        xmlOrPdfMode: form.xmlOrPdfMode,
        bridgeTransport: form.bridgeTransport
      })
      setPrepared(r.data.session)
      setFlash({ ok: true, text: r.data.msg })
      loadSessions()
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const stepFinalize = async (useFallback) => {
    if (!prepared?.sessionCode) { setFlash({ ok: false, text: 'Hãy chạy Bước 2: Prepare Hash trước.' }); return }
    try {
      const r = await api.usbFinalizeSignature({
        sessionCode: prepared.sessionCode,
        clientSignedHashBase64: useFallback ? null : clientSigB64,
        useServerFallback: useFallback
      })
      setPrepared(r.data.session)
      setFlash({ ok: true, text: r.data.msg })
      loadSessions()
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const d = readCertResult?.data || readCertResult?.Data

  return (
    <>
      <div className="card">
        <div className="card-header">
          <div>
            <h1 className="card-title">Ký số USB Token / HSM Bridge (Giao thức PKCS#11 DigestInfo)</h1>
            <div className="muted">Tương thích Agent cục bộ WebSocket / HTTP (`SignatureController`: CheckApp · GetCertificateInfo · SignData) &amp; Server RSA/XAdES Fallback</div>
          </div>
          <div className="row">
            <button type="button" className="btn ghost sm" onClick={() => api.exportUsbTokenExcel().catch(e => setFlash({ ok: false, text: e.message }))}>
              <Icon name="file" size={14} /> Xuất Excel (.xlsx)
            </button>
            <button type="button" className="btn ghost sm" onClick={() => api.exportUsbTokenPdf().catch(e => setFlash({ ok: false, text: e.message }))}>
              <Icon name="printer" size={14} /> In / Tải PDF
            </button>
          </div>
        </div>

        <Flash msg={flash} />

        <div className="dl">
          <div className="dl-item"><span className="k">Giao thức Bridge</span><span className="v">{bridgeInfo?.protocol || 'idn.ESign.Application PKCS#11 Bridge'}</span></div>
          <div className="dl-item"><span className="k">HTTP Endpoint</span><span className="v mono">{bridgeInfo?.endpoints?.httpSignData || 'http://localhost:19898/api/Signature/SignData'}</span></div>
          <div className="dl-item"><span className="k">WebSocket Bridge</span><span className="v mono">{bridgeInfo?.endpoints?.wsBridge || 'ws://127.0.0.1:18080/esign'}</span></div>
          <div className="dl-item">
            <span className="k">Dò Agent máy trạm</span>
            <button type="button" className="btn ghost xs" style={{ marginTop: 4 }} onClick={probeLocalWindowsAgent}>Kiểm tra Token Localhost</button>
          </div>
        </div>
        {localProbeMsg && <div className="flash ok">{localProbeMsg}</div>}

        <div className="section-h">Bước 1 · Đọc Chứng thư số USB Token / HSM (`GetCertificateInfo`)</div>
        <div className="filter-bar">
          <div className="f-item">
            <label>Chọn Chứng thư / Token CKS</label>
            <select value={form.certificateId} onChange={e => setForm({ ...form, certificateId: e.target.value })}>
              {certs.map(c => <option key={c.id} value={c.id}>{c.subject} ({c.serial} · {c.providerName})</option>)}
            </select>
          </div>
          <button type="button" className="btn ghost sm" onClick={readTokenCert}><Icon name="key" size={14} /> Đọc thông tin Token</button>
        </div>

        {d && (
          <div className="dl">
            <div className="dl-item"><span className="k">Subject CN</span><span className="v">{d.subject?.cn || d.Subject?.CN}</span></div>
            <div className="dl-item"><span className="k">Serial Number</span><span className="v mono">{d.serialNumber || d.SerialNumber}</span></div>
            <div className="dl-item"><span className="k">MST / TaxCode</span><span className="v mono">{d.mst || d.MST}</span></div>
            <div className="dl-item"><span className="k">Hiệu lực</span><span className="v tnum">{d.notBefore || d.NotBefore} → {d.notAfter || d.NotAfter}</span></div>
          </div>
        )}

        <div className="section-h">Bước 2 · Chuẩn bị SHA-256 DigestInfo (`POST /api/v1/usb-token/prepare-hash`)</div>
        <div className="form-grid" style={{ marginBottom: 10 }}>
          <Field label="Tên tài liệu *"><input value={form.docName} onChange={e => setForm({ ...form, docName: e.target.value })} /></Field>
          <Field label="Định dạng đầu ra">
            <select value={form.xmlOrPdfMode} onChange={e => setForm({ ...form, xmlOrPdfMode: e.target.value })}>
              <option value="XML">XML XAdES-BES</option>
              <option value="PDF">PDF PAdES Container</option>
              <option value="HASH">Raw PKCS#1 Hash</option>
            </select>
          </Field>
          <Field label="Kênh giao tiếp Bridge">
            <select value={form.bridgeTransport} onChange={e => setForm({ ...form, bridgeTransport: e.target.value })}>
              <option value="HTTP">HTTP Local Bridge (19898)</option>
              <option value="WS">WebSocket PKCS#11 (18080)</option>
            </select>
          </Field>
        </div>
        <Field label="Nội dung tài liệu XML / Text gốc *">
          <textarea rows={3} className="mono" value={form.sourceContent} onChange={e => setForm({ ...form, sourceContent: e.target.value })} />
        </Field>
        <div className="row" style={{ marginTop: 10 }}>
          <button type="button" className="btn sm" onClick={stepPrepareHash}><Icon name="shield" size={14} /> 1. Chuẩn bị Hash SHA-256</button>
          {prepared && (
            <button type="button" className="btn success sm" onClick={() => stepFinalize(true)}>
              <Icon name="pen" size={14} /> 2. Ký Server RSA / XAdES Fallback &amp; Ghép chữ ký
            </button>
          )}
        </div>

        {prepared && (
          <div className="card" style={{ marginTop: 14, background: 'var(--surface-subtle)' }}>
            <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
              <strong>Phiên ký: <span className="mono">{prepared.sessionCode}</span></strong>
              <Badge text={prepared.status} css={prepared.status === 'HASH_PREPARED' ? 'warning' : 'success'} />
            </div>
            <div className="dl">
              <div className="dl-item"><span className="k">SHA-256 Hex</span><span className="v mono" style={{ fontSize: 11.5 }}>{prepared.hashHex}</span></div>
              <div className="dl-item"><span className="k">ASN.1 DigestInfo (Base64)</span><span className="v mono" style={{ fontSize: 11.5 }}>{prepared.digestInfoBase64}</span></div>
            </div>
            <Field label="Hoặc dán Chữ ký Hash Base64 từ USB Token ngoài (ClientSignedHashBase64)">
              <div className="row">
                <input className="mono" placeholder="Base64 chữ ký RSA từ thiết bị USB Token..." value={clientSigB64} onChange={e => setClientSigB64(e.target.value)} />
                <button type="button" className="btn ghost sm" onClick={() => stepFinalize(false)}>Ghép chữ ký Client</button>
              </div>
            </Field>
            {prepared.signedEnvelopeOutput && (
              <div style={{ marginTop: 10 }}>
                <Field label="Kết quả Gói Chữ ký XAdES / PAdES đã ghép">
                  <textarea readOnly rows={3} className="mono" value={prepared.signedEnvelopeOutput} />
                </Field>
              </div>
            )}
          </div>
        )}
      </div>

      <div className="card">
        <div className="card-header">
          <h2 className="card-title">Lịch sử Phiên ký USB Token / Bridge ({sessions.totalCount})</h2>
          <div style={{ minWidth: 240 }}>
            <input placeholder="Lọc mã phiên, tài liệu, hash..." value={q} onChange={e => { setQ(e.target.value); setPage(1) }} />
          </div>
        </div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Mã phiên</th><th>Kênh</th><th>Tài liệu</th><th>Chứng thư &amp; Serial</th><th>SHA-256</th><th>Trạng thái</th><th>Thời gian</th></tr></thead>
            <tbody>
              {(sessions.items || []).map(s => (
                <tr key={s.id}>
                  <td className="mono"><strong>{s.sessionCode}</strong></td>
                  <td><span className="pill">{s.bridgeTransport} · {s.xmlOrPdfMode}</span></td>
                  <td>{s.docName}</td>
                  <td><div>{s.certSubject}</div><div className="mono muted" style={{ fontSize: 11 }}>{s.certSerial}</div></td>
                  <td className="mono muted" style={{ fontSize: 11 }}>{(s.hashHex || '').slice(0, 20)}...</td>
                  <td><Badge text={s.status} css={s.status === 'HASH_PREPARED' ? 'warning' : 'success'} /></td>
                  <td className="tnum muted">{fmtDateTime(s.finalizedAtUtc || s.createdAtUtc)}</td>
                </tr>
              ))}
              {(!sessions.items || sessions.items.length === 0) && <tr><td colSpan={7} className="center muted">Chưa có phiên ký nào.</td></tr>}
            </tbody>
          </table>
        </div>
        <Pager page={sessions.page || page} pageSize={sessions.pageSize || pageSize} totalCount={sessions.totalCount || 0} totalPages={sessions.totalPages || 1} onPage={setPage} onPageSize={s => { setPageSize(s); setPage(1) }} />
      </div>
    </>
  )
}
