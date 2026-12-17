// Shared Vercel-First + Automatic Render Fallback Edge Router for VinaCore 40 Apps

const EDGE_HEALTH_CACHE_KEY = 'vc_edge_target_cache_v1';
const EDGE_HEALTH_TTL_MS = 120 * 1000;

export function normalizeVinaAppSlug(raw) {
  return String(raw || '').toLowerCase().replace(/[^a-z0-9]/g, '');
}

export function buildVercelAppUrl(slug) {
  const clean = normalizeVinaAppSlug(slug);
  return clean ? `https://vinacore-${clean}.vercel.app` : '';
}

function readEdgeCache() {
  if (typeof window === 'undefined') return {};
  try {
    const raw = window.sessionStorage.getItem(EDGE_HEALTH_CACHE_KEY);
    if (!raw) return {};
    const parsed = JSON.parse(raw);
    return parsed && typeof parsed === 'object' ? parsed : {};
  } catch {
    return {};
  }
}

export function markAppEdgeTarget(slug, target, url = '') {
  if (typeof window === 'undefined') return;
  const clean = normalizeVinaAppSlug(slug);
  if (!clean) return;
  try {
    const cache = readEdgeCache();
    cache[clean] = {
      target: target === 'render' ? 'render' : 'vercel',
      url: url || (target === 'render' ? '' : buildVercelAppUrl(clean)),
      ts: Date.now(),
    };
    window.sessionStorage.setItem(EDGE_HEALTH_CACHE_KEY, JSON.stringify(cache));
  } catch {
    // Ignore storage quota / restricted contexts
  }
}

export function getCachedAppEdgeTarget(slug) {
  const clean = normalizeVinaAppSlug(slug);
  if (!clean) return null;
  const entry = readEdgeCache()[clean];
  if (!entry || !entry.ts) return null;
  if (Date.now() - entry.ts > EDGE_HEALTH_TTL_MS) return null;
  return entry;
}

/**
 * Resolves the optimal URL for a VinaCore app:
 *   1. Prioritize Vercel Edge (`https://vinacore-<slug>.vercel.app`) unless cached health marked it failed.
 *   2. Automatically fall back to Render (`renderUrl` / `url`) when Vercel Edge is unreachable.
 */
export function resolveSmartAppUrl(appOrSlug, explicitRenderUrl = '') {
  const obj = typeof appOrSlug === 'string' ? { slug: appOrSlug, renderUrl: explicitRenderUrl } : (appOrSlug || {});
  const slug = normalizeVinaAppSlug(obj.slug);
  const renderCandidate = [obj.renderUrl, obj.fallbackUrl, explicitRenderUrl, obj.url]
    .find((u) => typeof u === 'string' && /^https?:\/\//i.test(u) && /\.onrender\.com/i.test(u))
    || (typeof obj.url === 'string' && /^https?:\/\//i.test(obj.url) ? obj.url.trim().replace(/\/+$/, '') : '');

  const vercelCandidate = (typeof obj.vercelUrl === 'string' && /^https?:\/\//i.test(obj.vercelUrl))
    ? obj.vercelUrl.trim().replace(/\/+$/, '')
    : buildVercelAppUrl(slug);

  const cached = getCachedAppEdgeTarget(slug);
  if (cached?.target === 'render' && renderCandidate) {
    return renderCandidate;
  }

  if (obj.preferredHost === 'render' && renderCandidate) {
    return renderCandidate;
  }

  if (vercelCandidate) {
    return vercelCandidate;
  }

  return renderCandidate || '#';
}

export function resolveSmartRenderFallbackUrl(appOrSlug, explicitRenderUrl = '') {
  const obj = typeof appOrSlug === 'string' ? { slug: appOrSlug, renderUrl: explicitRenderUrl } : (appOrSlug || {});
  return [obj.renderUrl, obj.fallbackUrl, explicitRenderUrl, obj.url]
    .find((u) => typeof u === 'string' && /^https?:\/\//i.test(u) && /\.onrender\.com/i.test(u))
    || '';
}

/**
 * Probes Vercel Edge health in browser (`no-cors` fast reachability within timeoutMs)
 * and records `'render'` fallback in cache if Vercel fails/times out.
 */
export async function probeAndCacheVercelFirst(appOrSlug, { timeoutMs = 2400 } = {}) {
  const obj = typeof appOrSlug === 'string' ? { slug: appOrSlug } : (appOrSlug || {});
  const slug = normalizeVinaAppSlug(obj.slug);
  const vercelUrl = resolveSmartAppUrl({ ...obj, preferredHost: 'vercel' });
  const renderUrl = resolveSmartRenderFallbackUrl(obj);
  if (!slug || !vercelUrl || vercelUrl === '#') {
    return { target: renderUrl ? 'render' : 'vercel', url: renderUrl || '#' };
  }

  const cached = getCachedAppEdgeTarget(slug);
  if (cached) {
    return {
      target: cached.target,
      url: cached.target === 'render' && renderUrl ? renderUrl : vercelUrl,
      cached: true,
    };
  }

  const ctrl = typeof AbortController !== 'undefined' ? new AbortController() : null;
  const timer = ctrl ? setTimeout(() => ctrl.abort(), timeoutMs) : null;
  try {
    await fetch(`${vercelUrl}/`, {
      method: 'HEAD',
      mode: 'no-cors',
      cache: 'no-store',
      signal: ctrl?.signal,
    });
    if (timer) clearTimeout(timer);
    markAppEdgeTarget(slug, 'vercel', vercelUrl);
    return { target: 'vercel', url: vercelUrl, cached: false };
  } catch {
    if (timer) clearTimeout(timer);
    if (renderUrl) {
      markAppEdgeTarget(slug, 'render', renderUrl);
      return { target: 'render', url: renderUrl, cached: false, fallback: true };
    }
    return { target: 'vercel', url: vercelUrl, cached: false };
  }
}

export function resolvePreferredSsoUiOrigin() {
  if (typeof window === 'undefined') return 'https://vinacore-minisso.vercel.app';
  const h = window.location.hostname.toLowerCase();
  const isLocalSso = (h === '127.0.0.1' || h === 'localhost') && window.location.port === '5099';
  if (h.includes('minisso') || isLocalSso) return '';
  if (window.__VINACORE_CONFIG__?.ssoBaseUrl) {
    return String(window.__VINACORE_CONFIG__.ssoBaseUrl).replace(/\/+$/, '');
  }
  const envOrigin = typeof import.meta !== 'undefined' ? import.meta.env?.VITE_SSO_ORIGIN : '';
  if (envOrigin && !String(envOrigin).includes('.onrender.com')) {
    return String(envOrigin).replace(/\/+$/, '');
  }
  return resolveSmartAppUrl({
    slug: 'minisso',
    vercelUrl: 'https://vinacore-minisso.vercel.app',
    renderUrl: 'https://minisso-pw2f.onrender.com',
  });
}
