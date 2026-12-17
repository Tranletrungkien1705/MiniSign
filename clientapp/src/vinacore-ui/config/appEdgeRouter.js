// Shared Vercel-First + Automatic Render Fallback Edge Router for VinaCore 40 Apps

const EDGE_HEALTH_CACHE_KEY = 'vc_edge_target_cache_v1';
const EDGE_HEALTH_TTL_MS = 120 * 1000;
const LAZY_PREWARM_KEY_PREFIX = 'vc_lazy_prewarm_v1:';
const LAZY_PREWARM_COOLDOWN_MS = 180 * 1000;

export const RENDER_ORIGIN_MAP = {
  dropshipopsvn: 'https://dropshipopsvn.onrender.com',
  macroflowatlas: 'https://macroflowatlas.onrender.com',
  miniaccounting: 'https://miniaccounting-ezw7.onrender.com',
  minibooking: 'https://minibooking-ufn2.onrender.com',
  minicontract: 'https://minicontract-512u.onrender.com',
  minicopilothub: 'https://minicopilothub.onrender.com',
  minicskh: 'https://minicskh-2afa.onrender.com',
  minidevhub: 'https://minidevhub-pxrc.onrender.com',
  minidms: 'https://minidms-tk.onrender.com',
  miniform: 'https://miniform-kq7n.onrender.com',
  minigate: 'https://minigate-iskv.onrender.com',
  minigeo: 'https://minigeo.onrender.com',
  minihcc: 'https://minihcc-uwy3.onrender.com',
  minihr: 'https://minihr-yukw.onrender.com',
  minihtc: 'https://minihtc-vbx1.onrender.com',
  miniinsurance: 'https://miniinsurance-n1vy.onrender.com',
  miniloyalty: 'https://miniloyalty-28im.onrender.com',
  minimobile: 'https://minimobile-tk.onrender.com',
  mininotify: 'https://mininotify-take.onrender.com',
  miniorigin: 'https://miniorigin-huug.onrender.com',
  miniparts: 'https://miniparts-yzv3.onrender.com',
  minipay: 'https://minipay-yvvf.onrender.com',
  minipim: 'https://minipim-26na.onrender.com',
  minipricing: 'https://minipricing-ktv7.onrender.com',
  minipromo: 'https://minipromo.onrender.com',
  minirbac: 'https://minirbac-0tip.onrender.com',
  minireconcile: 'https://minireconcile-tw1x.onrender.com',
  minisales: 'https://minisales-vy1f.onrender.com',
  miniservice: 'https://miniservice-ev12.onrender.com',
  minishowroom: 'https://minishowroom-b4f4.onrender.com',
  minisign: 'https://minisign.onrender.com',
  minisso: 'https://minisso-pw2f.onrender.com',
  ministamp: 'https://ministamp-adcz.onrender.com',
  minitrace: 'https://minitrace-pfb4.onrender.com',
  minitvan: 'https://minitvan.onrender.com',
  minivehicle: 'https://minivehicle-x8ln.onrender.com',
  miniveloca: 'https://miniveloca-yyff.onrender.com',
  miniwms: 'https://miniwms-iegk.onrender.com',
  personalopshub: 'https://personalopshub.onrender.com',
  qinvoicelite: 'https://qinvoicelite.onrender.com',
};

export function normalizeVinaAppSlug(raw) {
  return String(raw || '').toLowerCase().replace(/[^a-z0-9]/g, '');
}

export function detectCurrentVinaAppSlug(hostname = typeof window !== 'undefined' ? window.location.hostname : '') {
  const host = String(hostname || '').trim().toLowerCase();
  if (!host) return '';
  if (host.endsWith('.vercel.app')) {
    const sub = host.slice(0, -'.vercel.app'.length).replace(/^vinacore-/, '');
    return normalizeVinaAppSlug(sub);
  }
  if (host.endsWith('.onrender.com')) {
    const sub = host.slice(0, -'.onrender.com'.length).split('-')[0];
    return normalizeVinaAppSlug(sub);
  }
  return '';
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
  const direct = [obj.renderUrl, obj.fallbackUrl, explicitRenderUrl, obj.url]
    .find((u) => typeof u === 'string' && /^https?:\/\//i.test(u) && /\.onrender\.com/i.test(u));
  if (direct) return direct.trim().replace(/\/+$/, '');
  const slug = normalizeVinaAppSlug(obj.slug);
  return RENDER_ORIGIN_MAP[slug] || '';
}

/**
 * Targeted Lazy Pre-warm for ONLY the active/hovered app's Render backend across the 4 Render accounts.
 * Enforces a 180s per-slug cooldown in sessionStorage and skips MiniSSO (Hot Auth runs on Vercel) so
 * unused Render containers stay asleep and preserve Render Free instance hours.
 */
export function lazyPrewarmRenderApp(appOrSlugOrOrigin, { force = false, healthPath = '/healthz' } = {}) {
  if (typeof window === 'undefined' || typeof fetch !== 'function') return false;
  let slug = '';
  let renderUrl = '';
  let effectivePath = healthPath;
  if (typeof appOrSlugOrOrigin === 'string') {
    const trimmed = appOrSlugOrOrigin.trim();
    if (/^https?:\/\//i.test(trimmed)) {
      renderUrl = trimmed.replace(/\/+$/, '');
      try { slug = detectCurrentVinaAppSlug(new URL(renderUrl).hostname); } catch {}
    } else {
      slug = normalizeVinaAppSlug(trimmed);
      renderUrl = RENDER_ORIGIN_MAP[slug] || '';
    }
  } else if (appOrSlugOrOrigin && typeof appOrSlugOrOrigin === 'object') {
    slug = normalizeVinaAppSlug(appOrSlugOrOrigin.slug);
    renderUrl = resolveSmartRenderFallbackUrl(appOrSlugOrOrigin);
    if (appOrSlugOrOrigin.healthPath && String(appOrSlugOrOrigin.healthPath).startsWith('/')) {
      effectivePath = String(appOrSlugOrOrigin.healthPath);
    }
  }

  if (!slug && !renderUrl) return false;
  if (!force && slug === 'minisso') return false;
  if (!renderUrl) renderUrl = RENDER_ORIGIN_MAP[slug] || '';
  if (!renderUrl || !/\.onrender\.com/i.test(renderUrl)) return false;

  const key = `${LAZY_PREWARM_KEY_PREFIX}${slug || renderUrl}`;
  const now = Date.now();
  if (!force) {
    try {
      const prev = Number(window.sessionStorage.getItem(key) || 0);
      if (prev > 0 && now - prev < LAZY_PREWARM_COOLDOWN_MS) return false;
      window.sessionStorage.setItem(key, String(now));
    } catch {}
  }

  try {
    const ctrl = typeof AbortController !== 'undefined' ? new AbortController() : null;
    const timer = ctrl ? window.setTimeout(() => ctrl.abort(), 4500) : null;
    fetch(`${renderUrl}${effectivePath}`, {
      method: 'GET',
      mode: 'no-cors',
      cache: 'no-store',
      keepalive: true,
      signal: ctrl?.signal,
    })
      .catch(() => {})
      .finally(() => {
        if (timer) window.clearTimeout(timer);
      });
    return true;
  } catch {
    return false;
  }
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
