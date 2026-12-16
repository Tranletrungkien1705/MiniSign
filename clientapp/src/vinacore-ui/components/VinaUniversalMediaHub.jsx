import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';

const ACCEPTED_MEDIA_TYPES =
  'image/png,image/jpeg,image/webp,image/svg+xml,application/pdf,video/mp4,video/webm';

const MEDIA_CATEGORIES = [
  { id: 'all', label: 'Tất cả' },
  { id: 'image', label: 'Ảnh (PNG/JPG)' },
  { id: 'pdf', label: 'Tài liệu PDF' },
  { id: 'video', label: 'Video (MP4/WebM)' },
];

const MEDIA_HUB_STYLE_ID = 'vc-universal-media-hub-css';

const MEDIA_HUB_CSS = `
.vmh-trigger-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 6px;
  height: 34px;
  min-width: 34px;
  padding: 0 11px;
  border-radius: 9px;
  border: 1px solid #cbd5e1;
  background: #ffffff;
  color: #0f172a;
  font-family: inherit;
  font-size: 12.5px;
  font-weight: 650;
  cursor: pointer;
  white-space: nowrap;
  transition: background-color 150ms ease, border-color 150ms ease, color 150ms ease, transform 90ms ease;
}
.vmh-trigger-btn:hover {
  background: #ecfdf5;
  border-color: #a7f3d0;
  color: #00703c;
}
.vmh-trigger-btn:active {
  transform: scale(0.98);
}
.vmh-backdrop {
  position: fixed;
  inset: 0;
  background: rgba(15, 23, 42, 0.56);
  backdrop-filter: blur(4px);
  -webkit-backdrop-filter: blur(4px);
  z-index: 1520;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 16px;
  box-sizing: border-box;
  animation: vmhFadeIn 160ms ease-out both;
}
@keyframes vmhFadeIn {
  from { opacity: 0; }
  to { opacity: 1; }
}
@keyframes vmhModalIn {
  from { opacity: 0; transform: translate3d(0, 14px, 0) scale(0.985); }
  to { opacity: 1; transform: translate3d(0, 0, 0) scale(1); }
}
.vmh-modal {
  width: min(980px, 94vw);
  max-width: 100%;
  height: min(86dvh, 820px);
  max-height: 92dvh;
  background: #ffffff;
  border-radius: 16px;
  border: 1px solid rgba(15, 23, 42, 0.1);
  box-shadow: 0 24px 64px rgba(15, 23, 42, 0.28);
  display: flex;
  flex-direction: column;
  overflow: hidden;
  font-family: Inter, 'Be Vietnam Pro', system-ui, -apple-system, sans-serif;
  color: #0f172a;
  animation: vmhModalIn 210ms cubic-bezier(0.16, 1, 0.3, 1) both;
}
.vmh-head {
  padding: 14px 18px;
  border-bottom: 1px solid #e2e8f0;
  background: linear-gradient(135deg, #f0fdf4 0%, #ffffff 100%);
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  flex-shrink: 0;
}
.vmh-head-title {
  margin: 0;
  font-size: 16px;
  font-weight: 800;
  color: #0f172a;
  line-height: 1.25;
}
.vmh-head-sub {
  margin: 2px 0 0;
  font-size: 12px;
  color: #475569;
}
.vmh-close-btn {
  width: 36px;
  height: 36px;
  flex-shrink: 0;
  border-radius: 10px;
  border: 1px solid #e2e8f0;
  background: #ffffff;
  color: #334155;
  font-size: 18px;
  cursor: pointer;
  display: inline-flex;
  align-items: center;
  justify-content: center;
}
.vmh-close-btn:hover {
  background: #f1f5f9;
  color: #0f172a;
}
.vmh-hub {
  display: flex;
  flex-direction: column;
  flex: 1 1 auto;
  min-height: 0;
  width: 100%;
  max-width: 100%;
  overflow: hidden;
}
.vmh-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 12px 18px;
  border-bottom: 1px solid #e2e8f0;
  background: #f8fafc;
  flex-shrink: 0;
}
.vmh-tabs {
  display: flex;
  align-items: center;
  gap: 6px;
  overflow-x: auto;
  -webkit-overflow-scrolling: touch;
  max-width: 100%;
  scrollbar-width: none;
}
.vmh-tabs::-webkit-scrollbar {
  display: none;
}
.vmh-tab {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  padding: 7px 12px;
  min-height: 36px;
  border-radius: 999px;
  border: 1px solid #cbd5e1;
  background: #ffffff;
  color: #334155;
  font-family: inherit;
  font-size: 12.5px;
  font-weight: 650;
  white-space: nowrap;
  cursor: pointer;
  flex-shrink: 0;
  transition: all 140ms ease;
}
.vmh-tab:hover {
  border-color: #00703c;
  color: #00703c;
  background: #f0fdf4;
}
.vmh-tab.active {
  background: #00703c;
  border-color: #00703c;
  color: #ffffff;
}
.vmh-tab-count {
  font-size: 11px;
  font-weight: 700;
  padding: 1px 6px;
  border-radius: 999px;
  background: rgba(15, 23, 42, 0.08);
  font-variant-numeric: tabular-nums;
}
.vmh-tab.active .vmh-tab-count {
  background: rgba(255, 255, 255, 0.22);
  color: #ffffff;
}
.vmh-search-box {
  display: flex;
  align-items: center;
  gap: 8px;
  flex: 1 1 200px;
  max-width: 300px;
  min-width: 0;
}
.vmh-search-input {
  width: 100%;
  min-width: 0;
  height: 36px;
  padding: 0 11px;
  border-radius: 9px;
  border: 1px solid #cbd5e1;
  background: #ffffff;
  color: #0f172a;
  font-family: inherit;
  font-size: 13px;
  box-sizing: border-box;
}
.vmh-search-input:focus {
  outline: none;
  border-color: #00703c;
  box-shadow: 0 0 0 3px rgba(0, 112, 60, 0.14);
}
.vmh-body {
  flex: 1 1 auto;
  min-height: 0;
  overflow-y: auto;
  overflow-x: hidden;
  padding: 16px 18px 20px;
  display: flex;
  flex-direction: column;
  gap: 14px;
}
.vmh-notice {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  padding: 10px 13px;
  border-radius: 11px;
  font-size: 12.5px;
  line-height: 1.45;
  border: 1px solid #fde68a;
  background: #fffbeb;
  color: #92400e;
}
.vmh-notice.is-error {
  border-color: #fecaca;
  background: #fef2f2;
  color: #991b1b;
}
.vmh-notice.is-success {
  border-color: #a7f3d0;
  background: #ecfdf5;
  color: #065f46;
}
.vmh-dropzone {
  border: 1.5px dashed #94a3b8;
  border-radius: 13px;
  background: #f8fafc;
  padding: 14px 16px;
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  cursor: pointer;
  transition: border-color 150ms ease, background-color 150ms ease;
}
.vmh-dropzone:hover,
.vmh-dropzone.is-dragover {
  border-color: #00703c;
  background: #f0fdf4;
}
.vmh-dropzone-text {
  display: flex;
  flex-direction: column;
  gap: 2px;
  min-width: 0;
}
.vmh-dropzone-title {
  font-size: 13.5px;
  font-weight: 700;
  color: #0f172a;
}
.vmh-dropzone-hint {
  font-size: 12px;
  color: #64748b;
}
.vmh-btn {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  gap: 6px;
  padding: 8px 13px;
  min-height: 36px;
  border-radius: 9px;
  border: 1px solid #cbd5e1;
  background: #ffffff;
  color: #0f172a;
  font-family: inherit;
  font-size: 12.5px;
  font-weight: 650;
  text-decoration: none;
  cursor: pointer;
  white-space: nowrap;
  transition: background-color 140ms ease, border-color 140ms ease, color 140ms ease;
}
.vmh-btn:hover:not(:disabled) {
  background: #f1f5f9;
}
.vmh-btn:disabled,
.vmh-btn.is-locked {
  opacity: 0.55;
  cursor: not-allowed;
}
.vmh-btn-primary {
  background: #00703c;
  border-color: #00703c;
  color: #ffffff;
}
.vmh-btn-primary:hover:not(:disabled) {
  background: #005a30;
}
.vmh-btn-pdf {
  background: #fef2f2;
  border-color: #fecaca;
  color: #b91c1c;
}
.vmh-btn-pdf:hover:not(:disabled) {
  background: #fee2e2;
}
.vmh-preview-stage {
  border: 1px solid #cbd5e1;
  border-radius: 14px;
  background: #f8fafc;
  overflow: hidden;
  display: flex;
  flex-direction: column;
}
.vmh-preview-head {
  padding: 10px 14px;
  border-bottom: 1px solid #e2e8f0;
  background: #ffffff;
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
}
.vmh-preview-name {
  font-size: 13.5px;
  font-weight: 700;
  color: #0f172a;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  max-width: 100%;
}
.vmh-preview-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}
.vmh-preview-content {
  padding: 12px;
  background: #f1f5f9;
}
.vmh-pdf-iframe {
  width: 100%;
  height: 440px;
  border: 1px solid #cbd5e1;
  border-radius: 10px;
  background: #ffffff;
  display: block;
}
.vmh-grid {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(190px, 1fr));
  gap: 12px;
  width: 100%;
  min-width: 0;
}
.vmh-card {
  border: 1px solid #e2e8f0;
  border-radius: 12px;
  background: #ffffff;
  overflow: hidden;
  display: flex;
  flex-direction: column;
  min-width: 0;
  transition: border-color 150ms ease, box-shadow 160ms ease, transform 150ms ease;
}
.vmh-card:hover {
  border-color: #00703c;
  box-shadow: 0 8px 22px rgba(15, 23, 42, 0.08);
  transform: translateY(-1px);
}
.vmh-card.is-selected {
  border-color: #00703c;
  box-shadow: 0 0 0 2px rgba(0, 112, 60, 0.2);
}
.vmh-thumb-wrap {
  position: relative;
  width: 100%;
  aspect-ratio: 16 / 10;
  background: #f1f5f9;
  display: flex;
  align-items: center;
  justify-content: center;
  overflow: hidden;
  cursor: pointer;
  border: none;
  padding: 0;
}
.vmh-thumb-wrap img {
  width: 100%;
  height: 100%;
  object-fit: cover;
  display: block;
}
.vmh-thumb-badge {
  position: absolute;
  top: 8px;
  left: 8px;
  padding: 2px 7px;
  border-radius: 999px;
  font-size: 10.5px;
  font-weight: 800;
  letter-spacing: 0.02em;
  background: rgba(15, 23, 42, 0.78);
  color: #ffffff;
}
.vmh-thumb-badge.is-pdf {
  background: #dc2626;
}
.vmh-thumb-badge.is-video {
  background: #2563eb;
}
.vmh-thumb-badge.is-image {
  background: #00703c;
}
.vmh-card-meta {
  padding: 10px 11px;
  display: flex;
  flex-direction: column;
  gap: 6px;
  flex: 1 1 auto;
}
.vmh-card-title {
  font-size: 12.5px;
  font-weight: 700;
  color: #0f172a;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.vmh-card-sub {
  font-size: 11px;
  color: #64748b;
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 6px;
  font-variant-numeric: tabular-nums;
}
.vmh-card-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-top: auto;
  padding-top: 4px;
}
.vmh-card-btn {
  flex: 1 1 auto;
  min-height: 30px;
  padding: 4px 8px;
  border-radius: 8px;
  border: 1px solid #cbd5e1;
  background: #f8fafc;
  color: #0f172a;
  font-family: inherit;
  font-size: 11.5px;
  font-weight: 650;
  text-align: center;
  text-decoration: none;
  cursor: pointer;
}
.vmh-card-btn:hover:not(:disabled) {
  background: #ecfdf5;
  border-color: #00703c;
  color: #00703c;
}
.vmh-card-btn:disabled {
  opacity: 0.52;
  cursor: not-allowed;
}
.vmh-empty {
  padding: 28px 16px;
  text-align: center;
  border: 1px dashed #cbd5e1;
  border-radius: 12px;
  background: #f8fafc;
  color: #475569;
  font-size: 13px;
}
.vmh-lightbox {
  position: fixed;
  inset: 0;
  z-index: 1620;
  background: rgba(15, 23, 42, 0.88);
  backdrop-filter: blur(5px);
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: 16px;
  gap: 12px;
}
.vmh-lightbox-bar {
  width: min(960px, 94vw);
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
  color: #ffffff;
}
.vmh-lightbox-img {
  max-width: min(94vw, 1100px);
  max-height: 78dvh;
  border-radius: 12px;
  box-shadow: 0 24px 64px rgba(0, 0, 0, 0.48);
  background: #ffffff;
  object-fit: contain;
  transition: transform 180ms ease;
}
.vmh-lightbox-img.is-zoomed {
  transform: scale(1.45);
  cursor: zoom-out;
}

@media (max-width: 639px) {
  .vmh-trigger-label {
    display: none;
  }
  .vmh-trigger-btn {
    padding: 0 9px;
  }
  .vmh-backdrop {
    align-items: flex-end;
    padding: 0;
  }
  .vmh-modal {
    width: 100vw;
    max-width: 100vw;
    height: 90dvh;
    max-height: 90dvh;
    border-radius: 16px 16px 0 0;
    padding-bottom: env(safe-area-inset-bottom, 0px);
  }
  .vmh-head {
    padding: 12px 14px;
  }
  .vmh-toolbar {
    padding: 10px 14px;
  }
  .vmh-search-box {
    max-width: 100%;
    flex: 1 1 100%;
  }
  .vmh-search-input {
    font-size: 16px;
    height: 42px;
  }
  .vmh-body {
    padding: 12px 14px calc(16px + env(safe-area-inset-bottom, 0px));
  }
  .vmh-grid {
    grid-template-columns: minmax(0, 1fr);
  }
  .vmh-pdf-iframe {
    height: 340px;
  }
  .vmh-btn,
  .vmh-tab {
    min-height: 40px;
  }
}

@media (min-width: 640px) and (max-width: 1199px) {
  .vmh-modal {
    width: min(680px, 92vw);
    max-width: 92vw;
  }
  .vmh-grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}
`;

