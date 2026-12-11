import React, { useRef, useState } from 'react';

export const VINACORE_CONSENT_POLICY_VERSION = '2026.1';

export function validateVinaConsentState(consentProfileAndLogin) {
  if (!consentProfileAndLogin) {
    return {
      valid: false,
      message:
        'Bạn cần tích xác nhận đồng ý lưu trữ thông tin cá nhân bắt buộc (Mức 1 theo NĐ 13/2023/NĐ-CP) trước khi tiếp tục.'
    };
  }
  return { valid: true, message: null };
}

export async function submitVinaConsent(apiBase = '', payload) {
  const check = validateVinaConsentState(payload?.consentProfileAndLogin);
  if (!check.valid) {
    throw new Error(check.message);
  }
  const res = await fetch(`${apiBase}/api/v1/consent/accept`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    credentials: 'include',
    body: JSON.stringify(payload)
  });
  if (!res.ok) {
    const err = await res.json().catch(() => ({}));
    throw new Error(err.message || 'Không thể lưu xác nhận đồng thuận NĐ 13/2023.');
  }
  return res.json();
}

export function VinaConsentCheckbox({
  consentProfileAndLogin = false,
  consentPreferencesAndAiHistory = false,
  onChangeTier1,
  onChangeTier2,
  onChange,
  showError = false,
  policyVersion = VINACORE_CONSENT_POLICY_VERSION,
  disabled = false
}) {
  const [policyModalOpen, setPolicyModalOpen] = useState(false);
  const downOnBackdrop = useRef(false);

  const handleTier1 = (checked) => {
    onChangeTier1?.(checked);
    onChange?.({
      consentProfileAndLogin: checked,
      consentPreferencesAndAiHistory
    });
  };

  const handleTier2 = (checked) => {
    onChangeTier2?.(checked);
    onChange?.({
      consentProfileAndLogin,
      consentPreferencesAndAiHistory: checked
    });
  };

  return (
    <div className={`vc-consent-box ${showError && !consentProfileAndLogin ? 'vc-consent-error' : ''}`}>
      <label className="vc-consent-row">
        <input
          type="checkbox"
          checked={Boolean(consentProfileAndLogin)}
          onChange={(e) => handleTier1(e.target.checked)}
          disabled={disabled}
          required
          aria-required="true"
        />
        <span>
          <span className="vc-consent-badge vc-consent-badge-req">Bắt buộc · Mức 1</span>
          Tôi đồng ý cho hệ thống lưu trữ và sử dụng thông tin cá nhân (Họ tên, Email, Số điện thoại, Vai trò công việc và thông tin phiên đăng nhập) để khởi tạo tài khoản, xác thực đăng nhập một lần (SSO) và phục vụ vận hành nghiệp vụ theo{' '}
          <strong>Nghị định 13/2023/NĐ-CP</strong>.
        </span>
      </label>

      <label className="vc-consent-row">
        <input
          type="checkbox"
          checked={Boolean(consentPreferencesAndAiHistory)}
          onChange={(e) => handleTier2(e.target.checked)}
          disabled={disabled}
        />
        <span>
          <span className="vc-consent-badge vc-consent-badge-opt">Tùy chọn · Mức 2</span>
          Cho phép ghi nhớ tùy chỉnh giao diện (ngôn ngữ, bộ lọc, chế độ hiển thị) và lịch sử hội thoại trợ lý AI Copilot theo tài khoản của tôi.
        </span>
      </label>

      {showError && !consentProfileAndLogin ? (
        <div role="alert" style={{ color: '#b91c1c', fontSize: '12.5px', fontWeight: 600 }}>
          Vui lòng tích đồng ý Mức 1 trước khi Đăng ký / Tiếp tục.
        </div>
      ) : null}

      <button
        type="button"
        className="vc-consent-policy-link"
        onClick={() => setPolicyModalOpen(true)}
      >
        Xem chi tiết Chính sách Lưu trữ Dữ liệu (v{policyVersion})
      </button>

      {policyModalOpen ? (
        <div
          className="vc-modal-backdrop"
          role="dialog"
          aria-modal="true"
          aria-label="Chính sách Bảo vệ Dữ liệu Cá nhân NĐ 13/2023"
          onMouseDown={(e) => { downOnBackdrop.current = e.target === e.currentTarget; }}
          onClick={(e) => {
            if (downOnBackdrop.current && e.target === e.currentTarget) setPolicyModalOpen(false);
            downOnBackdrop.current = false;
          }}
        >
          <div className="vc-modal" onClick={(e) => e.stopPropagation()}>
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '12px' }}>
              <h3 style={{ margin: 0, fontSize: '17px', color: '#0f172a' }}>
                Chính sách Bảo vệ Dữ liệu Cá nhân (v{policyVersion})
              </h3>
              <button
                type="button"
                className="vc-btn"
                onMouseDown={(e) => { downOnBackdrop.current = e.target === e.currentTarget; }}
          onClick={(e) => {
            if (downOnBackdrop.current && e.target === e.currentTarget) setPolicyModalOpen(false);
            downOnBackdrop.current = false;
          }}
                aria-label="Đóng chính sách"
              >
                Đóng
              </button>
            </div>
            <div style={{ fontSize: '13.5px', lineHeight: 1.55, color: '#334155', display: 'grid', gap: '10px' }}>
              <p style={{ margin: 0 }}>
                <strong>Căn cứ pháp lý:</strong> Nghị định 13/2023/NĐ-CP về Bảo vệ dữ liệu cá nhân.
              </p>
              <div>
                <strong>1. Dữ liệu được thu thập & lưu trữ:</strong>
                <ul style={{ margin: '4px 0 0 18px', padding: 0 }}>
                  <li>Họ và tên, Email, Số điện thoại công việc, Vai trò & Đơn vị trực thuộc.</li>
                  <li>Nhật ký xác thực phiên (thời điểm UTC, địa chỉ IP, User-Agent).</li>
                  <li>Tùy chọn giao diện & lịch sử hội thoại Copilot (chỉ lưu khi người dùng bật Mức 2).</li>
                </ul>
              </div>
              <div>
                <strong>2. Thời hạn lưu trữ:</strong> Trong suốt thời gian tài khoản hoạt động và tối đa 12 tháng sau khi nhận yêu cầu hủy/xóa trừ trường hợp pháp luật kế toán - thuế yêu cầu lưu giữ chứng từ.
              </div>
              <div>
                <strong>3. Quyền của chủ thể dữ liệu:</strong> Bạn có thể xem lại trạng thái đồng thuận, xuất bản sao dữ liệu cá nhân (<code>/api/v1/consent/export</code>), hoặc tắt Mức 2 / rút lại đồng thuận bất cứ lúc nào.
              </div>
            </div>
          </div>
        </div>
      ) : null}
    </div>
  );
}
