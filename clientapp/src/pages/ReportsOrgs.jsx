import React, { useEffect, useState } from 'react'
import { api, fmtDate, fmtDateTime, fmtNum } from '../api'
import { Badge, Field, Flash, Icon, Modal, Pager } from '../components/Ui'

export function ReportsBi() {
  const [bi, setBi] = useState(null)
  const [err, setErr] = useState('')

  useEffect(() => {
    api.signBi().then(r => setBi(r.data)).catch(e => setErr(e.message))
  }, [])

  if (err) return <Flash msg={{ ok: false, text: err }} />
  if (!bi) return <div className="card muted">Đang tổng hợp báo cáo Signing Turnaround SLA BI…</div>

  const s = bi.summary
  const steps = bi.stepBottlenecks || []
  const maxWait = Math.max(1, ...steps.map(x => x.avgWaitHours || 0))
  const stages = bi.stageDistribution || []
  const maxStage = Math.max(1, ...stages.map(x => x.count || 0))

  return (
    <>
      <div className="card">
        <div className="card-header">
          <div>
            <h1 className="card-title">Báo cáo Quản trị Hiệu suất Ký số (Signing Turnaround SLA BI)</h1>
            <div className="muted">Phân tích thời gian xử lý Sent → Completed, điểm nghẽn từng bước &amp; dự báo hết hạn chứng thư CA</div>
          </div>
          <div className="row">
            <button type="button" className="btn ghost sm" onClick={() => api.exportBiExcel().catch(e => setErr(e.message))}><Icon name="file" size={14} /> Xuất BI Excel (.xlsx)</button>
            <button type="button" className="btn sm" onClick={() => api.exportBiPdf().catch(e => setErr(e.message))}><Icon name="printer" size={14} /> In Báo cáo BI (PDF)</button>
          </div>
        </div>
      </div>

      <div className="kpi-grid">
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Turnaround TB (Sent → Done)</span><div className="kpi-icon"><Icon name="bar" size={17} /></div></div>
          <div className="kpi-val">{fmtNum(s.avgTurnaroundHours)} giờ</div>
          <div className="kpi-sub"><span>Hoàn tất: {s.completedEnvelopes}/{s.totalEnvelopes}</span><span className="delta-up">SLA {fmtNum(s.slaCompliancePct)}%</span></div>
        </div>
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Tỷ lệ hoàn tất luồng ký</span><div className="kpi-icon"><Icon name="shield" size={17} /></div></div>
          <div className="kpi-val">{fmtNum(s.completionRatePct)}%</div>
          <div className="kpi-sub"><span>Đang chờ: {s.pendingEnvelopes} · Nháp: {s.draftEnvelopes}</span></div>
        </div>
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Tỷ lệ từ chối / Quá hạn</span><div className="kpi-icon"><Icon name="doc" size={17} /></div></div>
          <div className="kpi-val">{fmtNum(s.declineRatePct)}% / {fmtNum(s.expiryRatePct)}%</div>
          <div className="kpi-sub"><span>Từ chối: {s.declinedEnvelopes}</span><span className={s.expiredEnvelopes > 0 ? 'delta-err' : 'delta-up'}>Quá hạn: {s.expiredEnvelopes}</span></div>
        </div>
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">CTS sắp hết hạn (&lt;=90n)</span><div className="kpi-icon"><Icon name="key" size={17} /></div></div>
          <div className="kpi-val">{(bi.certHealth?.expiring7 || 0) + (bi.certHealth?.expiring30 || 0) + (bi.certHealth?.expiring90 || 0)}</div>
          <div className="kpi-sub"><span>&lt;=7n: {bi.certHealth?.expiring7 || 0} · &lt;=30n: {bi.certHealth?.expiring30 || 0}</span><span className="delta-err">Thu hồi: {bi.certHealth?.revoked || 0}</span></div>
        </div>
      </div>

      <div className="charts-grid">
        <div className="card">
          <div className="card-header"><h2 className="card-title">Độ trễ trung bình từng bước ký (Step Bottleneck)</h2><span className="pill">{steps.length} cấp</span></div>
          <svg viewBox="0 0 460 155" style={{ width: '100%', height: 155 }} role="img" aria-label="Độ trễ từng bước ký">
            {steps.map((st, i) => {
              const y = 12 + i * 38
              const w = Math.max(10, (st.avgWaitHours / maxWait) * 230)
              return (
                <g key={st.stepOrder}>
                  <text x="4" y={y + 16} fontSize="12" fill="#334155" fontWeight="600">{st.label} ({st.signedCount}/{st.totalSteps})</text>
                  <rect x="135" y={y + 3} width="230" height="18" rx="6" fill="#f1f5f9" />
                  <rect x="135" y={y + 3} width={w} height="18" rx="6" fill="#0f766e" />
                  <text x="374" y={y + 16} fontSize="12" fill="#0f172a" fontWeight="700">{fmtNum(st.avgWaitHours)} giờ</text>
                </g>
              )
            })}
          </svg>
        </div>

        <div className="card">
          <div className="card-header"><h2 className="card-title">Phân bổ Giai đoạn Hồ sơ (WorkflowStage)</h2></div>
          <svg viewBox="0 0 400 185" style={{ width: '100%', height: 180 }} role="img" aria-label="Phân bổ giai đoạn hồ sơ">
            {stages.map((st, i) => {
              const y = 8 + i * 25
              const w = Math.max(6, (st.count / maxStage) * 185)
              const color = st.stage === 4 ? '#059669' : st.stage === 5 || st.stage === 6 ? '#dc2626' : st.stage === 0 ? '#64748b' : '#0284c7'
              return (
                <g key={st.stage}>
                  <text x="4" y={y + 13} fontSize="11" fill="#475569" fontWeight="600">{st.label}</text>
                  <rect x="165" y={y + 2} width="185" height="14" rx="4" fill="#f1f5f9" />
                  <rect x="165" y={y + 2} width={w} height="14" rx="4" fill={color} />
                  <text x="360" y={y + 13} fontSize="11.5" fill="#0f172a" fontWeight="700">{st.count}</text>
                </g>
              )
            })}
          </svg>
        </div>
      </div>

      <div className="card">
        <div className="card-header"><h2 className="card-title">Bảng xếp hạng tốc độ ký theo Người ký (Signer Leaderboard)</h2></div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Người ký</th><th>Email</th><th>Tổng lượt gán</th><th>Đã ký</th><th>Đang chờ</th><th>Từ chối</th><th>Phản hồi TB</th></tr></thead>
            <tbody>
              {(bi.signerLeaderboard || []).map((r, i) => (
                <tr key={i}>
                  <td><strong>{r.signerName}</strong></td>
                  <td className="muted">{r.signerEmail || '—'}</td>
                  <td className="tnum">{r.totalAssigned}</td>
                  <td><Badge text={String(r.signedCount)} css="success" /></td>
                  <td><Badge text={String(r.pendingCount)} css={r.pendingCount > 0 ? 'warning' : 'secondary'} /></td>
                  <td><Badge text={String(r.rejectedCount)} css={r.rejectedCount > 0 ? 'danger' : 'secondary'} /></td>
                  <td className="tnum"><strong>{fmtNum(r.avgResponseHours)} giờ</strong></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      <div className="card">
        <div className="card-header"><h2 className="card-title">Cảnh báo Chứng thư số Sắp hết hạn (&lt;=90 ngày) &amp; Đã thu hồi</h2></div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Chủ thể (CN)</th><th>Nhà cung cấp</th><th>Serial</th><th>Ngày hết hạn</th><th>Còn lại</th><th>Trạng thái</th></tr></thead>
            <tbody>
              {(bi.upcomingExpiries || []).map(c => (
                <tr key={c.id}>
                  <td><strong>{c.subject}</strong></td>
                  <td>{c.providerName}</td>
                  <td className="mono">{c.serial}</td>
                  <td className="tnum">{fmtDate(c.notAfter)}</td>
                  <td className="tnum">{c.daysUntilExpiry} ngày</td>
                  <td><Badge text={c.statusText} css={c.statusCss} /></td>
                </tr>
              ))}
              {(bi.upcomingExpiries || []).length === 0 && <tr><td colSpan={6} className="muted">Tất cả chứng thư đang hoạt động ổn định.</td></tr>}
            </tbody>
          </table>
        </div>
      </div>
    </>
  )
}

export function OrgsMaster({ onOrgChanged }) {
  const [paged, setPaged] = useState({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 })
  const [q, setQ] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(15)
  const [modal, setModal] = useState(null)
  const [rotatedKey, setRotatedKey] = useState(null)
  const [msg, setMsg] = useState(null)

  const load = (p = page, ps = pageSize) => api.orgs({ q, page: p, pageSize: ps }).then(r => setPaged(r.data))
  useEffect(() => { load(page, pageSize) }, [page, pageSize])

  const doSwitch = async (id) => {
    try {
      await api.switchOrg(id)
      window.location.reload()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doRotate = async (o) => {
    if (!confirm(`Xoay vòng API Key mới cho "${o.name}"?`)) return
    try {
      const r = await api.rotateOrgKey(o.id)
      setRotatedKey({ name: o.name, key: r.data.apiKey })
      load()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doDelete = async (o) => {
    if (!confirm(`Xóa tổ chức "${o.name}"?`)) return
    try {
      const r = await api.deleteOrg(o.id)
      setMsg({ ok: true, text: r.data.msg })
      load()
      if (onOrgChanged) onOrgChanged()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const exportTable = (type) => {
    const payload = {
      title: 'Danh sách Tổ chức & Tenant Multi-Tenant',
      fileName: `minisign-orgs.${type}`,
      headers: ['Mã tổ chức', 'Tên tổ chức', 'MST', 'Đại diện PL', 'Kênh OTP', 'API Key (Masked)', 'Trạng thái'],
      rows: paged.items.map(o => [o.code, o.name, o.taxCode || '—', o.legalRepresentative || '—', o.otpChannel, o.apiKeyMasked, o.isActive ? 'Hoạt động' : 'Tạm khóa'])
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  return (
    <>
      <Flash msg={msg} />
      <div className="card">
        <div className="card-header">
          <div>
            <h1 className="card-title">Quản trị Tổ chức &amp; Multi-Tenant Workspace</h1>
            <div className="muted">Cô lập dữ liệu hoàn toàn theo Tenant (`OrgId`), xoay API Key &amp; chuyển không gian làm việc</div>
          </div>
          <div className="row">
            <button type="button" className="btn ghost sm" onClick={() => exportTable('xlsx')}><Icon name="file" size={14} /> Xuất Excel</button>
            <button type="button" className="btn ghost sm" onClick={() => exportTable('pdf')}><Icon name="printer" size={14} /> In PDF</button>
            <button type="button" className="btn sm" onClick={() => setModal({ mode: 'create' })}><Icon name="plus" size={14} /> Tạo tổ chức</button>
          </div>
        </div>

        <div className="filter-bar">
          <div className="f-item" style={{ flex: 2 }}>
            <label>Tìm mã / tên / mã số thuế</label>
            <input placeholder="VD: ORG-SOUTH, Đông Đô..." value={q} onChange={e => setQ(e.target.value)}
              onKeyDown={e => e.key === 'Enter' && (setPage(1), load(1, pageSize))} />
          </div>
          <button type="button" className="btn sm" onClick={() => { setPage(1); load(1, pageSize) }}><Icon name="search" size={14} /> Tìm</button>
        </div>

        <div className="table-wrap">
          <table>
            <thead><tr><th>Mã</th><th>Tên tổ chức</th><th>MST / Đại diện PL</th><th>Kênh OTP</th><th>API Key</th><th>Trạng thái</th><th className="right">Thao tác</th></tr></thead>
            <tbody>
              {paged.items.map(o => (
                <tr key={o.id}>
                  <td className="mono">{o.code}</td>
                  <td><strong>{o.name}</strong>{o.current && <span className="badge primary" style={{ marginLeft: 6 }}>Đang chọn</span>}<div className="muted" style={{ fontSize: 11 }}>{o.address || '—'}</div></td>
                  <td><div className="mono">{o.taxCode || '—'}</div><div className="muted" style={{ fontSize: 11 }}>{o.legalRepresentative || '—'}</div></td>
                  <td><span className="pill">{o.otpChannel}</span></td>
                  <td className="mono muted">{o.apiKeyMasked}</td>
                  <td><Badge text={o.isActive ? 'Hoạt động' : 'Tạm khóa'} css={o.isActive ? 'success' : 'secondary'} /></td>
                  <td className="right">
                    <div className="row" style={{ justifyContent: 'flex-end', gap: 5, flexWrap: 'nowrap' }}>
                      {!o.current && o.isActive && <button type="button" className="btn success xs" onClick={() => doSwitch(o.id)}>Chuyển sang</button>}
                      <button type="button" className="btn ghost xs" onClick={() => doRotate(o)}>Xoay Key</button>
                      <button type="button" className="btn ghost xs" onClick={() => setModal({ mode: 'edit', data: o })}><Icon name="edit" size={12} /></button>
                      <button type="button" className="btn danger xs" onClick={() => doDelete(o)}><Icon name="trash" size={12} /></button>
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>

        <Pager page={paged.page} pageSize={paged.pageSize} totalCount={paged.totalCount} totalPages={paged.totalPages}
          onPage={p => setPage(p)} onPageSize={ps => { setPageSize(ps); setPage(1) }} />
      </div>

      {modal && (
        <OrgModal mode={modal.mode} data={modal.data} onClose={() => setModal(null)}
          onSaved={(text) => { setModal(null); setMsg({ ok: true, text }); load(); if (onOrgChanged) onOrgChanged() }} />
      )}

      {rotatedKey && (
        <Modal title={`API Key mới cho ${rotatedKey.name}`} onClose={() => setRotatedKey(null)} footer={
          <button type="button" className="btn sm" onClick={() => setRotatedKey(null)}>Đã sao chép</button>
        }>
          <p className="muted">API Key chỉ hiển thị đầy đủ 1 lần duy nhất tại đây:</p>
          <div className="dl-item"><span className="k">X-Api-Key</span><span className="v mono">{rotatedKey.key}</span></div>
        </Modal>
      )}
    </>
  )
}

function OrgModal({ mode, data, onClose, onSaved }) {
  const [f, setF] = useState({
    code: data?.code || '',
    name: data?.name || '',
    taxCode: data?.taxCode || '',
    legalRepresentative: data?.legalRepresentative || '',
    address: data?.address || '',
    webhookUrl: data?.webhookUrl || '',
    otpChannel: data?.otpChannel || 'Email',
    isActive: data?.isActive ?? true
  })
  const [err, setErr] = useState('')

  const save = async () => {
    setErr('')
    try {
      const r = mode === 'edit' ? await api.updateOrg(data.id, f) : await api.createOrg(f)
      onSaved(r.data.msg)
    } catch (e) { setErr(e.message) }
  }

  return (
    <Modal title={mode === 'edit' ? `Cập nhật ${data.name}` : 'Tạo Tổ chức / Tenant mới'} wide onClose={onClose} footer={
      <><button type="button" className="btn gray sm" onClick={onClose}>Hủy</button><button type="button" className="btn sm" onClick={save}>Lưu tổ chức</button></>
    }>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <div className="form-grid">
        <Field label="Mã tổ chức"><input placeholder="ORG-NORTH" value={f.code} onChange={e => setF({ ...f, code: e.target.value })} /></Field>
        <Field label="Tên tổ chức *"><input value={f.name} onChange={e => setF({ ...f, name: e.target.value })} /></Field>
        <Field label="Mã số thuế"><input value={f.taxCode} onChange={e => setF({ ...f, taxCode: e.target.value })} /></Field>
        <Field label="Người đại diện pháp luật"><input value={f.legalRepresentative} onChange={e => setF({ ...f, legalRepresentative: e.target.value })} /></Field>
        <Field label="Kênh OTP mặc định">
          <select value={f.otpChannel} onChange={e => setF({ ...f, otpChannel: e.target.value })}>
            <option>Email</option><option>SMS</option><option>ZaloZNS</option>
          </select>
        </Field>
        <Field label="Webhook Callback URL"><input placeholder="https://..." value={f.webhookUrl} onChange={e => setF({ ...f, webhookUrl: e.target.value })} /></Field>
      </div>
      <div style={{ marginTop: 10 }}>
        <Field label="Địa chỉ trụ sở"><input value={f.address} onChange={e => setF({ ...f, address: e.target.value })} /></Field>
      </div>
    </Modal>
  )
}