function injectMediaHubStyles() {
  if (typeof document === 'undefined') return;
  if (document.getElementById(MEDIA_HUB_STYLE_ID)) return;
  const styleEl = document.createElement('style');
  styleEl.id = MEDIA_HUB_STYLE_ID;
  styleEl.textContent = MEDIA_HUB_CSS;
  document.head.appendChild(styleEl);
}

function detectMediaCategory(item) {
  const explicit = String(item?.category || item?.mediaType || item?.type || '').toLowerCase();
  if (explicit === 'image' || explicit === 'img' || explicit.startsWith('image/')) return 'image';
  if (explicit === 'pdf' || explicit === 'application/pdf') return 'pdf';
  if (explicit === 'video' || explicit.startsWith('video/')) return 'video';

  const mime = String(item?.mimeType || item?.contentType || '').toLowerCase();
  if (mime.startsWith('image/')) return 'image';
  if (mime === 'application/pdf') return 'pdf';
  if (mime.startsWith('video/')) return 'video';

  const probe = String(item?.url || item?.fileName || item?.name || '').split('?')[0].toLowerCase();
  if (/\.(png|jpe?g|webp|svg|gif)$/.test(probe)) return 'image';
  if (/\.pdf$/.test(probe)) return 'pdf';
  if (/\.(mp4|webm)$/.test(probe)) return 'video';
  return 'image';
}

