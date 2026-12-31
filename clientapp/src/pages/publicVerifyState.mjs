// Public lookup is a single deliberate request, not a certificate or legal proof.
export function publicVerifyPrefill(params) {
  return params.get('code') || params.get('serial') || params.get('hash') || ''
}

export function publicVerifyPayload(mode, query, rsa) {
  if (mode === 'lookup' && typeof query === 'string' && query.trim()) return { query: query.trim() }
  if (mode === 'rsa' && typeof rsa?.serial === 'string' && rsa.serial.trim() &&
      typeof rsa.content === 'string' && typeof rsa.signature === 'string' && rsa.signature.trim()) {
    // Preserve signed content exactly, including whitespace or the empty string.
    return { serial: rsa.serial, content: rsa.content, signature: rsa.signature }
  }
  return null
}

export function createPublicVerifyFlow() {
  let revision = 0
  let pending = null
  return {
    invalidate() { ++revision },
    capture(owner) { return { revision, owner } },
    current(ticket, owner) { return !!ticket && ticket.revision === revision && ticket.owner === owner },
    begin(owner) {
      if (pending) return null
      pending = { revision: ++revision, owner }
      return pending
    },
    finish(ticket) { if (pending === ticket) pending = null }
  }
}

const reason = Object.freeze({
  VALID: 'Máy chủ trả về kết quả đạt kiểm tra.',
  NOT_FOUND: 'Máy chủ không tìm thấy bản ghi phù hợp.',
  INVALID_FORMAT: 'Máy chủ báo chữ ký sai định dạng.',
  TAMPERED: 'Máy chủ báo phép kiểm tra chữ ký không khớp.',
  REVOKED: 'Máy chủ báo chứng thư đã thu hồi.',
  EXPIRED: 'Máy chủ báo chứng thư hết hạn.',
  SUSPENDED: 'Máy chủ báo chứng thư đang tạm đình chỉ.',
  DECLINED: 'Máy chủ báo hồ sơ bị từ chối.',
  EXPIRED_SLA: 'Máy chủ báo hồ sơ quá hạn trình ký.'
})
const unknown = () => ({ kind: 'unknown', title: 'Chưa xác định', detail: 'Phản hồi chưa đủ để đối chiếu yêu cầu hiện tại.' })
const same = (a,b) => typeof a === 'string' && typeof b === 'string' && a.length > 0 && a.toLowerCase() === b.toLowerCase()

export function publicVerifyResult(data, payload) {
  if (!data || typeof data.valid !== 'boolean' || typeof data.verdictCode !== 'string' || !Object.hasOwn(reason,data.verdictCode) ||
      (data.valid !== (data.verdictCode === 'VALID'))) return unknown()
  const q = payload?.query || payload?.serial?.trim()
  if (!q) return unknown()
  const cert = same(data.certificate?.serial,q) || same(data.serial,q)
  if (typeof data.certificate?.serial === 'string' && typeof data.serial === 'string' && !same(data.certificate.serial,data.serial)) return unknown()
  const logs = Array.isArray(data.matchedLogs) ? data.matchedLogs : []
  const match = payload.serial !== undefined ? cert : /^[0-9a-f]{64}$/i.test(q)
    ? same(data.matchedEnvelope?.contentHash,q) || logs.some(l => same(l?.hash,q))
    : /^HS-/i.test(q) ? same(data.matchedEnvelope?.code,q) : cert
  if (data.verdictCode === 'NOT_FOUND') {
    if (match || data.matchedEnvelope || data.certificate || logs.length) return unknown()
    return { kind: 'missing', title: 'Không tìm thấy bản ghi', detail: reason.NOT_FOUND }
  }
  if (!match) return unknown()
  // Intentionally do not expose raw unscoped names, emails, server messages, seal URLs or signature material.
  return { kind: data.valid ? 'recorded' : 'review', title: data.valid ? 'Có phản hồi đối chiếu' : 'Cần kiểm tra lại', detail: reason[data.verdictCode] }
}
