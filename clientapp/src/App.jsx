import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Routes, Route, NavLink, Outlet, useLocation, useNavigate } from 'react-router-dom'
import { api } from './api'
import { Flash, Icon, Modal } from './components/Ui'
import { Dashboard, Envelopes } from './pages/DashboardEnvelopes'
import { EnvelopeDetailPage } from './pages/EnvelopeDetailPage'
import { Certs, Contacts } from './pages/CertsContacts'
import { Verify, Sign, Logs } from './pages/VerifySignLogs'
import { ReportsBi, OrgsMaster } from './pages/ReportsOrgs'
import { SignGateConsolePage } from './pages/SignGateConsolePage'
import { UsbTokenStudioPage } from './pages/UsbTokenStudioPage'
import './vinacore-ui/styles/vinacore-responsive.css'
import {
  VinaAppSwitcherButton,
  VinaNotifBell,
  VinaRowDetailHost,
  VinaLanguageSwitcher,
  VinaCopilotDrawer,
  VinaConsentCheckbox,
  VinaPageExportProvider,
  submitVinaConsent,
  useVinaPageExportContext
} from './vinacore-ui'

const MODULES = [
  {
    key: 'overview', label: 'Tổng quan & BI', icon: 'dash', path: '/',
    match: (p) => p === '/' || p.startsWith('/reports') || p.startsWith('/masters/orgs'),
    subs: [
      { to: '/', label: 'Tổng quan quy trình ký số', icon: 'dash', end: true, group: 'Báo cáo & Hệ thống' },
      { to: '/reports', label: 'Báo cáo tiến độ ký & hạn chứng thư', icon: 'bar', group: 'Báo cáo & Hệ thống' },
      { to: '/masters/orgs', label: 'Quản lý tổ chức', icon: 'org', group: 'Báo cáo & Hệ thống' }
    ]
  },
  {
    key: 'ca', label: 'CA, Token & Danh bạ', icon: 'key', path: '/certs',
    match: (p) => p.startsWith('/certs') || p.startsWith('/usb-token') || p.startsWith('/contacts') || p.startsWith('/masters/contacts'),
    subs: [
      { to: '/certs', label: 'Chứng thư số & nhà cung cấp', icon: 'key', group: 'Chứng thư & Danh bạ' },
      { to: '/usb-token', label: 'USB Token & thiết bị ký', icon: 'key', group: 'Chứng thư & Danh bạ' },
      { to: '/contacts', label: 'Danh bạ Người ký & Hồ sơ', icon: 'users', group: 'Chứng thư & Danh bạ' }
    ]
  },
  {
    key: 'signing', label: 'Luồng Ký & TSA', icon: 'pen', path: '/envelopes',
    match: (p, s = '') => (p.startsWith('/envelopes') && !s.includes('tab=governance')) || p.startsWith('/sign') || p.startsWith('/signgate'),
    subs: [
      { to: '/envelopes?tab=routing', label: 'Thứ tự người ký', icon: 'doc', group: 'Trình ký & Ký số' },
      { to: '/sign', label: 'Ký nhanh & ký công khai', icon: 'pen', group: 'Trình ký & Ký số' },
      { to: '/signgate?tab=tsa', label: 'Ký XML/PDF & dấu thời gian', icon: 'org', group: 'Trình ký & Ký số' },
      { to: '/envelopes', label: 'Danh sách Hồ sơ Trình ký', icon: 'doc', end: true, group: 'Trình ký & Ký số' }
    ]
  },
  {
    key: 'control', label: 'Ủy quyền & Xác thực', icon: 'shield', path: '/envelopes?tab=governance',
    match: (p, s = '') => (p.startsWith('/envelopes') && s.includes('tab=governance')) || p.toLowerCase().startsWith('/verify') || p.startsWith('/logs'),
    subs: [
      { to: '/envelopes?tab=governance', label: 'Ủy quyền, Trả sửa & Thu hồi', icon: 'shield', group: 'Kiểm soát & Xác thực' },
      { to: '/verify', label: 'Xác thực tài liệu & chữ ký', icon: 'shield', group: 'Kiểm soát & Xác thực' },
      { to: '/logs', label: 'Nhật ký Ký số Toàn hệ thống', icon: 'list', group: 'Kiểm soát & Xác thực' }
    ]
  }
]

