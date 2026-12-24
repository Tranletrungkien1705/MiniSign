import React, { useEffect, useMemo, useState } from 'react';
import { createPortal } from 'react-dom';

/**
 * Ma trận năng lực tích hợp dùng chung cho các hệ thống nghiệp vụ nguồn VinaCore.
 * Mỗi hệ thống nguồn chỉ hiển thị đúng các dịch vụ lõi liên quan (không tạo màn hình trùng lặp):
 *  - invoice  -> QinvoiceLite (Hóa đơn điện tử TT78 / CQT)
 *  - contract -> MiniContract (Hợp đồng điện tử)
 *  - sign     -> MiniSign     (Ký số HSM / OTP)
 *  - loyalty  -> MiniLoyalty  (Hội viên & Tích điểm)
 */
const APP_CAPABILITY_MATRIX = {
  minihcc:        { label: 'MiniHCC',        tabs: ['invoice', 'contract', 'sign', 'loyalty'], defaultRefPrefix: 'HCC' },
  minidms:        { label: 'MiniDMS',        tabs: ['invoice', 'contract', 'sign'],            defaultRefPrefix: 'DMS' },
  minisales:      { label: 'MiniSales',      tabs: ['invoice', 'contract', 'sign', 'loyalty'], defaultRefPrefix: 'SO' },
  miniservice:    { label: 'MiniService',    tabs: ['invoice', 'contract', 'sign', 'loyalty'], defaultRefPrefix: 'RO' },
  minishowroom:   { label: 'MiniShowroom',   tabs: ['invoice', 'contract', 'sign', 'loyalty'], defaultRefPrefix: 'SR' },
  miniparts:      { label: 'MiniParts',      tabs: ['invoice', 'contract', 'loyalty'],         defaultRefPrefix: 'PT' },
  minibooking:    { label: 'MiniBooking',    tabs: ['invoice', 'loyalty'],                     defaultRefPrefix: 'BK' },
  miniinsurance:  { label: 'MiniInsurance',  tabs: ['invoice', 'contract', 'sign', 'loyalty'], defaultRefPrefix: 'INS' },
  minipay:        { label: 'MiniPay',        tabs: ['invoice', 'loyalty'],                     defaultRefPrefix: 'PAY' },
  miniaccounting: { label: 'MiniAccounting', tabs: ['invoice', 'contract'],                    defaultRefPrefix: 'ACC' },
  minireconcile:  { label: 'MiniReconcile',  tabs: ['invoice', 'contract', 'sign'],            defaultRefPrefix: 'REC' },
  minicskh:       { label: 'MiniCSKH',       tabs: ['contract', 'loyalty'],                    defaultRefPrefix: 'CSKH' },
  minihr:         { label: 'MiniHR',         tabs: ['contract', 'sign'],                       defaultRefPrefix: 'HR' },
  minicontract:   { label: 'MiniContract',   tabs: ['invoice', 'sign'],                        defaultRefPrefix: 'CT' },
};

const TAB_META = {
  invoice:  { id: 'invoice',  label: 'Hóa đơn TT78',  target: 'QinvoiceLite', desc: 'Xuất hóa đơn GTGT TT78, ký số XAdES-BES & gửi CQT' },
  contract: { id: 'contract', label: 'Hợp đồng ĐT',   target: 'MiniContract', desc: 'Khởi tạo hợp đồng điện tử đa bên trên MiniContract' },
  sign:     { id: 'sign',     label: 'Ký số HSM/OTP', target: 'MiniSign',     desc: 'Gửi hồ sơ ký số tập trung đa người ký trên MiniSign' },
  loyalty:  { id: 'loyalty',  label: 'Tích điểm',     target: 'MiniLoyalty',  desc: 'Tra cứu hội viên & cộng điểm giao dịch trên MiniLoyalty' },
  logs:     { id: 'logs',     label: 'Lịch sử đẩy',   target: 'Audit',        desc: 'Các chứng từ đã đẩy sang hệ thống dùng chung' },
};

function resolveAppProfile(brandName = '') {
  const normBrand = String(brandName || '').toLowerCase().replace(/[^a-z0-9]/g, '');
  for (const [k, v] of Object.entries(APP_CAPABILITY_MATRIX)) {
    if (normBrand && (normBrand === k || normBrand.includes(k))) return { key: k, ...v };
  }
  if (typeof window !== 'undefined') {
    const host = window.location.hostname.toLowerCase();
    for (const [k, v] of Object.entries(APP_CAPABILITY_MATRIX)) {
      if (host.includes(k)) return { key: k, ...v };
    }
    const cfg = String(window.__VINACORE_CONFIG__?.appCode || window.__VINACORE_CONFIG__?.appSlug || '').toLowerCase().replace(/[^a-z0-9]/g, '');
    if (cfg && APP_CAPABILITY_MATRIX[cfg]) return { key: cfg, ...APP_CAPABILITY_MATRIX[cfg] };
  }
  return null;
}

