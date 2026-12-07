import React, { useEffect, useMemo, useState } from 'react'
import { Routes, Route, NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom'
import { api, exportUrls, fmtDate, fmtDateTime } from './api'

const Icon = ({ name, size = 16 }) => {
  const p = { width: size, height: size, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 2, strokeLinecap: 'round', strokeLinejoin: 'round', 'aria-hidden': true }
  switch (name) {
    case 'brand': return <svg {...p}><path d="M12 2l8 4v6c0 5.5-3.5 9.8-8 11-4.5-1.2-8-5.5-8-11V6l8-4z" /><path d="M9 12l2 2 4-4" /></svg>
    case 'dash': return <svg {...p}><rect x="3" y="3" width="7" height="9" rx="1" /><rect x="14" y="3" width="7" height="5" rx="1" /><rect x="14" y="12" width="7" height="9" rx="1" /><rect x="3" y="16" width="7" height="5" rx="1" /></svg>
    case 'doc': return <svg {...p}><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z" /><polyline points="14 2 14 8 20 8" /><line x1="16" y1="13" x2="8" y2="13" /><line x1="16" y1="17" x2="8" y2="17" /></svg>
    case 'pen': return <svg {...p}><path d="M12 20h9" /><path d="M16.5 3.5a2.121 2.121 0 0 1 3 3L7 19l-4 1 1-4L16.5 3.5z" /></svg>
    case 'shield': return <svg {...p}><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z" /></svg>
    case 'key': return <svg {...p}><path d="M21 2l-2 2m-7.61 7.61a5.5 5.5 0 1 1-7.778 7.778 5.5 5.5 0 0 1 7.777-7.777zm0 0L15.5 7.5m0 0l3 3L22 7l-3-3m-3.5 3.5L19 4" /></svg>
    case 'list': return <svg {...p}><line x1="8" y1="6" x2="21" y2="6" /><line x1="8" y1="12" x2="21" y2="12" /><line x1="8" y1="18" x2="21" y2="18" /><line x1="3" y1="6" x2="3.01" y2="6" /><line x1="3" y1="12" x2="3.01" y2="12" /><line x1="3" y1="18" x2="3.01" y2="18" /></svg>
    case 'search': return <svg {...p}><circle cx="11" cy="11" r="8" /><line x1="21" y1="21" x2="16.65" y2="16.65" /></svg>
    case 'menu': return <svg {...p}><line x1="3" y1="12" x2="21" y2="12" /><line x1="3" y1="6" x2="21" y2="6" /><line x1="3" y1="18" x2="21" y2="18" /></svg>
    case 'ext': return <svg {...p}><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6" /><polyline points="15 3 21 3 21 9" /><line x1="10" y1="14" x2="21" y2="3" /></svg>
    case 'plus': return <svg {...p}><line x1="12" y1="5" x2="12" y2="19" /><line x1="5" y1="12" x2="19" y2="12" /></svg>
    case 'close': return <svg {...p}><line x1="18" y1="6" x2="6" y2="18" /><line x1="6" y1="6" x2="18" y2="18" /></svg>
    case 'excel': return <svg {...p}><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z" /><polyline points="14 2 14 8 20 8" /><path d="M8 13h8" /><path d="M8 17h8" /><path d="M10 9v8" /></svg>
    case 'printer': return <svg {...p}><polyline points="6 9 6 2 18 2 18 9" /><path d="M6 18H4a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-2" /><rect x="6" y="14" width="12" height="8" /></svg>
    default: return <svg {...p}><circle cx="12" cy="12" r="9" /></svg>
  }
}

function Badge({ text, css }) { return <span className={`badge ${css || 'secondary'}`}>{text}</span> }
function Flash({ msg }) { return msg ? <div className={`flash ${msg.ok ? 'ok' : 'err'}`}>{msg.text}</div> : null }
function Field({ label, children }) { return <div style={{ flex: 1, minWidth: 0 }}><label>{label}</label>{children}</div> }

function Drawer({ title, subtitle, badge, onClose, children, footer }) {
  useEffect(() => {
    const h = (e) => { if (e.key === 'Escape') onClose() }
    window.addEventListener('keydown', h)
    return () => window.removeEventListener('keydown', h)
  }, [onClose])
  return (
    <div className="drawer-bg" onClick={onClose}>
      <aside className="drawer-panel" role="dialog" aria-modal="true" onClick={e => e.stopPropagation()}>
        <div className="drawer-head">
          <div>
            <div className="row" style={{ gap: 8 }}>
              <h2 className="drawer-title">{title}</h2>
              {badge}
            </div>
            {subtitle && <div className="drawer-sub">{subtitle}</div>}
          </div>
          <button type="button" className="btn gray xs" onClick={onClose} aria-label="Đóng chi tiết"><Icon name="close" size={14} /></button>
        </div>
        <div className="drawer-body">{children}</div>
        {footer && <div className="drawer-foot">{footer}</div>}
      </aside>
    </div>
  )
}

function Modal({ title, onClose, wide, children, footer }) {
  useEffect(() => {
    const h = (e) => { if (e.key === 'Escape') onClose() }
    window.addEventListener('keydown', h)
    return () => window.removeEventListener('keydown', h)
  }, [onClose])
  return (
    <div className="modal-bg" onClick={onClose}>
      <div className={`modal ${wide ? 'wide' : ''}`} onClick={e => e.stopPropagation()}>
        <div className="modal-head">
          <h2>{title}</h2>
          <button type="button" className="btn gray xs" onClick={onClose} aria-label="Đóng"><Icon name="close" size={14} /></button>
        </div>
        <div className="modal-body">{children}</div>
        {footer && <div className="modal-foot">{footer}</div>}
      </div>
    </div>
  )
}

const MODULES = [
  {
    key: 'overview', label: 'Tổng quan', icon: 'dash', path: '/',
    match: (p) => p === '/',
    subs: [{ to: '/', label: 'Bảng điều khiển', icon: 'dash', end: true }]
  },
  {
    key: 'signing', label: 'Hồ sơ & Ký số', icon: 'pen', path: '/envelopes',
    match: (p) => p.startsWith('/envelopes') || p.startsWith('/sign') || p.startsWith('/verify') || p.startsWith('/logs'),
    subs: [
      { to: '/envelopes', label: 'Hồ sơ trình ký đa bước', icon: 'doc' },
      { to: '/sign', label: 'Ký tài liệu nhanh', icon: 'pen' },
      { to: '/verify', label: 'Xác thực chữ ký', icon: 'shield' },
      { to: '/logs', label: 'Nhật ký ký số', icon: 'list' }
    ]
  },
  {
    key: 'ca', label: 'Chứng thư số (CA)', icon: 'key', path: '/certs',
    match: (p) => p.startsWith('/certs'),
    subs: [{ to: '/certs', label: 'Danh sách chứng thư RSA', icon: 'key' }]
  }
]

function Layout() {
  const loc = useLocation()
  const nav = useNavigate()
  const [collapsed, setCollapsed] = useState(false)
  const [subFilter, setSubFilter] = useState('')
  const [cmdOpen, setCmdOpen] = useState(false)
  const [cmdQ, setCmdQ] = useState('')

  const activeMod = useMemo(() => MODULES.find(m => m.match(loc.pathname)) || MODULES[0], [loc.pathname])
  const activeSub = useMemo(() => activeMod.subs.find(s => s.to === loc.pathname) || activeMod.subs[0], [activeMod, loc.pathname])

  useEffect(() => {
    const h = (e) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault(); setCmdOpen(o => !o); setCmdQ('')
      } else if (e.key === 'Escape') {
        setCmdOpen(false)
      }
    }
    window.addEventListener('keydown', h)
    return () => window.removeEventListener('keydown', h)
  }, [])

  const cmdItems = useMemo(() => {
    const all = [
      { label: 'Bảng điều khiển tổng quan', cat: 'Tổng quan', to: '/' },
      { label: 'Hồ sơ trình ký đa bước & Audit', cat: 'Hồ sơ & Ký số', to: '/envelopes' },
      { label: 'Ký tài liệu nhanh (SHA256withRSA)', cat: 'Hồ sơ & Ký số', to: '/sign' },
      { label: 'Xác thực chữ ký công khai', cat: 'Hồ sơ & Ký số', to: '/verify' },
      { label: 'Nhật ký ký số toàn hệ thống', cat: 'Hồ sơ & Ký số', to: '/logs' },
      { label: 'Quản lý chứng thư số RSA 2048', cat: 'CA', to: '/certs' }
    ]
    const q = cmdQ.trim().toLowerCase()
    return q ? all.filter(x => x.label.toLowerCase().includes(q) || x.cat.toLowerCase().includes(q)) : all
  }, [cmdQ])

  const filteredSubs = activeMod.subs.filter(s => !subFilter || s.label.toLowerCase().includes(subFilter.toLowerCase()))

  return (
    <div className="vc-shell">
      <header className="vc-topbar">
        <div className="vc-brand" onClick={() => nav('/')}>
          <div className="vc-brand-mark"><Icon name="brand" size={18} /></div>
          <div>
            <div className="vc-brand-name">MiniSign</div>
            <div className="vc-brand-sub">Cổng ký số & Xác thực PKI</div>
          </div>
        </div>

        <nav className="vc-top-tabs" aria-label="Phân hệ chính">
          {MODULES.map(m => (
            <button key={m.key} type="button" className={`vc-top-tab ${activeMod.key === m.key ? 'active' : ''}`} onClick={() => nav(m.path)}>
              <Icon name={m.icon} size={15} />
              <span>{m.label}</span>
            </button>
          ))}
        </nav>

        <div className="vc-top-right">
          <button type="button" className="vc-top-btn" onClick={() => { setCmdOpen(true); setCmdQ('') }}>
            <Icon name="search" size={14} />
            <span>Tìm nhanh</span>
            <span className="vc-kbd">Ctrl+K</span>
          </button>
          <a className="vc-top-btn" href="https://minisso.onrender.com/portal" target="_blank" rel="noopener noreferrer">
            <span>Portal</span>
            <Icon name="ext" size={13} />
          </a>
        </div>
      </header>

      <div className="vc-body">
        <aside className={`vc-sidebar ${collapsed ? 'collapsed' : ''}`}>
          <div className="vc-sidebar-head">
            <span className="vc-sidebar-title">{activeMod.label}</span>
            <button type="button" className="vc-collapse-btn" onClick={() => setCollapsed(c => !c)} aria-label="Thu gọn menu">
              <Icon name="menu" size={15} />
            </button>
          </div>
          <div className="vc-sidebar-search">
            <input placeholder="Lọc chức năng..." value={subFilter} onChange={e => setSubFilter(e.target.value)} />
          </div>
          <nav className="vc-subnav" aria-label="Menu phân hệ">
            {filteredSubs.map(s => (
              <NavLink key={s.to} to={s.to} end={s.end} className={({ isActive }) => `vc-sublink ${isActive ? 'active' : ''}`}>
                <Icon name={s.icon} size={16} />
                <span>{s.label}</span>
              </NavLink>
            ))}
          </nav>
          <div className="vc-sidebar-foot">
            <span>VinaCore eSign</span>
            <span className="badge primary">RSA-2048</span>
          </div>
        </aside>

        <main className="vc-main">
          <div className="vc-subbar">
            <div className="breadcrumb">
              <span>{activeMod.label}</span>
              <span>/</span>
              <strong>{activeSub?.label}</strong>
            </div>
            <div className="row" style={{ gap: 8 }}>
              <a className="btn ghost sm" href={exportUrls.excel} download="minisign-bao-cao-ky-so.xlsx"><Icon name="excel" size={14} /> Xuất Excel (.xlsx)</a>
              <a className="btn ghost sm" href={exportUrls.pdf} target="_blank" rel="noopener noreferrer"><Icon name="printer" size={14} /> In / Tải PDF</a>
              <button type="button" className="btn ghost sm" onClick={() => nav('/verify')}><Icon name="shield" size={14} /> Xác thực chữ ký</button>
              <button type="button" className="btn sm" onClick={() => nav('/envelopes')}><Icon name="plus" size={14} /> Trình ký mới</button>
            </div>
          </div>
          <div className="content-body"><Outlet /></div>
        </main>
      </div>

      {cmdOpen && (
        <div className="modal-bg" onClick={() => setCmdOpen(false)}>
          <div className="modal cmd-modal" onClick={e => e.stopPropagation()}>
            <input autoFocus className="cmd-input" placeholder="Tìm màn hình ký số, chứng thư, xác thực..." value={cmdQ} onChange={e => setCmdQ(e.target.value)} />
            <div className="cmd-list">
              {cmdItems.map((it, i) => (
                <button key={i} type="button" className="cmd-item" onClick={() => { setCmdOpen(false); nav(it.to) }}>
                  <span>{it.label}</span>
                  <span className="pill">{it.cat}</span>
                </button>
              ))}
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

/* ── 1. Dashboard ──────────────────────────────────────────────────────────── */
function Dashboard() {
  const [d, setD] = useState(null)
  const [envs, setEnvs] = useState([])
  const [logs, setLogs] = useState([])
  const [certs, setCerts] = useState([])
  const [openEnvId, setOpenEnvId] = useState(null)
  const [openLog, setOpenLog] = useState(null)

  const load = async () => {
    const [rd, re, rl, rc] = await Promise.all([api.dashboard(), api.envelopes(), api.signlogs(), api.certs()])
    setD(rd.data); setEnvs(re.data); setLogs(rl.data); setCerts(rc.data)
  }
  useEffect(() => { load() }, [])

  if (!d) return <div className="card muted">Đang tải tổng quan ký số…</div>

  const envGroups = [
    { label: 'Đang trình ký', count: envs.filter(e => e.status === 1).length, color: '#0284c7' },
    { label: 'Hoàn tất ký', count: envs.filter(e => e.status === 2).length, color: '#059669' },
    { label: 'Từ chối', count: envs.filter(e => e.status === 3).length, color: '#dc2626' }
  ]
  const maxEnv = Math.max(1, ...envGroups.map(x => x.count))

  const certGroups = [
    { label: 'Đang hiệu lực', count: certs.filter(c => c.status === 0).length, color: '#3730a3' },
    { label: 'Đã thu hồi', count: certs.filter(c => c.status === 1).length, color: '#dc2626' },
    { label: 'Hết hạn', count: certs.filter(c => c.status === 2).length, color: '#64748b' }
  ]
  const maxCert = Math.max(1, ...certGroups.map(x => x.count))

  return (
    <>
      <div className="kpi-grid">
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Chứng thư số</span><div className="kpi-icon"><Icon name="key" size={17} /></div></div>
          <div className="kpi-val">{d.certs}</div>
          <div className="kpi-sub"><span>Đang hiệu lực: {d.active}</span><span className="delta-up">RSA 2048</span></div>
        </div>
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Lượt ký tài liệu</span><div className="kpi-icon"><Icon name="pen" size={17} /></div></div>
          <div className="kpi-val">{d.signs}</div>
          <div className="kpi-sub"><span>Thuật toán SHA256withRSA</span><span className="delta-up">Verified</span></div>
        </div>
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Hồ sơ trình ký</span><div className="kpi-icon"><Icon name="doc" size={17} /></div></div>
          <div className="kpi-val">{envs.length}</div>
          <div className="kpi-sub"><span>Đang chờ: {envs.filter(e => e.status === 1).length}</span></div>
        </div>
        <div className="kpi">
          <div className="kpi-top"><span className="kpi-label">Tỷ lệ chứng thư hoạt động</span><div className="kpi-icon"><Icon name="shield" size={17} /></div></div>
          <div className="kpi-val">{d.certs ? Math.round((d.active / d.certs) * 100) : 0}%</div>
          <div className="kpi-sub"><span>Sẵn sàng ký số</span></div>
        </div>
      </div>

      <div className="charts-grid">
        <div className="card">
          <div className="card-header"><h2 className="card-title">Tiến độ hồ sơ trình ký</h2><span className="pill">{envs.length} hồ sơ</span></div>
          <svg viewBox="0 0 460 120" style={{ width: '100%', height: 130 }} role="img" aria-label="Tiến độ hồ sơ trình ký">
            {envGroups.map((g, i) => {
              const y = 12 + i * 36
              const w = Math.max(8, (g.count / maxEnv) * 260)
              return (
                <g key={g.label}>
                  <text x="4" y={y + 16} fontSize="12" fill="#475569" fontWeight="600">{g.label}</text>
                  <rect x="115" y={y + 3} width="260" height="18" rx="6" fill="#f1f5f9" />
                  <rect x="115" y={y + 3} width={w} height="18" rx="6" fill={g.color} />
                  <text x="388" y={y + 16} fontSize="12.5" fill="#0f172a" fontWeight="700">{g.count}</text>
                </g>
              )
            })}
          </svg>
        </div>

        <div className="card">
          <div className="card-header"><h2 className="card-title">Trạng thái chứng thư CA</h2></div>
          <svg viewBox="0 0 360 120" style={{ width: '100%', height: 130 }} role="img" aria-label="Trạng thái chứng thư">
            {certGroups.map((g, i) => {
              const y = 12 + i * 36
              const w = Math.max(8, (g.count / maxCert) * 180)
              return (
                <g key={g.label}>
                  <text x="4" y={y + 15} fontSize="12" fill="#475569" fontWeight="600">{g.label}</text>
                  <rect x="108" y={y + 3} width="180" height="16" rx="5" fill="#eef2ff" />
                  <rect x="108" y={y + 3} width={w} height="16" rx="5" fill={g.color} />
                  <text x="300" y={y + 15} fontSize="12" fill="#0f172a" fontWeight="700">{g.count}</text>
                </g>
              )
            })}
          </svg>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h2 className="card-title">Hồ sơ trình ký đa bước gần đây</h2>
          <span className="muted">Nhấp vào một dòng để mở chi tiết & ký xác nhận OTP</span>
        </div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Mã hồ sơ</th><th>Tên tài liệu</th><th>Luồng người ký</th><th>Trạng thái</th><th>Ngày tạo</th><th></th></tr></thead>
            <tbody>
              {envs.slice(0, 6).map(e => (
                <tr key={e.id} className="clickable" onClick={() => setOpenEnvId(e.id)}>
                  <td className="mono" style={{ fontWeight: 600 }}>{e.code}</td>
                  <td><strong>{e.docName}</strong></td>
                  <td>{e.signers.filter(s => s.status === 2).length}/{e.signers.length} đã ký</td>
                  <td><Badge text={e.statusText} css={e.statusCss} /></td>
                  <td className="muted tnum">{fmtDateTime(e.createdAt)}</td>
                  <td className="right">
                    <div className="row" style={{ justifyContent: 'flex-end', gap: 8, flexWrap: 'nowrap' }}>
                      <a className="btn ghost xs" href={exportUrls.envelopeCertificate(e.id)} target="_blank" rel="noopener noreferrer" onClick={ev => ev.stopPropagation()} title="Tải / In Chứng nhận Ký số (PDF)">
                        <Icon name="printer" size={12} /> Chứng nhận Ký số
                      </a>
                      <span className="row-arrow">›</span>
                    </div>
                  </td>
                </tr>
              ))}
              {envs.length === 0 && <tr><td colSpan={6} className="muted">Chưa có hồ sơ trình ký.</td></tr>}
            </tbody>
          </table>
        </div>
      </div>

      <div className="card">
        <div className="card-header">
          <h2 className="card-title">Nhật ký ký số gần nhất</h2>
          <span className="muted">Nhấp vào dòng để xem hash SHA-256 & kiểm tra chữ ký</span>
        </div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Tài liệu</th><th>Chủ thể ký</th><th>Serial CTS</th><th>SHA-256</th><th>Thời điểm</th><th></th></tr></thead>
            <tbody>
              {logs.slice(0, 6).map(l => (
                <tr key={l.id} className="clickable" onClick={() => setOpenLog(l)}>
                  <td><strong>{l.docName}</strong></td>
                  <td>{l.cert}</td>
                  <td className="mono">{l.serial}</td>
                  <td className="mono muted">{l.hash?.slice(0, 16)}…</td>
                  <td className="muted tnum">{fmtDateTime(l.createdAt)}</td>
                  <td className="right"><span className="row-arrow">›</span></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {openEnvId && <EnvelopeDetailDrawer id={openEnvId} onClose={() => setOpenEnvId(null)} onChanged={load} />}
      {openLog && <SignLogDrawer log={openLog} onClose={() => setOpenLog(null)} />}
    </>
  )
}

/* ── 2. Multi-Signer Envelopes & Audit Certificate ─────────────────────────── */
function Envelopes() {
  const [rows, setRows] = useState([])
  const [certs, setCerts] = useState([])
  const [openId, setOpenId] = useState(null)
  const [showCreate, setShowCreate] = useState(false)

  const load = async () => {
    const [re, rc] = await Promise.all([api.envelopes(), api.certs()])
    setRows(re.data); setCerts(rc.data.filter(c => c.usable))
  }
  useEffect(() => { load() }, [])

  return (
    <>
      <div className="card">
        <div className="card-header">
          <h1 className="card-title">Hồ sơ trình ký đa bước (Multi-Signer Routing)</h1>
          <div className="row" style={{ gap: 8 }}>
            <a className="btn ghost sm" href={exportUrls.excel} download="minisign-bao-cao-ky-so.xlsx"><Icon name="excel" size={14} /> Xuất Excel (.xlsx)</a>
            <a className="btn ghost sm" href={exportUrls.pdf} target="_blank" rel="noopener noreferrer"><Icon name="printer" size={14} /> In / Tải PDF</a>
            <button type="button" className="btn sm" onClick={() => setShowCreate(true)}><Icon name="plus" size={14} /> Tạo hồ sơ trình ký</button>
          </div>
        </div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Mã hồ sơ</th><th>Tên tài liệu</th><th>Mã băm (SHA-256)</th><th>Tiến độ ký</th><th>Trạng thái</th><th>Ngày tạo</th><th></th></tr></thead>
            <tbody>
              {rows.map(e => (
                <tr key={e.id} className="clickable" onClick={() => setOpenId(e.id)}>
                  <td className="mono" style={{ fontWeight: 600 }}>{e.code}</td>
                  <td><strong>{e.docName}</strong></td>
                  <td className="mono muted">{e.contentHash.slice(0, 16)}…</td>
                  <td className="tnum">{e.signers.filter(s => s.status === 2).length}/{e.signers.length} người ký</td>
                  <td><Badge text={e.statusText} css={e.statusCss} /></td>
                  <td className="muted tnum">{fmtDateTime(e.createdAt)}</td>
                  <td className="right">
                    <div className="row" style={{ justifyContent: 'flex-end', gap: 8, flexWrap: 'nowrap' }}>
                      <a className="btn ghost xs" href={exportUrls.envelopeCertificate(e.id)} target="_blank" rel="noopener noreferrer" onClick={ev => ev.stopPropagation()} title="Tải / In Chứng nhận Ký số (PDF)">
                        <Icon name="printer" size={12} /> Chứng nhận Ký số
                      </a>
                      <span className="row-arrow">›</span>
                    </div>
                  </td>
                </tr>
              ))}
              {rows.length === 0 && <tr><td colSpan={7} className="muted" style={{ padding: 20 }}>Chưa có hồ sơ trình ký.</td></tr>}
            </tbody>
          </table>
        </div>
      </div>

      {openId && <EnvelopeDetailDrawer id={openId} onClose={() => setOpenId(null)} onChanged={load} />}
      {showCreate && <EnvelopeModal certs={certs} onClose={() => setShowCreate(false)} onSaved={() => { setShowCreate(false); load() }} />}
    </>
  )
}

function EnvelopeDetailDrawer({ id, onClose, onChanged }) {
  const [e, setE] = useState(null)
  const [otp, setOtp] = useState('')
  const [msg, setMsg] = useState(null)

  const load = () => api.envelope(id).then(r => setE(r.data))
  useEffect(() => { load() }, [id])

  if (!e) return <Drawer title="Đang tải hồ sơ…" onClose={onClose}><p className="muted">Đang tải…</p></Drawer>

  const activeSigner = e.signers.find(s => s.status === 1)

  const doSendOtp = async () => {
    try {
      const r = await api.sendEnvelopeOtp(e.id, activeSigner.id)
      const dest = r.data.maskedEmail ? ` (${r.data.maskedEmail})` : ''
      const otpHint = r.data.otp ? ` Mã OTP: ${r.data.otp}` : ''
      setMsg({ ok: true, text: `${r.data.msg}${dest}.${otpHint}` })
      await load()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const doSign = async () => {
    const code = otp.trim()
    if (!code) {
      setMsg({ ok: false, text: 'Vui lòng nhập mã OTP đã nhận để xác thực ký số.' })
      return
    }
    try {
      const r = await api.signEnvelopeStep(e.id, activeSigner.id, code)
      setMsg({ ok: true, text: r.data.msg })
      setOtp('')
      await load(); onChanged()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  const doReject = async () => {
    try {
      const r = await api.rejectEnvelopeStep(e.id, activeSigner.id, 'Từ chối phê duyệt hồ sơ')
      setMsg({ ok: true, text: r.data.msg })
      await load(); onChanged()
    } catch (err) { setMsg({ ok: false, text: err.message }) }
  }

  return (
    <Drawer title={`Hồ sơ ${e.code}`} subtitle={e.docName} badge={<Badge text={e.statusText} css={e.statusCss} />} onClose={onClose}
      footer={
        <>
          <span className="muted">Chứng nhận kiểm toán chữ ký điện tử (PDF)</span>
          <a className="btn ghost sm" href={exportUrls.envelopeCertificate(e.id)} target="_blank" rel="noopener noreferrer">
            <Icon name="printer" size={14} /> Chứng nhận Ký số (PDF)
          </a>
        </>
      }>
      <Flash msg={msg} />

      <div className="stepper">
        {e.signers.map((s, i) => (
          <div key={s.id} className={`step-node ${s.status === 2 ? 'done' : s.status === 1 ? 'active' : ''}`}>
            <div className="step-dot">{s.status === 2 ? '✓' : s.stepOrder}</div>
            <span className="step-label">{s.signerName}</span>
            {i < e.signers.length - 1 && <div className="step-line" />}
          </div>
        ))}
      </div>

      <div className="dl">
        <div className="dl-item"><span className="k">Mã hồ sơ</span><span className="v mono">{e.code}</span></div>
        <div className="dl-item"><span className="k">Tài liệu</span><span className="v">{e.docName}</span></div>
        <div className="dl-item" style={{ gridColumn: '1 / -1' }}><span className="k">SHA-256 Content Hash</span><span className="v mono" style={{ fontSize: 12 }}>{e.contentHash}</span></div>
      </div>

      <div className="section-h">Nội dung tài liệu trình ký</div>
      <div className="card" style={{ background: 'var(--surface-subtle)', fontSize: 13, marginBottom: 14 }}>{e.content}</div>

      {activeSigner && e.status === 1 && (
        <div className="card" style={{ background: '#eef2ff', borderColor: '#c7d2fe' }}>
          <div className="section-h" style={{ marginTop: 0 }}>Lượt ký hiện tại: Bước {activeSigner.stepOrder} — {activeSigner.signerName}</div>
          <div className="muted" style={{ marginBottom: 8 }}>Chứng thư sử dụng: <strong>{activeSigner.certSubject}</strong> (<span className="mono">{activeSigner.certSerial}</span>)</div>
          <div className="muted" style={{ marginBottom: 10 }}>
            Trạng thái OTP:{' '}
            {activeSigner.hasActiveOtp
              ? <span className="badge success">Đang hiệu lực{activeSigner.otpExpiresAt ? ` đến ${fmtDateTime(activeSigner.otpExpiresAt)}` : ''}</span>
              : <span className="badge warning">Chưa cấp / Đã hết hạn</span>}
          </div>
          <div className="row" style={{ alignItems: 'flex-end' }}>
            <Field label="Nhập mã OTP xác nhận ký số">
              <input placeholder="Nhập mã OTP 6 chữ số" value={otp} onChange={ev => setOtp(ev.target.value)} />
            </Field>
            <button type="button" className="btn ghost sm" onClick={doSendOtp}>Gửi mã OTP</button>
            <button type="button" className="btn sm" onClick={doSign}><Icon name="pen" size={14} /> Ký xác thực OTP</button>
            <button type="button" className="btn danger sm" onClick={doReject}>Từ chối</button>
          </div>
        </div>
      )}

      <div className="section-h">Chứng nhận kiểm toán chữ ký (Audit Trail)</div>
      <div className="table-wrap">
        <table>
          <thead><tr><th>Bước</th><th>Người ký</th><th>Chứng thư</th><th>Trạng thái</th><th>Thời gian</th></tr></thead>
          <tbody>
            {e.signers.map(s => (
              <tr key={s.id}>
                <td className="tnum">#{s.stepOrder}</td>
                <td><strong>{s.signerName}</strong><div className="muted" style={{ fontSize: 11.5 }}>{s.signerEmail || '—'}</div></td>
                <td className="mono" style={{ fontSize: 11.5 }}>{s.certSerial}</td>
                <td><Badge text={s.statusText} css={s.statusCss} /></td>
                <td className="muted tnum" style={{ fontSize: 12 }}>{s.signedAt ? fmtDateTime(s.signedAt) : '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </Drawer>
  )
}

function EnvelopeModal({ certs, onClose, onSaved }) {
  const [docName, setDocName] = useState('BienBan_NghiemThu_2026.pdf')
  const [content, setContent] = useState('Biên bản nghiệm thu bàn giao hệ thống phần mềm doanh nghiệp ngày 2026.')
  const [s1, setS1] = useState({ signerName: 'Nguyễn Văn An', signerEmail: 'an.nv@doanhnghiep.vn', certificateId: certs[0]?.id || '' })
  const [s2, setS2] = useState({ signerName: 'Lê Thị Bình', signerEmail: 'binh.lt@doanhnghiep.vn', certificateId: certs[1]?.id || certs[0]?.id || '' })
  const [err, setErr] = useState('')

  const save = async () => {
    try {
      const signers = [
        { signerName: s1.signerName, signerEmail: s1.signerEmail, certificateId: Number(s1.certificateId) },
        ...(s2.signerName.trim() ? [{ signerName: s2.signerName, signerEmail: s2.signerEmail, certificateId: Number(s2.certificateId) }] : [])
      ]
      await api.createEnvelope({ docName, content, signers })
      onSaved()
    } catch (e) { setErr(e.message) }
  }

  return (
    <Modal title="Tạo hồ sơ trình ký đa bước" wide onClose={onClose} footer={
      <><button type="button" className="btn gray sm" onClick={onClose}>Hủy</button><button type="button" className="btn sm" onClick={save}>Phát hành trình ký</button></>
    }>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <Field label="Tên tài liệu *"><input value={docName} onChange={e => setDocName(e.target.value)} /></Field>
      <Field label="Nội dung văn bản / dữ liệu gốc *"><textarea rows={3} value={content} onChange={e => setContent(e.target.value)} /></Field>
      <div className="section-h">Bước 1 — Người ký thứ nhất</div>
      <div className="form-grid">
        <Field label="Họ tên"><input value={s1.signerName} onChange={e => setS1({ ...s1, signerName: e.target.value })} /></Field>
        <Field label="Email"><input value={s1.signerEmail} onChange={e => setS1({ ...s1, signerEmail: e.target.value })} /></Field>
        <Field label="Chứng thư RSA"><select value={s1.certificateId} onChange={e => setS1({ ...s1, certificateId: e.target.value })}>{certs.map(c => <option key={c.id} value={c.id}>{c.subject}</option>)}</select></Field>
      </div>
      <div className="section-h">Bước 2 — Người ký kế tiếp (tùy chọn)</div>
      <div className="form-grid">
        <Field label="Họ tên"><input value={s2.signerName} onChange={e => setS2({ ...s2, signerName: e.target.value })} /></Field>
        <Field label="Email"><input value={s2.signerEmail} onChange={e => setS2({ ...s2, signerEmail: e.target.value })} /></Field>
        <Field label="Chứng thư RSA"><select value={s2.certificateId} onChange={e => setS2({ ...s2, certificateId: e.target.value })}>{certs.map(c => <option key={c.id} value={c.id}>{c.subject}</option>)}</select></Field>
      </div>
    </Modal>
  )
}

/* ── 3. Certificates & Detail Drawer ───────────────────────────────────────── */
function Certs() {
  const nav = useNavigate()
  const [rows, setRows] = useState([])
  const [subject, setSubject] = useState('')
  const [years, setYears] = useState(3)
  const [selected, setSelected] = useState(null)
  const [certLogs, setCertLogs] = useState([])
  const [msg, setMsg] = useState(null)

  const load = () => api.certs().then(r => setRows(r.data))
  useEffect(() => { load() }, [])

  const openCert = async (c) => {
    setSelected(c)
    const r = await api.signlogs(c.id)
    setCertLogs(r.data)
  }

  const create = async () => {
    try {
      if (!subject.trim()) return
      await api.createCert({ subject, years: Number(years) })
      setSubject('')
      setMsg({ ok: true, text: 'Đã cấp chứng thư số RSA-2048 mới.' })
      load()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  const revoke = async (id) => {
    try {
      const r = await api.revoke(id)
      setMsg({ ok: true, text: r.data.msg })
      setSelected(null)
      load()
    } catch (e) { setMsg({ ok: false, text: e.message }) }
  }

  return (
    <>
      <Flash msg={msg} />
      <div className="card">
        <div className="card-header"><h1 className="card-title">Cấp phát chứng thư số RSA-2048</h1></div>
        <div className="row" style={{ alignItems: 'flex-end' }}>
          <Field label="Chủ thể (CN) *"><input placeholder="VD: Công ty TNHH Thương Mại Minh Long" value={subject} onChange={e => setSubject(e.target.value)} /></Field>
          <Field label="Thời hạn (năm)"><input type="number" min="1" max="10" value={years} onChange={e => setYears(e.target.value)} /></Field>
          <button type="button" className="btn sm" onClick={create}><Icon name="plus" size={14} /> Cấp chứng thư</button>
        </div>
      </div>

      <div className="card">
        <div className="card-header"><h2 className="card-title">Danh sách chứng thư số</h2><span className="muted">Nhấp vào một dòng để xem nhật ký ký & thao tác thu hồi</span></div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Chủ thể (CN)</th><th>Serial</th><th>Thuật toán</th><th>Hiệu lực</th><th>Trạng thái</th><th></th></tr></thead>
            <tbody>
              {rows.map(c => (
                <tr key={c.id} className="clickable" onClick={() => openCert(c)}>
                  <td><strong>{c.subject}</strong></td>
                  <td className="mono">{c.serial}</td>
                  <td>{c.algorithm}</td>
                  <td className="tnum">{fmtDate(c.notBefore)} – {fmtDate(c.notAfter)}</td>
                  <td><Badge text={c.statusText} css={c.statusCss} /></td>
                  <td className="right"><span className="row-arrow">›</span></td>
                </tr>
              ))}
              {rows.length === 0 && <tr><td colSpan={6} className="muted" style={{ padding: 20 }}>Chưa có chứng thư.</td></tr>}
            </tbody>
          </table>
        </div>
      </div>

      {selected && (
        <Drawer title={selected.subject} subtitle={`Serial: ${selected.serial}`} badge={<Badge text={selected.statusText} css={selected.statusCss} />} onClose={() => setSelected(null)}
          footer={
            <>
              {selected.status === 0 && <button type="button" className="btn danger sm" onClick={() => revoke(selected.id)}>Thu hồi chứng thư</button>}
              {selected.usable && <button type="button" className="btn sm" onClick={() => { setSelected(null); nav(`/sign?certId=${selected.id}`) }}>Ký tài liệu bằng CTS này</button>}
            </>
          }>
          <div className="dl">
            <div className="dl-item"><span className="k">Chủ thể (CN)</span><span className="v">{selected.subject}</span></div>
            <div className="dl-item"><span className="k">Serial</span><span className="v mono">{selected.serial}</span></div>
            <div className="dl-item"><span className="k">Thuật toán</span><span className="v">{selected.algorithm}</span></div>
            <div className="dl-item"><span className="k">Hiệu lực</span><span className="v tnum">{fmtDate(selected.notBefore)} – {fmtDate(selected.notAfter)}</span></div>
          </div>
          <div className="section-h">Lịch sử ký số bởi chứng thư này ({certLogs.length})</div>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Tài liệu</th><th>SHA-256</th><th>Thời điểm</th></tr></thead>
              <tbody>
                {certLogs.map(l => (
                  <tr key={l.id}><td>{l.docName}</td><td className="mono muted">{l.hash?.slice(0, 14)}…</td><td className="muted tnum">{fmtDateTime(l.createdAt)}</td></tr>
                ))}
                {certLogs.length === 0 && <tr><td colSpan={3} className="muted">Chưa có lượt ký nào.</td></tr>}
              </tbody>
            </table>
          </div>
        </Drawer>
      )}
    </>
  )
}

/* ── 4. Quick Sign, Verify & Logs ──────────────────────────────────────────── */
function Sign() {
  const [certs, setCerts] = useState([])
  const [f, setF] = useState({ certId: '', docName: 'hopdong_dichvu.pdf', content: '' })
  const [res, setRes] = useState(null)
  const [err, setErr] = useState(null)

  useEffect(() => {
    api.certs().then(r => {
      const usable = r.data.filter(c => c.usable)
      setCerts(usable)
      if (usable[0]) setF(s => ({ ...s, certId: usable[0].id }))
    })
  }, [])

  const doSign = async () => {
    try { const r = await api.sign({ certId: Number(f.certId), docName: f.docName, content: f.content }); setRes(r.data); setErr(null) }
    catch (e) { setErr(e.message); setRes(null) }
  }

  return (
    <>
      <div className="card">
        <div className="card-header"><h1 className="card-title">Ký tài liệu trực tiếp (SHA256withRSA)</h1></div>
        <div className="form-grid" style={{ marginBottom: 12 }}>
          <Field label="Chứng thư ký">
            <select value={f.certId} onChange={e => setF({ ...f, certId: e.target.value })}>
              {certs.map(c => <option key={c.id} value={c.id}>{c.subject}</option>)}
            </select>
          </Field>
          <Field label="Tên tài liệu">
            <input value={f.docName} onChange={e => setF({ ...f, docName: e.target.value })} />
          </Field>
        </div>
        <Field label="Nội dung tài liệu cần ký *">
          <textarea rows={5} value={f.content} onChange={e => setF({ ...f, content: e.target.value })} placeholder="Dán nội dung XML, JSON hoặc văn bản cần ký số…" />
        </Field>
        <div style={{ marginTop: 12 }}>
          <button type="button" className="btn sm" onClick={doSign} disabled={!f.certId}><Icon name="pen" size={14} /> Ký số ngay</button>
        </div>
      </div>

      {err && <Flash msg={{ ok: false, text: err }} />}
      {res && (
        <div className="card" style={{ borderLeft: '4px solid var(--ok)' }}>
          <div className="card-header"><h2 className="card-title" style={{ color: 'var(--ok)' }}>Đã ký số thành công</h2><Badge text={res.algo} css="success" /></div>
          <div className="dl">
            <div className="dl-item"><span className="k">Serial CTS</span><span className="v mono">{res.serial}</span></div>
            <div className="dl-item"><span className="k">SHA-256</span><span className="v mono" style={{ fontSize: 12 }}>{res.hash}</span></div>
            <div className="dl-item" style={{ gridColumn: '1 / -1' }}><span className="k">Chữ ký số (Base64)</span><span className="v mono" style={{ fontSize: 11.5 }}>{res.signature}</span></div>
          </div>
        </div>
      )}
    </>
  )
}

function Verify() {
  const [f, setF] = useState({ serial: '', content: '', signature: '' })
  const [res, setRes] = useState(null)

  const doVerify = async () => { const r = await api.verify(f); setRes(r.data) }

  return (
    <>
      <div className="card">
        <div className="card-header"><h1 className="card-title">Xác thực chữ ký số công khai</h1></div>
        <div className="form-grid" style={{ marginBottom: 12 }}>
          <Field label="Serial chứng thư *"><input placeholder="VD: 54c0ffee1234abcd5678" value={f.serial} onChange={e => setF({ ...f, serial: e.target.value })} /></Field>
        </div>
        <Field label="Nội dung tài liệu gốc *"><textarea rows={4} value={f.content} onChange={e => setF({ ...f, content: e.target.value })} /></Field>
        <div style={{ marginTop: 10 }}>
          <Field label="Chữ ký Base64 *"><textarea rows={3} value={f.signature} onChange={e => setF({ ...f, signature: e.target.value })} /></Field>
        </div>
        <div style={{ marginTop: 12 }}><button type="button" className="btn sm" onClick={doVerify}><Icon name="shield" size={14} /> Kiểm tra chữ ký</button></div>
      </div>

      {res && (
        <div className="card" style={{ borderLeft: `4px solid ${res.valid ? 'var(--ok)' : 'var(--err)'}` }}>
          <h2 style={{ marginTop: 0, color: res.valid ? 'var(--ok)' : 'var(--err)' }}>{res.valid ? 'Chữ ký HỢP LỆ — Toàn vẹn dữ liệu' : 'Chữ ký KHÔNG hợp lệ'}</h2>
          <p>{res.msg}</p>
          {res.subject && (
            <div className="dl">
              <div className="dl-item"><span className="k">Chủ thể ký</span><span className="v">{res.subject}</span></div>
              <div className="dl-item"><span className="k">Serial</span><span className="v mono">{res.serial}</span></div>
              {res.certStatus && <div className="dl-item"><span className="k">Trạng thái CTS</span><span className="v">{res.certStatus}</span></div>}
              {res.signedAt && <div className="dl-item"><span className="k">Thời điểm ký</span><span className="v tnum">{fmtDateTime(res.signedAt)}</span></div>}
            </div>
          )}
        </div>
      )}
    </>
  )
}

function Logs() {
  const [rows, setRows] = useState([])
  const [selected, setSelected] = useState(null)
  useEffect(() => { api.signlogs().then(r => setRows(r.data)) }, [])

  return (
    <>
      <div className="card">
        <div className="card-header"><h1 className="card-title">Nhật ký ký số toàn hệ thống</h1></div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>Tài liệu</th><th>Chủ thể</th><th>Serial CTS</th><th>SHA-256</th><th>Kích thước</th><th>Thời điểm</th><th></th></tr></thead>
            <tbody>
              {rows.map(l => (
                <tr key={l.id} className="clickable" onClick={() => setSelected(l)}>
                  <td><strong>{l.docName}</strong></td>
                  <td>{l.cert}</td>
                  <td className="mono">{l.serial}</td>
                  <td className="mono muted">{l.hash?.slice(0, 16)}…</td>
                  <td className="tnum">{l.contentLength} B</td>
                  <td className="muted tnum">{fmtDateTime(l.createdAt)}</td>
                  <td className="right"><span className="row-arrow">›</span></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
      {selected && <SignLogDrawer log={selected} onClose={() => setSelected(null)} />}
    </>
  )
}

function SignLogDrawer({ log, onClose }) {
  return (
    <Drawer title={log.docName} subtitle={`Ký bởi ${log.cert}`} badge={<Badge text="SHA256withRSA" css="primary" />} onClose={onClose}>
      <div className="dl">
        <div className="dl-item"><span className="k">Chủ thể ký</span><span className="v">{log.cert}</span></div>
        <div className="dl-item"><span className="k">Serial CTS</span><span className="v mono">{log.serial}</span></div>
        <div className="dl-item"><span className="k">Thời điểm</span><span className="v tnum">{fmtDateTime(log.createdAt)}</span></div>
        <div className="dl-item"><span className="k">Kích thước</span><span className="v tnum">{log.contentLength} bytes</span></div>
        <div className="dl-item" style={{ gridColumn: '1 / -1' }}><span className="k">Mã băm SHA-256</span><span className="v mono" style={{ fontSize: 12 }}>{log.hash}</span></div>
        {log.signature && <div className="dl-item" style={{ gridColumn: '1 / -1' }}><span className="k">Chữ ký Base64</span><span className="v mono" style={{ fontSize: 11.5 }}>{log.signature}</span></div>}
      </div>
    </Drawer>
  )
}

export default function App() {
  return (
    <Routes>
      <Route path="/" element={<Layout />}>
        <Route index element={<Dashboard />} />
        <Route path="envelopes" element={<Envelopes />} />
        <Route path="certs" element={<Certs />} />
        <Route path="sign" element={<Sign />} />
        <Route path="verify" element={<Verify />} />
        <Route path="logs" element={<Logs />} />
      </Route>
    </Routes>
  )
}
