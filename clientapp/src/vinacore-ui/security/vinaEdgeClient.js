/**
 * VinaCore High-Speed Browser Edge Key-K Client (Web Crypto AES-256-GCM)
 *
 * - Performs POST /edge/handshake once per ~100s (cached in memory, single-flight deduped).
 * - Encrypts JSON payloads with AES-256-GCM + AAD = METHOD|UPSTREAM_PATH|EPOCH|SID.
 * - Decrypts Edge-encrypted JSON responses transparently back into standard Response objects.
 * - Automatically falls back to plaintext fetch() when running directly on localhost or *.onrender.com
 *   or when no Cloudflare Edge Gateway handshake endpoint is present.
 */

const TEXT_ENCODER = new TextEncoder();
const TEXT_DECODER = new TextDecoder();
const SESSION_CACHE_MS = 100_000;
const FALLBACK_COOLDOWN_MS = 60_000;

const sessionCache = new Map();
const inflightHandshakes = new Map();
let edgeUnavailableUntilMs = 0;

function toBase64(bytes) {
  const arr = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  let bin = '';
  const chunk = 0x8000;
  for (let i = 0; i < arr.length; i += chunk) {
    bin += String.fromCharCode(...arr.subarray(i, i + chunk));
  }
  return btoa(bin);
}

function fromBase64(str) {
  const clean = String(str || '').trim().replace(/-/g, '+').replace(/_/g, '/');
  const pad = (4 - (clean.length % 4)) % 4;
  const bin = atob(clean + '='.repeat(pad));
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) {
    out[i] = bin.charCodeAt(i);
  }
  return out;
}

export function extractUpstreamPath(requestUrl, opts = {}) {
  if (opts.upstreamPath) return opts.upstreamPath;

  const baseOrigin = typeof window !== 'undefined' && window.location?.origin
    ? window.location.origin
    : 'https://edge.vinacore.pages.dev';

  const parsed = new URL(String(requestUrl), baseOrigin);
  let pathname = parsed.pathname || '/';

  if (opts.edgePrefix && pathname.startsWith(opts.edgePrefix + '/')) {
    pathname = pathname.slice(opts.edgePrefix.length);
  } else {
    const apiIdx = pathname.indexOf('/api/');
    if (apiIdx > 0) {
      pathname = pathname.slice(apiIdx);
    }
  }

  return pathname.startsWith('/') ? pathname : `/${pathname}`;
}

export function isDirectOriginEnvironment(requestUrl, opts = {}) {
  if (opts.forceEdgeCrypto === true) return false;
  if (opts.disableEdgeCrypto === true) return true;

  try {
    const baseOrigin = typeof window !== 'undefined' && window.location?.origin
      ? window.location.origin
      : 'https://localhost';
    const targetUrl = new URL(String(requestUrl), baseOrigin);
    const host = (opts.edgeBaseUrl ? new URL(opts.edgeBaseUrl).hostname : targetUrl.hostname).toLowerCase();
    return host === 'localhost' || host === '127.0.0.1' || host.endsWith('.onrender.com');
  } catch {
    return true;
  }
}

export async function handshakeEdgeSession(edgeBaseUrl = '', fetchImpl = fetch) {
  const base = String(edgeBaseUrl || '').replace(/\/+$/, '');
  const cacheKey = base || '__same_origin__';
  const nowMs = Date.now();

  const existing = sessionCache.get(cacheKey);
  if (existing && existing.expiresAtMs > nowMs) {
    return existing;
  }

  if (inflightHandshakes.has(cacheKey)) {
    return inflightHandshakes.get(cacheKey);
  }

  const p = (async () => {
    const res = await fetchImpl(`${base}/edge/handshake`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
    });

    if (!res.ok) {
      const err = new Error(`EDGE_HANDSHAKE_FAILED_${res.status}`);
      err.status = res.status;
      throw err;
    }

    const data = await res.json();
    const rawKey = fromBase64(data.keyB64);
    const aesKey = await crypto.subtle.importKey(
      'raw',
      rawKey,
      { name: 'AES-GCM', length: 256 },
      false,
      ['encrypt', 'decrypt']
    );

    const nowSec = Math.floor(Date.now() / 1000);
    // Cache up to 100s, clamped cleanly inside server's 120s bucket + 90s drift window
    const bucketMaxLifetimeMs = Math.max(10_000, ((Number(data.epoch) + 1) * 120 + 70 - nowSec) * 1000);
    const ttlMs = Math.min(SESSION_CACHE_MS, bucketMaxLifetimeMs);

    const session = {
      sid: data.sid,
      epoch: Number(data.epoch),
      sig: data.sig,
      keyB64: data.keyB64,
      aesKey,
      expiresAtMs: Date.now() + ttlMs,
    };
    sessionCache.set(cacheKey, session);
    return session;
  })().finally(() => {
    inflightHandshakes.delete(cacheKey);
  });

  inflightHandshakes.set(cacheKey, p);
  return p;
}

