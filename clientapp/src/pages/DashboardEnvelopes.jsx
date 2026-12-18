import React, { useEffect, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router-dom'
import { api, fmtDateTime, fmtNum } from '../api'
import { Badge, Drawer, Field, Flash, Icon, Modal, Pager, QrImg } from '../components/Ui'
import { SignaturePad } from '../components/SignaturePad'
import { BulkEnvelopeCsvModal } from '../components/BulkEnvelopeCsvModal'
import { VinaWorkflowMap, useVinaPageExport } from '../vinacore-ui/index.js'

export function Dashboard() {
  const nav = useNavigate()
  const [d, setD] = useState(null)
  const [envs, setEnvs] = useState([])
  const [logs, setLogs] = useState([])
  const [certs, setCerts] = useState([])
  const [monitor, setMonitor] = useState(null)
  const [bi, setBi] = useState(null)
  const [extra, setExtra] = useState({ contacts: 0, tsaCount: 0, sgSigned: 0 })
  const [openEnvId, setOpenEnvId] = useState(null)
  const [openLog, setOpenLog] = useState(null)

  const load = async () => {
    const [rd, re, rl, rc, rm, rbi, rct, rsg] = await Promise.all([
      api.dashboard(), api.envelopes(), api.signlogs(), api.certs(), api.certMonitor(), api.signBi(),
      api.contacts().catch(() => ({ data: [] })),
      api.signgateOverview().catch(() => ({ data: null }))
    ])
    setD(rd.data); setEnvs(re.data); setLogs(rl.data); setCerts(rc.data); setMonitor(rm.data); setBi(rbi.data)
    const cList = rct.data?.items || rct.data || []
    setExtra({
      contacts: rct.data?.totalCount ?? cList.length,
      tsaCount: rsg.data?.tsaCount ?? 0,
      sgSigned: rsg.data?.signedCount ?? 0
    })
  }
  useEffect(() => {
    load()
    const onRefresh = () => load()
    window.addEventListener('minisign-refresh', onRefresh)
    return () => window.removeEventListener('minisign-refresh', onRefresh)
  }, [])

  useVinaPageExport({
    title: 'Tổng quan Luồng Ký số 7 bước & Hạ tầng PKI',
    onExportExcel: () => api.exportExcel(),
    onExportPdf: () => api.exportPdf()
  }, [])

  if (!d) return <div className="card muted">Đang tải tổng quan ký số…</div>

  const envGroups = [
    { label: 'Nháp (Draft)', count: envs.filter(e => e.status === 0).length, color: '#64748b' },
    { label: 'Đang trình ký', count: envs.filter(e => e.status === 1).length, color: '#0284c7' },
    { label: 'Hoàn tất ký', count: envs.filter(e => e.status === 2).length, color: '#059669' },
    { label: 'Từ chối / Quá hạn', count: envs.filter(e => e.status === 3 || e.status === 4).length, color: '#dc2626' }
  ]
  const maxEnv = Math.max(1, ...envGroups.map(x => x.count))

  const certGroups = [
    { label: 'An toàn (>90 ngày)', count: monitor?.healthyCount ?? certs.filter(c => c.status === 0 && c.daysUntilExpiry > 90).length, color: '#00703c' },
    { label: 'Sắp hết hạn (<=90n)', count: (monitor?.expiring7Count || 0) + (monitor?.expiring30Count || 0) + (monitor?.expiring90Count || 0), color: '#d97706' },
    { label: 'Đã thu hồi / Hết hạn', count: (monitor?.revokedCount || 0) + (monitor?.expiredCount || 0), color: '#dc2626' }
  ]
  const maxCert = Math.max(1, ...certGroups.map(x => x.count))
  const warnCount = (monitor?.expiring7Count || 0) + (monitor?.expiring30Count || 0)
  const pendingEnvs = envs.filter(e => e.status === 1).length
  const governanceIssues = envs.filter(e => e.status === 3 || e.status === 4).length + (monitor?.revokedCount || 0)

  const workflowSteps = [
    {
      id: 'b1', stepNo: 1, phase: 'input',
      title: 'Nhà cung cấp CA & Chứng thư số/USB Token',
      subtitle: 'Cấp phát & quản trị VNPT SmartCA, Viettel-CA, FPT.CA, USB PKCS#11',
      role: 'Quản trị',
      count: `${d.certs} CTS`,
      status: warnCount > 0 ? 'warn' : 'ok',
      to: '/certs',
      passLabel: 'Mở Hồ sơ Ký',
      passRoute: '/envelopes',
      failLabel: 'Gia hạn / Kiểm tra CTS',
      failRoute: '/certs'
    },
    {
      id: 'b2', stepNo: 2, phase: 'input',
      title: 'Danh bạ Người ký & Thiết lập Hồ sơ',
      subtitle: 'Quản lý danh bạ đối tác, vai trò ký & khởi tạo hồ sơ trình ký',
      role: 'Vận hành',
      count: extra.contacts,
      countLabel: 'người ký',
      status: 'ok',
      to: '/contacts'
    },
    {
      id: 'b3', stepNo: 3, phase: 'process',
      title: 'Cấu hình Luồng Ký Tuần tự/Song song',
      subtitle: 'Thiết lập thứ tự ký Sequential/Parallel, hạn SLA & ký hàng loạt',
      role: 'Nghiệp vụ',
      count: envs.length,
      countLabel: 'hồ sơ',
      status: 'ok',
      to: '/envelopes?tab=routing',
      passLabel: 'Vào Cổng Ký',
      passRoute: '/sign',
      failLabel: 'Xử lý Thu hồi / Trả sửa',
      failRoute: '/envelopes?tab=governance'
    },
    {
      id: 'b4', stepNo: 4, phase: 'approve',
      title: 'Cổng Ký Công khai (SmartCA/USB/OTP)',
      subtitle: 'Ký nhanh RSA-2048, ký USB Token, OTP đa bước & cổng xác thực',
      role: 'Người ký',
      count: pendingEnvs,
      countLabel: 'chờ ký',
      pendingCount: pendingEnvs,
      status: pendingEnvs > 0 ? 'warn' : 'ok',
      to: '/sign',
      passLabel: 'Đóng dấu TSA / LTV',
      passRoute: '/signgate?tab=tsa',
      failLabel: 'Từ chối / Quá hạn ký',
      failRoute: '/envelopes?tab=governance'
    },
    {
      id: 'b5', stepNo: 5, phase: 'process',
      title: 'Ký số XAdES-BES / PAdES-LTV & Dấu TSA',
      subtitle: 'Ký hash tập trung SignGate, đóng dấu thời gian RFC-3161 TSA & OCSP',
      role: 'Hệ thống',
      count: `${extra.tsaCount} TSA`,
      status: 'ok',
      to: '/signgate?tab=tsa',
      passLabel: 'Xác thực Công khai',
      passRoute: '/verify',
      failLabel: 'Hàng đợi Lỗi Webhook',
      failRoute: '/webhook-dlq'
    },
    {
      id: 'b6', stepNo: 6, phase: 'finance',
      title: 'Xử lý Ủy quyền, Trả sửa & Thu hồi',
      subtitle: 'Xử lý hồ sơ bị từ chối/quá hạn, ủy quyền người ký & thu hồi CRL',
      role: 'Kiểm soát',
      count: governanceIssues,
      countLabel: 'xử lý',
      pendingCount: governanceIssues,
      status: governanceIssues > 0 ? 'warn' : 'ok',
      to: '/envelopes?tab=governance',
      passLabel: 'Báo cáo SLA BI',
      passRoute: '/reports',
      failLabel: 'Nhật ký Ký số & CRL',
      failRoute: '/logs'
    },
    {
      id: 'b7', stepNo: 7, phase: 'done',
      title: 'SLA Ký số, Hạn CTS & Sản lượng',
      subtitle: 'Theo dõi Turnaround SLA, nút thắt bước ký & cảnh báo hết hạn CKS',
      role: 'Quản lý',
      count: `${fmtNum(bi?.summary?.slaCompliancePct ?? 100)}% SLA`,
      status: 'ok',
      to: '/reports'
    }
  ]

  return (
    <>
      <VinaWorkflowMap
        title="Bản đồ Luồng Ký số & PKI Đầu – Cuối (7 Bước)"
        subtitle="Chọn vai trò phụ trách hoặc bấm vào từng bước để mở trực tiếp Chứng thư số, Luồng ký, Cổng TSA hay Bàn xử lý Thu hồi."
        steps={workflowSteps}
        activeStepId="b1"
        onSelectStep={(step) => {
          const target = step?.route || step?.to
          if (target) nav(target)
        }}
      />

      <div className="kpi-grid">
        <div className="kpi" style={{ cursor: 'pointer' }} onClick={() => nav('/certs')}>
          <div className="kpi-top"><span className="kpi-label">Chứng thư số (CA)</span><div className="kpi-icon"><Icon name="key" size={17} /></div></div>
          <div className="kpi-val">{d.certs}</div>
          <div className="kpi-sub"><span>Đang hiệu lực: {d.active}</span><span className={warnCount > 0 ? 'delta-warn' : 'delta-up'}>{warnCount > 0 ? `${warnCount} cần gia hạn` : 'RSA-2048'}</span></div>
        </div>
        <div className="kpi" style={{ cursor: 'pointer' }} onClick={() => nav('/logs')}>
          <div className="kpi-top"><span className="kpi-label">Lượt ký số RSA</span><div className="kpi-icon"><Icon name="pen" size={17} /></div></div>
          <div className="kpi-val">{d.signs}</div>
          <div className="kpi-sub"><span>SHA256withRSA</span><span className="delta-up">Toàn vẹn</span></div>
        </div>
        <div className="kpi" style={{ cursor: 'pointer' }} onClick={() => nav('/envelopes')}>
          <div className="kpi-top"><span className="kpi-label">Hồ sơ trình ký</span><div className="kpi-icon"><Icon name="doc" size={17} /></div></div>
          <div className="kpi-val">{envs.length}</div>
          <div className="kpi-sub"><span>Chờ ký: {envs.filter(e => e.status === 1).length} · Hoàn tất: {envs.filter(e => e.status === 2).length}</span></div>
        </div>
        <div className="kpi" style={{ cursor: 'pointer' }} onClick={() => nav('/reports')}>
          <div className="kpi-top"><span className="kpi-label">SLA Turnaround TB</span><div className="kpi-icon"><Icon name="bar" size={17} /></div></div>
          <div className="kpi-val">{fmtNum(bi?.summary?.avgTurnaroundHours ?? 0)} giờ</div>
          <div className="kpi-sub"><span>Đạt SLA: {fmtNum(bi?.summary?.slaCompliancePct ?? 100)}%</span><span className="delta-up">BI Live</span></div>
        </div>
      </div>

      <div className="charts-grid">
        <div className="card">
          <div className="card-header"><h2 className="card-title">Tiến độ hồ sơ trình ký đa bước</h2><span className="pill">{envs.length} hồ sơ</span></div>
          <svg viewBox="0 0 460 152" style={{ width: '100%', height: 150 }} role="img" aria-label="Tiến độ hồ sơ trình ký">
            {envGroups.map((g, i) => {
              const y = 10 + i * 35
              const w = Math.max(8, (g.count / maxEnv) * 245)
              return (
                <g key={g.label}>
                  <text x="4" y={y + 16} fontSize="11.5" fill="#475569" fontWeight="600">{g.label}</text>
                  <rect x="135" y={y + 3} width="245" height="18" rx="6" fill="#f1f5f9" />
                  <rect x="135" y={y + 3} width={w} height="18" rx="6" fill={g.color} />
                  <text x="394" y={y + 16} fontSize="12.5" fill="#0f172a" fontWeight="700">{g.count}</text>
                </g>
              )
            })}
          </svg>
        </div>

        <div className="card">
          <div className="card-header">
            <h2 className="card-title">Giám sát Sức khỏe &amp; Hết hạn CTS</h2>
            <button type="button" className="btn ghost xs" onClick={() => nav('/certs')}>Xem Monitor</button>
          </div>
          <svg viewBox="0 0 380 120" style={{ width: '100%', height: 132 }} role="img" aria-label="Sức khỏe chứng thư">
            {certGroups.map((g, i) => {
              const y = 10 + i * 36
              const w = Math.max(8, (g.count / maxCert) * 185)
              return (
                <g key={g.label}>
                  <text x="4" y={y + 15} fontSize="11.5" fill="#475569" fontWeight="600">{g.label}</text>
                  <rect x="136" y={y + 3} width="185" height="16" rx="5" fill="#f0fdfa" />
                  <rect x="136" y={y + 3} width={w} height="16" rx="5" fill={g.color} />
                  <text x="334" y={y + 15} fontSize="12" fill="#0f172a" fontWeight="700">{g.count}</text>
                </g>
              )
            })}
          </svg>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h2 className="card-title">Hồ sơ trình ký đa bước gần đây</h2>
          <div className="row">
            <button type="button" className="btn ghost sm" onClick={() => nav('/envelopes')}>Xem tất cả &amp; Ký hàng loạt</button>
          </div>
        </div>
        <div className="table-wrap">
          <table data-no-row-detail="true">
            <thead><tr><th>Mã hồ sơ</th><th>Tên tài liệu</th><th>Giai đoạn luồng</th><th>Tiến độ</th><th>Trạng thái</th><th>Ngày tạo</th><th></th></tr></thead>
            <tbody>
              {envs.slice(0, 6).map(e => (
                <tr key={e.id} className="clickable" data-no-row-detail="true" onClick={() => nav(`/envelopes/${e.id}`)}>
                  <td className="mono" style={{ fontWeight: 600 }}>{e.code}</td>
                  <td><div className="cell-ellipsis"><strong>{e.docName}</strong></div></td>
                  <td><Badge text={e.workflowStageText} css={e.workflowStageCss} /></td>
                  <td className="tnum">{e.signers.filter(s => s.status === 2).length}/{e.signers.length} đã ký</td>
                  <td><Badge text={e.statusText} css={e.statusCss} /></td>
                  <td className="muted tnum">{fmtDateTime(e.createdAt)}</td>
                  <td className="right">
                    <div className="row" style={{ justifyContent: 'flex-end', gap: 6, flexWrap: 'nowrap' }}>
                      <button type="button" className="btn ghost xs" onClick={ev => { ev.stopPropagation(); api.exportEnvelopeCertificatePdf(e.id) }}>
                        <Icon name="printer" size={12} /> Chứng nhận PDF
                      </button>
                      <span className="row-arrow">›</span>
                    </div>
                  </td>
                </tr>
              ))}
              {envs.length === 0 && <tr><td colSpan={7} className="muted">Chưa có hồ sơ trình ký.</td></tr>}
            </tbody>
          </table>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h2 className="card-title">Nhật ký ký số gần nhất</h2>
          <span className="muted">Nhấp vào dòng để xem mã băm SHA-256 &amp; kiểm tra chữ ký</span>
        </div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Tài liệu</th><th>Chủ thể ký</th><th>Serial CTS</th><th>Thao tác</th><th>SHA-256</th><th>Thời điểm</th><th></th></tr></thead>
            <tbody>
              {logs.slice(0, 6).map(l => (
                <tr key={l.id} className="clickable" onClick={() => setOpenLog(l)}>
                  <td><div className="cell-ellipsis"><strong>{l.docName}</strong></div></td>
                  <td><div className="cell-ellipsis">{l.cert}</div></td>
                  <td className="mono">{l.serial}</td>
                  <td><span className="pill">{l.actionType || 'Sign'}</span></td>
                  <td className="mono muted">{l.hash?.slice(0, 16)}…</td>
                  <td className="muted tnum">{fmtDateTime(l.createdAt)}</td>
                  <td className="right"><span className="row-arrow">›</span></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {openEnvId && <EnvelopeDetailDrawer id={openEnvId} certs={certs} onClose={() => setOpenEnvId(null)} onChanged={load} />}
      {openLog && <SignLogDrawer log={openLog} onClose={() => setOpenLog(null)} />}
    </>
  )
}

export function Envelopes() {
  const nav = useNavigate()
  const [sp, setSp] = useSearchParams()
  const initTab = sp.get('tab')
  const [tab, setTabState] = useState(initTab === 'routing' || initTab === 'governance' ? initTab : 'all')
  const setTab = (next) => {
    setTabState(next)
    setSp(next === 'all' ? {} : { tab: next }, { replace: true })
  }
  useEffect(() => {
    const t = sp.get('tab')
    if (t === 'routing' || t === 'governance') setTabState(t)
    else if (!t) setTabState('all')
  }, [sp])
  const [paged, setPaged] = useState({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 })
  const [allEnvs, setAllEnvs] = useState([])
  const [certs, setCerts] = useState([])
  const [contacts, setContacts] = useState([])
  const [q, setQ] = useState('')
  const [status, setStatus] = useState('')
  const [stage, setStage] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(15)
  const [selectedIds, setSelectedIds] = useState([])
  const [openId, setOpenId] = useState(null)
  const [editEnv, setEditEnv] = useState(null)
  const [showCreate, setShowCreate] = useState(false)
  const [showBulkModal, setShowBulkModal] = useState(false)
  const [showCsvBulkModal, setShowCsvBulkModal] = useState(false)
  const [msg, setMsg] = useState(null)

  const load = async (p = page, ps = pageSize) => {
    const [re, rAll, rc, rct] = await Promise.all([
      api.envelopes({ q, status, stage, page: p, pageSize: ps }),
      api.envelopes(),
      api.certs(),
      api.contacts()
    ])
    setPaged(re.data)
    setAllEnvs(rAll.data || [])
    setCerts(rc.data)
    setContacts(rct.data)
    setSelectedIds([])
  }

  useEffect(() => { load(page, pageSize) }, [page, pageSize, status, stage])

  const usableCerts = certs.filter(c => c.usable)
  const pendingRows = paged.items.filter(e => e.status === 1)
  const allPendingSelected = pendingRows.length > 0 && pendingRows.every(e => selectedIds.includes(e.id))

  const toggleSelect = (id, ev) => {
    ev.stopPropagation()
    setSelectedIds(prev => prev.includes(id) ? prev.filter(x => x !== id) : [...prev, id])
  }

  const toggleSelectAll = () => {
    if (allPendingSelected) setSelectedIds([])
    else setSelectedIds(pendingRows.map(e => e.id))
  }

  const doExpireCheck = async () => {
    try {
      const r = await api.expireOverdue()
      setMsg({ ok: true, text: r.data.msg })
      await load()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doPublish = async (id, ev) => {
    ev.stopPropagation()
    try {
      const r = await api.publishEnvelope(id)
      setMsg({ ok: true, text: r.data.msg })
      await load()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const doDelete = async (e, ev) => {
    ev.stopPropagation()
    if (!confirm(`Xác nhận xóa hồ sơ "${e.code}"?`)) return
    try {
      const r = await api.deleteEnvelope(e.id)
      setMsg({ ok: true, text: r.data.msg })
      await load()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const exportCurrentTable = (type) => {
    const payload = {
      title: 'Danh sách Hồ sơ trình ký đa bước',
      fileName: `minisign-hoso.${type}`,
      headers: ['Mã hồ sơ', 'Tài liệu', 'Danh mục', 'Giai đoạn', 'Tiến độ', 'Trạng thái', 'Ngày tạo'],
      rows: paged.items.map(e => [e.code, e.docName, e.category, e.workflowStageText, `${e.signers.filter(s => s.status === 2).length}/${e.signers.length}`, e.statusText, fmtDateTime(e.createdAt)])
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  const seqEnvs = allEnvs.filter(e => (e.routingMode || 'Sequential') === 'Sequential')
  const parEnvs = allEnvs.filter(e => e.routingMode === 'Parallel')
  const govEnvs = allEnvs.filter(e => e.status === 3 || e.status === 4 || e.status === 1)
  const riskCerts = certs.filter(c => c.status !== 0 || c.daysUntilExpiry <= 30)

  const exportTabDataset = (type) => {
    if (tab === 'routing') {
      const payload = {
        title: 'Luồng Ký Tuần tự và Song song (B3)',
        fileName: `minisign-luong-ky-b3.${type}`,
        headers: ['Mã HS', 'Tài liệu', 'Định tuyến', 'Số bước ký', 'Trạng thái', 'SLA (giờ)'],
        rows: allEnvs.map(e => [
          e.code,
          e.docName,
          e.routingMode || 'Sequential',
          (e.signers || []).map(s => `#${s.stepOrder} ${s.signerName}`).join(' -> '),
          e.statusText,
          e.slaHours || 72
        ])
      }
      return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
    }
    if (tab === 'governance') {
      const payload = {
        title: 'Kiểm soát Ủy quyền, Trả sửa & Thu hồi CTS (B6)',
        fileName: `minisign-uy-quyen-thu-hoi-b6.${type}`,
        headers: ['Mã HS / Serial', 'Tài liệu / Chủ thể CTS', 'Phân loại', 'Trạng thái', 'Chi tiết xử lý'],
        rows: [
          ...govEnvs.map(e => [e.code, e.docName, 'Hồ sơ trình ký', e.statusText, e.declineReason || `${e.signers.filter(s => s.status === 2).length}/${e.signers.length} đã ký`]),
          ...riskCerts.map(c => [c.serial, c.subject, 'Chứng thư số CRL', c.statusText, c.status === 1 ? 'Đã thu hồi CRL' : `Còn ${c.daysUntilExpiry} ngày`])
        ]
      }
      return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
    }
    return exportCurrentTable(type)
  }

  useVinaPageExport({
    title: tab === 'routing'
      ? 'Luồng Ký Tuần tự & Song song (B3)'
      : tab === 'governance'
        ? 'Ủy quyền, Trả sửa & Thu hồi CTS (B6)'
        : 'Danh sách Hồ sơ Trình ký Đa bước',
    onExportExcel: () => exportTabDataset('xlsx'),
    onExportPdf: () => exportTabDataset('pdf')
  }, [tab, paged.items, allEnvs, certs])

  const doRemind = async (id, ev) => {
    ev.stopPropagation()
    try {
      const r = await api.remindEnvelope(id)
      setMsg({ ok: true, text: r.data.msg })
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  return (
    <>
      <Flash msg={msg} />
      <div className="tabs">
        <button type="button" className={`tab-btn ${tab === 'all' ? 'active' : ''}`} onClick={() => setTab('all')}>
          Hồ sơ Trình ký Đa bước ({paged.totalCount})
        </button>
        <button type="button" className={`tab-btn ${tab === 'routing' ? 'active' : ''}`} onClick={() => setTab('routing')}>
          Cấu hình Luồng Tuần tự / Song song (B3)
        </button>
        <button type="button" className={`tab-btn ${tab === 'governance' ? 'active' : ''}`} onClick={() => setTab('governance')}>
          Ủy quyền, Trả sửa &amp; Thu hồi (B6 · {allEnvs.filter(e => e.status === 3 || e.status === 4).length + riskCerts.length})
        </button>
      </div>

      {tab === 'routing' && (
        <div className="card">
          <div className="card-header">
            <div>
              <h1 className="card-title">Cấu hình &amp; Giám sát Luồng Ký Tuần tự / Song song (B3)</h1>
              <div className="muted">So sánh hồ sơ định tuyến Sequential (theo thứ tự #1 → #2 → #3) vs Parallel (đồng thời) và điều chỉnh bước ký</div>
            </div>
            <div className="row" style={{ gap: 8 }}>
              <button type="button" className="btn ghost sm" onClick={() => setShowCsvBulkModal(true)}>
                <Icon name="send" size={14} /> Gửi hàng loạt từ Mẫu (CSV)
              </button>
              <button type="button" className="btn sm" onClick={() => nav('/envelopes/new')}>
                <Icon name="plus" size={14} /> Thiết lập Hồ sơ &amp; Luồng mới
              </button>
            </div>
          </div>
          <div className="kpi-grid">
            <div className="kpi"><div className="kpi-label">Luồng Tuần tự (Sequential)</div><div className="kpi-val">{seqEnvs.length}</div><div className="kpi-sub"><span>Ký chặt chẽ từng cấp duyệt</span></div></div>
            <div className="kpi"><div className="kpi-label">Luồng Song song (Parallel)</div><div className="kpi-val">{parEnvs.length}</div><div className="kpi-sub"><span>Nhiều bên ký đồng thời</span></div></div>
            <div className="kpi"><div className="kpi-label">Hồ sơ đang chạy (Pending)</div><div className="kpi-val" style={{ color: 'var(--brand)' }}>{allEnvs.filter(e => e.status === 1).length}</div><div className="kpi-sub"><span>Nháp sẵn sàng phát hành: {allEnvs.filter(e => e.status === 0).length}</span></div></div>
          </div>
          <div className="table-wrap">
            <table data-no-row-detail="true">
              <thead><tr><th>Mã HS</th><th>Tài liệu</th><th>Chế độ định tuyến</th><th>Chuỗi người ký</th><th>Trạng thái</th><th className="right">Điều chỉnh</th></tr></thead>
              <tbody>
                {allEnvs.slice(0, 12).map(e => (
                  <tr key={e.id} className="clickable" data-no-row-detail="true" onClick={() => nav(`/envelopes/${e.id}`)}>
                    <td className="mono"><strong>{e.code}</strong></td>
                    <td>{e.docName}</td>
                    <td><Badge text={e.routingMode || 'Sequential'} css={e.routingMode === 'Parallel' ? 'info' : 'primary'} /></td>
                    <td>
                      <div className="row" style={{ gap: 4 }}>
                        {(e.signers || []).map(s => (
                          <span key={s.id} className={`badge ${s.status === 2 ? 'success' : s.status === 1 ? 'warning' : 'secondary'}`}>
                            #{s.stepOrder} {s.signerName}
                          </span>
                        ))}
                      </div>
                    </td>
                    <td><Badge text={e.statusText} css={e.statusCss} /></td>
                    <td className="right" onClick={ev => ev.stopPropagation()}>
                      {e.status === 0 ? (
                        <button type="button" className="btn success xs" onClick={ev => doPublish(e.id, ev)}>Phát hành</button>
                      ) : (
                        <button type="button" className="btn ghost xs" onClick={() => nav(`/envelopes/${e.id}`)}>Xem bước ký</button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {tab === 'governance' && (
        <div className="card">
          <div className="card-header">
            <div>
              <h1 className="card-title">Bàn Kiểm soát Ủy quyền, Trả sửa &amp; Thu hồi Chứng thư (B6)</h1>
              <div className="muted">Xử lý hồ sơ bị từ chối/quá hạn SLA, ủy quyền lại người ký và kiểm soát thu hồi chứng thư số CRL</div>
            </div>
            <div className="row" style={{ gap: 8 }}>
              <button type="button" className="btn ghost sm" onClick={doExpireCheck}>Quét quá hạn SLA</button>
              <button type="button" className="btn sm" onClick={() => nav('/certs')}>Quản trị Thu hồi CTS (CRL)</button>
            </div>
          </div>
          <div className="table-wrap" style={{ marginBottom: 14 }}>
            <table data-no-row-detail="true">
              <thead><tr><th>Mã HS</th><th>Tài liệu</th><th>Trạng thái</th><th>Người ký / Lý do</th><th className="right">Xử lý Ủy quyền / Trả sửa</th></tr></thead>
              <tbody>
                {govEnvs.slice(0, 10).map(e => (
                  <tr key={e.id} className="clickable" data-no-row-detail="true" onClick={() => nav(`/envelopes/${e.id}`)}>
                    <td className="mono"><strong>{e.code}</strong></td>
                    <td>{e.docName}</td>
                    <td><Badge text={e.statusText} css={e.statusCss} /></td>
                    <td className="muted">{e.declineReason || `${e.signers.filter(s => s.status === 2).length}/${e.signers.length} đã ký`}</td>
                    <td className="right" onClick={ev => ev.stopPropagation()}>
                      <div className="row" style={{ justifyContent: 'flex-end', gap: 5 }}>
                        <button type="button" className="btn ghost xs" onClick={ev => doRemind(e.id, ev)}>Gửi nhắc ký</button>
                        {(e.status === 0 || (e.status === 1 && !e.signers.some(s => s.status === 2))) && (
                          <button type="button" className="btn xs" onClick={() => nav(`/envelopes/${e.id}?edit=1`)}>Ủy quyền / Đổi người ký</button>
                        )}
                        <button type="button" className="btn ghost xs" onClick={() => nav(`/envelopes/${e.id}`)}>Chi tiết</button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <div className="section-h">Chứng thư số Cần chú ý (Thu hồi CRL / Hết hạn / Sắp hết hạn &le;30 ngày)</div>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Chủ thể (CN)</th><th>Serial</th><th>Nhà cung cấp</th><th>Trạng thái</th><th>Hạn còn lại</th></tr></thead>
              <tbody>
                {riskCerts.map(c => (
                  <tr key={c.id}>
                    <td><strong>{c.subject}</strong></td>
                    <td className="mono">{c.serial}</td>
                    <td>{c.providerName}</td>
                    <td><Badge text={c.statusText} css={c.statusCss} /></td>
                    <td className="tnum">{c.status === 1 ? 'Đã thu hồi CRL' : `${c.daysUntilExpiry} ngày`}</td>
                  </tr>
                ))}
                {riskCerts.length === 0 && <tr><td colSpan={5} className="muted" style={{ padding: 16 }}>Không có chứng thư số rủi ro thu hồi/hết hạn.</td></tr>}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {tab === 'all' && (
      <div className="card">
        <div className="card-header">
          <div>
            <h1 className="card-title">Hồ sơ trình ký đa bước &amp; Ký hàng loạt</h1>
            <div className="muted">Định tuyến tuần tự / song song · Draft → Sent → Signer1Signed → Signer2Signed → Completed / Declined / Expired</div>
          </div>
          <div className="row" style={{ gap: 8 }}>
            {selectedIds.length > 0 && (
              <button type="button" className="btn success sm" onClick={() => setShowBulkModal(true)}>
                <Icon name="pen" size={14} /> Ký hàng loạt ({selectedIds.length})
              </button>
            )}
            <button type="button" className="btn ghost sm" onClick={() => setShowCsvBulkModal(true)}>
              <Icon name="send" size={14} /> Gửi hàng loạt CSV
            </button>
            <button type="button" className="btn ghost sm" onClick={doExpireCheck}>Kiểm tra quá hạn SLA</button>
            <button type="button" className="btn sm" onClick={() => nav('/envelopes/new')}><Icon name="plus" size={14} /> Tạo hồ sơ mới</button>
          </div>
        </div>

        <div className="filter-bar">
          <div className="f-item" style={{ flex: 2 }}>
            <label>Tìm mã hồ sơ / tài liệu / người ký</label>
            <input placeholder="VD: HS-2026, Hợp đồng, Lê Quang Minh..." value={q} onChange={e => setQ(e.target.value)}
              onKeyDown={e => e.key === 'Enter' && (setPage(1), load(1, pageSize))} />
          </div>
          <div className="f-item">
            <label>Trạng thái</label>
            <select value={status} onChange={e => { setStatus(e.target.value); setPage(1) }}>
              <option value="">Tất cả trạng thái</option>
              <option value="0">Nháp (Draft)</option>
              <option value="1">Đang trình ký</option>
              <option value="2">Hoàn tất ký</option>
              <option value="3">Từ chối</option>
              <option value="4">Hết hạn SLA</option>
            </select>
          </div>
          <div className="f-item">
            <label>Giai đoạn (Stage)</label>
            <select value={stage} onChange={e => { setStage(e.target.value); setPage(1) }}>
              <option value="">Tất cả giai đoạn</option>
              <option value="0">Bản nháp</option>
              <option value="1">Đã gửi</option>
              <option value="2">Người ký 1 đã ký</option>
              <option value="3">Người ký 2 đã ký</option>
              <option value="4">Hoàn thành</option>
              <option value="5">Từ chối</option>
              <option value="6">Hết hạn</option>
            </select>
          </div>
          <button type="button" className="btn sm" onClick={() => { setPage(1); load(1, pageSize) }}><Icon name="search" size={14} /> Lọc</button>
        </div>

        <div className="table-wrap">
          <table data-no-row-detail="true">
            <thead>
              <tr>
                <th style={{ width: 34 }}><input type="checkbox" aria-label="Chọn tất cả hồ sơ chờ ký" checked={allPendingSelected} onChange={toggleSelectAll} /></th>
                <th>Mã hồ sơ</th>
                <th>Tên tài liệu</th>
                <th>Giai đoạn</th>
                <th>Tiến độ</th>
                <th>Trạng thái</th>
                <th>Hạn SLA</th>
                <th className="right">Thao tác</th>
              </tr>
            </thead>
            <tbody>
              {paged.items.map(e => (
                <tr key={e.id} className="clickable" data-no-row-detail="true" onClick={() => nav(`/envelopes/${e.id}`)}>
                  <td onClick={ev => ev.stopPropagation()}>
                    {e.status === 1 ? (
                      <input type="checkbox" aria-label={`Chọn ${e.code}`} checked={selectedIds.includes(e.id)} onChange={ev => toggleSelect(e.id, ev)} />
                    ) : <span className="muted">—</span>}
                  </td>
                  <td className="mono" style={{ fontWeight: 600 }}>{e.code}</td>
                  <td>
                    <div className="cell-ellipsis"><strong>{e.docName}</strong></div>
                    <div className="muted" style={{ fontSize: 11 }}>{e.category} · {e.routingMode}</div>
                  </td>
                  <td><Badge text={e.workflowStageText} css={e.workflowStageCss} /></td>
                  <td className="tnum">{e.signers.filter(s => s.status === 2).length}/{e.signers.length} ký</td>
                  <td><Badge text={e.statusText} css={e.statusCss} /></td>
                  <td className="muted tnum" style={{ fontSize: 12 }}>{e.expiresAt ? fmtDateTime(e.expiresAt) : '—'}</td>
                  <td className="right" onClick={ev => ev.stopPropagation()}>
                    <div className="row" style={{ justifyContent: 'flex-end', gap: 5, flexWrap: 'nowrap' }}>
                      {e.status === 0 && (
                        <button type="button" className="btn success xs" onClick={ev => doPublish(e.id, ev)}>Phát hành</button>
                      )}
                      {(e.status === 0 || (e.status === 1 && !e.signers.some(s => s.status === 2))) && (
                        <button type="button" className="btn ghost xs" title="Chỉnh sửa" onClick={() => nav(`/envelopes/${e.id}?edit=1`)}><Icon name="edit" size={12} /></button>
                      )}
                      <button type="button" className="btn ghost xs" title="Chứng nhận PDF" onClick={() => api.exportEnvelopeCertificatePdf(e.id)}><Icon name="printer" size={12} /></button>
                      {e.status !== 2 && (
                        <button type="button" className="btn danger xs" title="Xóa hồ sơ" onClick={ev => doDelete(e, ev)}><Icon name="trash" size={12} /></button>
                      )}
                    </div>
                  </td>
                </tr>
              ))}
              {paged.items.length === 0 && <tr><td colSpan={8} className="muted" style={{ padding: 20 }}>Không có hồ sơ nào khớp bộ lọc.</td></tr>}
            </tbody>
          </table>
        </div>

        <Pager page={paged.page} pageSize={paged.pageSize} totalCount={paged.totalCount} totalPages={paged.totalPages}
          onPage={p => setPage(p)} onPageSize={ps => { setPageSize(ps); setPage(1) }} />
      </div>
      )}

      {openId && <EnvelopeDetailDrawer id={openId} certs={usableCerts} onClose={() => setOpenId(null)} onChanged={() => load()} />}
      {showCreate && (
        <EnvelopeModal certs={usableCerts} contacts={contacts} initial={editEnv}
          onClose={() => { setShowCreate(false); setEditEnv(null) }}
          onSaved={(text) => { setShowCreate(false); setEditEnv(null); setMsg({ ok: true, text }); load() }} />
      )}
      {showBulkModal && (
        <BulkSignModal
          selectedEnvelopes={paged.items.filter(e => selectedIds.includes(e.id))}
          certs={usableCerts}
          onClose={() => setShowBulkModal(false)}
          onDone={(res) => {
            setShowBulkModal(false)
            setMsg({ ok: res.signedCount > 0, text: res.msg })
            load()
          }}
        />
      )}
      {showCsvBulkModal && (
        <BulkEnvelopeCsvModal
          onClose={() => setShowCsvBulkModal(false)}
          onDispatched={(res) => {
            setMsg({ ok: true, text: `Lô ${res.batchCode}: Đã phát hành ${res.successCount}/${res.totalCount} hồ sơ từ mẫu.` })
            load()
          }}
        />
      )}
    </>
  )
}

function BulkSignModal({ selectedEnvelopes, certs, onClose, onDone }) {
  const [certificateId, setCertificateId] = useState(certs[0]?.id ? String(certs[0].id) : '0')
  const [confirmPin, setConfirmPin] = useState('')
  const [err, setErr] = useState('')
  const [busy, setBusy] = useState(false)

  const submit = async () => {
    setErr('')
    if (!confirmPin || confirmPin.trim().length < 4) { setErr('Vui lòng nhập mã PIN xác nhận tối thiểu 4 ký tự.'); return }
    setBusy(true)
    try {
      const r = await api.bulkSign({
        envelopeIds: selectedEnvelopes.map(e => e.id),
        certificateId: Number(certificateId || 0),
        confirmPin: confirmPin.trim()
      })
      onDone(r.data)
    } catch (e) { setErr(e.message) } finally { setBusy(false) }
  }

  return (
    <Modal title={`Ký hàng loạt (${selectedEnvelopes.length} hồ sơ)`} onClose={onClose} footer={
      <><button type="button" className="btn gray sm" onClick={onClose}>Hủy</button><button type="button" className="btn success sm" disabled={busy} onClick={submit}>{busy ? 'Đang ký...' : `Xác nhận ký ${selectedEnvelopes.length} hồ sơ`}</button></>
    }>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <div className="muted" style={{ marginBottom: 10 }}>Hệ thống sẽ thực thi ký RSA-2048 cho lượt đang chờ (Pending) của từng hồ sơ và ghi nhật ký kiểm toán <strong>BulkSign</strong> riêng cho từng hồ sơ:</div>
      <div className="table-wrap" style={{ marginBottom: 12, maxHeight: 160 }}>
        <table>
          <thead><tr><th>Mã hồ sơ</th><th>Tài liệu</th><th>Người ký đang chờ</th></tr></thead>
          <tbody>
            {selectedEnvelopes.map(e => {
              const act = e.signers.find(s => s.status === 1)
              return <tr key={e.id}><td className="mono">{e.code}</td><td>{e.docName}</td><td>{act ? `#${act.stepOrder} ${act.signerName}` : '—'}</td></tr>
            })}
          </tbody>
        </table>
      </div>
      <div className="form-grid">
        <Field label="Chứng thư số thực thi *">
          <select value={certificateId} onChange={e => setCertificateId(e.target.value)}>
            <option value="0">Dùng chứng thư được gán riêng của từng bước</option>
            {certs.map(c => <option key={c.id} value={c.id}>{c.subject} ({c.serial})</option>)}
          </select>
        </Field>
        <Field label="Mã PIN / Xác nhận HSM (tối thiểu 4 ký tự) *">
          <input type="password" placeholder="Nhập mã PIN" value={confirmPin} onChange={e => setConfirmPin(e.target.value)} />
        </Field>
      </div>
    </Modal>
  )
}

export function EnvelopeDetailDrawer({ id, certs = [], onClose, onChanged }) {
  const [e, setE] = useState(null)
  const [authMode, setAuthMode] = useState('otp')
  const [otp, setOtp] = useState('')
  const [confirmPin, setConfirmPin] = useState('')
  const [certId, setCertId] = useState('')
  const [rejectReason, setRejectReason] = useState('')
  const [showReject, setShowReject] = useState(false)
  const [showSigPad, setShowSigPad] = useState(false)
  const [handwrittenSig, setHandwrittenSig] = useState('')
  const [msg, setMsg] = useState(null)

  const load = async () => {
    const r = await api.envelope(id)
    setE(r.data)
    const act = r.data.signers.find(s => s.status === 1)
    if (act && !certId) setCertId(String(act.certificateId))
  }
  useEffect(() => { load() }, [id])

  if (!e) return <Drawer title="Đang tải hồ sơ…" onClose={onClose}><p className="muted">Đang tải…</p></Drawer>

  const activeSigner = e.signers.find(s => s.status === 1)

  const doSendOtp = async () => {
    try {
      const r = await api.sendEnvelopeOtp(e.id, activeSigner.id)
      const dest = r.data.maskedEmail ? ` tới ${r.data.maskedEmail}` : ''
      setMsg({ ok: true, text: `${r.data.msg}${dest}. (Mã OTP không hiển thị trên API JSON vì lý do bảo mật.)` })
      await load()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const doRemind = async () => {
    try {
      const r = await api.remindEnvelope(e.id)
      setMsg({ ok: true, text: r.data.msg })
      await load()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const doPublish = async () => {
    try {
      const r = await api.publishEnvelope(e.id)
      setMsg({ ok: true, text: r.data.msg })
      await load(); onChanged()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const doSign = async () => {
    try {
      const body = authMode === 'cert'
        ? { authMode: 'cert', certificateId: Number(certId || activeSigner.certificateId), confirmPin: confirmPin.trim() }
        : { otp: otp.trim() }
      const r = await api.signEnvelopeStep(e.id, activeSigner.id, body)
      setMsg({ ok: true, text: r.data.msg })
      setOtp(''); setConfirmPin('')
      await load(); onChanged()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const doReject = async () => {
    try {
      const r = await api.rejectEnvelopeStep(e.id, activeSigner.id, rejectReason || 'Từ chối phê duyệt hồ sơ')
      setMsg({ ok: true, text: r.data.msg })
      setShowReject(false)
      await load(); onChanged()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  return (
    <Drawer title={`Hồ sơ ${e.code}`} subtitle={e.docName}
      badge={<div className="row" style={{ gap: 6 }}><Badge text={e.workflowStageText} css={e.workflowStageCss} /><Badge text={e.statusText} css={e.statusCss} /></div>}
      onClose={onClose}
      footer={
        <>
          <div className="row">
            {e.status === 0 && <button type="button" className="btn success sm" onClick={doPublish}><Icon name="send" size={13} /> Phát hành hồ sơ</button>}
            {e.status === 1 && <button type="button" className="btn ghost sm" onClick={doRemind}><Icon name="bell" size={13} /> Nhắc ký</button>}
          </div>
          <button type="button" className="btn ghost sm" onClick={() => api.exportEnvelopeCertificatePdf(e.id)}>
            <Icon name="printer" size={14} /> Chứng nhận Ký số (PDF)
          </button>
        </>
      }>
      <Flash msg={msg} />

      <div className="stepper">
        {e.signers.map((s, i) => (
          <div key={s.id} className={`step-node ${s.status === 2 ? 'done' : s.status === 1 ? 'active' : s.status === 3 ? 'err' : ''}`}>
            <div className="step-dot">{s.status === 2 ? '✓' : s.status === 3 ? '✕' : s.stepOrder}</div>
            <span className="step-label">{s.signerName}</span>
            {i < e.signers.length - 1 && <div className="step-line" />}
          </div>
        ))}
      </div>

      <div className="dl">
        <div className="dl-item"><span className="k">Mã hồ sơ</span><span className="v mono">{e.code}</span></div>
        <div className="dl-item"><span className="k">Phân loại / Định tuyến</span><span className="v">{e.category} · {e.routingMode}</span></div>
        <div className="dl-item"><span className="k">Hạn SLA</span><span className="v tnum">{e.expiresAt ? fmtDateTime(e.expiresAt) : `${e.slaHours}h từ khi gửi`}</span></div>
        <div className="dl-item"><span className="k">Hoàn tất</span><span className="v tnum">{e.completedAt ? fmtDateTime(e.completedAt) : '—'}</span></div>
        <div className="dl-item" style={{ gridColumn: '1 / -1' }}><span className="k">SHA-256 Content Hash</span><span className="v mono" style={{ fontSize: 12 }}>{e.contentHash}</span></div>
      </div>

      <div className="row" style={{ gap: 14, alignItems: 'center', marginBottom: 14 }}>
        <QrImg text={`MINISIGN|ENV|${e.code}|${e.contentHash}`} size={86} />
        <div className="card" style={{ flex: 1, marginBottom: 0, background: 'var(--surface-subtle)', fontSize: 12.5 }}>{e.content}</div>
      </div>

      {e.declineReason && (
        <div className="flash err">Lý do từ chối: <strong>{e.declineReason}</strong></div>
      )}

      {activeSigner && e.status === 1 && (
        <div className="card" style={{ background: 'var(--brand-soft)', borderColor: 'var(--brand-border)' }}>
          <div className="section-h" style={{ marginTop: 0 }}>Lượt ký hiện tại: Bước {activeSigner.stepOrder} — {activeSigner.signerName} ({activeSigner.roleName})</div>
          <div className="muted" style={{ marginBottom: 8 }}>
            Chứng thư gán: <strong>{activeSigner.certSubject}</strong> (<span className="mono">{activeSigner.certSerial}</span>)
          </div>
          <div className="tabs" style={{ marginBottom: 10 }}>
            <button type="button" className={`tab-btn ${authMode === 'otp' ? 'active' : ''}`} onClick={() => setAuthMode('otp')}>Xác thực OTP</button>
            <button type="button" className={`tab-btn ${authMode === 'cert' ? 'active' : ''}`} onClick={() => setAuthMode('cert')}>Ký bằng Chứng thư &amp; PIN</button>
            <button type="button" className={`tab-btn ${showSigPad ? 'active' : ''}`} onClick={() => setShowSigPad(s => !s)}>
              {showSigPad ? 'Ẩn bảng ký tay' : '+ Vẽ chữ ký tay'}
            </button>
          </div>
          {showSigPad && (
            <div style={{ marginBottom: 12 }}>
              <SignaturePad
                compact
                height={150}
                value={handwrittenSig}
                onChange={setHandwrittenSig}
                signerLabel={activeSigner.signerName}
                title="Bảng trắng vẽ chữ ký tay đính kèm (Mực đen)"
              />
            </div>
          )}
          {authMode === 'otp' ? (
            <div className="row" style={{ alignItems: 'flex-end' }}>
              <Field label="Mã OTP 6 chữ số">
                <input placeholder="Nhập mã OTP đã nhận qua Email" value={otp} onChange={ev => setOtp(ev.target.value)} />
              </Field>
              <button type="button" className="btn ghost sm" onClick={doSendOtp}>Cấp lại OTP</button>
              <button type="button" className="btn sm" onClick={doSign}><Icon name="pen" size={14} /> Ký xác thực OTP</button>
              <button type="button" className="btn danger sm" onClick={() => setShowReject(s => !s)}>Từ chối</button>
            </div>
          ) : (
            <div className="row" style={{ alignItems: 'flex-end' }}>
              <Field label="Chứng thư HSM">
                <select value={certId} onChange={ev => setCertId(ev.target.value)}>
                  <option value={activeSigner.certificateId}>{activeSigner.certSubject}</option>
                  {certs.filter(c => c.id !== activeSigner.certificateId).map(c => <option key={c.id} value={c.id}>{c.subject}</option>)}
                </select>
              </Field>
              <Field label="Mã PIN xác nhận (>=4 ký tự)">
                <input type="password" placeholder="Nhập mã PIN" value={confirmPin} onChange={ev => setConfirmPin(ev.target.value)} />
              </Field>
              <button type="button" className="btn sm" onClick={doSign}><Icon name="pen" size={14} /> Ký ngay</button>
              <button type="button" className="btn danger sm" onClick={() => setShowReject(s => !s)}>Từ chối</button>
            </div>
          )}
          {showReject && (
            <div className="row" style={{ marginTop: 10, alignItems: 'flex-end' }}>
              <Field label="Lý do từ chối ký *">
                <input placeholder="Nhập lý do từ chối..." value={rejectReason} onChange={ev => setRejectReason(ev.target.value)} />
              </Field>
              <button type="button" className="btn danger sm" onClick={doReject}>Xác nhận từ chối</button>
            </div>
          )}
        </div>
      )}

      <div className="section-h">Nhật ký xử lý luồng người ký</div>
      <div className="table-wrap">
        <table>
          <thead><tr><th>Bước</th><th>Người ký / Vai trò</th><th>Chứng thư</th><th>Trạng thái</th><th>Nhắc ký</th><th>Thời gian</th></tr></thead>
          <tbody>
            {e.signers.map(s => (
              <tr key={s.id}>
                <td className="tnum">#{s.stepOrder}</td>
                <td><strong>{s.signerName}</strong><div className="muted" style={{ fontSize: 11 }}>{s.roleName} · {s.signerEmail || '—'}</div></td>
                <td className="mono" style={{ fontSize: 11.5 }}>{s.certSerial}</td>
                <td><Badge text={s.statusText} css={s.statusCss} /></td>
                <td className="tnum muted">{s.reminderCount || 0} lần</td>
                <td className="muted tnum" style={{ fontSize: 12 }}>{s.signedAt ? fmtDateTime(s.signedAt) : '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </Drawer>
  )
}

function EnvelopeModal({ certs, contacts, initial, onClose, onSaved }) {
  const [docName, setDocName] = useState(initial?.docName || 'HopDong_CungUng_2026.pdf')
  const [category, setCategory] = useState(initial?.category || 'Hợp đồng')
  const [routingMode, setRoutingMode] = useState(initial?.routingMode || 'Sequential')
  const [slaHours, setSlaHours] = useState(initial?.slaHours || 72)
  const [content, setContent] = useState(initial?.content || 'Hợp đồng cung ứng dịch vụ ký số & xác thực điện tử doanh nghiệp năm 2026.')
  const [signers, setSigners] = useState(() => {
    if (initial?.signers?.length) {
      return initial.signers.map(s => ({ signerName: s.signerName, signerEmail: s.signerEmail, roleName: s.roleName || 'Người ký', certificateId: String(s.certificateId) }))
    }
    return [
      { signerName: 'Lê Quang Minh', signerEmail: 'minh.lq@vietnhattrade.vn', roleName: 'Giám đốc', certificateId: String(certs[0]?.id || '') },
      { signerName: 'Trần Bảo Ngọc', signerEmail: 'ngoc.tb@vietnhattrade.vn', roleName: 'Kế toán trưởng', certificateId: String(certs[1]?.id || certs[0]?.id || '') }
    ]
  })
  const [err, setErr] = useState('')

  const updateSigner = (idx, patch) => setSigners(prev => prev.map((s, i) => i === idx ? { ...s, ...patch } : s))
  const addSigner = () => setSigners(prev => [...prev, { signerName: '', signerEmail: '', roleName: `Người ký #${prev.length + 1}`, certificateId: String(certs[0]?.id || '') }])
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

  const save = async (isDraft) => {
    setErr('')
    try {
      const payload = {
        docName, category, routingMode, slaHours: Number(slaHours || 72), content, isDraft,
        signers: signers.map(s => ({ ...s, certificateId: Number(s.certificateId) }))
      }
      if (initial) {
        await api.updateEnvelope(initial.id, payload)
        onSaved('Đã cập nhật hồ sơ trình ký.')
      } else {
        await api.createEnvelope(payload)
        onSaved(isDraft ? 'Đã lưu bản nháp hồ sơ trình ký.' : 'Đã phát hành hồ sơ trình ký.')
      }
    } catch (e) { setErr(e.message) }
  }

  return (
    <Modal title={initial ? `Chỉnh sửa hồ sơ ${initial.code}` : 'Tạo hồ sơ trình ký đa bước (1..N người ký)'} wide onClose={onClose} footer={
      <>
        <button type="button" className="btn gray sm" onClick={onClose}>Hủy</button>
        {!initial && <button type="button" className="btn ghost sm" onClick={() => save(true)}>Lưu Nháp (Draft)</button>}
        <button type="button" className="btn sm" onClick={() => save(false)}>{initial ? 'Lưu cập nhật' : 'Phát hành trình ký'}</button>
      </>
    }>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <div className="form-grid" style={{ marginBottom: 10 }}>
        <Field label="Tên tài liệu *"><input value={docName} onChange={e => setDocName(e.target.value)} /></Field>
        <Field label="Danh mục">
          <select value={category} onChange={e => setCategory(e.target.value)}>
            <option>Hợp đồng</option><option>Hợp đồng đại lý</option><option>Đối chiếu công nợ</option><option>Biên bản nghiệm thu</option><option>Thỏa thuận bảo mật</option>
          </select>
        </Field>
        <Field label="Định tuyến">
          <select value={routingMode} onChange={e => setRoutingMode(e.target.value)}>
            <option value="Sequential">Tuần tự (Sequential)</option>
            <option value="Parallel">Song song (Parallel)</option>
          </select>
        </Field>
        <Field label="Hạn SLA (giờ)">
          <input type="number" min="1" max="720" value={slaHours} onChange={e => setSlaHours(e.target.value)} />
        </Field>
      </div>
      <Field label="Nội dung tài liệu gốc *"><textarea rows={3} value={content} onChange={e => setContent(e.target.value)} /></Field>

      <div className="section-h">
        <span>Danh sách người ký ({signers.length} bước)</span>
        <button type="button" className="btn ghost xs" onClick={addSigner}><Icon name="plus" size={12} /> Thêm bước ký</button>
      </div>

      {signers.map((s, idx) => (
        <div key={idx} className="card" style={{ padding: 12, marginBottom: 10, background: 'var(--surface-subtle)' }}>
          <div className="row" style={{ justifyContent: 'space-between', marginBottom: 8 }}>
            <strong>Bước #{idx + 1}</strong>
            <div className="row">
              {contacts.length > 0 && (
                <select style={{ width: 200, padding: '4px 8px', fontSize: 12 }} value="" onChange={e => pickContact(idx, e.target.value)}>
                  <option value="">Chọn nhanh từ Danh bạ...</option>
                  {contacts.map(c => <option key={c.id} value={c.id}>{c.fullName} ({c.contactGroup})</option>)}
                </select>
              )}
              {signers.length > 1 && <button type="button" className="btn danger xs" onClick={() => removeSigner(idx)}>Xóa</button>}
            </div>
          </div>
          <div className="form-grid">
            <Field label="Họ tên *"><input value={s.signerName} onChange={e => updateSigner(idx, { signerName: e.target.value })} /></Field>
            <Field label="Email"><input value={s.signerEmail} onChange={e => updateSigner(idx, { signerEmail: e.target.value })} /></Field>
            <Field label="Vai trò"><input value={s.roleName} onChange={e => updateSigner(idx, { roleName: e.target.value })} /></Field>
            <Field label="Chứng thư RSA *">
              <select value={s.certificateId} onChange={e => updateSigner(idx, { certificateId: e.target.value })}>
                {certs.map(c => <option key={c.id} value={c.id}>{c.subject}</option>)}
              </select>
            </Field>
          </div>
        </div>
      ))}
    </Modal>
  )
}

export function SignLogDrawer({ log, onClose }) {
  return (
    <Drawer title={log.docName} subtitle={`Ký bởi ${log.cert || log.signerName}`} badge={<Badge text={log.actionType || 'SHA256withRSA'} css="primary" />} onClose={onClose}>
      <div className="dl">
        <div className="dl-item"><span className="k">Chủ thể ký</span><span className="v">{log.cert}</span></div>
        <div className="dl-item"><span className="k">Serial CTS</span><span className="v mono">{log.serial}</span></div>
        <div className="dl-item"><span className="k">Hồ sơ / Phương thức</span><span className="v">{log.envelopeCode || 'Ký trực tiếp'} · {log.authMethod || 'RSA-2048'}</span></div>
        <div className="dl-item"><span className="k">Thời điểm</span><span className="v tnum">{fmtDateTime(log.createdAt)}</span></div>
        <div className="dl-item"><span className="k">Kích thước</span><span className="v tnum">{log.contentLength} bytes</span></div>
        <div className="dl-item" style={{ gridColumn: '1 / -1' }}><span className="k">Mã băm SHA-256</span><span className="v mono" style={{ fontSize: 12 }}>{log.hash}</span></div>
        {log.signature && <div className="dl-item" style={{ gridColumn: '1 / -1' }}><span className="k">Chữ ký Base64</span><span className="v mono" style={{ fontSize: 11.5 }}>{log.signature}</span></div>}
      </div>
    </Drawer>
  )
}