const INTEGRATIONS_CSS = `
.vint-trigger-btn {
  display: inline-flex; align-items: center; gap: 6px;
  height: 34px; padding: 0 11px; border-radius: 9px;
  border: 1px solid var(--vc-brand-border); background: var(--vc-brand-soft); color: var(--vc-brand);
  font-family: inherit; font-size: 12.5px; font-weight: 700;
  cursor: pointer; white-space: nowrap; transition: all .15s ease;
}
.vint-trigger-btn:hover { background: var(--vc-brand); color: #ffffff; border-color: var(--vc-brand); }
.vint-backdrop {
  position: fixed; inset: 0; background: rgba(15, 23, 42, 0.48);
  backdrop-filter: blur(3px); z-index: 2100;
  display: flex; justify-content: flex-end;
}
.vint-drawer {
  width: min(680px, 96vw); height: 100%; background: #ffffff;
  box-shadow: -16px 0 44px rgba(15, 23, 42, 0.22);
  display: flex; flex-direction: column; overflow: hidden;
  font-family: Inter, 'Be Vietnam Pro', system-ui, sans-serif; color: #0f172a;
}
.vint-head {
  padding: 14px 18px; border-bottom: 1px solid #e2e8f0;
  display: flex; align-items: center; justify-content: space-between; gap: 12px;
  background: linear-gradient(135deg, var(--vc-brand-soft) 0%, #ffffff 100%);
}
.vint-head h3 { margin: 0; font-size: 16px; font-weight: 800; color: #0f172a; }
.vint-head p { margin: 2px 0 0; font-size: 12px; color: #475569; }
.vint-close {
  width: 32px; height: 32px; border-radius: 8px; border: 1px solid #e2e8f0;
  background: #fff; color: #475569; cursor: pointer; font-size: 18px; line-height: 1;
}
.vint-close:hover { background: #f1f5f9; color: #0f172a; }
.vint-tabs {
  display: flex; gap: 6px; padding: 10px 16px; border-bottom: 1px solid #e2e8f0;
  background: #f8fafc; overflow-x: auto; flex-shrink: 0;
}
.vint-tab {
  border: 1px solid #e2e8f0; background: #ffffff; color: #334155;
  padding: 7px 12px; border-radius: 9px; font-size: 12.5px; font-weight: 650;
  cursor: pointer; white-space: nowrap; transition: all .14s;
}
.vint-tab.active { background: var(--vc-brand); color: #ffffff; border-color: var(--vc-brand); }
.vint-body { flex: 1 1 auto; overflow-y: auto; padding: 16px 18px 24px; }
.vint-grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 10px; }
@media (max-width: 600px) { .vint-grid { grid-template-columns: 1fr; } .vint-trigger-label { display: none; } }
.vint-field { display: flex; flex-direction: column; gap: 4px; margin-bottom: 10px; }
.vint-field label { font-size: 12px; font-weight: 650; color: #334155; }
.vint-field input, .vint-field select, .vint-field textarea {
  width: 100%; box-sizing: border-box; padding: 8px 10px; border-radius: 8px;
  border: 1px solid #cbd5e1; font-size: 13px; font-family: inherit; color: #0f172a; background: #fff;
}
.vint-field input:focus, .vint-field select:focus, .vint-field textarea:focus {
  outline: none; border-color: var(--vc-brand); box-shadow: 0 0 0 3px color-mix(in srgb, var(--vc-brand) 14%, transparent);
}
.vint-btn {
  display: inline-flex; align-items: center; justify-content: center; gap: 6px;
  padding: 9px 14px; border-radius: 9px; border: 1px solid var(--vc-brand);
  background: var(--vc-brand); color: #fff; font-size: 13px; font-weight: 700; cursor: pointer;
}
.vint-btn:hover:not(:disabled) { background: var(--vc-brand-dk); }
.vint-btn:disabled { opacity: 0.6; cursor: not-allowed; }
.vint-btn.ghost { background: #fff; color: var(--vc-brand); }
.vint-btn.ghost:hover { background: var(--vc-brand-soft); }
.vint-btn.sm { padding: 5px 10px; font-size: 12px; }
.vint-alert {
  padding: 10px 12px; border-radius: 10px; font-size: 13px; margin-bottom: 12px;
  border: 1px solid transparent;
}
.vint-alert.ok { background: #ecfdf5; border-color: #a7f3d0; color: #065f46; }
.vint-alert.err { background: #fef2f2; border-color: #fecaca; color: #991b1b; }
.vint-line-row {
  display: grid; grid-template-columns: 2fr 70px 120px 80px 32px; gap: 6px; align-items: center; margin-bottom: 6px;
}
.vint-card {
  border: 1px solid #e2e8f0; border-radius: 12px; padding: 12px; background: #f8fafc; margin-bottom: 12px;
}
`;

