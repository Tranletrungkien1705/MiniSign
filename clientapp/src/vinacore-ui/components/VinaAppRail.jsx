import React from 'react';

export const VINACORE_RAIL_APPS = [
  { key: 'SSO', label: 'Tổ chức & User · MiniSSO', short: 'SSO', url: 'https://minisso.onrender.com', orgUrl: 'https://minisso.onrender.com/org-chart' },
  { key: 'CSKH', label: 'CSKH & eTicket · MiniCSKH', short: 'CS', url: 'https://minicskh-4pir.onrender.com' },
  { key: 'DMS', label: 'Bán xe & Đại lý · MiniDMS', short: 'DMS', url: 'https://minidms-tk.onrender.com' },
  { key: 'SERVICE', label: 'Dịch vụ Xưởng · MiniService', short: 'SV', url: 'https://miniservice-hytf.onrender.com' },
  { key: 'WMS', label: 'Kho vận · MiniWMS', short: 'WMS', url: 'https://miniwms.onrender.com' },
  { key: 'PARTS', label: 'Phụ tùng · MiniParts', short: 'PT', url: 'https://miniparts.onrender.com' },
  { key: 'INVOICE', label: 'Hóa đơn TT78 · QinvoiceLite', short: 'HĐ', url: 'https://qinvoicelite.onrender.com' },
  { key: 'CONTRACT', label: 'Hợp đồng · MiniContract', short: 'C', url: 'https://minicontract-512u.onrender.com' },
  { key: 'FORM', label: 'Phê duyệt · MiniForm', short: 'PD', url: 'https://miniform.onrender.com' },
  { key: 'DROPSHIP', label: 'Dropship · DropshipOpsVN', short: 'DS', url: 'https://dropshipopsvn.onrender.com' }
];

/**
 * Thanh App Rail dọc chuẩn SkyCS (58px, xanh đậm #00703c) dùng chung toàn hệ sinh thái VinaCore.
 */
export function VinaAppRail({
  activeKey = '',
  userInitial = 'U',
  userAvatarUrl = '',
  companyLogoUrl = '',
  companyName = 'VinaCore Enterprise',
  onAvatarClick = null,
}) {
  const [avatarErr, setAvatarErr] = React.useState(false);
  const [logoErr, setLogoErr] = React.useState(false);

  return (
    <aside className="vc-skycs-rail" aria-label="Chuyển nhanh giữa các hệ thống VinaCore">
      <div className="vc-skycs-rail-apps">
        <a
          className="vc-skycs-rail-logo"
          href="https://minisso.onrender.com/portal"
          title={`${companyName} · Cổng 39 Ứng dụng`}
          aria-label={companyName}
        >
          {companyLogoUrl && !logoErr ? (
            <img
              src={companyLogoUrl}
              alt={companyName}
              style={{ width: 34, height: 34, borderRadius: 8, objectFit: 'cover', background: '#fff' }}
              onError={() => setLogoErr(true)}
            />
          ) : (
            <span className="vc-skycs-rail-logo-badge">VC</span>
          )}
        </a>
        {VINACORE_RAIL_APPS.map((app) => {
          const isCurrent = String(activeKey).toUpperCase() === app.key;
          if (isCurrent) {
            return (
              <span key={app.key} className="vc-skycs-rail-btn active" title={app.label} aria-current="page">
                {app.short}
              </span>
            );
          }
          return (
            <a key={app.key} className="vc-skycs-rail-btn" href={app.url} title={app.label} aria-label={app.label}>
              {app.short}
            </a>
          );
        })}
      </div>
      <div className="vc-skycs-rail-foot">
        <a
          className="vc-skycs-rail-btn"
          href="https://minisso.onrender.com/org-chart"
          title="Sơ đồ Tổ chức & Logo Công ty (MiniSSO)"
          aria-label="Sơ đồ Tổ chức & Quản lý User"
        >
          TC
        </a>
        {onAvatarClick ? (
          <button type="button" className="vc-skycs-rail-avatar" onClick={onAvatarClick} title="Hồ sơ & Ảnh đại diện (MiniSSO)">
            {userAvatarUrl && !avatarErr ? (
              <img
                src={userAvatarUrl}
                alt={userInitial}
                style={{ width: '100%', height: '100%', borderRadius: '50%', objectFit: 'cover' }}
                onError={() => setAvatarErr(true)}
              />
            ) : userInitial}
          </button>
        ) : (
          <a className="vc-skycs-rail-avatar" href="https://minisso.onrender.com/users" title="Hồ sơ & Ảnh đại diện (MiniSSO)">
            {userAvatarUrl && !avatarErr ? (
              <img
                src={userAvatarUrl}
                alt={userInitial}
                style={{ width: '100%', height: '100%', borderRadius: '50%', objectFit: 'cover' }}
                onError={() => setAvatarErr(true)}
              />
            ) : userInitial}
          </a>
        )}
      </div>
    </aside>
  );
}
