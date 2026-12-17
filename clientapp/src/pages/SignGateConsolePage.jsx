import React, { useEffect, useState } from 'react'
import { useSearchParams } from 'react-router-dom'
import { api, fmtDateTime } from '../api'
import { Badge, Field, Flash, Icon, Modal, Pager } from '../components/Ui'
import { useVinaPageExport } from '../vinacore-ui/index.js'

export function SignGateConsolePage() {
  const [sp, setSp] = useSearchParams()
  const initTab = sp.get('tab')
  const validTabs = ['queue', 'vaults', 'tsa', 'crl', 'ledger', 'webhooks']
  const [tab, setTabState] = useState(validTabs.includes(initTab) ? initTab : 'queue')
  const setTab = (next) => {
    setTabState(next)
    setSp({ tab: next }, { replace: true })
  }
  useEffect(() => {
    const t = sp.get('tab')
    if (validTabs.includes(t)) setTabState(t)
  }, [sp])
  const [overview, setOverview] = useState(null)
  const [certs, setCerts] = useState([])
  const [data, setData] = useState({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 })
  const [q, setQ] = useState('')
  const [channelFilter, setChannelFilter] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(15)
  const [flash, setFlash] = useState(null)

  const [vaultModal, setVaultModal] = useState(false)
  const [vf, setVf] = useState({ vaultCode: '', taxCode: '', tenantOrgName: '', certificateId: '', hsmSlotLabel: 'HSM-SLOT-01', signingMode: 'RemoteHSM', pinPolicy: 'SHA256withRSA · OTP', webhookUrl: '' })

  const [reqModal, setReqModal] = useState(false)
  const [rf, setRf] = useState({ channel: 'TVAN', docType: 'XML_TT78', docName: 'HoaDon_0000991.xml', sourceContent: '<HDon><DLHDon><TTChung><SHDon>0000991</SHDon></TTChung></DLHDon></HDon>', certificateId: '', callbackWebhookUrl: 'https://qinvoice.vinacore.vn/hooks/tt78-signed', requestedBy: 'SignGate Console', autoSign: true })

  const [hashForm, setHashForm] = useState({ hashHex: 'e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855', docName: 'hash-remote-doc.xml', channel: 'RSSP_HASH', certificateId: '' })
  const [tsaInput, setTsaInput] = useState({ hashHex: '', tsaAuthority: 'VinaCore TSA Authority (RFC-3161)', requestCode: '' })
  const [crlInput, setCrlInput] = useState({ certSerial: '', checkType: 'OCSP' })
  const [whInput, setWhInput] = useState({ targetUrl: 'https://tvan.vinacore.vn/api/hooks/signgate', eventType: 'signgate.manual.ping', requestCode: '' })

  const loadMeta = async () => {
    try {
      const [ov, cs] = await Promise.all([api.signgateOverview(), api.certs()])
      setOverview(ov.data)
      setCerts((cs.data || []).filter(c => c.usable))
      const firstId = (cs.data || []).find(c => c.usable)?.id || ''
      setVf(s => ({ ...s, certificateId: s.certificateId || firstId }))
      setRf(s => ({ ...s, certificateId: s.certificateId || firstId }))
      setHashForm(s => ({ ...s, certificateId: s.certificateId || firstId }))
      setCrlInput(s => ({ ...s, certSerial: s.certSerial || (cs.data?.[0]?.serial || '') }))
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const loadTab = async (t = tab, p = page, ps = pageSize, search = q, ch = channelFilter) => {
    try {
      let r
      if (t === 'vaults') r = await api.signgateVaults({ q: search, page: p, pageSize: ps })
      else if (t === 'queue') r = await api.signgateRequests({ q: search, channel: ch, page: p, pageSize: ps })
      else if (t === 'tsa') r = await api.signgateTsaStamps({ q: search, page: p, pageSize: ps })
      else if (t === 'crl') r = await api.signgateCrlChecks({ q: search, page: p, pageSize: ps })
      else if (t === 'ledger') r = await api.signgateAuditLedger({ q: search, page: p, pageSize: ps })
      else r = await api.signgateWebhooks({ q: search, page: p, pageSize: ps })
      setData(r.data)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  useEffect(() => { loadMeta() }, [])
  useEffect(() => { loadTab(tab, page, pageSize, q, channelFilter) }, [tab, page, pageSize, q, channelFilter])

  const notifyAndReload = (ok, text) => {
    setFlash({ ok, text })
    loadMeta()
    loadTab()
  }

  const saveVault = async () => {
    try {
      const r = await api.upsertSigngateVault({ ...vf, certificateId: vf.certificateId ? Number(vf.certificateId) : null })
      setVaultModal(false)
      notifyAndReload(true, r.data.msg)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const removeVault = async (id) => {
    try {
      const r = await api.deleteSigngateVault(id)
      notifyAndReload(true, r.data.msg)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const createRequest = async () => {
    try {
      const r = await api.createSigngateRequest({ ...rf, certificateId: rf.certificateId ? Number(rf.certificateId) : null })
      setReqModal(false)
      notifyAndReload(true, r.data.msg)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const signRequestNow = async (id) => {
    try {
      const r = await api.signSigngateRequest(id, { addTsa: true })
      notifyAndReload(true, r.data.msg)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const runRemoteHashSign = async () => {
    try {
      const r = await api.signgateRemoteHashSign({ ...hashForm, certificateId: hashForm.certificateId ? Number(hashForm.certificateId) : null, addTsa: true })
      notifyAndReload(true, `${r.data.msg} (RSA Sig: ${r.data.result?.signatureBase64?.slice(0, 28)}...)`)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const issueTsa = async () => {
    try {
      const hex = tsaInput.hashHex.trim() || hashForm.hashHex
      const r = await api.signgateTsaStamp({ ...tsaInput, hashHex: hex })
      notifyAndReload(true, r.data.msg)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const checkCrlOcsp = async () => {
    try {
      const r = await api.signgateVerifyCrl(crlInput)
      notifyAndReload(true, r.data.msg)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const sendWebhook = async () => {
    try {
      const r = await api.createSigngateWebhook(whInput)
      notifyAndReload(true, r.data.msg)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const redeliverWebhook = async (id) => {
    try {
      const r = await api.dispatchSigngateWebhook(id)
      notifyAndReload(true, r.data.msg)
    } catch (e) { setFlash({ ok: false, text: e.message }) }
  }

  const exportSignGateTab = (type) => {
    const items = data.items || []
    const tabSpecs = {
      queue: {
        title: 'SignGate Hàng đợi Ký Tập trung & Remote Hash',
        file: `minisign-signgate-queue.${type}`,
        headers: ['Mã yêu cầu', 'Kênh', 'Tài liệu', 'SHA-256', 'TSA', 'Trạng thái', 'Webhook'],
        rows: items.map(r => [r.requestCode, r.channel, r.docName, (r.payloadHashSha256 || '').slice(0, 24), r.tsaTokenId || '—', r.status, r.webhookStatus])
      },
      vaults: {
        title: 'Cổng ký số - Kho chữ ký số của đơn vị',
        file: `minisign-signgate-vaults.${type}`,
        headers: ['Mã Vault', 'MST', 'Đơn vị', 'Serial CTS', 'Chế độ / Slot HSM', 'Trạng thái'],
        rows: items.map(v => [v.vaultCode, v.taxCode, v.tenantOrgName, v.certSerial, `${v.signingMode} · ${v.hsmSlotLabel}`, v.status])
      },
      tsa: {
        title: 'SignGate Nhật ký Tem Thời gian RFC-3161 TSA',
        file: `minisign-signgate-tsa.${type}`,
        headers: ['Stamp Token', 'Thuật toán & OID', 'SHA-256 Digest', 'TSA Authority', 'Thời điểm UTC'],
        rows: items.map(t => [t.stampToken, `${t.digestAlgorithm} · ${t.policyOid}`, (t.hashHex || '').slice(0, 28), t.tsaAuthority, fmtDateTime(t.genTimeUtc)])
      },
      crl: {
        title: 'SignGate Kiểm tra Trạng thái Thu hồi CRL / OCSP',
        file: `minisign-signgate-crl.${type}`,
        headers: ['Serial CTS', 'Giao thức', 'Kết quả', 'Diễn giải', 'Responder', 'Thời gian'],
        rows: items.map(c => [c.certSerial, c.checkType, c.revocationStatus, c.summary, c.responderUrl, fmtDateTime(c.checkedAtUtc)])
      },
      ledger: {
        title: 'SignGate Sổ cái Kiểm toán Chữ ký (Audit Ledger)',
        file: `minisign-signgate-ledger.${type}`,
        headers: ['ID Ledger', 'Nguồn', 'Mã tham chiếu', 'Chủ thể', 'Tài liệu', 'Kết quả', 'Thời điểm'],
        rows: items.map(l => [l.id, l.source, l.refCode, l.subject, l.docName, l.result, fmtDateTime(l.timestampUtc)])
      },
      webhooks: {
        title: 'SignGate Nhật ký Webhook Callback',
        file: `minisign-signgate-webhooks.${type}`,
        headers: ['Event Code', 'Event Type', 'Target URL', 'HTTP', 'Lần gửi', 'Trạng thái'],
        rows: items.map(w => [w.eventCode, w.eventType, w.targetUrl, w.httpStatus, w.attemptCount, w.status])
      }
    }
    const spec = tabSpecs[tab]
    if (!spec) {
      return type === 'xlsx' ? api.exportSignGateExcel() : api.exportSignGatePdf()
    }
    const payload = { title: spec.title, fileName: spec.file, headers: spec.headers, rows: spec.rows }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  useVinaPageExport({
    title: `SignGate Console (${tab.toUpperCase()})`,
    onExportExcel: () => exportSignGateTab('xlsx'),
    onExportPdf: () => exportSignGateTab('pdf')
  }, [tab, data.items])

  return (
    <>
      <div className="card">
        <div className="card-header">
          <div>
            <h1 className="card-title">SignGate Gateway Console (Ký tập trung, HSM Vault, TSA &amp; CRL/OCSP)</h1>
            <div className="muted">Cổng tích hợp ký số tập trung đa phân hệ TVAN · Qinvoice · QContract · KMS — Chuẩn RSSP &amp; RFC-3161</div>
          </div>
          <div className="row">
            <button type="button" className="btn sm" onClick={() => setReqModal(true)}>
              <Icon name="plus" size={14} /> Tạo yêu cầu SignGate
            </button>
          </div>
        </div>

        <Flash msg={flash} />

        {overview && (
          <div className="kpi-grid">
            <div className="kpi"><div className="kpi-label">Kho chữ ký số của đơn vị</div><div className="kpi-val">{overview.vaultCount}</div><div className="kpi-sub"><span>Đang hoạt động: {overview.activeVaultCount}</span></div></div>
            <div className="kpi"><div className="kpi-label">Hàng đợi SignGate</div><div className="kpi-val">{overview.requestCount}</div><div className="kpi-sub"><span>Đã ký: {overview.signedCount} · Chờ: {overview.queuedCount}</span></div></div>
            <div className="kpi"><div className="kpi-label">Tem thời gian TSA</div><div className="kpi-val">{overview.tsaCount}</div><div className="kpi-sub"><span>RFC-3161 OID SHA-256</span></div></div>
            <div className="kpi"><div className="kpi-label">Kiểm tra CRL / OCSP</div><div className="kpi-val">{overview.crlOcspCount}</div><div className="kpi-sub"><span>Phát hiện thu hồi: {overview.revokedDetected}</span></div></div>
            <div className="kpi"><div className="kpi-label">Webhook Callbacks</div><div className="kpi-val">{overview.webhookDelivered}/{overview.webhookCount}</div><div className="kpi-sub"><span>Delivered HTTP 200</span></div></div>
          </div>
        )}

        <div className="tabs">
          <button type="button" className={`tab-btn ${tab === 'queue' ? 'active' : ''}`} onClick={() => { setTab('queue'); setPage(1) }}>Hàng đợi &amp; Remote Hash</button>
          <button type="button" className={`tab-btn ${tab === 'vaults' ? 'active' : ''}`} onClick={() => { setTab('vaults'); setPage(1) }}>Kho chữ ký số của đơn vị</button>
          <button type="button" className={`tab-btn ${tab === 'tsa' ? 'active' : ''}`} onClick={() => { setTab('tsa'); setPage(1) }}>TSA Timestamp (XAdES/PAdES)</button>
          <button type="button" className={`tab-btn ${tab === 'crl' ? 'active' : ''}`} onClick={() => { setTab('crl'); setPage(1) }}>CRL / OCSP Guard</button>
          <button type="button" className={`tab-btn ${tab === 'ledger' ? 'active' : ''}`} onClick={() => { setTab('ledger'); setPage(1) }}>Audit Ledger</button>
          <button type="button" className={`tab-btn ${tab === 'webhooks' ? 'active' : ''}`} onClick={() => { setTab('webhooks'); setPage(1) }}>Webhook Callbacks</button>
        </div>

        {(tab === 'tsa' || tab === 'queue') && (
          <div className="flash ok" style={{ marginBottom: 12 }}>
            <span><strong>Chuẩn Ký số B5:</strong> Hỗ trợ đồng thời <b>XAdES-BES</b> (XML TT78), <b>PAdES-LTV</b> (PDF dài hạn) &amp; đóng dấu thời gian <b>RFC-3161 TSA</b> (SHA-256).</span>
          </div>
        )}

        <div className="filter-bar">
          <div className="f-item"><label>Tìm kiếm</label><input placeholder="Mã yêu cầu, tài liệu, serial, SHA-256..." value={q} onChange={e => { setQ(e.target.value); setPage(1) }} /></div>
          {tab === 'queue' && (
            <div className="f-item" style={{ maxWidth: 180 }}>
              <label>Kênh tích hợp</label>
              <select value={channelFilter} onChange={e => { setChannelFilter(e.target.value); setPage(1) }}>
                <option value="">Tất cả kênh</option>
                <option value="TVAN">TVAN Thuế</option>
                <option value="QINVOICE">Qinvoice TT78</option>
                <option value="QCONTRACT">QContract</option>
                <option value="RSSP_HASH">RSSP Hash</option>
              </select>
            </div>
          )}
          {tab === 'vaults' && (
            <button type="button" className="btn sm" onClick={() => setVaultModal(true)}><Icon name="plus" size={14} /> Thêm CKS Vault</button>
          )}
        </div>

        {tab === 'queue' && (
          <>
            <div className="card" style={{ background: 'var(--brand-soft)', borderColor: 'var(--brand-border)' }}>
              <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
                <strong>Ký Hash từ xa không truyền tài liệu gốc (POST /api/v1/signgate/remote-hash-sign)</strong>
                <span className="pill">RSA PKCS#1 SignHash + TSA RFC-3161</span>
              </div>
              <div className="form-grid">
                <Field label="SHA-256 Hash (64 hex)"><input className="mono" value={hashForm.hashHex} onChange={e => setHashForm({ ...hashForm, hashHex: e.target.value })} /></Field>
                <Field label="Tên tài liệu"><input value={hashForm.docName} onChange={e => setHashForm({ ...hashForm, docName: e.target.value })} /></Field>
                <Field label="Chứng thư ký HSM">
                  <select value={hashForm.certificateId} onChange={e => setHashForm({ ...hashForm, certificateId: e.target.value })}>
                    {certs.length === 0 && <option value="">-- Chưa có chứng thư HSM --</option>}
                    {certs.map(c => <option key={c.id} value={c.id}>{c.subject} ({c.serial})</option>)}
                  </select>
                </Field>
              </div>
              <div style={{ marginTop: 10 }}>
                <button type="button" className="btn sm" onClick={runRemoteHashSign}><Icon name="pen" size={14} /> Ký Remote Hash ngay</button>
              </div>
            </div>

            <div className="table-wrap">
              <table>
                <thead><tr><th>Mã yêu cầu</th><th>Kênh</th><th>Tài liệu</th><th>Mã băm SHA-256</th><th>TSA</th><th>Trạng thái</th><th>Webhook</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {(data.items || []).map(r => (
                    <tr key={r.id}>
                      <td className="mono"><strong>{r.requestCode}</strong></td>
                      <td><span className="pill">{r.channel}</span></td>
                      <td><div>{r.docName}</div><div className="muted" style={{ fontSize: 11 }}>{r.docType} · {r.requestedBy}</div></td>
                      <td className="mono muted" style={{ fontSize: 11 }}>{(r.payloadHashSha256 || '').slice(0, 22)}...</td>
                      <td className="mono">{r.tsaTokenId || '—'}</td>
                      <td><Badge text={r.status} css={r.status === 'SIGNED' || r.status === 'VERIFIED' ? 'success' : 'warning'} /></td>
                      <td><Badge text={r.webhookStatus} css={r.webhookStatus === 'DELIVERED' ? 'primary' : 'secondary'} /></td>
                      <td>
                        {r.status === 'QUEUED'
                          ? <button type="button" className="btn xs" onClick={() => signRequestNow(r.id)}>Ký SignGate</button>
                          : <span className="muted tnum">{fmtDateTime(r.signedAt)}</span>}
                      </td>
                    </tr>
                  ))}
                  {(!data.items || data.items.length === 0) && <tr><td colSpan={8} className="center muted">Chưa có yêu cầu ký nào.</td></tr>}
                </tbody>
              </table>
            </div>
          </>
        )}

        {tab === 'vaults' && (
          <div className="table-wrap">
            <table>
              <thead><tr><th>Mã Vault</th><th>MST</th><th>Đơn vị</th><th>Serial CTS &amp; CA</th><th>Chế độ / Slot HSM</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
              <tbody>
                {(data.items || []).map(v => (
                  <tr key={v.id}>
                    <td className="mono"><strong>{v.vaultCode}</strong></td>
                    <td className="mono">{v.taxCode}</td>
                    <td><strong>{v.tenantOrgName}</strong><div className="muted" style={{ fontSize: 11 }}>{v.webhookUrl || '—'}</div></td>
                    <td><div className="mono">{v.certSerial}</div><div className="muted" style={{ fontSize: 11 }}>{v.providerName}</div></td>
                    <td><span className="pill">{v.signingMode}</span> <span className="mono muted">{v.hsmSlotLabel}</span></td>
                    <td><Badge text={v.status} css={v.status === 'ACTIVE' ? 'success' : 'warning'} /></td>
                    <td><button type="button" className="btn gray xs" onClick={() => removeVault(v.id)}>Xóa</button></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        {tab === 'tsa' && (
          <>
            <div className="filter-bar">
              <div className="f-item"><label>SHA-256 cần đóng dấu thời gian</label><input className="mono" placeholder="Để trống sẽ dùng hash mẫu..." value={tsaInput.hashHex} onChange={e => setTsaInput({ ...tsaInput, hashHex: e.target.value })} /></div>
              <div className="f-item"><label>TSA Authority</label><input value={tsaInput.tsaAuthority} onChange={e => setTsaInput({ ...tsaInput, tsaAuthority: e.target.value })} /></div>
              <button type="button" className="btn sm" onClick={issueTsa}>Cấp Tem TSA RFC-3161</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Stamp Token</th><th>OID &amp; Thuật toán</th><th>SHA-256 Digest</th><th>TSA Authority</th><th>Thời điểm UTC</th></tr></thead>
                <tbody>
                  {(data.items || []).map(t => (
                    <tr key={t.id}>
                      <td className="mono"><strong>{t.stampToken}</strong></td>
                      <td className="mono">{t.digestAlgorithm} · {t.policyOid}</td>
                      <td className="mono muted" style={{ fontSize: 11 }}>{(t.hashHex || '').slice(0, 28)}...</td>
                      <td>{t.tsaAuthority}</td>
                      <td className="tnum">{fmtDateTime(t.genTimeUtc)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}

        {tab === 'crl' && (
          <>
            <div className="filter-bar">
              <div className="f-item"><label>Serial chứng thư cần kiểm tra</label><input className="mono" value={crlInput.certSerial} onChange={e => setCrlInput({ ...crlInput, certSerial: e.target.value })} /></div>
              <div className="f-item" style={{ maxWidth: 160 }}>
                <label>Giao thức</label>
                <select value={crlInput.checkType} onChange={e => setCrlInput({ ...crlInput, checkType: e.target.value })}>
                  <option value="OCSP">OCSP Live</option>
                  <option value="CRL">CRL List</option>
                </select>
              </div>
              <button type="button" className="btn sm" onClick={checkCrlOcsp}>Kiểm tra OCSP / CRL</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Serial CTS</th><th>Loại</th><th>Kết quả</th><th>Diễn giải</th><th>Responder</th><th>Thời gian</th></tr></thead>
                <tbody>
                  {(data.items || []).map(c => (
                    <tr key={c.id}>
                      <td className="mono"><strong>{c.certSerial}</strong></td>
                      <td><span className="pill">{c.checkType}</span></td>
                      <td><Badge text={c.revocationStatus} css={c.revocationStatus === 'GOOD' ? 'success' : 'danger'} /></td>
                      <td>{c.summary}</td>
                      <td className="mono muted" style={{ fontSize: 11 }}>{c.responderUrl}</td>
                      <td className="tnum">{fmtDateTime(c.checkedAtUtc)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}

        {tab === 'ledger' && (
          <div className="table-wrap">
            <table>
              <thead><tr><th>ID Ledger</th><th>Nguồn / Luồng</th><th>Mã tham chiếu</th><th>Chủ thể / Nội dung</th><th>Tài liệu</th><th>Kết quả</th><th>Thời điểm</th></tr></thead>
              <tbody>
                {(data.items || []).map(l => (
                  <tr key={l.id}>
                    <td className="mono">{l.id}</td>
                    <td><span className="pill">{l.source}</span></td>
                    <td className="mono">{l.refCode}</td>
                    <td>{l.subject}</td>
                    <td>{l.docName}</td>
                    <td><Badge text={l.result} css={String(l.result).includes('REVOKED') || String(l.result).includes('TAMPERED') ? 'danger' : 'primary'} /></td>
                    <td className="tnum">{fmtDateTime(l.timestampUtc)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        {tab === 'webhooks' && (
          <>
            <div className="filter-bar">
              <div className="f-item"><label>Webhook Target URL</label><input value={whInput.targetUrl} onChange={e => setWhInput({ ...whInput, targetUrl: e.target.value })} /></div>
              <div className="f-item"><label>Event Type</label><input value={whInput.eventType} onChange={e => setWhInput({ ...whInput, eventType: e.target.value })} /></div>
              <button type="button" className="btn sm" onClick={sendWebhook}>Gửi Webhook Test</button>
            </div>
            <div className="table-wrap">
              <table>
                <thead><tr><th>Event Code</th><th>Event Type</th><th>Target URL</th><th>HTTP</th><th>Lần gửi</th><th>Trạng thái</th><th>Thao tác</th></tr></thead>
                <tbody>
                  {(data.items || []).map(w => (
                    <tr key={w.id}>
                      <td className="mono"><strong>{w.eventCode}</strong></td>
                      <td><span className="pill">{w.eventType}</span></td>
                      <td className="mono muted" style={{ fontSize: 11 }}>{w.targetUrl}</td>
                      <td className="tnum">{w.httpStatus}</td>
                      <td className="tnum">{w.attemptCount}</td>
                      <td><Badge text={w.status} css={w.status === 'DELIVERED' ? 'success' : 'warning'} /></td>
                      <td><button type="button" className="btn ghost xs" onClick={() => redeliverWebhook(w.id)}>Đẩy lại</button></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}

        <Pager page={data.page || page} pageSize={data.pageSize || pageSize} totalCount={data.totalCount || 0} totalPages={data.totalPages || 1} onPage={setPage} onPageSize={s => { setPageSize(s); setPage(1) }} />
      </div>

      {vaultModal && (
        <Modal title="Thêm / Cập nhật kho chữ ký số của đơn vị" onClose={() => setVaultModal(false)} footer={<button type="button" className="btn" onClick={saveVault}>Lưu CKS Vault</button>}>
          <div className="form-grid">
            <Field label="Mã Vault (bỏ trống tự sinh)"><input value={vf.vaultCode} onChange={e => setVf({ ...vf, vaultCode: e.target.value })} /></Field>
            <Field label="Mã số thuế *"><input value={vf.taxCode} onChange={e => setVf({ ...vf, taxCode: e.target.value })} /></Field>
            <Field label="Tên đơn vị sở hữu *"><input value={vf.tenantOrgName} onChange={e => setVf({ ...vf, tenantOrgName: e.target.value })} /></Field>
            <Field label="Chứng thư số liên kết">
              <select value={vf.certificateId} onChange={e => setVf({ ...vf, certificateId: e.target.value })}>
                {certs.length === 0 && <option value="">-- Chưa có chứng thư số --</option>}
                {certs.map(c => <option key={c.id} value={c.id}>{c.subject} ({c.serial})</option>)}
              </select>
            </Field>
            <Field label="Chế độ ký">
              <select value={vf.signingMode} onChange={e => setVf({ ...vf, signingMode: e.target.value })}>
                <option value="RemoteHSM">RemoteHSM</option>
                <option value="CloudRSSP">CloudRSSP</option>
                <option value="UsbToken">UsbToken</option>
              </select>
            </Field>
            <Field label="HSM Slot Label"><input value={vf.hsmSlotLabel} onChange={e => setVf({ ...vf, hsmSlotLabel: e.target.value })} /></Field>
            <Field label="Callback Webhook URL"><input value={vf.webhookUrl} onChange={e => setVf({ ...vf, webhookUrl: e.target.value })} /></Field>
          </div>
        </Modal>
      )}

      {reqModal && (
        <Modal title="Tạo Yêu cầu Ký qua SignGate" onClose={() => setReqModal(false)} footer={<button type="button" className="btn" onClick={createRequest}>Gửi SignGate</button>}>
          <div className="form-grid">
            <Field label="Kênh tích hợp">
              <select value={rf.channel} onChange={e => setRf({ ...rf, channel: e.target.value })}>
                <option value="TVAN">TVAN</option>
                <option value="QINVOICE">QINVOICE</option>
                <option value="QCONTRACT">QCONTRACT</option>
              </select>
            </Field>
            <Field label="Loại tài liệu"><input value={rf.docType} onChange={e => setRf({ ...rf, docType: e.target.value })} /></Field>
            <Field label="Tên file tài liệu *"><input value={rf.docName} onChange={e => setRf({ ...rf, docName: e.target.value })} /></Field>
            <Field label="Chứng thư HSM">
              <select value={rf.certificateId} onChange={e => setRf({ ...rf, certificateId: e.target.value })}>
                {certs.length === 0 && <option value="">-- Chưa có chứng thư HSM --</option>}
                {certs.map(c => <option key={c.id} value={c.id}>{c.subject} ({c.serial})</option>)}
              </select>
            </Field>
          </div>
          <div style={{ marginTop: 10 }}>
            <Field label="Nội dung tài liệu *"><textarea rows={3} value={rf.sourceContent} onChange={e => setRf({ ...rf, sourceContent: e.target.value })} /></Field>
          </div>
          <label className="row" style={{ marginTop: 10 }}>
            <input type="checkbox" checked={rf.autoSign} onChange={e => setRf({ ...rf, autoSign: e.target.checked })} /> Ký ngay bằng RemoteHSM + đóng dấu TSA RFC-3161
          </label>
        </Modal>
      )}
    </>
  )
}