function formatFileSize(bytes) {
  const n = Number(bytes);
  if (!Number.isFinite(n) || n <= 0) return '';
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / (1024 * 1024)).toFixed(2)} MB`;
}

function normalizeMediaItem(raw, idx = 0) {
  if (!raw || typeof raw !== 'object') return null;
  const url = String(raw.url || raw.downloadUrl || raw.previewUrl || raw.src || raw.path || '').trim();
  if (!url) return null;
  const name = String(raw.name || raw.fileName || raw.originalName || raw.title || url.split('/').pop() || `Tệp #${idx + 1}`);
  const category = detectMediaCategory({ ...raw, name, url });
  return {
    id: String(raw.id || raw.mediaId || raw.key || `${category}-${idx}-${name}`),
    name,
    url,
    category,
    mimeType: String(raw.mimeType || raw.contentType || ''),
    size: Number(raw.size || raw.sizeBytes || raw.fileSize || 0),
    createdAt: raw.createdAt || raw.uploadedAt || null,
    isLocal: Boolean(raw.isLocal),
  };
}

function extractMediaList(payload) {
  const rawList = Array.isArray(payload)
    ? payload
    : Array.isArray(payload?.items)
      ? payload.items
      : Array.isArray(payload?.data)
        ? payload.data
        : Array.isArray(payload?.files)
          ? payload.files
          : [];
  return rawList.map((item, idx) => normalizeMediaItem(item, idx)).filter(Boolean);
}

