import React, { useEffect, useState } from 'react'
import { useNavigate } from 'react-router-dom'
import { api, fmtDate, fmtDateTime } from '../api'
import { Badge, Drawer, Field, Flash, Icon, Modal, Pager, QrImg } from '../components/Ui'
import { SignaturePad } from '../components/SignaturePad'
import { VinaAvatar, VinaImageLightbox, VinaImageUploader, useVinaPageExport } from '../vinacore-ui/index.js'

export function Certs() {
  const nav = useNavigate()
  const [paged, setPaged] = useState({ items: [], totalCount: 0, page: 1, pageSize: 15, totalPages: 1 })
  const [monitor, setMonitor] = useState(null)
  const [q, setQ] = useState('')
  const [statusFilter, setStatusFilter] = useState('')
  const [expiringDays, setExpiringDays] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(15)

  const [selected, setSelected] = useState(null)
  const [certLogs, setCertLogs] = useState([])
  const [logsLoading, setLogsLoading] = useState(false)
  const [drawerAppearanceOpen, setDrawerAppearanceOpen] = useState(false)
  const [drawerTab, setDrawerTab] = useState('draw')
  const [drawerDraftImg, setDrawerDraftImg] = useState('')
  const [drawerSavingImg, setDrawerSavingImg] = useState(false)

  const [createModal, setCreateModal] = useState(false)
  const [editModal, setEditModal] = useState(null)
  const [revokeModal, setRevokeModal] = useState(null)
  const [lightbox, setLightbox] = useState(null)
  const [msg, setMsg] = useState(null)

  const load = async (p = page, ps = pageSize) => {
    try {
      const [rc, rm] = await Promise.all([
        api.certs({ q, status: statusFilter, expiringDays, page: p, pageSize: ps }),
        api.certMonitor()
      ])
      setPaged(rc.data)
      setMonitor(rm.data)
      setSelected(prev => {
        if (!prev) return null
        const fresh = (rc.data?.items || []).find(x => x.id === prev.id)
        return fresh || prev
      })
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Không tải được danh sách chứng thư số.' })
    }
  }

  useEffect(() => { load(page, pageSize) }, [page, pageSize, statusFilter, expiringDays])

  const openCert = async (c) => {
    setSelected(c)
    setDrawerAppearanceOpen(false)
    setDrawerDraftImg(c.sealImageUrl || '')
    setLogsLoading(true)
    try {
      const r = await api.signlogs(c.id)
      setCertLogs(Array.isArray(r.data) ? r.data : (r.data?.items || []))
    } catch {
      setCertLogs([])
    } finally {
      setLogsLoading(false)
    }
  }

  const openCertLightbox = (c, ev) => {
    if (ev) ev.stopPropagation()
    setLightbox({
      src: c.sealPreviewUrl || `/api/v1/certs/${c.id}/seal.svg`,
      title: c.subject,
      subtitle: `${c.providerName} · Serial: ${c.serial} · ${c.statusText} (${fmtDate(c.notBefore)} – ${fmtDate(c.notAfter)})`,
      fileName: `chung-thu-${c.serial}.${c.hasCustomSeal ? 'png' : 'svg'}`
    })
  }

  const saveDrawerAppearance = async (clear = false) => {
    if (!selected) return
    setDrawerSavingImg(true)
    try {
      await api.updateCert(selected.id, {
        subject: selected.subject,
        providerName: selected.providerName,
        taxCode: selected.taxCode,
        sealImageUrl: clear ? '' : drawerDraftImg,
        clearSealImage: clear
      })
      setMsg({ ok: true, text: clear ? 'Đã khôi phục mẫu con dấu mặc định của chứng thư.' : 'Đã lưu ảnh con dấu / chữ ký tay cho chứng thư số.' })
      setDrawerAppearanceOpen(false)
      await load()
    } catch (e) {
      setMsg({ ok: false, text: e.message })
    } finally {
      setDrawerSavingImg(false)
    }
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
      fileName: `minisign-chung-thu-so.${type}`,
      headers: ['Chủ thể (CN)', 'Nhà cung cấp', 'Serial', 'Hiệu lực từ', 'Hiệu lực đến', 'Còn lại (ngày)', 'Trạng thái'],
      rows: paged.items.map(c => [c.subject, c.providerName, c.serial, fmtDate(c.notBefore), fmtDate(c.notAfter), c.daysUntilExpiry, c.statusText])
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  useVinaPageExport({
    title: 'Kho Chứng thư số (CA) & Hạn hiệu lực',
    onExportExcel: () => exportTable('xlsx'),
    onExportPdf: () => exportTable('pdf')
  }, [paged.items])

  return (
    <>
      <Flash msg={msg} />

      {monitor && (
        <div className="stage-grid">
          <button type="button" className={`stage-pill-card accent-brand ${expiringDays === '' && statusFilter === '' ? 'active' : ''}`} onClick={() => { setExpiringDays(''); setStatusFilter(''); setPage(1) }}>
            <div className="muted" style={{ fontSize: 11.5, fontWeight: 600 }}>Tất cả chứng thư</div>
            <div className="kpi-val" style={{ fontSize: 22 }}>{monitor.total}</div>
            <div className="muted" style={{ fontSize: 11 }}>Đang hiệu lực: <strong>{monitor.activeCount}</strong></div>
          </button>
          <button type="button" className={`stage-pill-card accent-err ${expiringDays === '7' ? 'active' : ''}`} onClick={() => { setExpiringDays('7'); setStatusFilter('0'); setPage(1) }}>
            <div style={{ fontSize: 11.5, color: 'var(--err)', fontWeight: 700 }}>Hết hạn &le; 7 ngày</div>
            <div className="kpi-val" style={{ fontSize: 22, color: 'var(--err)' }}>{monitor.expiring7Count}</div>
            <div className="muted" style={{ fontSize: 11 }}>Khẩn cấp gia hạn</div>
          </button>
          <button type="button" className={`stage-pill-card accent-warn ${expiringDays === '30' ? 'active' : ''}`} onClick={() => { setExpiringDays('30'); setStatusFilter('0'); setPage(1) }}>
            <div style={{ fontSize: 11.5, color: 'var(--warn)', fontWeight: 700 }}>Hết hạn &le; 30 ngày</div>
            <div className="kpi-val" style={{ fontSize: 22, color: 'var(--warn)' }}>{monitor.expiring30Count + monitor.expiring7Count}</div>
            <div className="muted" style={{ fontSize: 11 }}>Cảnh báo gia hạn</div>
          </button>
          <button type="button" className={`stage-pill-card accent-info ${expiringDays === '90' ? 'active' : ''}`} onClick={() => { setExpiringDays('90'); setStatusFilter('0'); setPage(1) }}>
            <div style={{ fontSize: 11.5, color: 'var(--info)', fontWeight: 700 }}>Hết hạn &le; 90 ngày</div>
            <div className="kpi-val" style={{ fontSize: 22, color: 'var(--info)' }}>{monitor.expiring90Count + monitor.expiring30Count + monitor.expiring7Count}</div>
            <div className="muted" style={{ fontSize: 11 }}>Kế hoạch thay thế</div>
          </button>
          <button type="button" className={`stage-pill-card accent-err ${statusFilter === '1' ? 'active' : ''}`} onClick={() => { setStatusFilter('1'); setExpiringDays(''); setPage(1) }}>
            <div style={{ fontSize: 11.5, color: 'var(--err)', fontWeight: 700 }}>Đã thu hồi (CRL)</div>
            <div className="kpi-val" style={{ fontSize: 22 }}>{monitor.revokedCount}</div>
            <div className="muted" style={{ fontSize: 11 }}>Chặn ký &amp; xác thực</div>
          </button>
        </div>
      )}

      <div className="card">
        <div className="card-header">
          <div>
            <h1 className="card-title">Kho Chứng thư số, Con dấu &amp; Giám sát Hết hạn</h1>
            <div className="muted">Nhấp vào ảnh con dấu / chữ ký để xem phóng to toàn màn hình · Chọn dòng để mở hồ sơ chi tiết &amp; vẽ chữ ký tay</div>
          </div>
          <div className="row" style={{ gap: 8 }}>
            <button type="button" className="btn ghost sm" onClick={() => nav('/sign')}>
              <Icon name="pen" size={14} /> Ký tay &amp; Ký tài liệu
            </button>
            <button type="button" className="btn sm" onClick={() => setCreateModal(true)}>
              <Icon name="plus" size={14} /> Cấp chứng thư mới
            </button>
          </div>
        </div>

        <div className="filter-bar">
          <div className="f-item" style={{ flex: 2 }}>
            <label>Tìm chủ thể / Serial / Nhà cung cấp CA</label>
            <input placeholder="VD: HSM Cloud, VNPT, hsmcloud2026..." value={q} onChange={e => setQ(e.target.value)}
              onKeyDown={e => e.key === 'Enter' && (setPage(1), load(1, pageSize))} />
          </div>
          <div className="f-item" style={{ maxWidth: 220 }}>
            <label>Trạng thái hiệu lực</label>
            <select value={statusFilter} onChange={e => { setStatusFilter(e.target.value); setExpiringDays(''); setPage(1) }}>
              <option value="">Tất cả trạng thái</option>
              <option value="0">Đang hiệu lực</option>
              <option value="1">Đã thu hồi</option>
              <option value="2">Hết hạn</option>
            </select>
          </div>
          <button type="button" className="btn sm" onClick={() => { setPage(1); load(1, pageSize) }}><Icon name="search" size={14} /> Tìm</button>
        </div>

        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th style={{ width: 106 }}>Ảnh dấu / CKS</th>
                <th>Chủ thể (CN) · Nhà cung cấp · Serial</th>
                <th>Thời hạn hiệu lực</th>
                <th>Trạng thái</th>
                <th className="right">Thao tác</th>
              </tr>
            </thead>
            <tbody>
              {paged.items.map(c => (
                <tr key={c.id} className="clickable" onClick={() => openCert(c)}>
                  <td onClick={ev => ev.stopPropagation()}>
                    <button
                      type="button"
                      className="cert-seal-thumb-btn"
                      data-testid={`cert-seal-thumb-${c.id}`}
                      data-cert-subject={c.subject}
                      title={`Bấm để xem ảnh con dấu / mẫu chữ ký của ${c.subject}`}
                      aria-label={`Xem ảnh ${c.subject}`}
                      onClick={(ev) => openCertLightbox(c, ev)}
                    >
                      <img
                        src={c.sealPreviewUrl || `/api/v1/certs/${c.id}/seal.svg`}
                        alt={`Con dấu chữ ký số ${c.subject}`}
                        className="cert-seal-thumb-img"
                      />
                      <span className="cert-seal-thumb-zoom" aria-hidden="true">
                        <Icon name="zoom-in" size={14} />
                      </span>
                    </button>
                  </td>
                  <td>
                    <div className="cert-subject-name" style={{ maxWidth: 460 }}>{c.subject}</div>
                    <div className="muted" style={{ fontSize: 11.5, marginTop: 3, display: 'flex', gap: 6, flexWrap: 'wrap', alignItems: 'center' }}>
                      <span className="pill" style={{ fontSize: 10.5, padding: '1px 7px' }}>{c.providerName}</span>
                      <span className="mono" style={{ color: 'var(--text-secondary)', fontWeight: 600 }}>{c.serial}</span>
                      <span>·</span>
                      <span>MST: <span className="mono">{c.taxCode || 'Nội bộ'}</span></span>
                      {c.hasCustomSeal && <span className="badge primary" style={{ fontSize: 10, padding: '1px 6px' }}>Ảnh chữ ký riêng</span>}
                    </div>
                  </td>
                  <td className="tnum" style={{ whiteSpace: 'nowrap' }}>
                    <div style={{ fontWeight: 600, fontSize: 12 }}>{fmtDate(c.notBefore)} – {fmtDate(c.notAfter)}</div>
                    <div style={{ fontSize: 11, color: c.status === 1 || c.daysUntilExpiry <= 7 ? 'var(--err)' : c.daysUntilExpiry <= 30 ? 'var(--warn)' : 'var(--text-muted)' }}>
                      {c.status === 1 ? 'Đã thu hồi CRL' : c.daysUntilExpiry < 0 ? 'Đã hết hạn' : `Còn ${c.daysUntilExpiry} ngày`}
                    </div>
                  </td>
                  <td><Badge text={c.statusText} css={c.statusCss} /></td>
                  <td className="right" onClick={ev => ev.stopPropagation()}>
                    <div className="row" style={{ justifyContent: 'flex-end', gap: 5, flexWrap: 'nowrap' }}>
                      <button
                        type="button"
                        className="btn ghost xs"
                        data-testid={`cert-view-img-${c.id}`}
                        title="Xem ảnh phóng to"
                        onClick={(ev) => openCertLightbox(c, ev)}
                      >
                        <Icon name="zoom-in" size={12} /> Xem ảnh
                      </button>
                      <button type="button" className="btn ghost xs" title="Xem hồ sơ chi tiết & vẽ chữ ký tay" onClick={() => openCert(c)}>
                        Chi tiết
                      </button>
                      <button type="button" className="btn ghost xs" title="Sửa thông tin & ảnh dấu" onClick={() => setEditModal(c)}><Icon name="edit" size={12} /></button>
                      {c.status === 0 && <button type="button" className="btn danger xs" title="Thu hồi chứng thư (CRL)" onClick={() => setRevokeModal(c)}>Thu hồi</button>}
                    </div>
                  </td>
                </tr>
              ))}
              {paged.items.length === 0 && <tr><td colSpan={5} className="muted center" style={{ padding: 28 }}>Chưa có chứng thư phù hợp với bộ lọc hiện tại.</td></tr>}
            </tbody>
          </table>
        </div>

        <Pager page={paged.page} pageSize={paged.pageSize} totalCount={paged.totalCount} totalPages={paged.totalPages}
          onPage={p => setPage(p)} onPageSize={ps => { setPageSize(ps); setPage(1) }} />
      </div>

      {selected && (
        <Drawer
          title={selected.subject}
          subtitle={`Serial: ${selected.serial} · ${selected.providerName} · RSA-${selected.keySize || 2048}`}
          badge={<Badge text={selected.statusText} css={selected.statusCss} />}
          onClose={() => setSelected(null)}
          footer={
            <>
              <div className="row" style={{ gap: 6 }}>
                <button
                  type="button"
                  className="btn ghost sm"
                  onClick={() => api.exportVerifyReportPdf({ serial: selected.serial }).catch(e => setMsg({ ok: false, text: e.message }))}
                >
                  <Icon name="printer" size={14} /> Phiếu xác thực PDF
                </button>
                {selected.status === 0 && <button type="button" className="btn danger sm" onClick={() => { setRevokeModal(selected); setSelected(null) }}>Thu hồi (CRL)</button>}
                {selected.status !== 1 && <button type="button" className="btn ghost sm" onClick={() => renew(selected.id, 1)}>Gia hạn +1 năm</button>}
                {certLogs.length === 0 && <button type="button" className="btn gray sm" onClick={(ev) => { deleteCert(selected, ev); setSelected(null) }}>Xóa CTS</button>}
              </div>
              {selected.usable && <button type="button" className="btn sm" onClick={() => { setSelected(null); nav(`/sign?certId=${selected.id}`) }}><Icon name="pen" size={14} /> Ký tài liệu bằng CTS này</button>}
            </>
          }
        >
          {/* Prominent Click-to-Zoom Certificate Seal / Signature Image Preview */}
          <div className="cert-drawer-seal-card">
            <div className="row" style={{ justifyContent: 'space-between', marginBottom: 10 }}>
              <div>
                <div style={{ fontWeight: 700, fontSize: 13.5, color: 'var(--text)' }}>Ảnh Con dấu &amp; Mẫu Chữ ký số</div>
                <div className="muted" style={{ fontSize: 11.5 }}>
                  {selected.hasCustomSeal ? 'Ảnh chữ ký tay / con dấu tùy chỉnh đã lưu' : 'Mẫu con dấu PKI tự động từ thông tin chứng thư'} · Bấm vào ảnh để phóng to 150% / 200%
                </div>
              </div>
              <span className={`badge ${selected.hasCustomSeal ? 'primary' : 'secondary'}`}>
                {selected.hasCustomSeal ? 'Tùy chỉnh' : 'Mẫu chuẩn PKI'}
              </span>
            </div>

            <button
              type="button"
              className="cert-drawer-seal-stage"
              onClick={(ev) => openCertLightbox(selected, ev)}
              title="Bấm để xem ảnh phóng to toàn màn hình"
            >
              <img
                src={selected.sealPreviewUrl || `/api/v1/certs/${selected.id}/seal.svg`}
                alt={`Ảnh con dấu ${selected.subject}`}
                className="cert-drawer-seal-img"
              />
              <span className="cert-drawer-seal-hover">
                <Icon name="zoom-in" size={16} /> Bấm để xem phóng to toàn màn hình
              </span>
            </button>

            <div className="row" style={{ marginTop: 10, justifyContent: 'space-between' }}>
              <div className="row" style={{ gap: 6 }}>
                <button type="button" className="btn sm" onClick={(ev) => openCertLightbox(selected, ev)}>
                  <Icon name="zoom-in" size={14} /> Xem ảnh phóng to
                </button>
                <button
                  type="button"
                  className="btn ghost sm"
                  onClick={() => {
                    setDrawerAppearanceOpen(o => !o)
                    setDrawerDraftImg(selected.sealImageUrl || '')
                  }}
                >
                  <Icon name="pen" size={14} /> {drawerAppearanceOpen ? 'Đóng trình sửa ảnh' : 'Vẽ chữ ký tay / Đổi ảnh'}
                </button>
              </div>
              {selected.hasCustomSeal && (
                <button type="button" className="btn gray xs" disabled={drawerSavingImg} onClick={() => saveDrawerAppearance(true)}>
                  Về mẫu dấu mặc định
                </button>
              )}
            </div>

            {drawerAppearanceOpen && (
              <div style={{ marginTop: 12, paddingTop: 12, borderTop: '1px solid var(--border)' }}>
                <div className="tabs" style={{ marginBottom: 10 }}>
                  <button type="button" className={`tab-btn ${drawerTab === 'draw' ? 'active' : ''}`} onClick={() => setDrawerTab('draw')}>
                    Vẽ chữ ký tay (Bảng trắng)
                  </button>
                  <button type="button" className={`tab-btn ${drawerTab === 'upload' ? 'active' : ''}`} onClick={() => setDrawerTab('upload')}>
                    Tải ảnh con dấu / chữ ký lên
                  </button>
                </div>

                {drawerTab === 'draw' ? (
                  <SignaturePad
                    compact
                    height={165}
                    value={drawerDraftImg}
                    onChange={setDrawerDraftImg}
                    signerLabel={selected.subject}
                    title="Bảng trắng vẽ chữ ký tay (Mực đen)"
                  />
                ) : (
                  <VinaImageUploader
                    label="Ảnh con dấu đỏ hoặc chữ ký tay (PNG / JPG / SVG)"
                    value={drawerDraftImg}
                    onChange={(url) => setDrawerDraftImg(url)}
                    onRemove={() => setDrawerDraftImg('')}
                    size={84}
                    shape="rounded"
                    previewSubtitle={selected.subject}
                  />
                )}

                <div className="row" style={{ justifyContent: 'flex-end', marginTop: 10 }}>
                  <button type="button" className="btn gray xs" onClick={() => setDrawerAppearanceOpen(false)}>Hủy</button>
                  <button
                    type="button"
                    className="btn sm"
                    disabled={drawerSavingImg || !drawerDraftImg}
                    onClick={() => saveDrawerAppearance(false)}
                  >
                    <Icon name="check" size={14} /> {drawerSavingImg ? 'Đang lưu...' : 'Lưu ảnh chữ ký cho CTS này'}
                  </button>
                </div>
              </div>
            )}
          </div>

          <div className="row" style={{ alignItems: 'stretch', gap: 12, marginBottom: 14 }}>
            <div className="dl" style={{ flex: 1, marginBottom: 0 }}>
              <div className="dl-item"><span className="k">Chủ thể (CN)</span><span className="v">{selected.subject}</span></div>
              <div className="dl-item"><span className="k">Nhà cung cấp / MST</span><span className="v">{selected.providerName} · {selected.taxCode || 'Nội bộ'}</span></div>
              <div className="dl-item"><span className="k">Số Serial CTS</span><span className="v mono">{selected.serial}</span></div>
              <div className="dl-item"><span className="k">Thời hạn hiệu lực</span><span className="v tnum">{fmtDate(selected.notBefore)} – {fmtDate(selected.notAfter)}</span></div>
              <div className="dl-item"><span className="k">Thuật toán &amp; Độ dài khóa</span><span className="v mono">{selected.algorithm || 'SHA256withRSA'} · {selected.keySize || 2048}-bit</span></div>
              <div className="dl-item"><span className="k">SHA-256 Thumbprint</span><span className="v mono" style={{ fontSize: 11 }}>{selected.thumbprintSha256 || '—'}</span></div>
              {selected.revokedAt && (
                <div className="dl-item" style={{ gridColumn: '1 / -1', borderColor: 'var(--err-border)', background: 'var(--err-bg)' }}>
                  <span className="k" style={{ color: 'var(--err)' }}>Thông tin thu hồi ({selected.revocationReasonCode})</span>
                  <span className="v">{fmtDateTime(selected.revokedAt)} — {selected.revocationNote || 'Đã thu hồi'}</span>
                </div>
              )}
            </div>
            <div style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', justifyContent: 'center', gap: 6, padding: 10, borderRadius: 10, border: '1px solid var(--border)', background: 'var(--surface-subtle)' }}>
              <QrImg text={`MINISIGN|CERT|${selected.serial}`} size={92} title={`Mã QR Chứng thư ${selected.serial}`} />
              <span className="muted" style={{ fontSize: 10.5, fontWeight: 600 }}>QR xác thực CTS</span>
            </div>
          </div>

          <div className="section-h">Lịch sử ký số bởi chứng thư này ({certLogs.length})</div>
          <div className="table-wrap">
            <table>
              <thead><tr><th>Tài liệu</th><th>Thao tác</th><th>SHA-256</th><th>Thời điểm</th></tr></thead>
              <tbody>
                {logsLoading ? (
                  <tr><td colSpan={4} className="muted center" style={{ padding: 16 }}>Đang tải lịch sử ký…</td></tr>
                ) : certLogs.map(l => (
                  <tr key={l.id}><td>{l.docName}</td><td><span className="pill">{l.actionType || 'Sign'}</span></td><td className="mono muted">{l.hash?.slice(0, 14)}…</td><td className="muted tnum">{fmtDateTime(l.createdAt)}</td></tr>
                ))}
                {!logsLoading && certLogs.length === 0 && <tr><td colSpan={4} className="muted center" style={{ padding: 16 }}>Chưa có lượt ký nào.</td></tr>}
              </tbody>
            </table>
          </div>
        </Drawer>
      )}

      {createModal && (
        <CreateCertModal
          onClose={() => setCreateModal(false)}
          onSaved={(text) => { setCreateModal(false); setMsg({ ok: true, text }); load() }}
        />
      )}
      {editModal && (
        <CertEditModal cert={editModal} onClose={() => setEditModal(null)} onSaved={(text) => { setEditModal(null); setMsg({ ok: true, text }); load() }} />
      )}
      {revokeModal && (
        <RevokeModal cert={revokeModal} onClose={() => setRevokeModal(null)} onSaved={(text) => { setRevokeModal(null); setMsg({ ok: true, text }); load() }} />
      )}

      <VinaImageLightbox
        open={!!lightbox}
        src={lightbox?.src || ''}
        title={lightbox?.title || 'Xem ảnh chứng thư số'}
        subtitle={lightbox?.subtitle || ''}
        fileName={lightbox?.fileName || 'chung-thu-so.png'}
        onClose={() => setLightbox(null)}
      />
    </>
  )
}

function CreateCertModal({ onClose, onSaved }) {
  const [subject, setSubject] = useState('')
  const [providerName, setProviderName] = useState('VNPT SmartCA')
  const [taxCode, setTaxCode] = useState('')
  const [years, setYears] = useState(3)
  const [appearanceTab, setAppearanceTab] = useState('draw')
  const [sealImageUrl, setSealImageUrl] = useState('')
  const [busy, setBusy] = useState(false)
  const [err, setErr] = useState('')

  const create = async () => {
    setErr('')
    if (!subject.trim()) { setErr('Cần nhập tên chủ thể (CN).'); return }
    setBusy(true)
    try {
      const r = await api.createCert({
        subject: subject.trim(),
        providerName,
        taxCode,
        years: Number(years),
        keySize: 2048,
        sealImageUrl: sealImageUrl || null
      })
      onSaved(r.data.msg || 'Đã cấp chứng thư số RSA-2048 mới.')
    } catch (e) { setErr(e.message) } finally { setBusy(false) }
  }

  return (
    <Modal title="Cấp phát chứng thư số RSA-2048 mới" wide onClose={onClose} footer={
      <><button type="button" className="btn gray sm" onClick={onClose}>Hủy</button><button type="button" className="btn sm" disabled={busy} onClick={create}><Icon name="plus" size={14} /> {busy ? 'Đang cấp phát...' : 'Cấp chứng thư số'}</button></>
    }>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <div className="form-grid" style={{ marginBottom: 14 }}>
        <Field label="Chủ thể (CN) *"><input placeholder="VD: Công ty TNHH Thương Mại Minh Long" value={subject} onChange={e => setSubject(e.target.value)} /></Field>
        <Field label="Nhà cung cấp CA">
          <select value={providerName} onChange={e => setProviderName(e.target.value)}>
            <option>VNPT SmartCA</option><option>Viettel-CA</option><option>FPT.CA</option><option>VinaSign HSM</option><option>BKAV-CA</option><option>Internal PKI</option>
          </select>
        </Field>
        <Field label="Mã số thuế"><input placeholder="0108998877" value={taxCode} onChange={e => setTaxCode(e.target.value)} /></Field>
        <Field label="Thời hạn (năm)"><input type="number" min="1" max="10" value={years} onChange={e => setYears(e.target.value)} /></Field>
      </div>

      <div className="section-h">Mẫu chữ ký tay / Ảnh con dấu hiển thị (tùy chọn — bỏ trống sẽ tự tạo mẫu dấu PKI)</div>
      <div className="tabs" style={{ marginBottom: 10 }}>
        <button type="button" className={`tab-btn ${appearanceTab === 'draw' ? 'active' : ''}`} onClick={() => setAppearanceTab('draw')}>
          Vẽ chữ ký tay (Bảng trắng)
        </button>
        <button type="button" className={`tab-btn ${appearanceTab === 'upload' ? 'active' : ''}`} onClick={() => setAppearanceTab('upload')}>
          Tải ảnh con dấu / chữ ký lên
        </button>
      </div>
      {appearanceTab === 'draw' ? (
        <SignaturePad
          compact
          height={165}
          value={sealImageUrl}
          onChange={setSealImageUrl}
          signerLabel={subject || 'Chủ thể chứng thư mới'}
        />
      ) : (
        <VinaImageUploader
          label="Ảnh con dấu đỏ hoặc chữ ký mẫu (PNG / JPG / SVG)"
          value={sealImageUrl}
          onChange={(url) => setSealImageUrl(url)}
          onRemove={() => setSealImageUrl('')}
          size={84}
          shape="rounded"
          previewSubtitle={subject || 'Chứng thư mới'}
        />
      )}
    </Modal>
  )
}

function CertEditModal({ cert, onClose, onSaved }) {
  const [subject, setSubject] = useState(cert.subject)
  const [providerName, setProviderName] = useState(cert.providerName || 'Internal PKI')
  const [taxCode, setTaxCode] = useState(cert.taxCode || '')
  const [appearanceTab, setAppearanceTab] = useState('upload')
  const [sealImageUrl, setSealImageUrl] = useState(cert.sealImageUrl || '')
  const [clearSealImage, setClearSealImage] = useState(false)
  const [err, setErr] = useState('')

  const save = async () => {
    try {
      const r = await api.updateCert(cert.id, {
        subject,
        providerName,
        taxCode,
        sealImageUrl: clearSealImage ? '' : sealImageUrl,
        clearSealImage
      })
      onSaved(r.data.msg)
    } catch (e) { setErr(e.message) }
  }

  return (
    <Modal title={`Cập nhật chứng thư ${cert.serial}`} wide onClose={onClose} footer={
      <><button type="button" className="btn gray sm" onClick={onClose}>Hủy</button><button type="button" className="btn sm" onClick={save}>Lưu thay đổi</button></>
    }>
      {err && <Flash msg={{ ok: false, text: err }} />}
      <div className="form-grid" style={{ marginBottom: 14 }}>
        <Field label="Chủ thể (CN) *"><input value={subject} onChange={e => setSubject(e.target.value)} /></Field>
        <Field label="Nhà cung cấp CA"><input value={providerName} onChange={e => setProviderName(e.target.value)} /></Field>
        <Field label="Mã số thuế"><input value={taxCode} onChange={e => setTaxCode(e.target.value)} /></Field>
      </div>

      <div className="section-h">Ảnh Con dấu &amp; Chữ ký tay hiển thị</div>
      <div className="tabs" style={{ marginBottom: 10 }}>
        <button type="button" className={`tab-btn ${appearanceTab === 'draw' ? 'active' : ''}`} onClick={() => setAppearanceTab('draw')}>
          Vẽ chữ ký tay (Bảng trắng)
        </button>
        <button type="button" className={`tab-btn ${appearanceTab === 'upload' ? 'active' : ''}`} onClick={() => setAppearanceTab('upload')}>
          Tải ảnh con dấu / chữ ký lên
        </button>
      </div>
      {appearanceTab === 'draw' ? (
        <SignaturePad
          compact
          height={165}
          value={sealImageUrl}
          onChange={(url) => { setSealImageUrl(url); setClearSealImage(!url) }}
          signerLabel={subject}
        />
      ) : (
        <VinaImageUploader
          label="Ảnh con dấu / chữ ký hiện tại (bấm vào ảnh để xem phóng to)"
          value={sealImageUrl || (clearSealImage ? '' : cert.sealPreviewUrl)}
          onChange={(url) => { setSealImageUrl(url); setClearSealImage(!url) }}
          onRemove={() => { setSealImageUrl(''); setClearSealImage(true) }}
          size={84}
          shape="rounded"
          previewSubtitle={`${subject} · ${cert.serial}`}
        />
      )}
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
    try {
      const [rct, rc] = await Promise.all([api.contacts({ q, group, page: p, pageSize: ps }), api.certs()])
      setPaged(rct.data); setCerts((rc.data || []).filter(c => c.usable))
    } catch (e) {
      setMsg({ ok: false, text: e.message || 'Không tải được danh bạ người ký.' })
    }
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
      fileName: `minisign-danh-ba-nguoi-ky.${type}`,
      headers: ['Mã', 'Họ tên', 'Email', 'SĐT', 'Đơn vị / MST', 'Nhóm', 'Xác thực mặc định'],
      rows: paged.items.map(c => [c.contactCode, c.fullName, c.email, c.phoneNumber || '—', `${c.companyName || '—'} (${c.taxCode || ''})`, c.contactGroup, c.defaultAuthMethod])
    }
    return type === 'xlsx' ? api.exportTableExcel(payload) : api.exportTablePdf(payload)
  }

  useVinaPageExport({
    title: 'Danh bạ Người ký & Đối tác',
    onExportExcel: () => exportTable('xlsx'),
    onExportPdf: () => exportTable('pdf')
  }, [paged.items])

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
            <button type="button" className="btn sm" onClick={() => setModal({ mode: 'create' })}><Icon name="plus" size={14} /> Thêm người ký</button>
          </div>
        </div>

        <div className="filter-bar">
          <div className="f-item" style={{ flex: 2 }}>
            <label>Tìm họ tên / email / công ty / mã</label>
            <input placeholder="VD: VietLog, minh.lq..." value={q} onChange={e => setQ(e.target.value)}
              onKeyDown={e => e.key === 'Enter' && (setPage(1), load(1, pageSize))} />
          </div>
          <div className="f-item" style={{ maxWidth: 210 }}>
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
                  <td>
                    <div className="row" style={{ gap: 9, flexWrap: 'nowrap' }}>
                      <VinaAvatar name={c.fullName} size={32} shape="circle" bg="#00703c" />
                      <div style={{ minWidth: 0 }}>
                        <strong>{c.fullName}</strong>
                        <div className="muted" style={{ fontSize: 11 }}>{c.jobTitle || '—'}</div>
                      </div>
                    </div>
                  </td>
                  <td><div>{c.email}</div><div className="muted tnum" style={{ fontSize: 11 }}>{c.phoneNumber || '—'}</div></td>
                  <td><div className="cell-ellipsis">{c.companyName || '—'}</div><div className="muted mono" style={{ fontSize: 11 }}>{c.taxCode || '—'}</div></td>
                  <td><span className="pill">{c.contactGroup}</span></td>
                  <td><Badge text={c.defaultAuthMethod} css="primary" /></td>
                  <td className="right">
                    <div className="row" style={{ justifyContent: 'flex-end', gap: 5, flexWrap: 'nowrap' }}>
                      <button type="button" className="btn ghost xs" title="Sửa" onClick={() => setModal({ mode: 'edit', data: c })}><Icon name="edit" size={12} /></button>
                      <button type="button" className="btn danger xs" title="Xóa" onClick={() => remove(c)}><Icon name="trash" size={12} /></button>
                    </div>
                  </td>
                </tr>
              ))}
              {paged.items.length === 0 && <tr><td colSpan={7} className="muted center" style={{ padding: 20 }}>Chưa có liên hệ nào.</td></tr>}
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
