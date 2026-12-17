/**
 * VinaCore Smooth Runtime (Zero-Dependency Drop-In Module)
 * Extracted from Hot-Web Benchmarks: TanStack Query, shadcn-admin, Twenty, Plane, Cal.com, Refine, shadcn/ui.
 *
 * Implements:
 *   Logic 1 — Global Auth/SSO-Safe SWR Cache & In-Flight Request Deduplication (<1ms warm revisit + mutation invalidation)
 *   Logic 2 — Hover-Intent (>= 65ms) Route & API Prefetching (auto-learns route -> GET endpoints for VinaSkyTopbar)
 *   Logic 3 — Slim 2.5px GPU Top Progress Bar (transform: scaleX) + Smooth Route Fade-Slide Reveal + View Transition helper
 *   Logic 5 — Smart Scroll Restoration (Back/Forward restore, Forward top reset) + Non-Blocking Filter Debouncer
 *
 * Safe to drop into `_platform/vinacore-ui-kit/src/smooth/vinaSmoothRuntime.js` and invoke once from `src/index.js`:
 *   import './smooth/vinaSmoothMotion.css';
 *   import { installVinaSmoothRuntime } from './smooth/vinaSmoothRuntime.js';
 *   installVinaSmoothRuntime();
 */

const GLOBAL_KEY = '__VINACORE_SMOOTH_RUNTIME__';
const RAW_FETCH_KEY = '__VINACORE_RAW_FETCH__';

const DEFAULT_CONFIG = Object.freeze({
  swrEnabled: true,
  swrStaleMs: 15_000,       // <15s: instant RAM hit, 0 network
  swrMaxAgeMs: 60_000,      // 15s..60s: instant RAM hit + silent background refresh
  swrMaxEntries: 250,       // LRU ceiling
  swrMaxEntryBytes: 512 * 1024, // Skip caching payloads > 512KB
  apiPrefix: '/api/',
  hoverPrefetchEnabled: true,
  hoverIntentMs: 65,
  hoverCooldownMs: 15_000,
  maxConcurrentPrefetches: 2,
  progressBarEnabled: true,
  progressShowDelayMs: 90,
  routeTransitionEnabled: true,
  scrollRestorationEnabled: true,
  debug: false,
});

// Strict Auth / SSO / Streaming / Binary exclusion list — NEVER cached or prefetched
const EXCLUDED_PATH_PATTERNS = [
  /^\/api\/auth(\/|$)/i,
  /^\/api\/sso(\/|$)/i,
  /^\/oauth(\/|$)/i,
  /^\/sso-/i,
  /^\/connect(\/|$)/i,
  /^\/api\/session(\/|$)/i,
  /^\/api\/token(\/|$)/i,
  /^\/api\/login(\/|$)/i,
  /^\/api\/logout(\/|$)/i,
  /^\/api\/me(\/|$)/i,
  /^\/api\/csrf(\/|$)/i,
  /^\/api\/antiforgery(\/|$)/i,
  /^\/api\/health(\/|$)/i,
  /^\/api\/stream(\/|$)/i,
  /^\/api\/sse(\/|$)/i,
  /^\/api\/events(\/|$)/i,
  /^\/api\/v1\/realtime(\/|$)/i,
  /^\/api\/v1\/rbac(\/|$)/i,
  /^\/api\/v1\/sod/i,
  /^\/api\/v1\/break-glass(\/|$)/i,
  /^\/api\/v1\/access-requests(\/|$)/i,
  /^\/api\/matrix(\/|$)/i,
  /^\/api\/roles(\/|$)/i,
  /^\/api\/permissions(\/|$)/i,
  /^\/api\/export(\/|$)/i,
  /^\/api\/download(\/|$)/i,
  /^\/api\/print(\/|$)/i,
  /^\/api\/upload(\/|$)/i,
  /^\/api\/signalr(\/|$)/i,
  /^\/hubs(\/|$)/i,
  /\/(export|download|pdf|xlsx|xml|stream|sse|auth|login|logout|token|refresh)(\/|$|\?)/i,
];

