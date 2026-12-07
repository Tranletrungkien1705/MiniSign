const base = '/api/v1'

async function req(path, opts = {}) {
  const res = await fetch(base + path, {
    headers: { 'Content-Type': 'application/json' },
    credentials: 'same-origin',
    ...opts,
    body: opts.body ? JSON.stringify(opts.body) : undefined
  })
  const text = await res.text()
  let data = null
  try { data = text ? JSON.parse(text) : null } catch { data = { error: text } }
  if (!res.ok) throw new Error(data?.error || `Lỗi ${res.status}`)
  return { data, cache: res.headers.get('X-Cache') }
}

export const api = {
  dashboard: () => req('/dashboard'),
  certs: () => req('/certs'),
  createCert: (b) => req('/certs', { method: 'POST', body: b }),
  revoke: (id) => req(`/certs/${id}/revoke`, { method: 'POST' }),
  sign: (b) => req('/sign', { method: 'POST', body: b }),
  verify: (b) => req('/verify', { method: 'POST', body: b }),
  signlogs: (certId) => req(`/signlogs${certId ? `?certId=${certId}` : ''}`),
  envelopes: () => req('/envelopes'),
  envelope: (id) => req(`/envelopes/${id}`),
  createEnvelope: (b) => req('/envelopes', { method: 'POST', body: b }),
  sendEnvelopeOtp: (id, signerId) => req(`/envelopes/${id}/signers/${signerId}/send-otp`, { method: 'POST' }),
  signEnvelopeStep: (id, signerId, otp) => req(`/envelopes/${id}/signers/${signerId}/sign`, { method: 'POST', body: { otp } }),
  rejectEnvelopeStep: (id, signerId, reason) => req(`/envelopes/${id}/signers/${signerId}/reject`, { method: 'POST', body: { reason } })
}

export const exportUrls = {
  excel: `${base}/export/sign.xlsx`,
  pdf: `${base}/export/sign.pdf`,
  envelopeCertificate: (id) => `${base}/export/envelopes/${id}/certificate.pdf`
}

export const fmtDate = (s) => s ? new Date(s).toLocaleDateString('vi-VN') : '—'
export const fmtDateTime = (s) => s ? new Date(s).toLocaleString('vi-VN') : '—'