const SIDEBAR_TIERS = [
  ...MODULES[1].subs,
  ...MODULES[2].subs,
  ...MODULES[3].subs,
  ...MODULES[0].subs
]

const ALL_SUBS = MODULES.flatMap(m => m.subs)

function Layout({ orgState, reloadOrgs }) {
  const loc = useLocation()
  const nav = useNavigate()
  const { exportConfig } = useVinaPageExportContext()
  const isPublicRoute = loc.pathname.toLowerCase().startsWith('/verify')
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false)
  const [ssoError, setSsoError] = useState(() => {
    try { return new URLSearchParams(window.location.search).get('sso_error') || '' } catch { return '' }
  })
  const [openGroups, setOpenGroups] = useState({})
  const [mobileNavOpen, setMobileNavOpen] = useState(false)
  const [subFilter, setSubFilter] = useState('')
  const [cmdOpen, setCmdOpen] = useState(false)
  const [cmdQ, setCmdQ] = useState('')
  const [signRole, setSignRole] = useState('Lãnh đạo ký')
  const [session, setSession] = useState({
    authenticated: false,
    checked: false,
    name: null,
    email: null,
    tenant: null,
    roles: [],
    ssoAuthority: 'https://minisso-pw2f.onrender.com',
    ssoLoginUrl: '/api/auth/sso/login',
    ssoRegisterUrl: 'https://minisso-pw2f.onrender.com/register',
    ssoPortalUrl: 'https://minisso-pw2f.onrender.com/portal'
  })
  const [sessionModalOpen, setSessionModalOpen] = useState(false)
  const [consentOpen, setConsentOpen] = useState(false)
  const [consentEmail, setConsentEmail] = useState('lanhdao@minisign.vn')
  const [consentName, setConsentName] = useState('Cán bộ Trình ký')
  const [consentVal, setConsentVal] = useState({ consentProfileAndLogin: false, consentPreferencesAndAiHistory: true })
  const [consentMsg, setConsentMsg] = useState('')
  const [exportBusy, setExportBusy] = useState('')
  const [flashMsg, setFlashMsg] = useState(null)
  const consentBackdropDown = useRef(false)
  const cmdBackdropDown = useRef(false)

  const flash = useCallback((ok, text) => {
    setFlashMsg({ ok, text })
    setTimeout(() => setFlashMsg(cur => (cur?.text === text ? null : cur)), 5500)
  }, [])

  const fetchSession = useCallback(async () => {
    try {
      const r = await fetch('/api/auth/session', { credentials: 'same-origin' })
      if (r.ok) {
        const data = await r.json()
        setSession(prev => ({ ...prev, ...data, checked: true }))
        return
      }
    } catch { /* ignore */ }
    setSession(prev => ({ ...prev, checked: true }))
  }, [])

  const startSsoLogin = useCallback(() => {
    const returnTo = `${window.location.pathname}${window.location.search}${window.location.hash}`
    const base = session?.ssoLoginUrl || '/api/auth/sso/login'
    window.location.assign(`${base}?returnTo=${encodeURIComponent(returnTo)}`)
  }, [session?.ssoLoginUrl])

  const handleLogout = useCallback(async () => {
    let ssoLogoutUrl = null
    try {
      const res = await fetch('/api/auth/logout', { method: 'POST', credentials: 'same-origin' })
      const data = await res.json().catch(() => ({}))
      ssoLogoutUrl = data?.ssoLogoutUrl || null
    } catch { /* ignore */ }
    setSession(prev => ({ ...prev, authenticated: false, name: null, email: null, tenant: null, roles: [] }))
    setSessionModalOpen(false)
    if (ssoLogoutUrl) {
      window.location.assign(ssoLogoutUrl)
    }
  }, [])

  const syncWorkspaceRole = async (nextRole) => {
    setSignRole(nextRole)
    await fetch('/api/v1/auth/workspace-session', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      credentials: 'same-origin',
      body: JSON.stringify({ role: nextRole, fullName: consentName, email: consentEmail })
    }).catch(() => {})
  }

  useEffect(() => {
    syncWorkspaceRole(signRole)
    fetchSession()
  }, [])

  useEffect(() => {
    const params = new URLSearchParams(window.location.search)
    const ssoErr = params.get('sso_error')
    if (ssoErr) {
      setSsoError(ssoErr)
      params.delete('sso_error')
      const clean = `${window.location.pathname}${params.toString() ? `?${params}` : ''}${window.location.hash}`
      window.history.replaceState({}, '', clean)
    }
  }, [])

  useEffect(() => { setMobileNavOpen(false) }, [loc.pathname, loc.search])

  const activeMod = useMemo(() => MODULES.find(m => m.match(loc.pathname, loc.search)) || MODULES[0], [loc.pathname, loc.search])
  const activeSub = useMemo(() => ALL_SUBS.find(s => {
    const [sp, sq] = s.to.split('?')
    if (sq) return loc.pathname.toLowerCase() === sp.toLowerCase() && loc.search.includes(sq)
    return loc.pathname.toLowerCase() === sp.toLowerCase() || (sp !== '/' && loc.pathname.toLowerCase().startsWith(sp.toLowerCase()))
  }) || activeMod.subs[0], [activeMod, loc.pathname, loc.search])

  useEffect(() => {
    if (activeSub?.group) {
      setOpenGroups(prev => (prev[activeSub.group] ? prev : { ...prev, [activeSub.group]: true }))
    }
  }, [activeSub?.group])

  const ssoRetrying = Boolean(
    ssoError &&
      (() => {
        try {
          return sessionStorage.getItem('vc_sso_retried') !== '1'
        } catch {
          return false
        }
      })()
  )

  useEffect(() => {
    if (session.authenticated) {
      try { sessionStorage.removeItem('vc_sso_retried') } catch {}
      return
    }
    if (isPublicRoute || !session.checked) return
    if (!ssoError) {
      startSsoLogin()
      return
    }
    try {
      if (sessionStorage.getItem('vc_sso_retried') !== '1') {
        const t = setTimeout(() => {
          try { sessionStorage.setItem('vc_sso_retried', '1') } catch {}
          startSsoLogin()
        }, 1200)
        return () => clearTimeout(t)
      }
    } catch {}
  }, [isPublicRoute, session.checked, session.authenticated, ssoError, startSsoLogin])


  useEffect(() => {
    const h = (e) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
        e.preventDefault(); setCmdOpen(o => !o); setCmdQ('')
      } else if (e.key === 'Escape') {
        setCmdOpen(false)
        setSessionModalOpen(false)
        setConsentOpen(false)
        setMobileNavOpen(false)
      }
    }
    window.addEventListener('keydown', h)
    return () => window.removeEventListener('keydown', h)
  }, [])

  const cmdItems = useMemo(() => {
    const all = [
      { label: 'Bảng điều khiển tổng quan', cat: 'Điều hành', to: '/' },
      { label: 'Báo cáo Signing Turnaround SLA BI', cat: 'Điều hành', to: '/reports' },
      { label: 'Hồ sơ trình ký đa bước & Ký hàng loạt', cat: 'Luồng ký số', to: '/envelopes' },
      { label: 'Ký tài liệu nhanh', cat: 'Luồng ký số', to: '/sign' },
      { label: 'SignGate Gateway Console (HSM Vault / TSA / OCSP)', cat: 'Cổng SignGate', to: '/signgate' },
      { label: 'Ký số USB Token / HSM Bridge PKCS#11', cat: 'Cổng SignGate', to: '/usb-token' },
      { label: 'Xác thực tài liệu & chữ ký', cat: 'Kiểm chứng', to: '/verify' },
      { label: 'Nhật ký ký số toàn hệ thống', cat: 'Kiểm chứng', to: '/logs' },
      { label: 'Kho Chứng thư số & Giám sát hết hạn', cat: 'Master Data', to: '/certs' },
      { label: 'Danh bạ Người ký & Đối tác', cat: 'Master Data', to: '/contacts' },
      { label: 'Quản trị Tổ chức & Đơn vị', cat: 'Master Data', to: '/masters/orgs' }
    ]
    const q = cmdQ.trim().toLowerCase()
    return q ? all.filter(x => x.label.toLowerCase().includes(q) || x.cat.toLowerCase().includes(q)) : all
  }, [cmdQ])

  const filteredSubs = SIDEBAR_TIERS.filter(s => !subFilter || `${s.label} ${s.group}`.toLowerCase().includes(subFilter.toLowerCase()))
  const groupedSubs = filteredSubs.reduce((acc, s) => {
    const last = acc[acc.length - 1]
    if (last && last.group === s.group) last.items.push(s)
    else acc.push({ group: s.group, items: [s] })
    return acc
  }, [])
  const toggleGroup = (g) => setOpenGroups(prev => ({ ...prev, [g]: !prev[g] }))

  const handleOrgSwitch = async (id) => {
    await api.switchOrg(id)
    window.location.reload()
  }

  const handleScreenExport = async (kind) => {
    if (exportBusy) return
    const handler = kind === 'xlsx' ? exportConfig?.onExportExcel : exportConfig?.onExportPdf
    if (!handler) return
    setExportBusy(kind)
    try {
      await handler()
      flash(true, `Đã xuất ${kind === 'xlsx' ? 'Excel (.xlsx)' : 'PDF (.pdf)'} cho màn hình: ${exportConfig?.title || activeSub?.label || 'MiniSign'}.`)
    } catch (e) {
      flash(false, e?.message || 'Xuất tệp thất bại.')
    } finally {
      setExportBusy('')
    }
  }

  const ssoRegisterUrl = session?.ssoRegisterUrl || 'https://minisso-pw2f.onrender.com/register'
  const ssoPortalUrl = session?.ssoPortalUrl || 'https://minisso-pw2f.onrender.com/portal'
  const ssoAuthority = session?.ssoAuthority || 'https://minisso-pw2f.onrender.com'

  if (!isPublicRoute) {
    if (!session.checked || (!session.authenticated && (!ssoError || ssoRetrying))) {
      return (
        <div style={{ minHeight: '100dvh', display: 'grid', placeItems: 'center', background: '#0f172a', color: '#e2e8f0', padding: 24, textAlign: 'center', fontFamily: 'inherit' }}>
          <div>Đang đồng bộ phiên đăng nhập tập trung MiniSSO...</div>
        </div>
      )
    }
    if (!session.authenticated) {
      return (
        <div style={{ minHeight: '100dvh', display: 'grid', placeItems: 'center', background: '#0f172a', padding: 24 }}>
          <div className="card" style={{ maxWidth: 420, width: '100%', textAlign: 'center', marginBottom: 0 }}>
            <h2 className="card-title" style={{ marginBottom: 8 }}>MiniSign · Đăng nhập tập trung</h2>
            <p className="muted">Đăng nhập tập trung MiniSSO chưa hoàn tất ({ssoError}). Vui lòng thử lại.</p>
            <div style={{ display: 'grid', gap: 10, marginTop: 14 }}>
              <button type="button" className="btn" onClick={startSsoLogin}>Đăng nhập qua MiniSSO</button>
            </div>
          </div>
        </div>
      )
    }
  }

  const canExportXlsx = !!exportConfig?.onExportExcel
  const canExportPdf = !!exportConfig?.onExportPdf

  return (
    <div className={`vc-shell ${sidebarCollapsed ? 'sidebar-collapsed' : ''}`}>
      <VinaRowDetailHost />
      <header className="vc-topbar">
        <div className="vc-topbar-left">
          <button type="button" className="vc-mobile-toggle" onClick={() => setMobileNavOpen(o => !o)} aria-label="Mở menu" aria-expanded={mobileNavOpen}>
            <Icon name="menu" size={18} />
          </button>
          <button
            type="button"
            className="vc-tb-btn vc-tb-icon vc-sidebar-toggle"
            onClick={() => setSidebarCollapsed(c => !c)}
            title={sidebarCollapsed ? 'Mở rộng menu trái' : 'Thu gọn menu trái'}
            aria-label={sidebarCollapsed ? 'Mở rộng menu trái' : 'Thu gọn menu trái'}
            aria-pressed={sidebarCollapsed}
          >
            <Icon name={sidebarCollapsed ? 'panel-left-open' : 'panel-left-close'} size={18} />
          </button>
          <VinaAppSwitcherButton />
          <div className="vc-brand" onClick={() => nav('/')}>
            <div className="vc-brand-mark"><Icon name="brand" size={18} /></div>
            <div style={{ minWidth: 0 }}>
              <div className="vc-brand-name">MiniSign</div>
              <div className="vc-brand-sub">Cổng Ký số &amp; PKI</div>
            </div>
          </div>
        </div>

        <div className="vc-top-context">
          <span className="vc-top-crumb-group">{activeMod.label}</span>
          <span className="vc-top-crumb-sep">/</span>
          <strong className="vc-top-crumb-title">{activeSub?.label}</strong>
        </div>

        <div className="vc-top-right">
          <VinaNotifBell />
          <VinaLanguageSwitcher />
          {orgState.items?.length > 0 && (
            <select aria-label="Chuyển tổ chức" className="vc-org-select" value={orgState.currentOrgId || ''} onChange={e => handleOrgSwitch(e.target.value)}>
              {orgState.items.filter(o => o.isActive).map(o => <option key={o.id} value={o.id}>{o.name}</option>)}
            </select>
          )}
          <button type="button" className="vc-top-btn cmd-btn" onClick={() => { setCmdOpen(true); setCmdQ('') }} title="Tìm nhanh (Ctrl+K)">
            <Icon name="search" size={14} /> <span className="vc-kbd">Ctrl+K</span>
          </button>
          <button
            type="button"
            className="vc-top-btn sso-btn"
            onClick={() => (session?.authenticated ? setSessionModalOpen(true) : startSsoLogin())}
          >
            <Icon name="shield" size={14} />{' '}
            <span className="vc-user-label">
              {session?.authenticated
                ? `${session.tenant ? `[${session.tenant}] ` : ''}${session.name || session.email || 'Tài khoản'}`
                : 'Đăng nhập MiniSSO'}
            </span>
          </button>
          {session?.authenticated ? (
            <button type="button" className="vc-top-btn sso-btn" onClick={handleLogout}>
              <Icon name="logout" size={14} />
              <span>Đăng xuất</span>
            </button>
          ) : (
            <a href={ssoRegisterUrl} target="_blank" rel="noreferrer" className="vc-top-btn sso-btn" style={{ textDecoration: 'none' }}>
              <span>Đăng ký</span>
            </a>
          )}
        </div>
      </header>

      <div className="vc-body">
        {mobileNavOpen && <div className="mobile-nav-backdrop" onClick={() => setMobileNavOpen(false)} />}
        <aside className={`vc-sidebar ${sidebarCollapsed ? 'collapsed' : ''} ${mobileNavOpen ? 'mobile-open' : ''}`}>
          <div className="vc-sidebar-head">
            <span className="vc-sidebar-title">Danh mục &amp; Nghiệp vụ</span>
            <div className="row" style={{ gap: 5, flexWrap: 'nowrap' }}>
              <button type="button" className="vc-sidebar-close" onClick={() => setMobileNavOpen(false)} aria-label="Đóng menu">
                <Icon name="close" size={14} />
              </button>
            </div>
          </div>
          <div className="vc-sidebar-search">
            <input placeholder="Lọc chức năng..." value={subFilter} onChange={e => setSubFilter(e.target.value)} />
          </div>
          <nav className="vc-subnav" aria-label="Menu chức năng">
            {groupedSubs.map(({ group, items }) => {
              const isOpen = !!subFilter.trim() || !!openGroups[group]
              return (
                <React.Fragment key={group}>
                  <button type="button" className="vc-nav-group vc-nav-group-btn" aria-expanded={isOpen} onClick={() => toggleGroup(group)}>
                    <span>{group}</span>
                    <span className="vc-nav-group-chev" aria-hidden="true">
                      <Icon name={isOpen ? 'chevron-down' : 'chevron-right'} size={15} />
                    </span>
                  </button>
                  {isOpen && items.map(s => {
                    const [spPath, spQuery] = s.to.split('?')
                    const isItemActive = spQuery
                      ? loc.pathname.toLowerCase() === spPath.toLowerCase() && loc.search.includes(spQuery)
                      : (s.end
                          ? loc.pathname.toLowerCase() === spPath.toLowerCase() && !loc.search.includes('tab=')
                          : loc.pathname.toLowerCase() === spPath.toLowerCase() || (spPath !== '/' && loc.pathname.toLowerCase().startsWith(spPath.toLowerCase()) && !loc.search.includes('tab=governance')))
                    return (
                      <NavLink key={s.to} to={s.to} end={s.end} onClick={() => setMobileNavOpen(false)} className={`vc-sublink ${isItemActive ? 'active' : ''}`}>
                        <Icon name={s.icon} size={15} />
                        <span>{s.label}</span>
                      </NavLink>
                    )
                  })}
                </React.Fragment>
              )
            })}
          </nav>
          <div className="vc-sidebar-foot">
            <a href={ssoPortalUrl} target="_blank" rel="noreferrer" style={{ color: 'var(--brand)', fontWeight: 600, textDecoration: 'none' }}>
              ← Cổng 39 App
            </a>
            <span className="badge primary">Bảo mật cao</span>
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
              {canExportXlsx && (
                <button type="button" className="btn ghost sm" disabled={!!exportBusy} onClick={() => handleScreenExport('xlsx')} title={`Xuất Excel (.xlsx) · ${exportConfig?.title || activeSub?.label || 'MiniSign'}`}>
                  <Icon name="file" size={14} /> {exportBusy === 'xlsx' ? 'Đang xuất...' : 'Xuất Excel (.xlsx)'}
                </button>
              )}
              {canExportPdf && (
                <button type="button" className="btn ghost sm" disabled={!!exportBusy} onClick={() => handleScreenExport('pdf')} title={`In / Tải PDF · ${exportConfig?.title || activeSub?.label || 'MiniSign'}`}>
                  <Icon name="printer" size={14} /> {exportBusy === 'pdf' ? 'Đang tạo...' : 'In / Tải PDF'}
                </button>
              )}
              <select
                aria-label="Vai trò phiên làm việc"
                value={signRole}
                onChange={e => syncWorkspaceRole(e.target.value)}
                style={{ width: 'auto', padding: '4px 8px', fontSize: 12, fontWeight: 600 }}
              >
                <option value="Lãnh đạo ký">Vai trò: Lãnh đạo ký</option>
                <option value="Văn thư">Vai trò: Văn thư</option>
                <option value="Pháp chế">Vai trò: Pháp chế</option>
                <option value="Admin">Vai trò: Admin</option>
              </select>
              <button type="button" className="btn ghost sm" onClick={() => { setConsentMsg(''); setConsentOpen(true) }}>
                <Icon name="shield" size={14} /> Riêng tư NĐ 13
              </button>
              <button type="button" className="btn ghost sm" onClick={() => nav('/verify')}>
                <Icon name="shield" size={14} /> Xác thực chữ ký
              </button>
              <button type="button" className="btn sm" onClick={() => nav('/envelopes/new')}>
                <Icon name="plus" size={14} /> Trình ký mới
              </button>
            </div>
          </div>
          <div className="content-body">
            {flashMsg && <Flash msg={flashMsg} />}
            <Outlet />
          </div>
        </main>
      </div>

      {sessionModalOpen && (
        <Modal
          title="Tài khoản & Tổ chức (MiniSSO Tập trung)"
          onClose={() => setSessionModalOpen(false)}
          footer={
            <>
              <button type="button" className="btn danger sm" onClick={handleLogout}>
                Đăng xuất SSO
              </button>
              <a
                href={`${ssoAuthority}/privacy-consent`}
                target="_blank"
                rel="noreferrer"
                className="btn ghost sm"
                style={{ textDecoration: 'none' }}
              >
                Quản trị tài khoản &amp; NĐ 13
              </a>
              <button
                type="button"
                className="btn ghost sm"
                onClick={() => { setSessionModalOpen(false); setConsentMsg(''); setConsentOpen(true) }}
              >
                Riêng tư cục bộ NĐ 13
              </button>
            </>
          }
        >
          <div className="dl">
            <div className="dl-item"><span className="k">Tổ chức (Tenant)</span><span className="v"><b>{session?.tenant || 'VinaCore'}</b></span></div>
            <div className="dl-item"><span className="k">Người dùng</span><span className="v">{session?.name || '—'}</span></div>
            <div className="dl-item"><span className="k">Email</span><span className="v">{session?.email || '—'}</span></div>
            <div className="dl-item"><span className="k">Vai trò</span><span className="v mono">{(session?.roles || []).join(', ') || 'User'}</span></div>
          </div>
        </Modal>
      )}

      {consentOpen && (
        <div
          className="modal-bg"
          onMouseDown={e => { consentBackdropDown.current = e.target === e.currentTarget }}
          onClick={e => {
            if (consentBackdropDown.current && e.target === e.currentTarget) setConsentOpen(false)
            consentBackdropDown.current = false
          }}
        >
          <div className="modal" role="dialog" aria-modal="true" aria-label="Đồng thuận NĐ 13/2023">
            <div className="modal-head">
              <h2>Quản lý Đồng thuận Dữ liệu Cá nhân (NĐ 13/2023)</h2>
              <button type="button" className="btn gray sm" onClick={() => setConsentOpen(false)}>Đóng</button>
            </div>
            <div className="modal-body" style={{ display: 'grid', gap: 12 }}>
              <div className="form-grid">
                <div>
                  <label>Họ tên người ký / cán bộ *</label>
                  <input value={consentName} onChange={e => setConsentName(e.target.value)} required />
                </div>
                <div>
                  <label>Email công việc *</label>
                  <input type="email" value={consentEmail} onChange={e => setConsentEmail(e.target.value)} required />
                </div>
              </div>
              {consentMsg && <div className="flash ok" role="status"><span>{consentMsg}</span></div>}
              <VinaConsentCheckbox
                consentProfileAndLogin={consentVal.consentProfileAndLogin}
                consentPreferencesAndAiHistory={consentVal.consentPreferencesAndAiHistory}
                onChange={setConsentVal}
              />
            </div>
            <div className="modal-foot">
              <button type="button" className="btn gray sm" onClick={() => setConsentOpen(false)}>Đóng</button>
              <button
                type="button"
                className="btn sm"
                disabled={!consentVal.consentProfileAndLogin || !consentEmail.trim() || !consentName.trim()}
                onClick={async () => {
                  try {
                    await submitVinaConsent('', {
                      userId: consentEmail.trim(),
                      email: consentEmail.trim(),
                      fullName: consentName.trim(),
                      role: signRole,
                      systemCode: 'MiniSign',
                      consentProfileAndLogin: consentVal.consentProfileAndLogin,
                      consentPreferencesAndAiHistory: consentVal.consentPreferencesAndAiHistory
                    })
                    setConsentMsg('Đã lưu xác nhận đồng thuận NĐ 13/2023.')
                  } catch (ex) {
                    setConsentMsg(ex?.message || 'Lỗi lưu đồng thuận.')
                  }
                }}
              >
                Lưu đồng thuận
              </button>
            </div>
          </div>
        </div>
      )}

      <VinaCopilotDrawer
        key={`${signRole}-${session?.email || 'guest'}`}
        botName="SignCopilot"
        ssoLoginUrl={session?.ssoLoginUrl || '/api/auth/sso/login'}
        roleLabel={signRole}
        providerLabel="Gemini 3.5 Flash"
        welcomeMessage="Xin chào! Tôi là SignCopilot (Gemini 3.5 Flash AI v1.2.0) — trợ lý Trình ký số & PKI của MiniSign. Hãy hỏi danh sách hồ sơ đang chờ ký, kiểm tra hạn chứng thư số CA, chuẩn bị phiên USB Token hoặc tra cứu nhật ký xác thực chữ ký."
        onActionConfirmed={() => window.dispatchEvent(new CustomEvent('minisign-refresh'))}
        suggestedPrompts={[
          'Danh sách hồ sơ đang chờ trình ký',
          'Kiểm tra kho chứng thư số và hạn CKS',
          'Chuẩn bị phiên ký USB Token cho tài liệu Hợp đồng dịch vụ 2026',
          'Kiểm tra nhật ký xác thực chữ ký gần đây'
        ]}
      />

      {cmdOpen && (
        <div
          className="modal-bg"
          onMouseDown={e => { cmdBackdropDown.current = e.target === e.currentTarget }}
          onClick={e => {
            if (cmdBackdropDown.current && e.target === e.currentTarget) setCmdOpen(false)
            cmdBackdropDown.current = false
          }}
        >
          <div className="modal cmd-modal">
            <input autoFocus className="cmd-input" placeholder="Tìm màn hình ký số, chứng thư, xác thực, BI..." value={cmdQ} onChange={e => setCmdQ(e.target.value)} />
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

export default function App() {
  const [orgState, setOrgState] = useState({ currentOrgId: '', items: [] })
  const loadOrgs = () => api.orgs().then(r => setOrgState(r.data)).catch(() => { })
  useEffect(() => { loadOrgs() }, [])

  return (
    <VinaPageExportProvider>
      <Routes>
        <Route path="/" element={<Layout orgState={orgState} reloadOrgs={loadOrgs} />}>
          <Route index element={<Dashboard />} />
          <Route path="envelopes" element={<Envelopes />} />
          <Route path="envelopes/new" element={<EnvelopeDetailPage />} />
          <Route path="envelopes/:id" element={<EnvelopeDetailPage />} />
          <Route path="certs" element={<Certs />} />
          <Route path="contacts" element={<Contacts />} />
          <Route path="masters/contacts" element={<Contacts />} />
          <Route path="sign" element={<Sign />} />
          <Route path="signgate" element={<SignGateConsolePage />} />
          <Route path="usb-token" element={<UsbTokenStudioPage />} />
          <Route path="verify" element={<Verify />} />
          <Route path="Verify" element={<Verify />} />
          <Route path="logs" element={<Logs />} />
          <Route path="reports" element={<ReportsBi />} />
          <Route path="masters/orgs" element={<OrgsMaster onOrgChanged={loadOrgs} />} />
          <Route path="*" element={<Dashboard />} />
        </Route>
      </Routes>
    </VinaPageExportProvider>
  )
}
