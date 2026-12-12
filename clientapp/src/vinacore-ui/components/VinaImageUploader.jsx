import React, { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import { useVinaI18n } from '../i18n/VinaI18nProvider.jsx';

const ImagePlusIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.85" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M21 12v7a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h7" />
    <line x1="16" x2="22" y1="5" y2="5" />
    <line x1="19" x2="19" y1="2" y2="8" />
    <circle cx="9" cy="9" r="2" />
    <path d="m21 15-3.086-3.086a2 2 0 0 0-2.828 0L6 21" />
  </svg>
);

const LoaderIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.85" strokeLinecap="round" strokeLinejoin="round" className="spin" aria-hidden="true">
    <path d="M21 12a9 9 0 1 1-6.219-8.56" />
  </svg>
);

const TrashIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.85" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M3 6h18" />
    <path d="M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6" />
    <path d="M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2" />
    <line x1="10" x2="10" y1="11" y2="17" />
    <line x1="14" x2="14" y1="11" y2="17" />
  </svg>
);

const ZoomInIcon = ({ size = 14 }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <circle cx="11" cy="11" r="8" />
    <line x1="21" y1="21" x2="16.65" y2="16.65" />
    <line x1="11" y1="8" x2="11" y2="14" />
    <line x1="8" y1="11" x2="14" y2="11" />
  </svg>
);

const ExternalLinkIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6" />
    <polyline points="15 3 21 3 21 9" />
    <line x1="10" y1="14" x2="21" y2="3" />
  </svg>
);

const DownloadIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.9" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4" />
    <polyline points="7 10 12 15 17 10" />
    <line x1="12" y1="15" x2="12" y2="3" />
  </svg>
);

const CloseIcon = () => (
  <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <line x1="18" y1="6" x2="6" y2="18" />
    <line x1="6" y1="6" x2="18" y2="18" />
  </svg>
);

function dataUrlToBlob(dataUrl) {
  const [header, body] = String(dataUrl).split(',', 2);
  const mimeMatch = header.match(/data:([^;]+)/i);
  const mime = mimeMatch ? mimeMatch[1] : 'image/png';
  if (header.includes(';base64')) {
    const bin = atob(body || '');
    const arr = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) arr[i] = bin.charCodeAt(i);
    return new Blob([arr], { type: mime });
  }
  return new Blob([decodeURIComponent(body || '')], { type: mime });
}

function guessExtFromSrc(src) {
  const s = String(src || '').toLowerCase();
  if (s.includes('image/svg') || s.includes('.svg')) return 'svg';
  if (s.includes('image/webp') || s.includes('.webp')) return 'webp';
  if (s.includes('image/jpeg') || s.includes('.jpg') || s.includes('.jpeg')) return 'jpg';
  return 'png';
}

function sanitizeFileName(name, fallbackExt = 'png') {
  const base = String(name || 'hinh-anh')
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/[^a-zA-Z0-9._-]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, 64) || 'hinh-anh';
  return /\.[a-z0-9]{2,5}$/i.test(base) ? base : `${base}.${fallbackExt}`;
}

async function openImageInNewTab(src) {
  if (!src || typeof window === 'undefined') return;
  try {
    if (String(src).startsWith('data:')) {
      const blob = dataUrlToBlob(src);
      const blobUrl = URL.createObjectURL(blob);
      window.open(blobUrl, '_blank', 'noopener,noreferrer');
      window.setTimeout(() => { try { URL.revokeObjectURL(blobUrl); } catch {} }, 60000);
      return;
    }
    window.open(src, '_blank', 'noopener,noreferrer');
  } catch {
    window.open(src, '_blank', 'noopener,noreferrer');
  }
}

async function downloadImageSrc(src, fileName) {
  if (!src || typeof document === 'undefined') return;
  const safeName = sanitizeFileName(fileName, guessExtFromSrc(src));
  try {
    let href = src;
    let revoke = false;
    if (String(src).startsWith('data:')) {
      href = URL.createObjectURL(dataUrlToBlob(src));
      revoke = true;
    } else if (!String(src).startsWith('blob:')) {
      const res = await fetch(src, { credentials: 'same-origin' });
      if (res.ok) {
        const blob = await res.blob();
        href = URL.createObjectURL(blob);
        revoke = true;
      }
    }
    const a = document.createElement('a');
    a.href = href;
    a.download = safeName;
    document.body.appendChild(a);
    a.click();
    a.remove();
    if (revoke) {
      window.setTimeout(() => { try { URL.revokeObjectURL(href); } catch {} }, 2500);
    }
  } catch {
    const a = document.createElement('a');
    a.href = src;
    a.download = safeName;
    a.target = '_blank';
    document.body.appendChild(a);
    a.click();
    a.remove();
  }
}

