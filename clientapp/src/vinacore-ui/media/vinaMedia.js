// Một chỗ duy nhất để tải ảnh, video, PDF lên kho ảnh: có tiến độ, hỏng thì ném lỗi thật của máy chủ.

// Ghi rõ từng loại (không dùng image/*) để iPhone tự đổi HEIC sang JPEG khi chọn ảnh.
export const IMAGE_ACCEPT = 'image/png,image/jpeg,image/webp,image/gif,image/bmp,image/avif,image/svg+xml';
export const MEDIA_ACCEPT = `${IMAGE_ACCEPT},application/pdf,video/mp4,video/webm`;
export const MAX_MEDIA_BYTES = 25 * 1024 * 1024;

/** Thu nhỏ ảnh chụp trước khi gửi. Ảnh vector, ảnh động và ảnh đã đủ nhỏ giữ nguyên tệp gốc. */
export async function shrinkImageFile(file, maxSide = 1920, maxBytes = 1.5 * 1024 * 1024) {
  if (!/^image\/(png|jpeg|webp|bmp|avif)$/.test(file?.type || '')) return file;
  let bitmap;
  try {
    bitmap = await createImageBitmap(file);
  } catch {
    return file; // trình duyệt không đọc được thì để máy chủ kiểm và báo lý do
  }
  const scale = Math.min(1, maxSide / Math.max(bitmap.width, bitmap.height));
  if (scale === 1 && file.size <= maxBytes) { bitmap.close(); return file; }
  const canvas = document.createElement('canvas');
  canvas.width = Math.max(1, Math.round(bitmap.width * scale));
  canvas.height = Math.max(1, Math.round(bitmap.height * scale));
  canvas.getContext('2d').drawImage(bitmap, 0, 0, canvas.width, canvas.height);
  bitmap.close();
  const encode = (quality) => new Promise((resolve) => canvas.toBlob(resolve, 'image/webp', quality));
  let blob = await encode(0.86);
  if (blob && blob.size > maxBytes) blob = await encode(0.7);
  if (!blob || blob.size >= file.size) return file;
  const ext = blob.type === 'image/webp' ? 'webp' : 'png';
  return new File([blob], `${file.name.replace(/\.[^.]+$/, '')}.${ext}`, { type: blob.type });
}

/** Gửi kèm tiến độ 0..100. Trả JSON; lỗi có .status và lời báo của máy chủ. */
export function sendWithProgress(url, body, { method = 'POST', headers = null, onProgress = null } = {}) {
  return new Promise((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open(method, url);
    xhr.withCredentials = true;
    xhr.setRequestHeader('Accept', 'application/json');
    Object.entries(headers || {}).forEach(([k, v]) => xhr.setRequestHeader(k, v));
    xhr.upload.onprogress = (e) => { if (e.lengthComputable) onProgress?.(Math.round((e.loaded / e.total) * 100)); };
    const fail = (message, status = 0) => reject(Object.assign(new Error(message), { status }));
    xhr.onerror = () => fail('Mất kết nối tới máy chủ. Tệp chưa được lưu, hãy thử lại.');
    xhr.onabort = () => fail('Đã dừng tải tệp.');
    xhr.onload = () => {
      let json = null;
      try { json = JSON.parse(xhr.responseText); } catch { /* không phải JSON */ }
      if (xhr.status >= 200 && xhr.status < 300 && json) return resolve(json);
      const fallback = xhr.status === 401 ? 'Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.'
        : xhr.status === 413 ? 'Tệp quá lớn so với giới hạn của máy chủ.'
          : `Máy chủ không lưu được tệp (HTTP ${xhr.status}).`;
      return fail(json?.message || fallback, xhr.status);
    };
    xhr.send(body);
  });
}

/** Tải một tệp lên kho ảnh. Trả { id, url, title, mediaType, contentType, sizeBytes, ... }. */
export async function uploadVinaMedia(file, { title = '', apiBase = '', headers = null, onProgress = null } = {}) {
  if (!file) throw new Error('Chưa chọn tệp.');
  if (file.size > MAX_MEDIA_BYTES) throw new Error(`"${file.name}" vượt quá 25 MB.`);
  const ready = await shrinkImageFile(file);
  const form = new FormData();
  form.append('file', ready, ready.name);
  form.append('title', title || file.name);
  const base = String(apiBase || '').replace(/\/+$/, '');
  const saved = await sendWithProgress(`${base}/api/v1/vina-media/upload`, form, { headers, onProgress });
  if (!saved.url) throw new Error('Máy chủ không trả về địa chỉ tệp. Hãy thử lại.');
  return saved;
}

/** Xóa tệp khỏi kho theo địa chỉ. Tệp đã mất sẵn coi như đã xóa. */
export async function deleteVinaMedia(url, { headers = null } = {}) {
  const match = String(url).match(/^(.*\/api\/v1\/vina-media)\/file\/([^/?#]+)/);
  if (!match) return;
  const res = await fetch(`${match[1]}/${match[2]}`, { method: 'DELETE', credentials: 'include', headers: headers || {} });
  if (res.ok || res.status === 404 || res.status === 410) return;
  const json = await res.json().catch(() => null);
  throw new Error(json?.message || `Máy chủ không xóa được tệp (HTTP ${res.status}).`);
}
