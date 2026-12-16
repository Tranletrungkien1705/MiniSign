// Nguồn duy nhất cho SSO_AUTHORITY phía FE (không hard-code host onrender.com).
// Thứ tự: giá trị lấy từ /api/auth/session (setSsoAuthority) -> sessionStorage -> VITE_SSO_AUTHORITY -> cùng origin (khi chạy trên chính MiniSSO).
const KEY = 'vc_sso_authority_v1';
const EVT = 'vc-sso-authority-changed';

const clean = (v) => String(v || '').trim().replace(/\/+$/, '');

export function isOnSsoHost() {
  if (typeof window === 'undefined') return false;
  const h = window.location.hostname;
  return h.includes('minisso') || ((h === '127.0.0.1' || h === 'localhost') && window.location.port === '5099');
}

export function getSsoAuthority() {
  if (typeof window === 'undefined') return '';
  if (window.__VC_SSO_AUTHORITY__) return clean(window.__VC_SSO_AUTHORITY__);
  try {
    const saved = window.sessionStorage.getItem(KEY);
    if (saved) return clean(saved);
  } catch {}
  let envVal = '';
  try { envVal = clean(import.meta.env?.VITE_SSO_AUTHORITY); } catch {}
  if (envVal) return envVal;
  return isOnSsoHost() ? window.location.origin : '';
}

export function setSsoAuthority(value) {
  const v = clean(value);
  if (!v || typeof window === 'undefined') return;
  if (window.__VC_SSO_AUTHORITY__ === v) return;
  window.__VC_SSO_AUTHORITY__ = v;
  try { window.sessionStorage.setItem(KEY, v); } catch {}
  window.dispatchEvent(new Event(EVT));
}

export function onSsoAuthorityChange(fn) {
  window.addEventListener(EVT, fn);
  return () => window.removeEventListener(EVT, fn);
}

export function ssoUrl(path = '') {
  const base = getSsoAuthority();
  return `${base}${path}`;
}

export function envSsoAuthority() {
  return getSsoAuthority();
}
