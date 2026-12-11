import { useCallback, useEffect, useState } from 'react';

/**
 * Tự động lưu nháp dữ liệu biểu mẫu vào localStorage để người dùng không bị mất dữ liệu khi rớt mạng/F5.
 * @param {string} draftKey Khóa duy nhất theo màn hình & bản ghi (VD: 'minidms_order_new')
 * @param {object} initialValue Giá trị khởi tạo mặc định
 * @returns {[object, Function, { hasDraft: boolean, clearDraft: Function, lastSavedAt: string | null }]}
 */
export function useDraftState(draftKey, initialValue) {
  const storageKey = `vc_draft_${draftKey}`;
  const [hasDraft, setHasDraft] = useState(false);
  const [lastSavedAt, setLastSavedAt] = useState(null);

  const [state, setState] = useState(() => {
    try {
      const raw = window.localStorage.getItem(storageKey);
      if (raw) {
        const parsed = JSON.parse(raw);
        if (parsed && parsed.data && typeof parsed.data === 'object') {
          setHasDraft(true);
          setLastSavedAt(parsed.savedAt || null);
          return { ...initialValue, ...parsed.data };
        }
      }
    } catch {}
    return initialValue;
  });

  useEffect(() => {
    if (!draftKey) return;
    const timer = window.setTimeout(() => {
      try {
        const now = new Date().toLocaleTimeString('vi-VN', { hour: '2-digit', minute: '2-digit' });
        window.localStorage.setItem(storageKey, JSON.stringify({ data: state, savedAt: now }));
        setHasDraft(true);
        setLastSavedAt(now);
      } catch {}
    }, 500);
    return () => window.clearTimeout(timer);
  }, [draftKey, storageKey, state]);

  const clearDraft = useCallback(() => {
    try { window.localStorage.removeItem(storageKey); } catch {}
    setHasDraft(false);
    setLastSavedAt(null);
  }, [storageKey]);

  return [state, setState, { hasDraft, clearDraft, lastSavedAt }];
}