/**
 * Lightbox xem ảnh phóng to toàn màn hình (100% / 150% / 200%, Mở tab mới, Tải ảnh về, ESC / click nền).
 */
export function VinaImageLightbox({
  open = false,
  src = '',
  title = 'Xem ảnh chi tiết',
  subtitle = '',
  fileName = '',
  onClose = null,
}) {
  const [zoom, setZoom] = useState(100);
  const backdropDown = useRef(false);

  useEffect(() => {
    if (!open) return undefined;
    setZoom(100);
    const onKey = (e) => {
      if (e.key === 'Escape') onClose?.();
      else if (e.key === '+' || e.key === '=') setZoom((z) => Math.min(200, z + 50));
      else if (e.key === '-') setZoom((z) => Math.max(100, z - 50));
    };
    const prevOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    window.addEventListener('keydown', onKey);
    return () => {
      document.body.style.overflow = prevOverflow;
      window.removeEventListener('keydown', onKey);
    };
  }, [open, src, onClose]);

  if (!open || !src || typeof document === 'undefined') return null;

  const zoomLevels = [100, 150, 200];

  const modalNode = (
    <div
      className="vc-lightbox-backdrop"
      role="dialog"
      aria-modal="true"
      aria-label={title || 'Xem ảnh chi tiết'}
      onMouseDown={(e) => { backdropDown.current = e.target === e.currentTarget; }}
      onClick={(e) => {
        if (backdropDown.current && e.target === e.currentTarget) onClose?.();
        backdropDown.current = false;
      }}
    >
      <div className="vc-lightbox-shell" onClick={(e) => e.stopPropagation()}>
        <div className="vc-lightbox-head">
          <div className="vc-lightbox-meta">
            <div className="vc-lightbox-title">{title || 'Xem ảnh chi tiết'}</div>
            {subtitle && <div className="vc-lightbox-sub">{subtitle}</div>}
          </div>
          <div className="vc-lightbox-actions">
            <div className="vc-lightbox-zoom-group" role="group" aria-label="Tỷ lệ phóng to">
              {zoomLevels.map((lv) => (
                <button
                  key={lv}
                  type="button"
                  className={`vc-lightbox-zoom-btn${zoom === lv ? ' is-active' : ''}`}
                  onClick={() => setZoom(lv)}
                >
                  {lv}%
                </button>
              ))}
            </div>
            <button
              type="button"
              className="vc-lightbox-btn"
              onClick={() => openImageInNewTab(src)}
              title="Mở ảnh trong tab mới"
            >
              <ExternalLinkIcon /> <span>Mở tab mới</span>
            </button>
            <button
              type="button"
              className="vc-lightbox-btn vc-lightbox-btn-primary"
              onClick={() => downloadImageSrc(src, fileName || title)}
              title="Tải ảnh về máy"
            >
              <DownloadIcon /> <span>Tải ảnh về</span>
            </button>
            <button
              type="button"
              className="vc-lightbox-btn vc-lightbox-btn-close"
              onClick={() => onClose?.()}
              aria-label="Đóng xem ảnh"
            >
              <CloseIcon /> <span>Đóng</span>
            </button>
          </div>
        </div>

        <div
          className="vc-lightbox-stage"
          onClick={(e) => {
            if (e.target === e.currentTarget) onClose?.();
          }}
        >
          <div className="vc-lightbox-canvas" style={{ width: `${zoom}%`, minWidth: zoom === 100 ? 'auto' : `${zoom}%` }}>
            <img
              src={src}
              alt={title || 'Ảnh phóng to'}
              className="vc-lightbox-img"
              style={{
                maxWidth: zoom === 100 ? '100%' : 'none',
                maxHeight: zoom === 100 ? '68vh' : 'none',
                width: zoom === 100 ? 'auto' : `${zoom}%`,
                cursor: zoom < 200 ? 'zoom-in' : 'zoom-out',
              }}
              onClick={() => setZoom((z) => (z === 100 ? 150 : z === 150 ? 200 : 100))}
            />
          </div>
        </div>

        <div className="vc-lightbox-foot">
          <span>Bấm trực tiếp vào ảnh để đổi mức phóng to ({zoom}%) · Nhấn ESC hoặc bấm nền ngoài để đóng</span>
        </div>
      </div>
    </div>
  );

  return createPortal(modalNode, document.body);
}