const MediaIcon = () => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <rect x="3" y="4" width="18" height="16" rx="2" />
    <circle cx="8.5" cy="9.5" r="1.5" />
    <path d="m21 15-4.5-4.5a1.5 1.5 0 0 0-2.1 0L7 18" />
  </svg>
);

const PdfGlyph = () => (
  <svg width="38" height="38" viewBox="0 0 24 24" fill="none" stroke="#dc2626" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z" />
    <polyline points="14 2 14 8 20 8" />
    <line x1="8" y1="13" x2="16" y2="13" />
    <line x1="8" y1="17" x2="13" y2="17" />
  </svg>
);

const VideoGlyph = () => (
  <svg width="40" height="40" viewBox="0 0 24 24" fill="none" stroke="#2563eb" strokeWidth="1.7" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <rect x="2" y="4" width="20" height="16" rx="2.5" />
    <polygon points="10 9 16 12 10 15 10 9" fill="#2563eb" stroke="none" />
  </svg>
);

/**
 * VinaUniversalMediaHub — Trung tâm Đa phương tiện PNG/JPG/PDF/MP4 dùng chung cho toàn bộ 40 App VinaCore.
 */
export function VinaUniversalMediaHub({
  apiBase = '',
  brandName = 'VinaCore',
  initialCategory = 'all',
  onSelectMedia = null,
}) {
  injectMediaHubStyles();

  const [items, setItems] = useState([]);
  const [loading, setLoading] = useState(true);
  const [uploading, setUploading] = useState(false);
  const [endpointMissing, setEndpointMissing] = useState(false);
  const [statusMsg, setStatusMsg] = useState('');
  const [errorMsg, setErrorMsg] = useState('');
  const [activeCategory, setActiveCategory] = useState(initialCategory);
  const [searchQuery, setSearchQuery] = useState('');
  const [dragOver, setDragOver] = useState(false);
  const [selectedItem, setSelectedItem] = useState(null);
  const [lightboxItem, setLightboxItem] = useState(null);
  const [lightboxZoomed, setLightboxZoomed] = useState(false);
  const [pdfUnlocked, setPdfUnlocked] = useState({});

  const fileInputRef = useRef(null);
  const videoRef = useRef(null);
  const localBlobUrlsRef = useRef([]);

  const normalizedBase = String(apiBase || '').replace(/\/+$/, '');

  const fetchMedia = useCallback(async () => {
    setLoading(true);
    setErrorMsg('');
    try {
      const resp = await fetch(`${normalizedBase}/api/v1/vina-media`, {
        method: 'GET',
        credentials: 'include',
        headers: { Accept: 'application/json' },
      });
      if (resp.status === 404 || resp.status === 405 || resp.status === 501) {
        setEndpointMissing(true);
        setLoading(false);
        return;
      }
      if (!resp.ok) {
        throw new Error(`Máy chủ trả về mã HTTP ${resp.status}`);
      }
      const json = await resp.json().catch(() => []);
      const serverItems = extractMediaList(json);
      setEndpointMissing(false);
      setItems((prev) => {
        const localOnly = prev.filter((it) => it.isLocal);
        return [...localOnly, ...serverItems];
      });
    } catch (err) {
      setEndpointMissing(true);
      if (err && err.message && !/failed to fetch|network/i.test(err.message)) {
        setErrorMsg(`Không thể tải danh sách Media (${err.message}).`);
      }
    } finally {
      setLoading(false);
    }
  }, [normalizedBase]);

  useEffect(() => {
    fetchMedia();
    return () => {
      localBlobUrlsRef.current.forEach((blobUrl) => {
        try {
          URL.revokeObjectURL(blobUrl);
        } catch (_err) {
          // Bỏ qua nếu URL đã thu hồi
        }
      });
      localBlobUrlsRef.current = [];
    };
  }, [fetchMedia]);

  useEffect(() => {
    setActiveCategory(initialCategory || 'all');
  }, [initialCategory]);

  // Fallback tự mở khóa nút Tải PDF sau khi panel xem trước mở (đảm bảo hoạt động cả khi trình duyệt chặn onLoad cross-origin)
  useEffect(() => {
    if (!selectedItem || selectedItem.category !== 'pdf') return undefined;
    if (pdfUnlocked[selectedItem.id]) return undefined;
    const timer = window.setTimeout(() => {
      setPdfUnlocked((prev) => ({ ...prev, [selectedItem.id]: true }));
    }, 1100);
    return () => window.clearTimeout(timer);
  }, [selectedItem, pdfUnlocked]);

  useEffect(() => {
    if (!lightboxItem) return undefined;
    const onKey = (e) => {
      if (e.key === 'Escape') {
        setLightboxItem(null);
        setLightboxZoomed(false);
      }
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [lightboxItem]);

  const counts = useMemo(() => {
    const c = { all: items.length, image: 0, pdf: 0, video: 0 };
    items.forEach((it) => {
      if (c[it.category] !== undefined) c[it.category] += 1;
    });
    return c;
  }, [items]);

  const filteredItems = useMemo(() => {
    const q = searchQuery.trim().toLowerCase();
    return items.filter((it) => {
      if (activeCategory !== 'all' && it.category !== activeCategory) return false;
      if (q && !it.name.toLowerCase().includes(q)) return false;
      return true;
    });
  }, [items, activeCategory, searchQuery]);

  const handleFilesSelected = async (fileList) => {
    const files = Array.from(fileList || []).filter(Boolean);
    if (files.length === 0) return;

    setUploading(true);
    setErrorMsg('');
    setStatusMsg('');

    let uploadedCount = 0;
    let localPreviewCount = 0;
    const addedItems = [];

    for (const file of files) {
      const cat = detectMediaCategory({ name: file.name, mimeType: file.type });
      try {
        const formData = new FormData();
        formData.append('file', file);
        formData.append('category', cat);
        formData.append('appName', brandName);

        const resp = await fetch(`${normalizedBase}/api/v1/vina-media/upload`, {
          method: 'POST',
          credentials: 'include',
          body: formData,
        });

        if (resp.status === 404 || resp.status === 405 || resp.status === 501) {
          throw new Error('ENDPOINT_UNAVAILABLE');
        }
        if (!resp.ok) {
          throw new Error(`HTTP ${resp.status}`);
        }

        const payload = await resp.json().catch(() => null);
        const normalized = normalizeMediaItem(payload?.item || payload?.data || payload, Date.now());
        if (normalized) {
          addedItems.push(normalized);
        }
        uploadedCount += 1;
      } catch (err) {
        const blobUrl = URL.createObjectURL(file);
        localBlobUrlsRef.current.push(blobUrl);
        addedItems.push({
          id: `local-${Date.now()}-${Math.random().toString(36).slice(2, 7)}`,
          name: file.name,
          url: blobUrl,
          category: cat,
          mimeType: file.type || '',
          size: file.size || 0,
          createdAt: new Date().toISOString(),
          isLocal: true,
        });
        localPreviewCount += 1;
        if (err && err.message === 'ENDPOINT_UNAVAILABLE') {
          setEndpointMissing(true);
        }
      }
    }

    if (addedItems.length > 0) {
      setItems((prev) => [...addedItems, ...prev]);
      const first = addedItems[0];
      if (first.category === 'pdf' || first.category === 'video') {
        setSelectedItem(first);
      } else if (first.category === 'image' && addedItems.length === 1) {
        setLightboxItem(first);
        setLightboxZoomed(false);
      }
    }

    if (uploadedCount > 0 && localPreviewCount === 0) {
      setStatusMsg(`Đã tải lên thành công ${uploadedCount} tệp đa phương tiện.`);
      fetchMedia();
    } else if (localPreviewCount > 0 && uploadedCount === 0) {
      setStatusMsg(`Đã mở ${localPreviewCount} tệp ở chế độ xem trước trực tiếp trên trình duyệt.`);
    } else if (uploadedCount > 0 && localPreviewCount > 0) {
      setStatusMsg(`Đã tải lên ${uploadedCount} tệp và mở xem trước cục bộ ${localPreviewCount} tệp.`);
    }

    setUploading(false);
    if (fileInputRef.current) fileInputRef.current.value = '';
  };

  const handleOpenPreview = (item) => {
    if (item.category === 'image') {
      setLightboxItem(item);
      setLightboxZoomed(false);
      onSelectMedia?.(item);
      return;
    }
    setSelectedItem(item);
    onSelectMedia?.(item);
  };

  const handleVideoFullscreen = () => {
    const el = videoRef.current;
    if (!el) return;
    try {
      if (typeof el.requestFullscreen === 'function') {
        el.requestFullscreen();
      } else if (typeof el.webkitEnterFullscreen === 'function') {
        el.webkitEnterFullscreen();
      }
    } catch (_err) {
      // Trình duyệt hạn chế chế độ toàn màn hình theo chính sách cử chỉ
    }
  };

  const activePdfUnlocked = selectedItem?.category === 'pdf' && Boolean(pdfUnlocked[selectedItem.id]);

  return (
    <div className="vmh-hub">
      <div className="vmh-toolbar">
        <div className="vmh-tabs" role="tablist" aria-label="Phân loại tệp đa phương tiện">
          {MEDIA_CATEGORIES.map((tab) => (
            <button
              key={tab.id}
              type="button"
              role="tab"
              aria-selected={activeCategory === tab.id}
              className={`vmh-tab${activeCategory === tab.id ? ' active' : ''}`}
              onClick={() => setActiveCategory(tab.id)}
            >
              <span>{tab.label}</span>
              <span className="vmh-tab-count">{counts[tab.id] ?? 0}</span>
            </button>
          ))}
        </div>

        <div className="vmh-search-box">
          <input
            type="search"
            className="vmh-search-input"
            value={searchQuery}
            onChange={(e) => setSearchQuery(e.target.value)}
            placeholder="Tìm theo tên tệp..."
            aria-label="Tìm kiếm tệp đa phương tiện"
          />
          <button
            type="button"
            className="vmh-btn"
            onClick={fetchMedia}
            disabled={loading}
            title="Tải lại thư viện"
          >
            {loading ? '...' : 'Làm mới'}
          </button>
        </div>
      </div>

      <div className="vmh-body">
        {endpointMissing && (
          <div className="vmh-notice" role="status">
            <span>
              <strong>Chế độ tương thích:</strong> Máy chủ hiện tại chưa bật API <code>/api/v1/vina-media</code>. Bạn vẫn có thể kéo-thả hoặc chọn tệp PNG, JPG, PDF, MP4 bên dưới để xem trước trực tiếp ngay lập tức.
            </span>
            <button type="button" className="vmh-btn" onClick={fetchMedia}>
              Kiểm tra lại
            </button>
          </div>
        )}

        {errorMsg && (
          <div className="vmh-notice is-error" role="alert">
            <span>{errorMsg}</span>
          </div>
        )}

        {statusMsg && (
          <div className="vmh-notice is-success" role="status">
            <span>{statusMsg}</span>
          </div>
        )}

        <div
          className={`vmh-dropzone${dragOver ? ' is-dragover' : ''}`}
          role="button"
          tabIndex={0}
          onClick={() => fileInputRef.current?.click()}
          onKeyDown={(e) => {
            if (e.key === 'Enter' || e.key === ' ') {
              e.preventDefault();
              fileInputRef.current?.click();
            }
          }}
          onDragOver={(e) => {
            e.preventDefault();
            setDragOver(true);
          }}
          onDragLeave={() => setDragOver(false)}
          onDrop={(e) => {
            e.preventDefault();
            setDragOver(false);
            handleFilesSelected(e.dataTransfer?.files);
          }}
        >
          <div className="vmh-dropzone-text">
            <span className="vmh-dropzone-title">
              {uploading ? 'Đang tải tệp lên kho Media...' : 'Kéo-thả hoặc nhấn để tải tệp lên'}
            </span>
            <span className="vmh-dropzone-hint">
              Hỗ trợ Ảnh (PNG, JPG, WebP, SVG), Tài liệu PDF xem trực tiếp và Video MP4 / WebM
            </span>
          </div>
          <button
            type="button"
            className="vmh-btn vmh-btn-primary"
            disabled={uploading}
            onClick={(e) => {
              e.stopPropagation();
              fileInputRef.current?.click();
            }}
          >
            {uploading ? 'Đang xử lý...' : '+ Chọn tệp'}
          </button>
          <input
            ref={fileInputRef}
            type="file"
            multiple
            accept={ACCEPTED_MEDIA_TYPES}
            style={{ display: 'none' }}
            onChange={(e) => handleFilesSelected(e.target.files)}
          />
        </div>

        {selectedItem && (selectedItem.category === 'pdf' || selectedItem.category === 'video') && (
          <section className="vmh-preview-stage" aria-label="Khung xem trước trực tiếp">
            <div className="vmh-preview-head">
              <div style={{ minWidth: 0, flex: '1 1 220px' }}>
                <div className="vmh-preview-name" title={selectedItem.name}>
                  {selectedItem.category === 'pdf' ? '📄 ' : '🎬 '}
                  {selectedItem.name}
                </div>
                <div style={{ fontSize: 11.5, color: '#64748b' }}>
                  {selectedItem.category === 'pdf'
                    ? (activePdfUnlocked ? 'Đã xem trước trực tiếp — nút Tải PDF đã sẵn sàng' : 'Đang mở bản xem trước PDF trực tiếp...')
                    : 'Trình phát Video HTML5 trực tiếp'}
                  {selectedItem.size > 0 ? ` · ${formatFileSize(selectedItem.size)}` : ''}
                </div>
              </div>
              <div className="vmh-preview-actions">
                {selectedItem.category === 'pdf' ? (
                  activePdfUnlocked ? (
                    <a
                      href={selectedItem.url}
                      download={selectedItem.name}
                      target="_blank"
                      rel="noopener noreferrer"
                      className="vmh-btn vmh-btn-pdf"
                    >
                      ⬇ Tải PDF
                    </a>
                  ) : (
                    <button
                      type="button"
                      className="vmh-btn vmh-btn-pdf is-locked"
                      disabled
                      title="Đang tải bản xem trước PDF"
                    >
                      🔒 Đang mở xem trước...
                    </button>
                  )
                ) : (
                  <>
                    <button type="button" className="vmh-btn" onClick={handleVideoFullscreen}>
                      ⛶ Toàn màn hình
                    </button>
                    <a
                      href={selectedItem.url}
                      download={selectedItem.name}
                      target="_blank"
                      rel="noopener noreferrer"
                      className="vmh-btn vmh-btn-primary"
                    >
                      ⬇ Tải video
                    </a>
                  </>
                )}
                <button
                  type="button"
                  className="vmh-btn"
                  onClick={() => setSelectedItem(null)}
                >
                  Đóng khung xem
                </button>
              </div>
            </div>

            <div className="vmh-preview-content">
              {selectedItem.category === 'pdf' ? (
                <object
                  data={selectedItem.url}
                  type="application/pdf"
                  aria-label={`Xem trước PDF: ${selectedItem.name}`}
                  className="vmh-pdf-iframe"
                  onLoad={() =>
                    setPdfUnlocked((prev) => ({ ...prev, [selectedItem.id]: true }))
                  }
                >
                  <div style={{ padding: 20, textAlign: 'center', fontSize: 13 }}>
                    Trình duyệt không hỗ trợ nhúng PDF trực tiếp.{' '}
                    <a
                      href={selectedItem.url}
                      target="_blank"
                      rel="noopener noreferrer"
                      onClick={() =>
                        setPdfUnlocked((prev) => ({ ...prev, [selectedItem.id]: true }))
                      }
                    >
                      Mở PDF trong tab mới
                    </a>
                  </div>
                </object>
              ) : (
                <video
                  ref={videoRef}
                  src={selectedItem.url}
                  controls
                  playsInline
                  preload="metadata"
                  style={{
                    width: '100%',
                    maxHeight: 420,
                    borderRadius: 12,
                    background: '#0f172a',
                    display: 'block',
                  }}
                />
              )}
            </div>
          </section>
        )}

        {loading && items.length === 0 ? (
          <div className="vmh-empty">Đang tải thư viện đa phương tiện...</div>
        ) : filteredItems.length === 0 ? (
          <div className="vmh-empty">
            Chưa có tệp nào trong mục này. Kéo-thả hoặc nhấn <strong>+ Chọn tệp</strong> để thêm Ảnh (PNG/JPG), PDF hoặc Video (MP4/WebM).
          </div>
        ) : (
          <div className="vmh-grid">
            {filteredItems.map((item) => {
              const isSelected = selectedItem?.id === item.id;
              const isPdfReady = Boolean(pdfUnlocked[item.id]);
              return (
                <article
                  key={item.id}
                  className={`vmh-card${isSelected ? ' is-selected' : ''}`}
                >
                  <button
                    type="button"
                    className="vmh-thumb-wrap"
                    onClick={() => handleOpenPreview(item)}
                    aria-label={`Xem trước ${item.name}`}
                  >
                    {item.category === 'image' ? (
                      <img src={item.url} alt={item.name} loading="lazy" />
                    ) : item.category === 'pdf' ? (
                      <PdfGlyph />
                    ) : (
                      <VideoGlyph />
                    )}
                    <span className={`vmh-thumb-badge is-${item.category}`}>
                      {item.category === 'image' ? 'ẢNH' : item.category === 'pdf' ? 'PDF' : 'VIDEO'}
                    </span>
                  </button>

                  <div className="vmh-card-meta">
                    <div className="vmh-card-title" title={item.name}>
                      {item.name}
                    </div>
                    <div className="vmh-card-sub">
                      <span>{item.isLocal ? 'Xem trước cục bộ' : 'Kho Media'}</span>
                      <span>{formatFileSize(item.size)}</span>
                    </div>
                    <div className="vmh-card-actions">
                      <button
                        type="button"
                        className="vmh-card-btn"
                        onClick={() => handleOpenPreview(item)}
                      >
                        {item.category === 'image'
                          ? 'Phóng to'
                          : item.category === 'pdf'
                            ? 'Xem PDF'
                            : 'Phát video'}
                      </button>
                      {item.category === 'pdf' ? (
                        isPdfReady ? (
                          <a
                            href={item.url}
                            download={item.name}
                            target="_blank"
                            rel="noopener noreferrer"
                            className="vmh-card-btn"
                          >
                            Tải PDF
                          </a>
                        ) : (
                          <button
                            type="button"
                            className="vmh-card-btn"
                            disabled
                            title="Mở xem trước PDF trước khi tải"
                          >
                            Chờ xem
                          </button>
                        )
                      ) : (
                        <a
                          href={item.url}
                          download={item.name}
                          target="_blank"
                          rel="noopener noreferrer"
                          className="vmh-card-btn"
                        >
                          Tải về
                        </a>
                      )}
                    </div>
                  </div>
                </article>
              );
            })}
          </div>
        )}
      </div>

      {lightboxItem && typeof document !== 'undefined'
        ? createPortal(
            <div
              className="vmh-lightbox"
              role="dialog"
              aria-modal="true"
              aria-label={`Xem ảnh ${lightboxItem.name}`}
              onClick={(e) => {
                if (e.target === e.currentTarget) {
                  setLightboxItem(null);
                  setLightboxZoomed(false);
                }
              }}
            >
              <div className="vmh-lightbox-bar">
                <div style={{ fontWeight: 700, fontSize: 14, minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }}>
                  {lightboxItem.name}
                </div>
                <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8 }}>
                  <button
                    type="button"
                    className="vmh-btn"
                    onClick={() => setLightboxZoomed((z) => !z)}
                  >
                    {lightboxZoomed ? 'Thu gọn' : 'Phóng to'}
                  </button>
                  <a
                    href={lightboxItem.url}
                    download={lightboxItem.name}
                    target="_blank"
                    rel="noopener noreferrer"
                    className="vmh-btn vmh-btn-primary"
                  >
                    ⬇ Tải ảnh
                  </a>
                  <button
                    type="button"
                    className="vmh-btn"
                    onClick={() => {
                      setLightboxItem(null);
                      setLightboxZoomed(false);
                    }}
                  >
                    ✕ Đóng
                  </button>
                </div>
              </div>
              <img
                src={lightboxItem.url}
                alt={lightboxItem.name}
                className={`vmh-lightbox-img${lightboxZoomed ? ' is-zoomed' : ''}`}
                onClick={() => setLightboxZoomed((z) => !z)}
              />
            </div>,
            document.body
          )
        : null}
    </div>
  );
}

