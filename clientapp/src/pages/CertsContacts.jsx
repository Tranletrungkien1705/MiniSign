import React, { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, fmtDate, fmtDateTime } from '../api'
import { Badge, Drawer, Field, Flash, Icon, Modal, Pager } from '../components/Ui'

export function Certs() {
  const nav = useNavigate()
  const [paged, setPaged] = useState({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 })
  const [monitor, setMonitor] = useState(null)
  const [q, setQ] = useState('')
  const [statusFilter, setStatusFilter] = useState('')
  const [expiringDays, setExpiringDays] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(15)

  const [subject, setSubject] = useState('')
  const [providerName, setProviderName] = useState('VNPT SmartCA')
  const [taxCode, setTaxCode] = useState('')
  const [years, setYears] = useState(3)

  const [selected, setSelected] = useState(null)
  const [certLogs, setCertLogs] = useState([])
  const [editModal, setEditModal] = useState(null)
  const [revokeModal, setRevokeModal] = useState(null)
  const [msg, setMsg] = useState(null)

  const load = async (p = page, ps = pageSize) => {
    const [rc, rm] = await Promise.all([
      api.certs({ q, status: statusFilter, expiringDays, page: p, pageSize: ps }),
      api.certMonitor()
    ])
    setPaged(rc.data)
    setMonitor(rm.data)
  }

  useEffect(() => { load(page, pageSize) }, [page, pageSize, statusFilter, expiringDays])

  const openCert = async (c) => {
    setSelected(c)
    const r = await api.signlogs(c.id)
    setCertLogs(r.data)
  }

  const create = async () => {
    try {
      if (!subject.trim()) { setMsg({ ok: false, text: 'Cần nhập tên chủ thể (CN).' }); return }
      const r = await api.createCert({ subject: subject.trim(), providerName, taxCode, years: Number(years), keySize: 2048 })
      setSubject(''); setTaxCode('')
      setMsg({ ok: true, text: r.data.msg || 'Đã cấp chứng thư số RSA-2048 mới.' })
      load()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const renew = async (id, yrs = 1) => {
    try {
      const r = await api.renewCert(id, yrs)
      setMsg({ ok: true, text: r.data.msg })
      setSelected(null)
      load()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const deleteCert = async (c, ev) => {
    ev.stopPropagation()
    if (!confirm(`Xóa chứng thư "${c.subject}"?`)) return
    try {
      const r = await api.deleteCert(c.id)
      setMsg({ ok: true, text: r.data.msg })
      load()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const exportTable = (type) => {
    const payload = {
      title: 'Kho Chứng thư số (CA) & Hạn hiệu lực',
      fileName: `minisign-certs.${type}`,
      headers: ['Chủ thể (CN)', 'Nhà cung cấp', 'Serial', 'Hiệu lực từ', 'Hiệu lực đến', 'Còn lại (ngày)', 'Trạng thái'],
      rows: paged.items.map(c => [c.subject, c.providerName, c.serial, fmtDate(c.notBefore), fmtDate(c.notAfter), c.daysUntilExpiry, c.statusText])
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  return (
    <>
      <Flash msg={msg} />

      {monitor && (
        <div className="stage-grid">
          <button type="button" className={`stage-pill-card ${expiringDays === '' && statusFilter === '' ? 'active' : ''}`} onClick={() => { setExpiringDays(''); setStatusFilter(''); setPage(1) }}>
            <div className="muted" style={{ fontSize: 11.5 }}>Tất cả chứng thư</div>
            <div className="kpi-val" style={{ fontSize: 20 }}>{monitor.total}</div>
            <div className="muted" style={{ fontSize: 11 }}>Hiệu lực: {monitor.activeCount}</div>
          </button>
          <button type="button" className={`stage-pill-card ${expiringDays === '7' ? 'active' : ''}`} onClick={() => { setExpiringDays('7'); setStatusFilter('0'); setPage(1) }}>
            <div style={{ fontSize: 11.5, color: 'var(--err)', fontWeight: 700 }}>Hết hạn &lt;= 7 ngày</div>
            <div className="kpi-val" style={{ fontSize: 20, color: 'var(--err)' }}>{monitor.expiring7Count}</div>
            <div className="muted" style={{ fontSize: 11 }}>Khẩn cấp gia hạn</div>
          </button>
          <button type="button" className={`stage-pill-card ${expiringDays === '30' ? 'active' : ''}`} onClick={() => { setExpiringDays('30'); setStatusFilter('0'); setPage(1) }}>
            <div style={{ fontSize: 11.5, color: 'var(--warn)', fontWeight: 700 }}>Hết hạn &lt;= 30 ngày</div>
            <div className="kpi-val" style={{ fontSize: 20, color: 'var(--warn)' }}>{monitor.expiring30Count + monitor.expiring7Count}</div>
            <div className="muted" style={{ fontSize: 11 }}>Cảnh báo gia hạn</div>
          </button>
          <button type="button" className={`stage-pill-card ${expiringDays === '90' ? 'active' : ''}`} onClick={() => { setExpiringDays('90'); setStatusFilter('0'); setPage(1) }}>
            <div style={{ fontSize: 11.5, color: 'var(--info)', fontWeight: 700 }}>Hết hạn &lt;= 90 ngày</div>
            <div className="kpi-val" style={{ fontSize: 20, color: 'var(--info)' }}>{monitor.expiring90Count + monitor.expiring30Count + monitor.expiring7Count}</div>
            <div className="muted" style={{ fontSize: 11 }}>Kế hoạch thay thế</div>
          </button>
          <button type="button" className={`stage-pill-card ${statusFilter === '1' ? 'active' : ''}`} onClick={() => { setStatusFilter('1'); setExpiringDays(''); setPage(1) }}>
            <div style={{ fontSize: 11.5, color: 'var(--err)', fontWeight: 700 }}>Đã thu hồi (CRL)</div>
            <div className="kpi-val" style={{ fontSize: 20 }}>{monitor.revokedCount}</div>
            <div className="muted" style={{ fontSize: 11 }}>Chặn ký &amp; verify</div>
          </button>
        </div>
      )}

      <div className="card">
        <div className="card-header"><h2 className="card-title">Cấp phát chứng thư số RSA-2048 mới</h2></div>
        <div className="form-grid" style={{ alignItems: 'flex-end' }}>
          <Field label="Chủ thể (CN) *"><input placeholder="VD: Công ty TNHH Thương Mại Minh Long" value={subject} onChange={e => setSubject(e.target.value)} /></Field>
          <Field label="Nhà cung cấp CA">
            <select value={providerName} onChange={e => setProviderName(e.target.value)}>
              <option>VNPT SmartCA</option><option>Viettel-CA</option><option>FPT.CA</option><option>VinaSign HSM</option><option>BKAV-CA</option><option>Internal PKI</option>
            </select>
          </Field>
          <Field label="Mã số thuế"><input placeholder="0108998877" value={taxCode} onChange={e => setTaxCode(e.target.value)} /></Field>
          <Field label="Thời hạn (năm)"><input type="number" min="1" max="10" value={years} onChange={e => setYears(e.target.value)} /></Field>
          <div><button type="button" className="btn sm" onClick={create}><Icon name="plus" size={14} /> Cấp chứng thư</button></div>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h1 className="card-title">Kho Chứng thư số &amp; Giám sát Thu hồi / Hết hạn</h1>
          <div className="row">
            <button type="button" className="btn ghost sm" onClick={() => exportTable('xlsx')}><Icon name="file" size={14} /> Xuất Excel</button>
            <button type="button" className="btn ghost sm" onClick={() => exportTable('pdf')}><Icon name="printer" size={14} /> In PDF</button>
          </div>
        </div>

        <div className="filter-bar">
          <div className="f-item" style={{ flex: 2 }}>
            <label>Tìm chủ thể / Serial / Nhà cung cấp</label>
            <input placeholder="VD: VNPT, 54c0ffee..." value={q} onChange={e => setQ(e.target.value)}
              onKeyDown={e => e.key === 'Enter' && (setPage(1), load(1, pageSize))} />
          </div>
          <div className="f-item">
            <label>Trạng thái</label>
            <select value={statusFilter} onChange={e => { setStatusFilter(e.target.value); setExpiringDays(''); setPage(1) }}>
              <option value="">Tất cả</option>
              <option value="0">Đang hiệu lực</option>
              <option value="1">Đã thu hồi</option>
              <option value="2">Hết hạn</option>
            </select>
          </div>
          <button type="button" className="btn sm" onClick={() => { setPage(1); load(1, pageSize) }}><Icon name="search" size={14} /> Tìm</button>
        </div>

        <div className="table-wrap">
          <table>
            <thead><tr><th>Chủ thể (CN)</th><th>Nhà cung cấp</th><th>Serial</th><th>Hiệu lực</th><th>Còn lại</th><th>Trạng thái</th><th className="right">Thao tác</th></tr></thead>
            <tbody>
              {paged.items.map(c => (
                <tr key={c.id} className="clickable" onClick={() => openCert(c)}>
                  <td><div className="cell-ellipsis"><strong>{c.subject}</strong></div></td>
                  <td>{c.providerName}</td>
                  <td className="mono">{c.serial}</td>
                  <td className="tnum">{fmtDate(c.notBefore)} – {fmtDate(c.notAfter)}</td>
                  <td className="tnum">{c.status === 1 ? 'Thu hồi' : `${c.daysUntilExpiry} ngày`}</td>
                  <td><Badge text={c.statusText} css={c.statusCss} /></td>
                  <td className="right" onClick={ev => ev.stopPropagation()}>
                    <div className="row" style={{ justifyContent: 'flex-end', gap: 5, flexWrap: 'nowrap' }}>
                      {c.status !== 1 && <button type="button" className="btn ghost xs" onClick={() => renew(c.id, 1)}>Gia hạn +1n</button>}
                      <button type="button" className="btn ghost xs" title="Sửa" onClick={() => setEditModal(c)}><Icon name="edit" size={12} /></button>
                      {c.status === 0 && <button type="button" className="btn danger xs" onClick={() => setRevokeModal(c)}>Thu hồi</button>}
                      <button type="button" className="btn gray xs" title="Xóa" onClick={ev => deleteCert(c, ev)}><Icon name="trash" size={12} /></button>
                    </div>
                  </td>
                </tr>
              ))}
              {paged.items.length === 0 && <tr><td colSpan={7} className="muted" style={{ padding: 20 }}>Chưa có chứng thư phù hợp.</td></tr>}
            </tbody>
          </table>
        </div>

        <Pager page={paged.page} pageSize={paged.pageSize} totalCount={paged.totalCount} totalPages={paged.totalPages}
          onPage={p => setPage(p)} onPageSize={ps => { setPageSize(ps); setPage(1) }} />
      </div>

      {selected && (
        <Drawer title={selected.subject} subtitle={`Serial: ${selected.serial} · ${selected.providerName}`} badge={<Badge text={selected.statusText} css={selected.statusCss} />} onClose={() => setSelected(null)}
          footer={
            <>
              <div className="row">
                {selected.status === 0 && <button type="button" className="btn danger sm" onClick={() => { setRevokeModal(selected); setSelected(null) }}>Thu hồi (CRL)</button>}
                {selected.status !== 1 && <button type="button" className="btn ghost sm" onClick={() => renew(selected.id, 1)}>Gia hạn +1 năm</button>}
              </div>
              {selected.usable && <button type="button" className="btn sm" onClick={() => { setSelected(null); nav(`/sign?certId=${selected.id}`) }}>Ký tài liệu bằng CTS này</button>}
            </>
          }>
          <div className="dl">
            <div className="dl-item"><span className="k">Chủ thể (CN)</span><span className="v">{selected.subject}</span></div>
            <div className="dl-item"><span className="k">Nhà cung cấp / MST</span><span className="v">{selected.providerName} · {selected.taxCode || '—'}</span></div>
            <div className="dl-item"><span className="k">Serial</span><span className="v mono">{selected.serial}</span></div>
            <div className="dl-item"><span className="k">Hiệu lực</span><span className="v tnum">{fmtDate(selected.notBefore)} – {fmtDate(selected.notAfter)}</span></div>
            {selected.revokedAt && (
              <div className="dl-item" style={{ gridColumn: '1 / -1', borderColor: 'var(--err-border)', background: 'var(--err-bg)' }}>
                <span className="k" style={{ color: 'var(--err)' }}>Thông tin thu hồi ({selected.revocationReasonCode})</span>
                <span className="v">{fmtDateTime(selected.revokedAt)} — {selected.revocationNote || 'Đã thu hồi'}</span>
              </div>
            )}
          </div>
          <div className="section-h">Lịch sử ký số bởi chứng thư này ({certLogs.length})</div>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Tài liệu</th><th>Thao tác</th><th>SHA-256</th><th>Thời điểm</th></tr></thead>
              <tbody>
                {certLogs.map(l => (
                  <tr key={l.id}><td>{l.docName}</td><td><span className="pill">{l.actionType || 'Sign'}</span></td><td className="mono muted">{l.hash?.slice(0, 14)}…</td><td className="muted tnum">{fmtDateTime(l.createdAt)}</td></tr>
                ))}
                {certLogs.length === 0 && <tr><td colSpan={4} className="muted">Chưa có lượt ký nào.</td></tr>}
              </tbody>
            </table>
          </div>
        </Drawer>
      )}

      {editModal && (
        <CertEditModal cert={editModal} onClose={() => setEditModal(null)} onSaved={(text) => { setEditModal(null); setMsg({ ok: true, text }); load() }} />
      )}
      {revokeModal && (
        <RevokeModal cert={revokeModal} onClose={() => setRevokeModal(null)} onSaved={(text) => { setRevokeModal(null); setMsg({ ok: true, text }); load() }} />
      )}
    </>
  )
}

function CertEditModal({ cert, onClose, onSaved }) {
  const [subject, setSubject] = useState(cert.subject)
  const [providerName, setProviderName] = useState(cert.providerName || 'Internal PKI')
  const [taxCode, setTaxCode] = useState(cert.taxCode || '')
  const [err, setErr] = useState('')

  const save = async () => {
    try {
      const r = await api.updateCert(cert.id, { subject, providerName, taxCode })
      onSaved(r.data.msg)
    } catch (e) { setErr(e.message) }
  }

  return (
    <Modal title={`Cập nhật chứng thư ${cert.serial}`} onClose={onClose} footer={
      <><button type="button" className="btn gray sm" onClick={onClose}>Hủy</button><button type="button" className="btn sm" onClick={save}>Lưu thay đổi</button></>
    }>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <div className="form-grid">
        <Field label="Chủ thể (CN) *"><input value={subject} onChange={e => setSubject(e.target.value)} /></Field>
        <Field label="Nhà cung cấp CA"><input value={providerName} onChange={e => setProviderName(e.target.value)} /></Field>
        <Field label="Mã số thuế"><input value={taxCode} onChange={e => setTaxCode(e.target.value)} /></Field>
      </div>
    </Modal>
  )
}

function RevokeModal({ cert, onClose, onSaved }) {
  const [reasonCode, setReasonCode] = useState('KEY_COMPROMISE')
  const [note, setNote] = useState('')
  const [err, setErr] = useState('')

  const submit = async () => {
    try {
      const r = await api.revoke(cert.id, { reasonCode, note })
      onSaved(r.data.msg)
    } catch (e) { setErr(e.message) }
  }

  return (
    <Modal title={`Thu hồi chứng thư ${cert.serial}`} onClose={onClose} footer={
      <><button type="button" className="btn gray sm" onClick={onClose}>Hủy</button><button type="button" className="btn danger sm" onClick={submit}>Xác nhận thu hồi (CRL)</button></>
    }>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <p className="muted">Thu hồi chứng thư <strong>{cert.subject}</strong> sẽ chặn ngay mọi thao tác ký mới và đánh dấu không hợp lệ khi kiểm tra xác thực công khai.</p>
      <div className="form-grid">
        <Field label="Mã lý do RFC 5280 *">
          <select value={reasonCode} onChange={e => setReasonCode(e.target.value)}>
            <option value="KEY_COMPROMISE">KEY_COMPROMISE (Lộ khóa riêng)</option>
            <option value="CA_COMPROMISE">CA_COMPROMISE (Sự cố CA)</option>
            <option value="AFFILIATION_CHANGED">AFFILIATION_CHANGED (Thay đổi nhân sự/đơn vị)</option>
            <option value="SUPERSEDED">SUPERSEDED (Cấp đổi chứng thư mới)</option>
            <option value="CESSATION_OF_OPERATION">CESSATION_OF_OPERATION (Ngừng sử dụng)</option>
          </select>
        </Field>
        <Field label="Ghi chú thu hồi">
          <input placeholder="Mô tả chi tiết lý do thu hồi..." value={note} onChange={e => setNote(e.target.value)} />
        </Field>
      </div>
    </Modal>
  )
}

export function Contacts() {
  const [paged, setPaged] = useState({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 })
  const [certs, setCerts] = useState([])
  const [q, setQ] = useState('')
  const [group, setGroup] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(15)
  const [modal, setModal] = useState(null)
  const [msg, setMsg] = useState(null)

  const load = async (p = page, ps = pageSize) => {
    const [rct, rc] = await Promise.all([api.contacts({ q, group, page: p, pageSize: ps }), api.certs()])
    setPaged(rct.data); setCerts(rc.data.filter(c => c.usable))
  }
  useEffect(() => { load(page, pageSize) }, [page, pageSize, group])

  const remove = async (c) => {
    if (!confirm(`Xóa người ký "${c.fullName}" khỏi danh bạ?`)) return
    try {
      const r = await api.deleteContact(c.id)
      setMsg({ ok: true, text: r.data.msg })
      load()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const exportTable = (type) => {
    const payload = {
      title: 'Danh bạ Người ký & Đối tác',
      fileName: `minisign-contacts.${type}`,
      headers: ['Mã', 'Họ tên', 'Email', 'SĐT', 'Đơn vị / MST', 'Nhóm', 'Xác thực mặc định'],
      rows: paged.items.map(c => [c.contactCode, c.fullName, c.email, c.phoneNumber || '—', `${c.companyName || '—'} (${c.taxCode || ''})`, c.contactGroup, c.defaultAuthMethod])
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  return (
    <>
      <Flash msg={msg} />
      <div className="card">
        <div className="card-header">
          <div>
            <h1 className="card-title">Danh bạ Người ký &amp; Đối tác (Master Data)</h1>
            <div className="muted">Dùng chọn nhanh người ký khi tạo hồ sơ trình ký đa bước</div>
          </div>
          <div className="row">
            <button type="button" className="btn ghost sm" onClick={() => exportTable('xlsx')}><Icon name="file" size={14} /> Xuất Excel</button>
            <button type="button" className="btn ghost sm" onClick={() => exportTable('pdf')}><Icon name="printer" size={14} /> In PDF</button>
            <button type="button" className="btn sm" onClick={() => setModal({ mode: 'create' })}><Icon name="plus" size={14} /> Thêm người ký</button>
          </div>
        </div>

        <div className="filter-bar">
          <div className="f-item" style={{ flex: 2 }}>
            <label>Tìm họ tên / email / công ty / mã</label>
            <input placeholder="VD: VietLog, minh.lq..." value={q} onChange={e => setQ(e.target.value)}
              onKeyDown={e => e.key === 'Enter' && (setPage(1), load(1, pageSize))} />
          </div>
          <div className="f-item">
            <label>Nhóm đối tác</label>
            <select value={group} onChange={e => { setGroup(e.target.value); setPage(1) }}>
              <option value="">Tất cả nhóm</option>
              <option>Nội bộ</option><option>Khách hàng</option><option>Đại lý</option><option>Nhà cung cấp</option>
            </select>
          </div>
          <button type="button" className="btn sm" onClick={() => { setPage(1); load(1, pageSize) }}><Icon name="search" size={14} /> Lọc</button>
        </div>

        <div className="table-wrap">
          <table>
            <thead><tr><th>Mã</th><th>Họ tên / Chức vụ</th><th>Email &amp; SĐT</th><th>Đơn vị / MST</th><th>Nhóm</th><th>Xác thực</th><th className="right">Thao tác</th></tr></thead>
            <tbody>
              {paged.items.map(c => (
                <tr key={c.id}>
                  <td className="mono">{c.contactCode}</td>
                  <td><strong>{c.fullName}</strong><div className="muted" style={{ fontSize: 11 }}>{c.jobTitle || '—'}</div></td>
                  <td><div>{c.email}</div><div className="muted tnum" style={{ fontSize: 11 }}>{c.phoneNumber || '—'}</div></td>
                  <td><div className="cell-ellipsis">{c.companyName || '—'}</div><div className="muted mono" style={{ fontSize: 11 }}>{c.taxCode || '—'}</div></td>
                  <td><span className="pill">{c.contactGroup}</span></td>
                  <td><Badge text={c.defaultAuthMethod} css="primary" /></td>
                  <td className="right">
                    <div className="row" style={{ justifyContent: 'flex-end', gap: 5, flexWrap: 'nowrap' }}>
                      <button type="button" className="btn ghost xs" onClick={() => setModal({ mode: 'edit', data: c })}><Icon name="edit" size={12} /></button>
                      <button type="button" className="btn danger xs" onClick={() => remove(c)}><Icon name="trash" size={12} /></button>
                    </div>
                  </td>
                </tr>
              ))}
              {paged.items.length === 0 && <tr><td colSpan={7} className="muted" style={{ padding: 20 }}>Chưa có liên hệ nào.</td></tr>}
            </tbody>
          </table>
        </div>

        <Pager page={paged.page} pageSize={paged.pageSize} totalCount={paged.totalCount} totalPages={paged.totalPages}
          onPage={p => setPage(p)} onPageSize={ps => { setPageSize(ps); setPage(1) }} />
      </div>

      {modal && (
        <ContactModal mode={modal.mode} data={modal.data} certs={certs}
          onClose={() => setModal(null)}
          onSaved={(text) => { setModal(null); setMsg({ ok: true, text }); load() }} />
      )}
    </>
  )
}

function ContactModal({ mode, data, certs, onClose, onSaved }) {
  const [f, setF] = useState({
    contactCode: data?.contactCode || '',
    fullName: data?.fullName || '',
    email: data?.email || '',
    phoneNumber: data?.phoneNumber || '',
    companyName: data?.companyName || '',
    taxCode: data?.taxCode || '',
    jobTitle: data?.jobTitle || '',
    contactGroup: data?.contactGroup || 'Nội bộ',
    defaultAuthMethod: data?.defaultAuthMethod || 'EmailOTP',
    defaultCertificateId: data?.defaultCertificateId ? String(data.defaultCertificateId) : ''
  })
  const [err, setErr] = useState('')

  const save = async () => {
    setErr('')
    try {
      const payload = { ...f, defaultCertificateId: f.defaultCertificateId ? Number(f.defaultCertificateId) : null, isActive: true }
      const r = mode === 'edit' ? await api.updateContact(data.id, payload) : await api.createContact(payload)
      onSaved(r.data.msg)
    } catch (e) { setErr(e.message) }
  }

  return (
    <Modal title={mode === 'edit' ? `Sửa liên hệ ${data.fullName}` : 'Thêm người ký vào Danh bạ'} wide onClose={onClose} footer={
      <><button type="button" className="btn gray sm" onClick={onClose}>Hủy</button><button type="button" className="btn sm" onClick={save}>Lưu danh bạ</button></>
    }>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <div className="form-grid">
        {mode === 'create' && <Field label="Mã danh bạ (để trống tự sinh)"><input placeholder="CT-009" value={f.contactCode} onChange={e => setF({ ...f, contactCode: e.target.value })} /></Field>}
        <Field label="Họ tên *"><input value={f.fullName} onChange={e => setF({ ...f, fullName: e.target.value })} /></Field>
        <Field label="Email *"><input value={f.email} onChange={e => setF({ ...f, email: e.target.value })} /></Field>
        <Field label="Số điện thoại"><input value={f.phoneNumber} onChange={e => setF({ ...f, phoneNumber: e.target.value })} /></Field>
        <Field label="Công ty / Tổ chức"><input value={f.companyName} onChange={e => setF({ ...f, companyName: e.target.value })} /></Field>
        <Field label="Mã số thuế"><input value={f.taxCode} onChange={e => setF({ ...f, taxCode: e.target.value })} /></Field>
        <Field label="Chức vụ"><input value={f.jobTitle} onChange={e => setF({ ...f, jobTitle: e.target.value })} /></Field>
        <Field label="Nhóm">
          <select value={f.contactGroup} onChange={e => setF({ ...f, contactGroup: e.target.value })}>
            <option>Nội bộ</option><option>Khách hàng</option><option>Đại lý</option><option>Nhà cung cấp</option>
          </select>
        </Field>
        <Field label="Xác thực mặc định">
          <select value={f.defaultAuthMethod} onChange={e => setF({ ...f, defaultAuthMethod: e.target.value })}>
            <option>EmailOTP</option><option>SmsOTP</option><option>RemoteCA</option><option>UsbToken</option>
          </select>
        </Field>
        <Field label="Chứng thư số mặc định">
          <select value={f.defaultCertificateId} onChange={e => setF({ ...f, defaultCertificateId: e.target.value })}>
            <option value="">— Không gán sẵn —</option>
            {certs.map(c => <option key={c.id} value={c.id}>{c.subject}</option>)}
          </select>
        </Field>
      </div>
    </Modal>
  )
}