const SUMMARY_PATH_RE = /\/api\/(dashboard|summary|stats|kpi|overview|analytics|counts?|badges?|notifications?|home|metrics)(\/|$)/i;
const AUTH_MUTATION_RE = /^\/(api\/auth|api\/sso|oauth|sso-|connect|api\/logout|api\/login|api\/session)/i;
const MUTATION_METHODS = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

function fnv1aHash(str) {
  let hash = 0x811c9dc5;
  for (let i = 0; i < str.length; i++) {
    hash ^= str.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193);
  }
  return (hash >>> 0).toString(36);
}

function normalizeRouteKey(loc = typeof window !== 'undefined' ? window.location : null) {
  if (!loc) return '/';
  const hash = (loc.hash || '').replace(/^#/, '');
  const raw = hash.startsWith('/') ? hash : loc.pathname || '/';
  return raw.split('?')[0].replace(/\/+$/, '') || '/';
}

function normalizeLabelKey(text) {
  return String(text || '')
    .trim()
    .toLowerCase()
    .replace(/\s+/g, ' ');
}

function extractHeaderValue(headers, name) {
  if (!headers) return '';
  const target = name.toLowerCase();
  if (typeof headers.get === 'function') {
    return headers.get(name) || '';
  }
  if (Array.isArray(headers)) {
    for (const pair of headers) {
      if (pair && String(pair[0]).toLowerCase() === target) return String(pair[1] || '');
    }
    return '';
  }
  if (typeof headers === 'object') {
    for (const [k, v] of Object.entries(headers)) {
      if (k.toLowerCase() === target) return String(v || '');
    }
  }
  return '';
}

function getRequestMethod(input, init) {
  if (init && init.method) return String(init.method).toUpperCase();
  if (typeof Request !== 'undefined' && input instanceof Request && input.method) {
    return String(input.method).toUpperCase();
  }
  return 'GET';
}

function resolveRequestUrl(input) {
  try {
    const raw =
      typeof input === 'string'
        ? input
        : typeof URL !== 'undefined' && input instanceof URL
          ? input.href
          : input && typeof input.url === 'string'
            ? input.url
            : '';
    if (!raw) return null;
    return new URL(raw, window.location.origin);
  } catch {
    return null;
  }
}

function isExcludedPath(pathname) {
  return EXCLUDED_PATH_PATTERNS.some((re) => re.test(pathname));
}

function getResourcePrefix(pathname) {
  // e.g. /api/v1/orders/42/approve -> /api/v1/orders ; /api/orders/42 -> /api/orders
  const parts = pathname.split('/').filter(Boolean);
  if (parts.length <= 2) return `/${parts.join('/')}`;
  if (/^v\d+$/i.test(parts[1]) && parts.length >= 3) {
    return `/${parts[0]}/${parts[1]}/${parts[2]}`;
  }
  return `/${parts[0]}/${parts[1]}`;
}

function shouldRespectSaveData() {
  try {
    const conn = navigator?.connection || navigator?.mozConnection || navigator?.webkitConnection;
    if (!conn) return false;
    if (conn.saveData) return true;
    if (conn.effectiveType === 'slow-2g' || conn.effectiveType === '2g') return true;
  } catch {}
  return false;
}

// ---------------------------------------------------------------------------
// Logic 3: Slim 2.5px GPU Top Progress Bar Controller
// ---------------------------------------------------------------------------
function createProgressController(config) {
  let rootEl = null;
  let barEl = null;
  let activeCount = 0;
  let progress = 0;
  let showTimer = null;
  let trickleTimer = null;
  let hideTimer = null;
  let visible = false;

  const ensureDom = () => {
    if (typeof document === 'undefined' || !document.body) return false;
    if (rootEl && document.body.contains(rootEl)) return true;
    const existing = document.getElementById('vc-top-progress');
    if (existing) {
      rootEl = existing;
      barEl = existing.querySelector('.vc-top-progress-bar');
      return Boolean(barEl);
    }
    rootEl = document.createElement('div');
    rootEl.id = 'vc-top-progress';
    rootEl.className = 'vc-top-progress';
    rootEl.setAttribute('aria-hidden', 'true');
    barEl = document.createElement('div');
    barEl.className = 'vc-top-progress-bar';
    rootEl.appendChild(barEl);
    document.body.appendChild(rootEl);
    return true;
  };

  const applyScale = (val) => {
    if (!barEl) return;
    const clamped = Math.max(0, Math.min(1, val));
    barEl.style.transform = `scaleX(${clamped.toFixed(4)})`;
  };

  const stopTimers = () => {
    if (showTimer) {
      clearTimeout(showTimer);
      showTimer = null;
    }
    if (trickleTimer) {
      clearInterval(trickleTimer);
      trickleTimer = null;
    }
    if (hideTimer) {
      clearTimeout(hideTimer);
      hideTimer = null;
    }
  };

  const revealBar = () => {
    if (!ensureDom()) return;
    visible = true;
    progress = Math.max(progress, 0.16);
    rootEl.classList.add('is-active');
    rootEl.classList.remove('is-finishing');
    applyScale(progress);
    if (!trickleTimer) {
      trickleTimer = window.setInterval(() => {
        if (progress < 0.92) {
          const step = (0.94 - progress) * 0.18;
          progress = Math.min(0.92, progress + Math.max(0.015, step));
          applyScale(progress);
        }
      }, 180);
    }
  };

  const start = (immediate = false) => {
    if (!config.progressBarEnabled) return;
    activeCount++;
    if (hideTimer) {
      clearTimeout(hideTimer);
      hideTimer = null;
    }
    if (visible) return;
    if (immediate) {
      if (showTimer) {
        clearTimeout(showTimer);
        showTimer = null;
      }
      revealBar();
      return;
    }
    if (!showTimer) {
      showTimer = window.setTimeout(() => {
        showTimer = null;
        if (activeCount > 0) revealBar();
      }, config.progressShowDelayMs);
    }
  };

  const done = () => {
    if (!config.progressBarEnabled) return;
    activeCount = Math.max(0, activeCount - 1);
    if (activeCount > 0) return;

    if (showTimer) {
      clearTimeout(showTimer);
      showTimer = null;
    }
    if (!visible) return;

    if (trickleTimer) {
      clearInterval(trickleTimer);
      trickleTimer = null;
    }
    progress = 1;
    applyScale(1);
    if (rootEl) rootEl.classList.add('is-finishing');

    hideTimer = window.setTimeout(() => {
      visible = false;
      progress = 0;
      if (rootEl) {
        rootEl.classList.remove('is-active', 'is-finishing');
      }
      applyScale(0);
      hideTimer = null;
    }, 220);
  };

  const pulseRoute = () => {
    if (!config.progressBarEnabled) return;
    start(true);
    window.setTimeout(() => done(), 180);
  };

  const destroy = () => {
    stopTimers();
    if (rootEl && rootEl.parentNode) rootEl.parentNode.removeChild(rootEl);
    rootEl = null;
    barEl = null;
  };

  return { start, done, pulseRoute, destroy };
}

// ---------------------------------------------------------------------------
// Logic 3b: View Transition API & GPU Route Reveal helper
// ---------------------------------------------------------------------------
export function withVinaViewTransition(updateFn) {
  if (typeof updateFn !== 'function') return;
  const reducedMotion =
    typeof window !== 'undefined' &&
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  if (
    !reducedMotion &&
    typeof document !== 'undefined' &&
    typeof document.startViewTransition === 'function'
  ) {
    try {
      document.startViewTransition(() => updateFn());
      return;
    } catch {
      // fall through
    }
  }
  updateFn();
}

// ---------------------------------------------------------------------------
// Logic 5b: Non-Blocking Filter / Search Debouncer (with rAF paint yield)
// ---------------------------------------------------------------------------
export function createSmoothDebouncer(fn, delayMs = 120) {
  let timer = null;
  let rafId = null;

  const debounced = (...args) => {
    if (timer) clearTimeout(timer);
    if (rafId && typeof cancelAnimationFrame === 'function') cancelAnimationFrame(rafId);
    timer = setTimeout(() => {
      timer = null;
      if (typeof requestAnimationFrame === 'function') {
        rafId = requestAnimationFrame(() => {
          rafId = null;
          fn(...args);
        });
      } else {
        fn(...args);
      }
    }, delayMs);
  };

  debounced.cancel = () => {
    if (timer) {
      clearTimeout(timer);
      timer = null;
    }
    if (rafId && typeof cancelAnimationFrame === 'function') {
      cancelAnimationFrame(rafId);
      rafId = null;
    }
  };

  return debounced;
}

// ---------------------------------------------------------------------------
// Main Installer (Idempotent, Zero External Dependencies)
// ---------------------------------------------------------------------------
export function installVinaSmoothRuntime(userConfig = {}) {
  if (typeof window === 'undefined' || typeof document === 'undefined') {
    return null;
  }

  // Idempotent guard: return existing controller if already installed
  if (window[GLOBAL_KEY]) {
    return window[GLOBAL_KEY];
  }

  const config = { ...DEFAULT_CONFIG, ...(userConfig || {}) };
  const rawFetch = window[RAW_FETCH_KEY] || window.fetch.bind(window);
  window[RAW_FETCH_KEY] = rawFetch;

  const progress = createProgressController(config);

  // SWR Cache & In-Flight Deduplication stores
  const swrCache = new Map();       // cacheKey -> { pathname, status, statusText, headers, bodyText, storedAt, stale }
  const inFlight = new Map();       // cacheKey -> Promise<CachedRecord | null>
  const routeApiMap = new Map();    // routeKey or labelKey -> Set<string fullUrl>
  const hoverCooldown = new Map();  // url -> lastPrefetchedAt
  const scrollPositions = new Map();// routeKey -> { winY, mainY }

  const stats = {
    swrFreshHits: 0,
    swrStaleHits: 0,
    inFlightDedupes: 0,
    networkMisses: 0,
    mutationInvalidations: 0,
    hoverPrefetches: 0,
  };

  let activePrefetches = 0;
  let hiddenAt = 0;
  let currentRouteKey = normalizeRouteKey();
  let lastRouteChangeAt = Date.now();
  let lastClickedLabelKey = '';

  // Mark document root so vinaSmoothMotion.css activates progressive enhancements
  document.documentElement.classList.add('vc-smooth-ready');

  const log = (...args) => {
    if (config.debug) console.debug('[VinaSmooth]', ...args);
  };

  const buildCacheKey = (url, input, init) => {
    const reqHeaders = init?.headers || (typeof Request !== 'undefined' && input instanceof Request ? input.headers : null);
    const auth = extractHeaderValue(reqHeaders, 'authorization');
    const tenant =
      extractHeaderValue(reqHeaders, 'x-tenant-id') ||
      extractHeaderValue(reqHeaders, 'x-org-id') ||
      extractHeaderValue(reqHeaders, 'x-workspace-id');
    const authTag = auth ? fnv1aHash(auth) : 'anon';
    const tenantTag = tenant ? fnv1aHash(tenant) : 'def';
    return `${authTag}:${tenantTag}:${url.pathname}${url.search}`;
  };

  const isCacheableRead = (url, input, init) => {
    if (!config.swrEnabled || !url) return false;
    if (getRequestMethod(input, init) !== 'GET') return false;
    if (url.origin !== window.location.origin) return false;
    if (!url.pathname.startsWith(config.apiPrefix)) return false;
    if (isExcludedPath(url.pathname)) return false;

    const cacheOpt = init?.cache || (typeof Request !== 'undefined' && input instanceof Request ? input.cache : '');
    if (cacheOpt === 'no-store' || cacheOpt === 'no-cache' || cacheOpt === 'reload') return false;

    const reqHeaders = init?.headers || (typeof Request !== 'undefined' && input instanceof Request ? input.headers : null);
    const cc = extractHeaderValue(reqHeaders, 'cache-control').toLowerCase();
    if (cc.includes('no-store') || cc.includes('no-cache')) return false;
    if (extractHeaderValue(reqHeaders, 'x-vina-no-cache') || extractHeaderValue(reqHeaders, 'x-vina-bypass-swr')) {
      return false;
    }
    const accept = extractHeaderValue(reqHeaders, 'accept').toLowerCase();
    if (
      accept.includes('text/event-stream') ||
      accept.includes('application/octet-stream') ||
      accept.includes('application/pdf')
    ) {
      return false;
    }
    return true;
  };

  const buildResponseFromRecord = (rec, cacheState) => {
    const headers = new Headers(rec.headers);
    headers.set('X-Vina-SWR', cacheState);
    return new Response(rec.bodyText, {
      status: rec.status,
      statusText: rec.statusText,
      headers,
    });
  };

  const putCacheRecord = (key, rec) => {
    if (swrCache.has(key)) swrCache.delete(key);
    swrCache.set(key, rec);
    while (swrCache.size > config.swrMaxEntries) {
      const oldestKey = swrCache.keys().next().value;
      swrCache.delete(oldestKey);
    }
  };

  const clearCache = () => {
    swrCache.clear();
    log('SWR cache cleared');
  };

  const invalidateByMutationPath = (mutationPathname) => {
    if (AUTH_MUTATION_RE.test(mutationPathname)) {
      clearCache();
      stats.mutationInvalidations++;
      return;
    }
    const prefix = getResourcePrefix(mutationPathname);
    let evicted = 0;
    for (const [k, rec] of swrCache.entries()) {
      if (rec.pathname.startsWith(prefix) || SUMMARY_PATH_RE.test(rec.pathname)) {
        swrCache.delete(k);
        evicted++;
      }
    }
    if (evicted > 0) {
      stats.mutationInvalidations += evicted;
      log(`Invalidated ${evicted} SWR entries for prefix ${prefix}`);
    }
  };

  const learnRouteEndpoint = (url) => {
    const elapsed = Date.now() - lastRouteChangeAt;
    if (elapsed > 1800) return;
    const fullApiPath = `${url.pathname}${url.search}`;
    const recordForKey = (key) => {
      if (!key) return;
      let set = routeApiMap.get(key);
      if (!set) {
        set = new Set();
        routeApiMap.set(key, set);
      }
      if (set.size < 4) set.add(fullApiPath);
    };
    recordForKey(`route:${currentRouteKey}`);
    if (lastClickedLabelKey) recordForKey(`label:${lastClickedLabelKey}`);
  };

  const fetchAndCache = (cacheKey, url, input, init, { silent = false } = {}) => {
    const existing = inFlight.get(cacheKey);
    if (existing) {
      stats.inFlightDedupes++;
      return existing;
    }

    if (!silent) progress.start(false);

    const promise = (async () => {
      try {
        const res = await rawFetch(input, init);

        // Auth state invalidated -> wipe cache immediately
        if (res.status === 401 || res.status === 403) {
          clearCache();
          return { rawResponse: res, record: null };
        }

        const serverCc = (res.headers.get('cache-control') || '').toLowerCase();
        const ct = (res.headers.get('content-type') || '').toLowerCase();
        const isTextOrJson =
          ct.includes('application/json') || ct.includes('+json') || ct.includes('text/plain');

        if (res.ok && isTextOrJson && !serverCc.includes('no-store')) {
          const cloned = res.clone();
          const bodyText = await cloned.text();
          if (bodyText.length <= config.swrMaxEntryBytes) {
            const headersArr = [];
            res.headers.forEach((v, k) => headersArr.push([k, v]));
            const record = {
              pathname: url.pathname,
              status: res.status,
              statusText: res.statusText,
              headers: headersArr,
              bodyText,
              storedAt: Date.now(),
              stale: false,
            };
            putCacheRecord(cacheKey, record);
            return { rawResponse: null, record };
          }
        }
        return { rawResponse: res, record: null };
      } finally {
        inFlight.delete(cacheKey);
        if (!silent) progress.done();
      }
    })();

    inFlight.set(cacheKey, promise);
    return promise;
  };

  // Patched global fetch
  const smoothFetch = function patchedVinaFetch(input, init) {
    const url = resolveRequestUrl(input);
    const method = getRequestMethod(input, init);

    // Non-GET mutation -> run normally, show progress bar, auto-invalidate related SWR entries
    if (MUTATION_METHODS.has(method)) {
      progress.start(false);
      return rawFetch(input, init)
        .then((res) => {
          if (url && url.origin === window.location.origin) {
            if (res.status === 401 || res.status === 403) {
              clearCache();
            } else if (res.ok) {
              invalidateByMutationPath(url.pathname);
            }
          }
          return res;
        })
        .finally(() => progress.done());
    }

    // Non-cacheable GET (auth, SSO, external, SSE, binary, no-store) -> direct passthrough
    if (!isCacheableRead(url, input, init)) {
      const isStream =
        url &&
        (/\/(stream|sse|events|signalr|hubs)(\/|$)/i.test(url.pathname) ||
          extractHeaderValue(init?.headers, 'accept').toLowerCase().includes('text/event-stream'));
      if (isStream) return rawFetch(input, init);
      progress.start(false);
      return rawFetch(input, init).finally(() => progress.done());
    }

    // Learn route -> GET mapping for future hover-intent prefetch
    learnRouteEndpoint(url);

    const cacheKey = buildCacheKey(url, input, init);
    const cached = swrCache.get(cacheKey);
    const now = Date.now();

    if (cached) {
      const age = now - cached.storedAt;
      if (!cached.stale && age < config.swrStaleMs) {
        stats.swrFreshHits++;
        log('SWR HIT (fresh <1ms)', url.pathname);
        return Promise.resolve(buildResponseFromRecord(cached, 'HIT-FRESH'));
      }
      if (age < config.swrMaxAgeMs) {
        stats.swrStaleHits++;
        log('SWR HIT (stale -> silent background revalidate)', url.pathname);
        // Trigger background refresh without blocking or flashing progress bar
        fetchAndCache(cacheKey, url, input, init, { silent: true }).catch(() => {});
        return Promise.resolve(buildResponseFromRecord(cached, 'HIT-STALE-REVALIDATING'));
      }
      swrCache.delete(cacheKey);
    }

    stats.networkMisses++;
    return fetchAndCache(cacheKey, url, input, init, { silent: false }).then((outcome) => {
      if (outcome.record) {
        return buildResponseFromRecord(outcome.record, 'MISS-POPULATED');
      }
      return outcome.rawResponse;
    });
  };

  window.fetch = smoothFetch;

  // -------------------------------------------------------------------------
  // Logic 2: Hover-Intent API & Route Prefetching (>= 65ms dwell)
  // -------------------------------------------------------------------------
  const prefetchUrl = (apiUrlString) => {
    if (!config.swrEnabled || !config.hoverPrefetchEnabled || shouldRespectSaveData()) return;
    if (activePrefetches >= config.maxConcurrentPrefetches) return;

    const url = resolveRequestUrl(apiUrlString);
    if (!url || !isCacheableRead(url, url.href, { method: 'GET' })) return;

    const now = Date.now();
    const last = hoverCooldown.get(url.href) || 0;
    if (now - last < config.hoverCooldownMs) return;

    const cacheKey = buildCacheKey(url, url.href, { method: 'GET' });
    const cached = swrCache.get(cacheKey);
    if (cached && !cached.stale && now - cached.storedAt < config.swrStaleMs) return;

    hoverCooldown.set(url.href, now);
    activePrefetches++;
    stats.hoverPrefetches++;
    log('Hover-intent prefetch', url.pathname + url.search);

    fetchAndCache(cacheKey, url, url.href, { method: 'GET', credentials: 'same-origin' }, { silent: true })
      .catch(() => {})
      .finally(() => {
        activePrefetches = Math.max(0, activePrefetches - 1);
      });
  };

  const prefetchRoute = (routeOrLabelKey, explicitUrls = []) => {
    const urls = new Set(explicitUrls);
    if (routeOrLabelKey) {
      const byRoute = routeApiMap.get(`route:${routeOrLabelKey}`);
      if (byRoute) byRoute.forEach((u) => urls.add(u));
      const byLabel = routeApiMap.get(`label:${normalizeLabelKey(routeOrLabelKey)}`);
      if (byLabel) byLabel.forEach((u) => urls.add(u));
    }
    for (const u of urls) prefetchUrl(u);
  };

  let hoverTimer = null;
  let hoveredEl = null;

  const findPrefetchTarget = (el) => {
    if (!el || typeof el.closest !== 'function') return null;
    return el.closest(
      '[data-vina-prefetch], .vsky-dd-item, .vsky-nav-tab, .vc-pop-app, a[href^="#/"], a[href^="/"]'
    );
  };

  const triggerElementPrefetch = (target) => {
    if (!target) return;
    // 1) Explicit data-vina-prefetch="/api/orders,/api/customers"
    const explicit = target.getAttribute('data-vina-prefetch');
    if (explicit) {
      explicit
        .split(',')
        .map((s) => s.trim())
        .filter(Boolean)
        .forEach((u) => prefetchUrl(u));
    }
    // 2) Route key from href or data-route
    const href = target.getAttribute('href') || target.getAttribute('data-route') || '';
    if (href) {
      const cleanRoute = href.replace(/^#/, '').split('?')[0].replace(/\/+$/, '') || '/';
      prefetchRoute(cleanRoute);
    }
    // 3) Learned label key (works with VinaSkyTopbar buttons that navigate via React onClick!)
    const labelEl = target.querySelector('.vsky-dd-label') || target;
    const labelKey = normalizeLabelKey(labelEl.textContent);
    if (labelKey) prefetchRoute(labelKey);

    // 4) Optional JS chunk modulepreload hint
    const chunkHint = target.getAttribute('data-vina-prefetch-chunk');
    if (chunkHint && !document.querySelector(`link[rel="modulepreload"][href="${CSS.escape(chunkHint)}"]`)) {
      const link = document.createElement('link');
      link.rel = 'modulepreload';
      link.href = chunkHint;
      document.head.appendChild(link);
    }
  };

  const onPointerOver = (e) => {
    if (!config.hoverPrefetchEnabled) return;
    const target = findPrefetchTarget(e.target);
    if (!target || target === hoveredEl) return;
    if (hoverTimer) clearTimeout(hoverTimer);
    hoveredEl = target;
    hoverTimer = window.setTimeout(() => {
      hoverTimer = null;
      triggerElementPrefetch(target);
    }, config.hoverIntentMs);
  };

  const onPointerOut = (e) => {
    if (!hoveredEl) return;
    const next = e.relatedTarget;
    if (next && hoveredEl.contains(next)) return;
    if (hoverTimer) {
      clearTimeout(hoverTimer);
      hoverTimer = null;
    }
    hoveredEl = null;
  };

  const onClickCapture = (e) => {
    const target = findPrefetchTarget(e.target);
    if (!target) return;
    const labelEl = target.querySelector('.vsky-dd-label') || target;
    lastClickedLabelKey = normalizeLabelKey(labelEl.textContent);
  };

  // -------------------------------------------------------------------------
  // Logic 3 & 5: Route Reveal Animation + Smart Scroll Restoration
  // -------------------------------------------------------------------------
  const getMainContainer = () =>
    document.querySelector('.vsky-main, main, [role="main"], .app-main, .page-content');

  const saveScrollForCurrentRoute = () => {
    if (!config.scrollRestorationEnabled) return;
    const mainEl = getMainContainer();
    scrollPositions.set(currentRouteKey, {
      winY: window.scrollY || 0,
      mainY: mainEl ? mainEl.scrollTop || 0 : 0,
    });
  };

  const triggerRouteReveal = () => {
    if (!config.routeTransitionEnabled) return;
    const mainEl = getMainContainer();
    if (!mainEl) return;
    mainEl.classList.remove('vc-route-enter');
    // Force single frame reflow to restart CSS keyframe cleanly
    void mainEl.offsetWidth;
    mainEl.classList.add('vc-route-enter');
    const cleanup = () => {
      mainEl.classList.remove('vc-route-enter');
    };
    mainEl.addEventListener('animationend', cleanup, { once: true });
    window.setTimeout(cleanup, 320);
  };

  const handleRouteChange = (isHistoryPop = false) => {
    saveScrollForCurrentRoute();
    const nextKey = normalizeRouteKey();
    if (nextKey === currentRouteKey) return;

    currentRouteKey = nextKey;
    lastRouteChangeAt = Date.now();
    progress.pulseRoute();
    triggerRouteReveal();

    if (config.scrollRestorationEnabled) {
      window.requestAnimationFrame(() => {
        const mainEl = getMainContainer();
        if (isHistoryPop && scrollPositions.has(nextKey)) {
          const saved = scrollPositions.get(nextKey);
          window.scrollTo({ top: saved.winY, behavior: 'auto' });
          if (mainEl && saved.mainY) mainEl.scrollTop = saved.mainY;
        } else {
          window.scrollTo({ top: 0, behavior: 'auto' });
          if (mainEl) mainEl.scrollTop = 0;
        }
      });
    }
  };

  const onHashChange = () => handleRouteChange(false);
  const onPopState = () => handleRouteChange(true);

  // Wrap history.pushState / replaceState safely for React Router BrowserRouter apps
  const origPushState = window.history.pushState.bind(window.history);
  const origReplaceState = window.history.replaceState.bind(window.history);
  window.history.pushState = function patchedPushState(...args) {
    saveScrollForCurrentRoute();
    const ret = origPushState(...args);
    handleRouteChange(false);
    return ret;
  };
  window.history.replaceState = function patchedReplaceState(...args) {
    const ret = origReplaceState(...args);
    currentRouteKey = normalizeRouteKey();
    return ret;
  };

  // Tab visibility focus revalidation (TanStack Query focusManager pattern)
  const onVisibilityChange = () => {
    if (document.visibilityState === 'hidden') {
      hiddenAt = Date.now();
    } else if (document.visibilityState === 'visible') {
      if (hiddenAt && Date.now() - hiddenAt >= config.swrStaleMs) {
        for (const rec of swrCache.values()) {
          rec.stale = true;
        }
        log('Tab refocused after >=15s -> marked SWR entries stale for background refresh');
      }
      hiddenAt = 0;
    }
  };

  const onAuthResetEvent = () => clearCache();

  document.addEventListener('pointerover', onPointerOver, { passive: true });
  document.addEventListener('pointerout', onPointerOut, { passive: true });
  document.addEventListener('click', onClickCapture, { capture: true, passive: true });
  window.addEventListener('hashchange', onHashChange);
  window.addEventListener('popstate', onPopState);
  document.addEventListener('visibilitychange', onVisibilityChange);
  window.addEventListener('vina:auth-changed', onAuthResetEvent);

  const controller = {
    version: '1.0.0',
    config,
    stats,
    progress,
    clearCache,
    invalidatePrefix: (prefix) => invalidateByMutationPath(prefix),
    prefetchUrl,
    prefetchRoute,
    withViewTransition: withVinaViewTransition,
    createSmoothDebouncer,
    uninstall: () => {
      window.fetch = rawFetch;
      window.history.pushState = origPushState;
      window.history.replaceState = origReplaceState;
      document.removeEventListener('pointerover', onPointerOver);
      document.removeEventListener('pointerout', onPointerOut);
      document.removeEventListener('click', onClickCapture, { capture: true });
      window.removeEventListener('hashchange', onHashChange);
      window.removeEventListener('popstate', onPopState);
      document.removeEventListener('visibilitychange', onVisibilityChange);
      window.removeEventListener('vina:auth-changed', onAuthResetEvent);
      progress.destroy();
      swrCache.clear();
      inFlight.clear();
      document.documentElement.classList.remove('vc-smooth-ready');
      delete window[GLOBAL_KEY];
    },
  };

  window[GLOBAL_KEY] = controller;
  return controller;
}

export default installVinaSmoothRuntime;