/**
 * Nén ảnh client-side về WebP/JPEG gọn nhẹ (<= maxWidth px) để lưu bền vững trong DB SQLite/PostgreSQL.
 */
async function compressImageFile(file, maxWidth = 640, quality = 0.82) {
  if (!file) return null;
  if (file.type === 'image/svg+xml') {
    return await new Promise((resolve, reject) => {
      const reader = new FileReader();
      reader.onload = () => resolve(String(reader.result || ''));
      reader.onerror = reject;
      reader.readAsDataURL(file);
    });
  }
  const dataUrl = await new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result || ''));
    reader.onerror = reject;
    reader.readAsDataURL(file);
  });
  return await new Promise((resolve) => {
    const img = new Image();
    img.onload = () => {
      const scale = Math.min(1, maxWidth / Math.max(img.width || 1, img.height || 1));
      const w = Math.max(1, Math.round(img.width * scale));
      const h = Math.max(1, Math.round(img.height * scale));
      const canvas = document.createElement('canvas');
      canvas.width = w;
      canvas.height = h;
      const ctx = canvas.getContext('2d');
      ctx.drawImage(img, 0, 0, w, h);
      const out = canvas.toDataURL('image/webp', quality);
      resolve(out.startsWith('data:image/webp') ? out : canvas.toDataURL('image/jpeg', quality));
    };
    img.onerror = () => resolve(dataUrl);
    img.src = dataUrl;
  });
}

/**
 * Hiển thị ảnh đại diện người dùng / logo công ty / ảnh con dấu có fallback sạch & click xem Lightbox toàn màn hình.
 */
export function VinaAvatar({
  src = '',
  name = 'V',
  size = 36,
  shape = 'circle', // 'circle' | 'rounded' | 'square'
  bg = '#00703c',
  className = '',
  previewable = true,
  previewTitle = '',
  previewSubtitle = '',
  fileName = '',
  onClick = null,
}) {
  const { t } = useVinaI18n();
  const [broken, setBroken] = useState(false);
  const [lightboxOpen, setLightboxOpen] = useState(false);
  const initial = String(name || 'V').trim().slice(0, 2).toUpperCase();
  const radius = shape === 'circle' ? '50%' : shape === 'rounded' ? '10px' : '4px';

  useEffect(() => { setBroken(false); }, [src]);

  if (src && !broken) {
    const canZoom = previewable !== false;
    const handleTrigger = (e) => {
      if (onClick) {
        onClick(e);
        return;
      }
      if (!canZoom) return;
      e.stopPropagation();
      setLightboxOpen(true);
    };

    return (
      <>
        <span
          className={`vc-media-avatar-wrap${canZoom ? ' is-previewable' : ''} ${className}`}
          role={canZoom ? 'button' : undefined}
          tabIndex={canZoom ? 0 : undefined}
          title={canZoom ? `Bấm để xem ảnh phóng to${name ? ` — ${name}` : ''}` : name}
          aria-label={canZoom ? `Xem ảnh ${name || ''}` : undefined}
          onClick={handleTrigger}
          onKeyDown={canZoom ? (e) => {
            if (e.key === 'Enter' || e.key === ' ') {
              e.preventDefault();
              handleTrigger(e);
            }
          } : undefined}
          style={{
            width: size,
            height: size,
            borderRadius: radius,
          }}
        >
          <img
            src={src}
            alt={name || t('img.alt', 'Ảnh')}
            className="vc-media-avatar"
            style={{
              width: '100%',
              height: '100%',
              borderRadius: radius,
              objectFit: 'cover',
              border: '1px solid #e2e8f0',
              background: '#f8fafc',
              display: 'block',
            }}
            onError={() => setBroken(true)}
          />
          {canZoom && (
            <span className="vc-media-avatar-zoom-badge" aria-hidden="true">
              <ZoomInIcon size={Math.max(11, Math.min(16, Math.round(size * 0.28)))} />
            </span>
          )}
        </span>
        {canZoom && (
          <VinaImageLightbox
            open={lightboxOpen}
            src={src}
            title={previewTitle || name || 'Xem ảnh chi tiết'}
            subtitle={previewSubtitle}
            fileName={fileName || previewTitle || name}
            onClose={() => setLightboxOpen(false)}
          />
        )}
      </>
    );
  }
  return (
    <span
      className={`vc-media-avatar vc-media-avatar-fallback ${className}`}
      style={{
        width: size,
        height: size,
        borderRadius: radius,
        background: bg,
        color: '#ffffff',
        fontSize: Math.max(11, Math.round(size * 0.36)),
        fontWeight: 800,
        display: 'inline-flex',
        alignItems: 'center',
        justifyContent: 'center',
        flexShrink: 0,
        userSelect: 'none',
      }}
      title={name}
    >
      {initial}
    </span>
  );
}

