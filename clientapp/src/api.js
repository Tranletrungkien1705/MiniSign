import { openVinaPdfPreview } from './vinacore-ui/index.js'

const base = '/api/v1'

async function req(path, opts = {}) {
  const res = await fetch(base + path, {
    headers: { 'Content-Type': 'application/json' },
    credentials: 'same-origin',
    ...opts,
    body: opts.body !== undefined ? JSON.stringify(opts.body) : undefined
  })
  const text = await res.text()
  let data = null
  try { data = text ? JSON.parse(text) : null } catch { data = { error: text } }
  if (!res.ok) throw Object.assign(new Error(data?.error || data?.msg || `Lỗi HTTP ${res.status}`), { status: res.status })
  return { data, cache: res.headers.get('X-Cache') }
}

export async function previewPdfFile(url, opts = {}, fallbackName = 'document.pdf', title = 'Xem trước tài liệu PDF') {
  const headers = {}
  if (opts.body !== undefined) headers['Content-Type'] = 'application/json'
  const res = await fetch(url, {
    credentials: 'same-origin',
    method: opts.method || 'GET',
    headers,
    body: opts.body !== undefined ? JSON.stringify(opts.body) : undefined
  })
  if (!res.ok) {
    let msg = `Lỗi xuất PDF HTTP ${res.status}`
    try {
      const data = await res.json()
      msg = data?.error || data?.message || msg
    } catch { /* ignore */ }
    throw new Error(msg)
  }
  const blob = await res.blob()
  const cd = res.headers.get('Content-Disposition') || ''
  const match = cd.match(/filename\*=UTF-8''([^;]+)|filename="?([^";]+)"?/i)
  const fileName = decodeURIComponent(match?.[1] || match?.[2] || fallbackName)
  openVinaPdfPreview(blob, title || fileName, fileName)
}

export async function downloadFile(url, opts = {}, fallbackName = 'export.bin') {
  const headers = {}
  if (opts.body !== undefined) headers['Content-Type'] = 'application/json'
  const res = await fetch(url, {
    credentials: 'same-origin',
    method: opts.method || 'GET',
    headers,
    body: opts.body !== undefined ? JSON.stringify(opts.body) : undefined
  })
  if (!res.ok) {
    let msg = `Lỗi xuất tệp HTTP ${res.status}`
    try {
      const data = await res.json()
      msg = data?.error || data?.message || msg
    } catch { /* ignore */ }
    throw new Error(msg)
  }
  const blob = await res.blob()
  const cd = res.headers.get('Content-Disposition') || ''
  const match = cd.match(/filename\*=UTF-8''([^;]+)|filename="?([^";]+)"?/i)
  const fileName = decodeURIComponent(match?.[1] || match?.[2] || fallbackName)
  const objUrl = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = objUrl
  a.download = fileName
  document.body.appendChild(a)
  a.click()
  a.remove()
  setTimeout(() => URL.revokeObjectURL(objUrl), 1500)
}

const qs = (obj) => {
  const sp = new URLSearchParams()
  Object.entries(obj || {}).forEach(([k, v]) => {
    if (v !== undefined && v !== null && v !== '') sp.set(k, String(v))
  })
  const s = sp.toString()
  return s ? `?${s}` : ''
}

