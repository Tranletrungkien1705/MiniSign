import React, { useRef, useState } from 'react';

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
 * Hiển thị ảnh đại diện người dùng / logo công ty / ảnh sản phẩm có fallback sạch.
 */
export function VinaAvatar({
  src = '',
  name = 'V',
  size = 36,
  shape = 'circle', // 'circle' | 'rounded' | 'square'
  bg = '#00703c',
  className = '',
}) {
  const [broken, setBroken] = useState(false);
  const initial = String(name || 'V').trim().slice(0, 2).toUpperCase();
  const radius = shape === 'circle' ? '50%' : shape === 'rounded' ? '10px' : '4px';

  if (src && !broken) {
    return (
      <img
        src={src}
        alt={name || 'Ảnh'}
        className={`vc-media-avatar ${className}`}
        style={{
          width: size,
          height: size,
          borderRadius: radius,
          objectFit: 'cover',
          border: '1px solid #e2e8f0',
          background: '#f8fafc',
          flexShrink: 0,
        }}
        onError={() => setBroken(true)}
      />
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
 * Bộ tải ảnh chuẩn VinaCore (Avatar User, Logo Công ty, Ảnh Sản phẩm/Xe/Phụ tùng).
 * Hỗ trợ:
 *  - Nếu truyền `uploadEndpoint` (VD: '/api/v1/media/upload'): tự POST `{ ownerType, ownerId, fileName, dataUrl }` và trả về `url` từ DB.
 *  - Nếu không truyền `uploadEndpoint`: trả trực tiếp `dataUrl` đã nén nhẹ qua `onChange(dataUrl)`.
 */
export function VinaImageUploader({
  value = '',
  onChange = null,
  onRemove = null,
  label = 'Ảnh hiển thị',
  placeholder = 'Chọn ảnh (JPG/PNG/WebP/SVG, tối đa 5MB)',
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
}) {
  const inputRef = useRef(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState('');

  const handleFile = async (file) => {
    if (!file) return;
    setErr('');
    if (!file.type.startsWith('image/')) {
      setErr('Vui lòng chọn tệp ảnh (JPG, PNG, WebP hoặc SVG).');
      return;
    }
    if (file.size > 5 * 1024 * 1024) {
      setErr('Ảnh vượt quá 5MB. Vui lòng chọn ảnh nhỏ hơn.');
      return;
    }
    setBusy(true);
    try {
      const dataUrl = await compressImageFile(file, maxWidth, 0.82);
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
      setErr(`Tải ảnh thất bại: ${e?.message || 'Lỗi kết nối'}`);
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
      if (deleteEndpoint) {
        await fetch(deleteEndpoint, {
          method: 'DELETE',
          credentials: 'include',
          headers: { 'Content-Type': 'application/json', ...(headers || {}) },
          body: JSON.stringify({ ownerType, ownerId: String(ownerId || ''), url: value }),
        });
      } else if (uploadEndpoint && String(value).includes('/api/v1/media/')) {
        const idPart = String(value).split('/api/v1/media/')[1]?.split('?')[0];
        if (idPart) {
          await fetch(`/api/v1/media/${encodeURIComponent(idPart)}?ownerType=${encodeURIComponent(ownerType)}&ownerId=${encodeURIComponent(String(ownerId || ''))}`, {
            method: 'DELETE',
            credentials: 'include',
            headers: { ...(headers || {}) },
          }).catch(() => {});
        }
      }
      onRemove?.();
      onChange?.('', null);
    } catch (e) {
      setErr(`Xóa ảnh thất bại: ${e?.message || 'Lỗi kết nối'}`);
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="vc-img-uploader">
      {label && <div className="vc-img-uploader-label">{label}</div>}
      <div className="vc-img-uploader-row">
        <VinaAvatar src={value} name={label} size={size} shape={shape} bg="#0e223d" />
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
            {busy ? 'Đang xử lý...' : (value ? 'Đổi ảnh' : 'Tải ảnh lên')}
          </button>
          {value && removable && !disabled && (
            <button
              type="button"
              className="vc-btn"
              style={{ color: '#b91c1c', borderColor: '#fecaca', background: '#fef2f2' }}
              disabled={busy}
              onClick={handleDelete}
            >
              Xóa ảnh
            </button>
          )}
          <div className="vc-img-uploader-hint">{placeholder}</div>
          {err && <div className="vc-img-uploader-err">{err}</div>}
        </div>
      </div>
    </div>
  );
}