/**
 * VinaUniversalMediaModal — Cửa sổ nổi / Bottom-sheet responsive chứa VinaUniversalMediaHub.
 */
export function VinaUniversalMediaModal({
  open = false,
  onClose = null,
  apiBase = '',
  brandName = 'VinaCore',
  initialCategory = 'all',
  onSelectMedia = null,
}) {
  injectMediaHubStyles();

  useEffect(() => {
    if (!open) return undefined;
    const onKey = (e) => {
      if (e.key === 'Escape') onClose?.();
    };
    document.addEventListener('keydown', onKey);
    return () => document.removeEventListener('keydown', onKey);
  }, [open, onClose]);

  if (!open || typeof document === 'undefined') return null;

  return createPortal(
    <div
      className="vmh-backdrop"
      role="dialog"
      aria-modal="true"
      aria-label="Kho Media đa phương tiện"
      onClick={(e) => {
        if (e.target === e.currentTarget) onClose?.();
      }}
    >
      <div className="vmh-modal">
        <header className="vmh-head">
          <div style={{ minWidth: 0 }}>
            <h3 className="vmh-head-title">Thư viện Media · {brandName}</h3>
            <p className="vmh-head-sub">
              Quản lý, tải lên &amp; xem trực tiếp Ảnh (PNG/JPG), Tài liệu PDF và Video (MP4/WebM)
            </p>
          </div>
          <button
            type="button"
            className="vmh-close-btn"
            aria-label="Đóng Thư viện Media"
            onClick={() => onClose?.()}
          >
            ✕
          </button>
        </header>
        <VinaUniversalMediaHub
          apiBase={apiBase}
          brandName={brandName}
          initialCategory={initialCategory}
          onSelectMedia={onSelectMedia}
        />
      </div>
    </div>,
    document.body
  );
}