export const api = {
  dashboard: () => req('/dashboard'),

  // Certificates & Expiry/Revocation Monitor
  certs: (p) => req(`/certs${qs(p)}`),
  certMonitor: () => req('/certs/monitor'),
  createCert: (b) => req('/certs', { method: 'POST', body: b }),
  updateCert: (id, b) => req(`/certs/${id}`, { method: 'PUT', body: b }),
  deleteCert: (id) => req(`/certs/${id}`, { method: 'DELETE' }),
  revoke: (id, b) => req(`/certs/${id}/revoke`, { method: 'POST', body: b || {} }),
  renewCert: (id, years = 1) => req(`/certs/${id}/renew`, { method: 'POST', body: { years } }),

  // Sign & Public Verification
  sign: (b) => req('/sign', { method: 'POST', body: b }),
  verify: (b) => req('/verify', { method: 'POST', body: b }),
  verifyPublic: (b, opts = {}) => req('/public/verify', { method: 'POST', body: b, ...(opts.noReplay === true ? { _vcRefreshRetried: true, redirect: 'error' } : {}) }),
  qrSvgUrl: (text) => `${base}/public/qr.svg?text=${encodeURIComponent(text || 'MINISIGN')}`,
  signlogs: (p) => req(typeof p === 'number' ? `/signlogs?certId=${p}` : `/signlogs${qs(p)}`),

  // Envelopes & Bulk Signing & Routing Order / Visual Fields / Templates
  envelopes: (p) => req(`/envelopes${qs(p)}`),
  envelope: (id) => req(`/envelopes/${id}`),
  createEnvelope: (b) => req('/envelopes', { method: 'POST', body: b }),
  updateEnvelope: (id, b) => req(`/envelopes/${id}`, { method: 'PUT', body: b }),
  deleteEnvelope: (id) => req(`/envelopes/${id}`, { method: 'DELETE' }),
  publishEnvelope: (id) => req(`/envelopes/${id}/publish`, { method: 'POST' }),
  remindEnvelope: (id) => req(`/envelopes/${id}/remind`, { method: 'POST' }),
  remindPending: (id, b) => req(`/envelopes/${id}/remind-pending`, { method: 'POST', body: b || {} }),
  envelopeReminders: (id) => req(`/envelopes/${id}/reminders`),
  getRoutingOrder: (id) => req(`/envelopes/${id}/routing-order`),
  updateRoutingOrder: (id, b) => req(`/envelopes/${id}/routing-order`, { method: 'PUT', body: b }),
  getEnvelopeFields: (id) => req(`/envelopes/${id}/fields`),
  saveEnvelopeFields: (id, b) => req(`/envelopes/${id}/fields`, { method: 'PUT', body: b }),
  templates: () => req('/templates'),
  createTemplate: (b) => req('/templates', { method: 'POST', body: b }),
  bulkSendTemplate: (id, b) => req(`/templates/${id}/bulk-send`, { method: 'POST', body: b }),
  bulkBatches: () => req('/templates/bulk-batches'),
  expireOverdue: () => req('/envelopes/expire-overdue', { method: 'POST' }),
  bulkSign: (b) => req('/envelopes/bulk-sign', { method: 'POST', body: b }),
  sendEnvelopeOtp: (id, signerId) => req(`/envelopes/${id}/signers/${signerId}/send-otp`, { method: 'POST' }),
  signEnvelopeStep: (id, signerId, body) => req(`/envelopes/${id}/signers/${signerId}/sign`, { method: 'POST', body: typeof body === 'string' ? { otp: body } : body }),
  rejectEnvelopeStep: (id, signerId, reason) => req(`/envelopes/${id}/signers/${signerId}/reject`, { method: 'POST', body: { reason } }),

  // Signer Contacts Master
  contacts: (p) => req(`/contacts${qs(p)}`),
  createContact: (b) => req('/contacts', { method: 'POST', body: b }),
  updateContact: (id, b) => req(`/contacts/${id}`, { method: 'PUT', body: b }),
  deleteContact: (id) => req(`/contacts/${id}`, { method: 'DELETE' }),

  mediaBundle: (scope) => req(`/media-bundles${qs({ scope })}`),
  saveMediaBundle: (body) => req('/media-bundles', { method: 'PUT', body }),
  // Tổ chức
  orgs: (p) => req(`/orgs${qs(p)}`),
  createOrg: (b) => req('/orgs', { method: 'POST', body: b }),
  updateOrg: (id, b) => req(`/orgs/${id}`, { method: 'PUT', body: b }),
  deleteOrg: (id) => req(`/orgs/${id}`, { method: 'DELETE' }),
  switchOrg: (id) => req(`/orgs/${id}/switch`, { method: 'POST' }),
  rotateOrgKey: (id) => req(`/orgs/${id}/rotate-key`, { method: 'POST' }),

  // SLA BI Reports & Exports
  signBi: () => req('/reports/sign-bi'),
  exportExcel: () => downloadFile(`${base}/export/sign.xlsx`, {}, 'minisign-bao-cao-ky-so.xlsx'),
  exportPdf: () => previewPdfFile(`${base}/export/sign.pdf`, {}, 'minisign-ha-tang-ky-so.pdf', 'Báo cáo Hạ tầng Ký số & PKI'),
  exportEnvelopeCertificatePdf: (id) => previewPdfFile(`${base}/export/envelopes/${id}/certificate.pdf`, {}, `chung-nhan-ky-so-${id}.pdf`, `Chứng nhận Ký số Hồ sơ #${id}`),
  exportBiExcel: () => downloadFile(`${base}/export/bi.xlsx`, {}, 'minisign-sla-bi.xlsx'),
  exportBiPdf: () => previewPdfFile(`${base}/export/bi.pdf`, {}, 'minisign-sla-bi.pdf', 'Báo cáo Hiệu suất Ký số SLA BI'),
  exportVerifyReportPdf: (p) => previewPdfFile(`${base}/export/verify-report.pdf${qs(p)}`, {}, 'minisign-xac-thuc.pdf', 'Phiếu Xác thực Chứng thư số / Hồ sơ'),
  exportSignGateExcel: () => downloadFile(`${base}/export/signgate.xlsx`, {}, 'minisign-signgate.xlsx'),
  exportSignGatePdf: () => previewPdfFile(`${base}/export/signgate.pdf`, {}, 'minisign-signgate.pdf', 'Báo cáo SignGate Gateway & TSA'),
  exportUsbTokenExcel: () => downloadFile(`${base}/export/usb-token.xlsx`, {}, 'minisign-usb-token.xlsx'),
  exportUsbTokenPdf: () => previewPdfFile(`${base}/export/usb-token.pdf`, {}, 'minisign-usb-token.pdf', 'Báo cáo Phiên ký USB Token'),
  exportTableExcel: (payload) => downloadFile(`${base}/export/table.xlsx`, { method: 'POST', body: payload }, payload?.fileName || 'minisign-table.xlsx'),
  exportTablePdf: (payload) => previewPdfFile(`${base}/export/table.pdf`, { method: 'POST', body: payload }, payload?.fileName || 'minisign-table.pdf', payload?.title || 'Xem trước tài liệu PDF'),

  // SignGate Gateway APIs
  signgateOverview: () => req('/signgate/overview'),
  signgateChannels: () => req('/signgate/channels'),
  signgateVerifyBatch: (b) => req('/signgate/verify-batch', { method: 'POST', body: b }),
  signgateTsaTimestampList: (p) => req(`/signgate/tsa-timestamp${qs(p)}`),
  signgateTsaTimestampCreate: (b) => req('/signgate/tsa-timestamp', { method: 'POST', body: b }),
  networkGenProvisions: () => req('/network-gen/provisions'),
  networkGenProvision: (b) => req('/network-gen/provision', { method: 'POST', body: b }),
  signgateVaults: (p) => req(`/signgate/vaults${qs(p)}`),
  upsertSigngateVault: (b) => req('/signgate/vaults', { method: 'POST', body: b }),
  deleteSigngateVault: (id) => req(`/signgate/vaults/${id}`, { method: 'DELETE' }),
  signgateRequests: (p) => req(`/signgate/requests${qs(p)}`),
  createSigngateRequest: (b) => req('/signgate/requests', { method: 'POST', body: b }),
  signSigngateRequest: (id, b) => req(`/signgate/requests/${id}/sign`, { method: 'POST', body: b || {} }),
  signgateRemoteHashSign: (b) => req('/signgate/remote-hash-sign', { method: 'POST', body: b }),
  signgateTsaStamps: (p) => req(`/signgate/tsa/stamps${qs(p)}`),
  signgateTsaStamp: (b) => req('/signgate/tsa/stamp', { method: 'POST', body: b }),
  signgateCrlChecks: (p) => req(`/signgate/crl-ocsp/checks${qs(p)}`),
  signgateVerifyCrl: (b) => req('/signgate/crl-ocsp/verify', { method: 'POST', body: b }),
  signgateAuditLedger: (p) => req(`/signgate/audit-ledger${qs(p)}`),
  signgateWebhooks: (p) => req(`/signgate/webhooks${qs(p)}`),
  createSigngateWebhook: (b) => req('/signgate/webhooks', { method: 'POST', body: b }),
  dispatchSigngateWebhook: (id) => req(`/signgate/webhooks/${id}/dispatch`, { method: 'POST' }),

  // USB Token PKCS#11 Bridge Protocol
  usbBridgeSpec: () => req('/usb-token/bridge-spec'),
  usbCheckApp: (b) => req('/usb-token/check-app', { method: 'POST', body: b || {} }),
  usbReadCert: (b) => req('/usb-token/read-cert', { method: 'POST', body: b || {} }),
  usbPrepareHash: (b) => req('/usb-token/prepare-hash', { method: 'POST', body: b }),
  usbPrepareDigest: (b) => req('/usb-token/prepare-digest', { method: 'POST', body: b }),
  usbFinalizeSignature: (b) => req('/usb-token/finalize-signature', { method: 'POST', body: b }),
  usbSessions: (p) => req(`/usb-token/sessions${qs(p)}`)
}

export const exportUrls = {
  excel: `${base}/export/sign.xlsx`,
  pdf: `${base}/export/sign.pdf`,
  envelopeCertificate: (id) => `${base}/export/envelopes/${id}/certificate.pdf`,
  biExcel: `${base}/export/bi.xlsx`,
  biPdf: `${base}/export/bi.pdf`
}

export const fmtDate = (s) => s ? new Date(s).toLocaleDateString('vi-VN') : '—'
export const fmtDateTime = (s) => s ? new Date(s).toLocaleString('vi-VN') : '—'
export const fmtNum = (n) => Number(n || 0).toLocaleString('vi-VN', { maximumFractionDigits: 1 })