async function callIntegrationApi(url, method = 'GET', body = null) {
  const opts = {
    method,
    credentials: 'include',
    headers: { Accept: 'application/json' },
  };
  if (body !== null) {
    opts.headers['Content-Type'] = 'application/json';
    opts.body = JSON.stringify(body);
  }
  const resp = await fetch(url, opts);
  const text = await resp.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = { error: text }; }
  if (!resp.ok) {
    throw new Error(json?.error || json?.message || `HTTP ${resp.status}`);
  }
  return json;
}

export function VinaCrossAppIntegrationsButton({ brandName = '' }) {
  const profile = useMemo(() => resolveAppProfile(brandName), [brandName]);
  const [open, setOpen] = useState(false);
  const [activeTab, setActiveTab] = useState('invoice');
  const [busy, setBusy] = useState(false);
  const [result, setResult] = useState(null);
  const [err, setErr] = useState('');
  const [logs, setLogs] = useState([]);

  // Invoice form state (QinvoiceLite TT78)
  const [invForm, setInvForm] = useState({
    sourceRef: '',
    series: '1C25MQL',
    buyerName: '',
    buyerTaxCode: '',
    autoIssue: true,
    lines: [{ name: '', quantity: 1, unitPrice: 1000000, vatRate: 8 }],
  });

  // Contract form state (MiniContract)
  const [ctForm, setCtForm] = useState({
    sourceRef: '',
    title: '',
    value: 50000000,
    partyBName: '',
    partyBTaxCode: '',
    partyBEmail: '',
    partyBPhone: '',
    partyBRepresent: '',
    body: '',
  });

  // Sign form state (MiniSign)
  const [signForm, setSignForm] = useState({
    sourceRef: '',
    docName: '',
    category: 'Chứng từ thương mại',
    signerName: '',
    signerEmail: '',
    authMethod: 'OTP',
    content: '',
  });

  // Loyalty form state (MiniLoyalty)
  const [loyQuery, setLoyQuery] = useState('');
  const [loyMembers, setLoyMembers] = useState([]);
  const [loyForm, setLoyForm] = useState({
    sourceRef: '',
    memberId: '',
    memberName: '',
    phone: '',
    email: '',
    amount: 2500000,
    note: '',
  });

  const allowedTabs = useMemo(() => {
    if (!profile) return [];
    return [...profile.tabs, 'logs'];
  }, [profile]);

  useEffect(() => {
    if (profile && !allowedTabs.includes(activeTab)) {
      setActiveTab(profile.tabs[0] || 'logs');
    }
  }, [profile, allowedTabs, activeTab]);

  // Listen for programmatic integration requests from any screen/detail page
  useEffect(() => {
    if (!profile || typeof window === 'undefined') return undefined;
    const onIntegrate = (ev) => {
      const d = ev?.detail || {};
      const tab = d.tab && profile.tabs.includes(d.tab) ? d.tab : profile.tabs[0];
      setActiveTab(tab);
      setErr('');
      setResult(null);
      if (tab === 'invoice') {
        setInvForm((prev) => ({
          ...prev,
          sourceRef: d.sourceRef ?? prev.sourceRef,
          buyerName: d.buyerName ?? prev.buyerName,
          buyerTaxCode: d.buyerTaxCode ?? prev.buyerTaxCode,
          lines: Array.isArray(d.lines) && d.lines.length > 0 ? d.lines : prev.lines,
        }));
      } else if (tab === 'contract') {
        setCtForm((prev) => ({
          ...prev,
          sourceRef: d.sourceRef ?? prev.sourceRef,
          title: d.title ?? prev.title,
          value: d.value ?? prev.value,
          partyBName: d.partyBName ?? prev.partyBName,
          partyBTaxCode: d.partyBTaxCode ?? prev.partyBTaxCode,
          partyBEmail: d.partyBEmail ?? prev.partyBEmail,
          partyBPhone: d.partyBPhone ?? prev.partyBPhone,
          body: d.body ?? prev.body,
        }));
      } else if (tab === 'sign') {
        setSignForm((prev) => ({
          ...prev,
          sourceRef: d.sourceRef ?? prev.sourceRef,
          docName: d.docName ?? prev.docName,
          signerName: d.signerName ?? prev.signerName,
          signerEmail: d.signerEmail ?? prev.signerEmail,
          content: d.content ?? prev.content,
        }));
      } else if (tab === 'loyalty') {
        setLoyForm((prev) => ({
          ...prev,
          sourceRef: d.sourceRef ?? prev.sourceRef,
          memberName: d.memberName ?? prev.memberName,
          phone: d.phone ?? prev.phone,
          email: d.email ?? prev.email,
          amount: d.amount ?? prev.amount,
          note: d.note ?? prev.note,
        }));
      }
      setOpen(true);
    };
    window.addEventListener('vinacore:integrate', onIntegrate);
    return () => window.removeEventListener('vinacore:integrate', onIntegrate);
  }, [profile]);

  const loadLogs = async () => {
    try {
      const data = await callIntegrationApi('/api/v1/integrations/logs', 'GET');
      setLogs(Array.isArray(data?.items) ? data.items : []);
    } catch {
      setLogs([]);
    }
  };

  useEffect(() => {
    if (open && activeTab === 'logs') loadLogs();
  }, [open, activeTab]);

  if (!profile) return null;

  const submitInvoice = async (e) => {
    e.preventDefault();
    setBusy(true); setErr(''); setResult(null);
    try {
      const res = await callIntegrationApi('/api/v1/integrations/invoice/issue', 'POST', {
        sourceSystem: profile.label,
        sourceRef: invForm.sourceRef || `${profile.defaultRefPrefix}-${Date.now().toString().slice(-6)}`,
        series: invForm.series,
        buyerName: invForm.buyerName,
        buyerTaxCode: invForm.buyerTaxCode,
        autoIssue: invForm.autoIssue,
        lines: invForm.lines.map((l) => ({
          name: l.name,
          quantity: Number(l.quantity || 1),
          unitPrice: Number(l.unitPrice || 0),
          vatRate: Number(l.vatRate ?? 8),
        })),
      });
      setResult(res);
    } catch (ex) {
      setErr(ex.message || 'Không thể gửi hóa đơn sang QInvoice TT78.');
    } finally {
      setBusy(false);
    }
  };

  const submitContract = async (e) => {
    e.preventDefault();
    setBusy(true); setErr(''); setResult(null);
    try {
      const res = await callIntegrationApi('/api/v1/integrations/contract/create', 'POST', {
        sourceSystem: profile.label,
        sourceRef: ctForm.sourceRef || `${profile.defaultRefPrefix}-${Date.now().toString().slice(-6)}`,
        title: ctForm.title,
        value: Number(ctForm.value || 0),
        partyBName: ctForm.partyBName,
        partyBTaxCode: ctForm.partyBTaxCode,
        partyBEmail: ctForm.partyBEmail,
        partyBPhone: ctForm.partyBPhone,
        partyBRepresent: ctForm.partyBRepresent,
        body: ctForm.body,
      });
      setResult(res);
    } catch (ex) {
      setErr(ex.message || 'Không thể tạo hợp đồng trên MiniContract.');
    } finally {
      setBusy(false);
    }
  };

  const submitSign = async (e) => {
    e.preventDefault();
    setBusy(true); setErr(''); setResult(null);
    try {
      const res = await callIntegrationApi('/api/v1/integrations/sign/envelope', 'POST', {
        sourceSystem: profile.label,
        sourceRef: signForm.sourceRef || `${profile.defaultRefPrefix}-${Date.now().toString().slice(-6)}`,
        docName: signForm.docName,
        category: signForm.category,
        content: signForm.content,
        signers: signForm.signerName ? [{
          signerName: signForm.signerName,
          signerEmail: signForm.signerEmail,
          roleName: 'Bên ký xác nhận',
          authMethod: signForm.authMethod,
        }] : [],
      });
      setResult(res);
    } catch (ex) {
      setErr(ex.message || 'Không thể gửi hồ sơ ký số sang MiniSign.');
    } finally {
      setBusy(false);
    }
  };

  const searchLoyalty = async () => {
    setBusy(true); setErr('');
    try {
      const list = await callIntegrationApi(`/api/v1/integrations/loyalty/members?q=${encodeURIComponent(loyQuery)}`, 'GET');
      setLoyMembers(Array.isArray(list) ? list.slice(0, 8) : []);
    } catch (ex) {
      setErr(ex.message || 'Không tra cứu được hội viên MiniLoyalty.');
    } finally {
      setBusy(false);
    }
  };

  const submitLoyalty = async (e) => {
    e.preventDefault();
    setBusy(true); setErr(''); setResult(null);
    try {
      const res = await callIntegrationApi('/api/v1/integrations/loyalty/earn', 'POST', {
        sourceSystem: profile.label,
        sourceRef: loyForm.sourceRef || `${profile.defaultRefPrefix}-${Date.now().toString().slice(-6)}`,
        memberId: loyForm.memberId ? Number(loyForm.memberId) : null,
        memberName: loyForm.memberName,
        phone: loyForm.phone,
        email: loyForm.email,
        amount: Number(loyForm.amount || 0),
        note: loyForm.note,
      });
      setResult(res);
    } catch (ex) {
      setErr(ex.message || 'Không thể tích điểm sang MiniLoyalty.');
    } finally {
      setBusy(false);
    }
  };

  const invTotal = invForm.lines.reduce((acc, l) => {
    const amt = Number(l.quantity || 0) * Number(l.unitPrice || 0);
    return acc + amt * (1 + Number(l.vatRate || 0) / 100);
  }, 0);

  return (
    <>
      <style>{INTEGRATIONS_CSS}</style>
      <button
        type="button"
        className="vint-trigger-btn"
        data-testid="vina-shared-integrations-btn"
        title={`Tích hợp dùng chung từ ${profile.label}: ${profile.tabs.map((t) => TAB_META[t].label).join(' · ')}`}
        onClick={() => { setOpen(true); setErr(''); setResult(null); }}
      >
        <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71" />
          <path d="M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71" />
        </svg>
        <span className="vint-trigger-label">Liên kết API</span>
      </button>

      {open && (typeof document !== 'undefined' ? createPortal(
        <div className="vint-backdrop" onClick={(e) => { if (e.target === e.currentTarget) setOpen(false); }}>
          <aside className="vint-drawer" role="dialog" aria-label="Tích hợp hệ thống lõi dùng chung">
            <div className="vint-head">
              <div>
                <h3>Tích hợp Hệ thống lõi dùng chung — {profile.label}</h3>
                <p>Gọi trực tiếp REST API (JWT MiniSSO) sang QInvoice TT78 · MiniContract · MiniSign · MiniLoyalty</p>
              </div>
              <button type="button" className="vint-close" onClick={() => setOpen(false)} aria-label="Đóng">×</button>
            </div>

            <div className="vint-tabs">
              {allowedTabs.map((tid) => (
                <button
                  key={tid}
                  type="button"
                  className={`vint-tab${activeTab === tid ? ' active' : ''}`}
                  onClick={() => { setActiveTab(tid); setErr(''); setResult(null); }}
                >
                  {TAB_META[tid].label}
                </button>
              ))}
            </div>

            <div className="vint-body">
              {err && <div className="vint-alert err">{err}</div>}
              {result?.ok && (
                <div className="vint-alert ok">
                  <div style={{ fontWeight: 700, marginBottom: 4 }}>
                    Thành công — đã đẩy sang {result.targetService}!
                  </div>
                  <div style={{ fontSize: 12.5, marginBottom: 6 }}>
                    {result.invoiceId && <>Số HĐ: <b>{result.series} {result.number ? `#${String(result.number).padStart(8, '0')}` : '(Nháp)'}</b> · Trạng thái: <b>{result.status}</b> {result.authorityCode ? `· Mã CQT: ${result.authorityCode}` : ''}</>}
                    {result.contractId && <>Mã HĐ: <b>{result.contractNo || `#${result.contractId}`}</b> · Giá trị: <b>{Number(result.value || 0).toLocaleString('vi-VN')} ₫</b></>}
                    {result.envelopeId && <>Hồ sơ ký số <b>#{result.envelopeId}</b> · {result.msg}</>}
                    {result.memberId && <>Hội viên <b>{result.memberName || `#${result.memberId}`}</b> · Cộng <b>+{result.points}</b> điểm (Tổng: <b>{result.balance}</b> điểm)</>}
                  </div>
                  {result.warning && <div style={{ fontSize: 12, color: '#92400e', marginBottom: 6 }}>{result.warning}</div>}
                  <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                    {result.viewUrl && (
                      <a href={result.viewUrl} target="_blank" rel="noreferrer" className="vint-btn sm" style={{ textDecoration: 'none' }}>
                        Mở trên {result.targetService} ↗
                      </a>
                    )}
                    {result.pdfUrl && (
                      <a href={result.pdfUrl} target="_blank" rel="noreferrer" className="vint-btn sm ghost" style={{ textDecoration: 'none' }}>
                        Xem bản thể hiện PDF A4 ↗
                      </a>
                    )}
                  </div>
                </div>
              )}

              {activeTab === 'invoice' && (
                <form onSubmit={submitInvoice}>
                  <div className="vint-card" style={{ fontSize: 12.5, color: '#334155' }}>
                    <b>API đích:</b> <code>POST QinvoiceLite/api/invoices</code> (+ ký XAdES-BES &amp; gửi CQT <code>/issue</code>)
                  </div>
                  <div className="vint-grid">
                    <div className="vint-field">
                      <label>Tên khách hàng / Đơn vị mua *</label>
                      <input required value={invForm.buyerName} onChange={(e) => setInvForm({ ...invForm, buyerName: e.target.value })} placeholder="VD: Công ty TNHH Minh Anh" />
                    </div>
                    <div className="vint-field">
                      <label>Mã số thuế (MST)</label>
                      <input value={invForm.buyerTaxCode} onChange={(e) => setInvForm({ ...invForm, buyerTaxCode: e.target.value })} placeholder="0108991234" />
                    </div>
                    <div className="vint-field">
                      <label>Ký hiệu hóa đơn TT78</label>
                      <input value={invForm.series} onChange={(e) => setInvForm({ ...invForm, series: e.target.value })} />
                    </div>
                    <div className="vint-field">
                      <label>Mã chứng từ nguồn ({profile.label})</label>
                      <input value={invForm.sourceRef} onChange={(e) => setInvForm({ ...invForm, sourceRef: e.target.value })} placeholder={`${profile.defaultRefPrefix}-2026-001`} />
                    </div>
                  </div>
                  <div className="vint-field">
                    <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                      <label>Chi tiết hàng hóa / dịch vụ chịu thuế</label>
                      <button type="button" className="vint-btn sm ghost" onClick={() => setInvForm({ ...invForm, lines: [...invForm.lines, { name: '', quantity: 1, unitPrice: 500000, vatRate: 8 }] })}>
                        + Thêm dòng
                      </button>
                    </div>
                    {invForm.lines.map((line, idx) => (
                      <div key={idx} className="vint-line-row">
                        <input required placeholder="Tên hàng hóa / dịch vụ" value={line.name} onChange={(e) => {
                          const next = [...invForm.lines]; next[idx] = { ...line, name: e.target.value }; setInvForm({ ...invForm, lines: next });
                        }} />
                        <input type="number" min="1" step="1" value={line.quantity} onChange={(e) => {
                          const next = [...invForm.lines]; next[idx] = { ...line, quantity: e.target.value }; setInvForm({ ...invForm, lines: next });
                        }} />
                        <input type="number" min="0" step="1000" value={line.unitPrice} onChange={(e) => {
                          const next = [...invForm.lines]; next[idx] = { ...line, unitPrice: e.target.value }; setInvForm({ ...invForm, lines: next });
                        }} />
                        <select value={line.vatRate} onChange={(e) => {
                          const next = [...invForm.lines]; next[idx] = { ...line, vatRate: Number(e.target.value) }; setInvForm({ ...invForm, lines: next });
                        }}>
                          <option value={0}>0%</option>
                          <option value={5}>5%</option>
                          <option value={8}>8%</option>
                          <option value={10}>10%</option>
                        </select>
                        <button type="button" className="vint-close" style={{ width: 28, height: 28 }} disabled={invForm.lines.length <= 1} onClick={() => setInvForm({ ...invForm, lines: invForm.lines.filter((_, i) => i !== idx) })}>×</button>
                      </div>
                    ))}
                    <div style={{ textAlign: 'right', fontSize: 13, fontWeight: 700, color: 'var(--vc-brand)', marginTop: 4 }}>
                      Tổng thanh toán (gồm VAT): {Math.round(invTotal).toLocaleString('vi-VN')} ₫
                    </div>
                  </div>
                  <label style={{ display: 'flex', alignItems: 'center', gap: 8, fontSize: 13, marginBottom: 12, cursor: 'pointer' }}>
                    <input type="checkbox" checked={invForm.autoIssue} onChange={(e) => setInvForm({ ...invForm, autoIssue: e.target.checked })} style={{ width: 'auto' }} />
                    Tự động ký số XAdES-BES &amp; gửi Cơ quan Thuế (CQT) cấp mã ngay
                  </label>
                  <button type="submit" className="vint-btn" disabled={busy}>
                    {busy ? 'Đang gửi sang QInvoice TT78...' : 'Xuất Hóa đơn điện tử TT78'}
                  </button>
                </form>
              )}

              {activeTab === 'contract' && (
                <form onSubmit={submitContract}>
                  <div className="vint-card" style={{ fontSize: 12.5, color: '#334155' }}>
                    <b>API đích:</b> <code>POST MiniContract/api/v1/contracts</code> (tự động ánh xạ Bên A / Bên B &amp; giá trị hợp đồng)
                  </div>
                  <div className="vint-field">
                    <label>Tiêu đề Hợp đồng điện tử *</label>
                    <input required value={ctForm.title} onChange={(e) => setCtForm({ ...ctForm, title: e.target.value })} placeholder={`Hợp đồng cung cấp dịch vụ từ ${profile.label}`} />
                  </div>
                  <div className="vint-grid">
                    <div className="vint-field">
                      <label>Bên B (Khách hàng / Đối tác) *</label>
                      <input required value={ctForm.partyBName} onChange={(e) => setCtForm({ ...ctForm, partyBName: e.target.value })} placeholder="Công ty TNHH Hoàng Gia" />
                    </div>
                    <div className="vint-field">
                      <label>MST Bên B</label>
                      <input value={ctForm.partyBTaxCode} onChange={(e) => setCtForm({ ...ctForm, partyBTaxCode: e.target.value })} placeholder="0312456789" />
                    </div>
                    <div className="vint-field">
                      <label>Email nhận link ký</label>
                      <input type="email" value={ctForm.partyBEmail} onChange={(e) => setCtForm({ ...ctForm, partyBEmail: e.target.value })} placeholder="doitac@company.vn" />
                    </div>
                    <div className="vint-field">
                      <label>Số điện thoại</label>
                      <input value={ctForm.partyBPhone} onChange={(e) => setCtForm({ ...ctForm, partyBPhone: e.target.value })} placeholder="0901234567" />
                    </div>
                    <div className="vint-field">
                      <label>Giá trị hợp đồng (VNĐ)</label>
                      <input type="number" min="0" step="100000" value={ctForm.value} onChange={(e) => setCtForm({ ...ctForm, value: e.target.value })} />
                    </div>
                    <div className="vint-field">
                      <label>Mã tham chiếu ({profile.label})</label>
                      <input value={ctForm.sourceRef} onChange={(e) => setCtForm({ ...ctForm, sourceRef: e.target.value })} placeholder={`${profile.defaultRefPrefix}-CT-001`} />
                    </div>
                  </div>
                  <div className="vint-field">
                    <label>Tóm tắt điều khoản chính</label>
                    <textarea rows={4} value={ctForm.body} onChange={(e) => setCtForm({ ...ctForm, body: e.target.value })} placeholder="Điều 1: Phạm vi cung cấp... Điều 2: Thanh toán & bàn giao..." />
                  </div>
                  <button type="submit" className="vint-btn" disabled={busy}>
                    {busy ? 'Đang khởi tạo trên MiniContract...' : 'Khởi tạo Hợp đồng điện tử'}
                  </button>
                </form>
              )}

              {activeTab === 'sign' && (
                <form onSubmit={submitSign}>
                  <div className="vint-card" style={{ fontSize: 12.5, color: '#334155' }}>
                    <b>API đích:</b> <code>POST MiniSign/api/v1/envelopes</code> (gửi luồng ký số HSM / OTP tập trung)
                  </div>
                  <div className="vint-grid">
                    <div className="vint-field">
                      <label>Tên tài liệu trình ký *</label>
                      <input required value={signForm.docName} onChange={(e) => setSignForm({ ...signForm, docName: e.target.value })} placeholder={`Biên bản bàn giao / Quyết toán ${profile.label}`} />
                    </div>
                    <div className="vint-field">
                      <label>Mã tham chiếu</label>
                      <input value={signForm.sourceRef} onChange={(e) => setSignForm({ ...signForm, sourceRef: e.target.value })} placeholder={`${profile.defaultRefPrefix}-SIGN-001`} />
                    </div>
                    <div className="vint-field">
                      <label>Họ tên người ký</label>
                      <input value={signForm.signerName} onChange={(e) => setSignForm({ ...signForm, signerName: e.target.value })} placeholder="Nguyễn Văn An" />
                    </div>
                    <div className="vint-field">
                      <label>Email người ký</label>
                      <input type="email" value={signForm.signerEmail} onChange={(e) => setSignForm({ ...signForm, signerEmail: e.target.value })} placeholder="nguoiky@company.vn" />
                    </div>
                    <div className="vint-field">
                      <label>Phương thức ký</label>
                      <select value={signForm.authMethod} onChange={(e) => setSignForm({ ...signForm, authMethod: e.target.value })}>
                        <option value="OTP">Ký điện tử OTP + Vẽ tay</option>
                        <option value="HSM">Ký số HSM Cloud (PKCS#7)</option>
                      </select>
                    </div>
                    <div className="vint-field">
                      <label>Phân loại tài liệu</label>
                      <input value={signForm.category} onChange={(e) => setSignForm({ ...signForm, category: e.target.value })} />
                    </div>
                  </div>
                  <div className="vint-field">
                    <label>Nội dung / Tóm tắt hồ sơ ký</label>
                    <textarea rows={4} value={signForm.content} onChange={(e) => setSignForm({ ...signForm, content: e.target.value })} placeholder="Nội dung xác nhận ký số..." />
                  </div>
                  <button type="submit" className="vint-btn" disabled={busy}>
                    {busy ? 'Đang gửi sang MiniSign...' : 'Gửi luồng Ký số MiniSign'}
                  </button>
                </form>
              )}

              {activeTab === 'loyalty' && (
                <div>
                  <div className="vint-card" style={{ fontSize: 12.5, color: '#334155' }}>
                    <b>API đích:</b> <code>GET MiniLoyalty/api/v1/members</code> &amp; <code>POST /api/v1/members/{'{id}'}/earn</code>
                  </div>
                  <div style={{ display: 'flex', gap: 8, marginBottom: 10 }}>
                    <input
                      value={loyQuery}
                      onChange={(e) => setLoyQuery(e.target.value)}
                      placeholder="Tìm hội viên theo SĐT, Email hoặc Tên..."
                      style={{ flex: 1, padding: '8px 10px', borderRadius: 8, border: '1px solid #cbd5e1', fontSize: 13 }}
                    />
                    <button type="button" className="vint-btn sm ghost" onClick={searchLoyalty} disabled={busy}>
                      Tra cứu
                    </button>
                  </div>
                  {loyMembers.length > 0 && (
                    <div className="vint-card" style={{ padding: 8 }}>
                      <div style={{ fontSize: 11.5, fontWeight: 700, color: '#475569', marginBottom: 6 }}>Chọn hội viên (nhấn để điền):</div>
                      <div style={{ display: 'flex', flexDirection: 'column', gap: 4 }}>
                        {loyMembers.map((m) => (
                          <button
                            key={m.id}
                            type="button"
                            className="vint-btn sm ghost"
                            style={{ justifyContent: 'space-between', fontWeight: 500 }}
                            onClick={() => setLoyForm({ ...loyForm, memberId: String(m.id), memberName: m.name || '', phone: m.phone || '', email: m.email || '' })}
                          >
                            <span><b>{m.name}</b> ({m.phone || m.email || m.code})</span>
                            <span>{m.rank || 'Thành viên'} · {Number(m.points || 0).toLocaleString('vi-VN')} điểm</span>
                          </button>
                        ))}
                      </div>
                    </div>
                  )}
                  <form onSubmit={submitLoyalty}>
                    <div className="vint-grid">
                      <div className="vint-field">
                        <label>Tên khách hàng / Hội viên *</label>
                        <input required={!loyForm.memberId} value={loyForm.memberName} onChange={(e) => setLoyForm({ ...loyForm, memberName: e.target.value })} placeholder="Trần Minh Tuấn (tự tạo nếu chưa có)" />
                      </div>
                      <div className="vint-field">
                        <label>Số điện thoại</label>
                        <input value={loyForm.phone} onChange={(e) => setLoyForm({ ...loyForm, phone: e.target.value })} placeholder="0903123456" />
                      </div>
                      <div className="vint-field">
                        <label>Giá trị giao dịch tính điểm (VNĐ) *</label>
                        <input type="number" min="1000" step="10000" required value={loyForm.amount} onChange={(e) => setLoyForm({ ...loyForm, amount: e.target.value })} />
                      </div>
                      <div className="vint-field">
                        <label>Mã đơn / Hóa đơn tham chiếu</label>
                        <input value={loyForm.sourceRef} onChange={(e) => setLoyForm({ ...loyForm, sourceRef: e.target.value })} placeholder={`${profile.defaultRefPrefix}-2026-001`} />
                      </div>
                    </div>
                    <div className="vint-field">
                      <label>Ghi chú tích điểm</label>
                      <input value={loyForm.note} onChange={(e) => setLoyForm({ ...loyForm, note: e.target.value })} placeholder={`Tích điểm giao dịch từ ${profile.label}`} />
                    </div>
                    <button type="submit" className="vint-btn" disabled={busy}>
                      {busy ? 'Đang gửi sang MiniLoyalty...' : 'Cộng điểm Loyalty ngay'}
                    </button>
                  </form>
                </div>
              )}

              {activeTab === 'logs' && (
                <div>
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: 10 }}>
                    <strong style={{ fontSize: 13.5 }}>Chứng từ đã đẩy từ {profile.label} ({logs.length})</strong>
                    <button type="button" className="vint-btn sm ghost" onClick={loadLogs}>Làm mới</button>
                  </div>
                  {logs.length === 0 ? (
                    <div className="vint-card" style={{ color: '#64748b', fontSize: 13 }}>
                      Chưa có giao dịch đẩy liên hệ thống nào trong phiên này.
                    </div>
                  ) : (
                    logs.map((l) => (
                      <div key={l.dispatchId} className="vint-card" style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: 10 }}>
                        <div>
                          <div style={{ fontWeight: 700, fontSize: 13 }}>
                            [{l.targetService}] {l.summary}
                          </div>
                          <div style={{ fontSize: 11.5, color: '#64748b' }}>
                            Trạng thái: <b>{l.status}</b> · Nguồn: {l.sourceRef || l.sourceSystem} · {l.actor}
                          </div>
                        </div>
                        {l.viewUrl && (
                          <a href={l.viewUrl} target="_blank" rel="noreferrer" className="vint-btn sm ghost" style={{ textDecoration: 'none' }}>
                            Mở ↗
                          </a>
                        )}
                      </div>
                    ))
                  )}
                </div>
              )}
            </div>
          </aside>
        </div>,
        document.body
      ) : null)}
    </>
  );
}

export default VinaCrossAppIntegrationsButton;