/**
 * VinaUniversalMediaButton — Nút "Media" nhỏ gọn trên thanh VinaSkyTopbar cho toàn bộ 40 ứng dụng.
 */
export function VinaUniversalMediaButton({
  apiBase = '',
  brandName = 'VinaCore',
  label = 'Media',
  className = '',
}) {
  injectMediaHubStyles();
  const [open, setOpen] = useState(false);
  const [initialCategory, setInitialCategory] = useState('all');

  useEffect(() => {
    if (typeof window === 'undefined') return undefined;
    const onOpenEvent = (ev) => {
      const cat = ev?.detail?.category || 'all';
      setInitialCategory(cat);
      setOpen(true);
    };
    window.addEventListener('vinacore:open-media-hub', onOpenEvent);
    return () => window.removeEventListener('vinacore:open-media-hub', onOpenEvent);
  }, []);

  return (
    <>
      <button
        type="button"
        data-testid="vina-media-btn"
        className={`vmh-trigger-btn vc-media-hub-btn${className ? ` ${className}` : ''}`}
        onClick={() => setOpen(true)}
        aria-label="Mở thư viện Media (Ảnh, PDF, Video)"
        title="Thư viện Media: Ảnh (PNG/JPG), PDF & Video (MP4/WebM)"
      >
        <MediaIcon />
        <span className="vmh-trigger-label">{label}</span>
      </button>

      <VinaUniversalMediaModal
        open={open}
        onClose={() => setOpen(false)}
        apiBase={apiBase}
        brandName={brandName}
        initialCategory={initialCategory}
      />
    </>
  );
}

export default VinaUniversalMediaHub;