export async function encryptPayloadWithSession(session, method, upstreamPath, plaintext) {
  const iv = new Uint8Array(12);
  crypto.getRandomValues(iv);
  const aad = TEXT_ENCODER.encode(`${method.toUpperCase()}|${upstreamPath}|${session.epoch}|${session.sid}`);
  const plainBytes = typeof plaintext === 'string'
    ? TEXT_ENCODER.encode(plaintext)
    : (plaintext instanceof Uint8Array ? plaintext : TEXT_ENCODER.encode(JSON.stringify(plaintext)));

  const cipherBuf = await crypto.subtle.encrypt(
    { name: 'AES-GCM', iv, additionalData: aad },
    session.aesKey,
    plainBytes
  );
  const ivB64 = toBase64(iv);
  return {
    nonce: ivB64,
    envelopeJson: JSON.stringify({
      v: 1,
      iv: ivB64,
      ct: toBase64(new Uint8Array(cipherBuf)),
    }),
  };
}

export async function decryptPayloadWithSession(session, method, upstreamPath, envelopeJson) {
  const envObj = typeof envelopeJson === 'string' ? JSON.parse(envelopeJson) : envelopeJson;
  const iv = fromBase64(envObj.iv);
  const ct = fromBase64(envObj.ct);
  const aad = TEXT_ENCODER.encode(`${method.toUpperCase()}|${upstreamPath}|${session.epoch}|${session.sid}`);
  const plainBuf = await crypto.subtle.decrypt(
    { name: 'AES-GCM', iv, additionalData: aad },
    session.aesKey,
    ct
  );
  return TEXT_DECODER.decode(plainBuf);
}

export function clearEdgeSessionCache() {
  sessionCache.clear();
  inflightHandshakes.clear();
  edgeUnavailableUntilMs = 0;
}

/**
 * Drop-in secure replacement for fetch() supporting Cloudflare Edge Key-K AES-256-GCM encryption
 * with transparent automatic fallback to plaintext fetch() on direct Render or localhost origins.
 */
export async function secureFetch(url, opts = {}) {
  const fetchImpl = opts.fetchImpl || fetch;
  const edgeBaseUrl = opts.edgeBaseUrl || '';

  if (
    typeof crypto === 'undefined' ||
    !crypto.subtle ||
    isDirectOriginEnvironment(url, opts) ||
    (edgeUnavailableUntilMs > Date.now() && opts.forceEdgeCrypto !== true)
  ) {
    return fetchImpl(url, opts);
  }

  let session;
  try {
    session = await handshakeEdgeSession(edgeBaseUrl, fetchImpl);
  } catch (err) {
    if (opts.forceEdgeCrypto === true) {
      throw err;
    }
    edgeUnavailableUntilMs = Date.now() + FALLBACK_COOLDOWN_MS;
    return fetchImpl(url, opts);
  }

  const method = String(opts.method || 'GET').toUpperCase();
  const upstreamPath = extractUpstreamPath(url, opts);

  const sendAttempt = async (activeSession) => {
    const headers = new Headers(opts.headers || {});
    let bodyToSend = opts.body;

    const nonceBytes = new Uint8Array(12);
    crypto.getRandomValues(nonceBytes);
    let nonceB64 = toBase64(nonceBytes);

    if (bodyToSend !== undefined && bodyToSend !== null && method !== 'GET' && method !== 'HEAD') {
      const rawBodyStr = typeof bodyToSend === 'string' ? bodyToSend : JSON.stringify(bodyToSend);
      const enc = await encryptPayloadWithSession(activeSession, method, upstreamPath, rawBodyStr);
      nonceB64 = enc.nonce;
      bodyToSend = enc.envelopeJson;
      if (!headers.has('Content-Type')) {
        headers.set('Content-Type', 'application/json');
      }
    }

    headers.set('X-Vina-Payload-Enc', 'v1');
    headers.set('X-Vina-Sid', activeSession.sid);
    headers.set('X-Vina-Epoch', String(activeSession.epoch));
    headers.set('X-Vina-Sig', activeSession.sig);
    headers.set('X-Vina-Nonce', nonceB64);

    const reqOpts = { ...opts, method, headers };
    if (bodyToSend !== undefined) reqOpts.body = bodyToSend;
    delete reqOpts.edgeBaseUrl;
    delete reqOpts.edgePrefix;
    delete reqOpts.upstreamPath;
    delete reqOpts.forceEdgeCrypto;
    delete reqOpts.disableEdgeCrypto;
    delete reqOpts.fetchImpl;

    return fetchImpl(url, reqOpts);
  };

  let res = await sendAttempt(session);
  if (res.status === 401) {
    const cacheKey = (edgeBaseUrl || '').replace(/\/+$/, '') || '__same_origin__';
    sessionCache.delete(cacheKey);
    try {
      session = await handshakeEdgeSession(edgeBaseUrl, fetchImpl);
      res = await sendAttempt(session);
    } catch {
      return res;
    }
  }

  if (res.headers.get('X-Vina-Payload-Enc') === 'v1') {
    const encText = await res.text();
    const plainText = await decryptPayloadWithSession(session, method, upstreamPath, encText);
    const cleanHeaders = new Headers(res.headers);
    cleanHeaders.delete('X-Vina-Payload-Enc');
    cleanHeaders.delete('Content-Length');
    return new Response(plainText, {
      status: res.status,
      statusText: res.statusText,
      headers: cleanHeaders,
    });
  }

  return res;
}

export function createVinaEdgeClient(defaults = {}) {
  return {
    fetch: (url, opts = {}) => secureFetch(url, { ...defaults, ...opts }),
    handshake: () => handshakeEdgeSession(defaults.edgeBaseUrl || '', defaults.fetchImpl || fetch),
    clearSession: clearEdgeSessionCache,
  };
}