/**
 * Bộ tải ảnh chuẩn VinaCore (Avatar User, Logo Công ty, Con dấu / Chữ ký số, Ảnh Sản phẩm).
 * Hỗ trợ xem ảnh phóng to trực tiếp qua VinaImageLightbox.
 */
export function VinaImageUploader({
  value = '',
  onChange = null,
  onRemove = null,
  label: labelProp,
  placeholder: placeholderProp,
  shape = 'rounded', // 'circle' | 'rounded'
  size = 76,
  maxWidth = 640,
  uploadEndpoint = '',
  deleteEndpoint = '',
  headers = null,
  ownerType = 'product',
  ownerId = '',
  removable = true,
  disabled = false,
  useEdgeR2 = true,
  previewSubtitle = '',
}) {
  const { t } = useVinaI18n();
  const label = labelProp === undefined ? t('img.label', 'Ảnh hiển thị') : labelProp;
  const placeholder = placeholderProp === undefined
    ? t('img.placeholder', 'Chọn ảnh (JPG/PNG/WebP/SVG, tối đa 5MB)')
    : placeholderProp;
  const inputRef = useRef(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');
  const [lightboxOpen, setLightboxOpen] = useState(false);

  const handleFile = async (file) => {
    if (!file) return;
    setErr('');
    if (!file.type.startsWith('image/')) {
      setErr(t('img.errType', 'Vui lòng chọn tệp ảnh (JPG, PNG, WebP hoặc SVG).'));
      return;
    }
    if (file.size > 5 * 1024 * 1024) {
      setErr(t('img.errSize', 'Ảnh vượt quá 5MB. Vui lòng chọn ảnh nhỏ hơn.'));
      return;
    }
    setBusy(true);
    try {
      const dataUrl = await compressImageFile(file, maxWidth, 0.82);
      const r2Base = (typeof window !== 'undefined' && window.__VINACORE_MEDIA_EDGE_URL__)
        ? String(window.__VINACORE_MEDIA_EDGE_URL__).replace(/\/+$/, '')
        : 'https://vinacore-edge-gateway.kientlt59.workers.dev';

      if (r2Base && (useEdgeR2 || !uploadEndpoint)) {
        try {
          const r2Res = await fetch(`${r2Base}/edge/media/upload`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', ...(headers || {}) },
            body: JSON.stringify({ ownerType, ownerId: String(ownerId || ''), fileName: file.name, dataUrl }),
          });
          if (r2Res.ok) {
            const r2Json = await r2Res.json();
            if (r2Json?.url) {
              onChange?.(r2Json.url, r2Json);
              return;
            }
          }
        } catch {
          // Graceful fallback to app DB endpoint below
        }
      }

      if (uploadEndpoint) {
        const res = await fetch(uploadEndpoint, {
          method: 'POST',
          credentials: 'include',
          headers: { 'Content-Type': 'application/json', ...(headers || {}) },
          body: JSON.stringify({ ownerType, ownerId: String(ownerId || ''), fileName: file.name, dataUrl }),
        });
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
        const json = await res.json();
        const url = json.url || json.imageUrl || json.avatarUrl || json.logoUrl || dataUrl;
        onChange?.(url, json);
      } else {
        onChange?.(dataUrl, null);
      }
    } catch (e) {
      setErr(`${t('img.errUpload', 'Tải ảnh thất bại')}: ${e?.message || t('img.errConn', 'Lỗi kết nối')}`);
    } finally {
      setBusy(false);
      if (inputRef.current) inputRef.current.value = '';
    }
  };

  const handleDelete = async () => {
    if (!value || disabled || busy) return;
    setErr('');
    setBusy(true);
    try {
      if (String(value).includes('/edge/media/')) {
        const res = await fetch(String(value), {
          method: 'DELETE',
          headers: { ...(headers || {}) },
        });
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
      } else if (deleteEndpoint) {
        const res = await fetch(deleteEndpoint, {
          method: 'DELETE',
          credentials: 'include',
          headers: { 'Content-Type': 'application/json', ...(headers || {}) },
          body: JSON.stringify({ ownerType, ownerId: String(ownerId || ''), url: value }),
        });
        if (!res.ok) throw new Error(`HTTP ${res.status}`);
      } else if (uploadEndpoint && String(value).includes('/api/v1/media/')) {
        const idPart = String(value).split('/api/v1/media/')[1]?.split('?')[0];
        if (idPart) {
          const res = await fetch(`/api/v1/media/${encodeURIComponent(idPart)}?ownerType=${encodeURIComponent(ownerType)}&ownerId=${encodeURIComponent(String(ownerId || ''))}`, {
            method: 'DELETE',
            credentials: 'include',
            headers: { ...(headers || {}) },
          });
          if (!res.ok) throw new Error(`HTTP ${res.status}`);
        }
      }
      onRemove?.();
      onChange?.('', null);
    } catch (e) {
      setErr(`${t('img.errDelete', 'Xóa ảnh thất bại')}: ${e?.message || t('img.errConn', 'Lỗi kết nối')}`);
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="vc-img-uploader">
      {label && <div className="vc-img-uploader-label">{label}</div>}
      <div className="vc-img-uploader-row">
        <VinaAvatar
          src={value}
          name={label}
          size={size}
          shape={shape}
          bg="#00703c"
          previewable={true}
          previewTitle={label}
          previewSubtitle={previewSubtitle}
        />
        <div className="vc-img-uploader-actions">
          <input
            ref={inputRef}
            type="file"
            accept="image/png,image/jpeg,image/webp,image/svg+xml"
            style={{ display: 'none' }}
            disabled={disabled || busy}
            onChange={(e) => handleFile(e.target.files?.[0])}
          />
          <button
            type="button"
            className="vc-btn"
            disabled={disabled || busy}
            onClick={() => inputRef.current?.click()}
          >
            {busy ? <LoaderIcon /> : <ImagePlusIcon />}{' '}
            {busy ? t('img.processing', 'Đang xử lý...') : (value ? t('img.change', 'Đổi ảnh') : t('img.upload', 'Tải ảnh lên'))}
          </button>
          {value && (
            <button
              type="button"
              className="vc-btn"
              style={{ color: '#00703c', borderColor: '#a7f3d0', background: '#ecfdf5' }}
              onClick={() => setLightboxOpen(true)}
            >
              <ZoomInIcon size={14} /> Xem ảnh
            </button>
          )}
          {value && removable && !disabled && (
            <button
              type="button"
              className="vc-btn"
              style={{ color: '#b91c1c', borderColor: '#fecaca', background: '#fef2f2' }}
              disabled={busy}
              onClick={handleDelete}
            >
              <TrashIcon /> {t('img.remove', 'Xóa ảnh')}
            </button>
          )}
          <div className="vc-img-uploader-hint">{placeholder}</div>
          {err && <div className="vc-img-uploader-err">{err}</div>}
        </div>
      </div>
      <VinaImageLightbox
        open={lightboxOpen}
        src={value}
        title={label || 'Xem ảnh chi tiết'}
        subtitle={previewSubtitle}
        fileName={label}
        onClose={() => setLightboxOpen(false)}
      />
    </div>
  );
}
