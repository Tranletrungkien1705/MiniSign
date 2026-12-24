import React, { useCallback, useEffect, useRef, useState } from 'react';
import { VinaSecureShadowHost } from './VinaSecureShadowHost.jsx';
import { secureFetch } from '../security/vinaEdgeClient.js';

const MEDIA_URL_REGEX =
  /((?:https?:\/\/|\/(?:api|uploads|media|files|static|assets)\/)[^\s"'<>()[\]]+?\.(?:png|jpe?g|webp|svg|gif|pdf|mp4|webm)(?:\?[^\s"'<>()[\]]*)?)/gi;

function detectMediaKind(url, mimeOrType = '') {
  const hint = String(mimeOrType || '').toLowerCase();
  if (hint === 'image' || hint.startsWith('image/')) return 'image';
  if (hint === 'pdf' || hint === 'application/pdf') return 'pdf';
  if (hint === 'video' || hint.startsWith('video/')) return 'video';
  const clean = String(url || '').split('?')[0].toLowerCase();
  if (/\.(png|jpe?g|webp|svg|gif)$/.test(clean)) return 'image';
  if (/\.pdf$/.test(clean)) return 'pdf';
  if (/\.(mp4|webm)$/.test(clean)) return 'video';
  return null;
}

function getFileLabelFromUrl(url, fallback = 'Tệp đính kèm') {
  try {
    const clean = String(url || '').split('?')[0];
    const last = clean.split('/').filter(Boolean).pop();
    return last ? decodeURIComponent(last) : fallback;
  } catch (_err) {
    return fallback;
  }
}

function extractMessageMedia(msg) {
  const seen = new Set();
  const list = [];

  const pushItem = (url, kindHint = '', label = '') => {
    const cleanUrl = String(url || '').trim().replace(/[.,;:!?]+$/, '');
    if (!cleanUrl || seen.has(cleanUrl)) return;
    const kind = detectMediaKind(cleanUrl, kindHint);
    if (!kind) return;
    seen.add(cleanUrl);
    list.push({
      url: cleanUrl,
      kind,
      label: label || getFileLabelFromUrl(cleanUrl, kind === 'pdf' ? 'Tài liệu PDF' : kind === 'video' ? 'Video' : 'Hình ảnh'),
    });
  };

  const explicitMedia = Array.isArray(msg?.media)
    ? msg.media
    : msg?.media && typeof msg.media === 'object'
      ? [msg.media]
      : [];
  explicitMedia.forEach((entry) => {
    if (typeof entry === 'string') {
      pushItem(entry);
    } else if (entry && typeof entry === 'object') {
      pushItem(
        entry.url || entry.src || entry.downloadUrl || entry.previewUrl,
        entry.type || entry.category || entry.mimeType || entry.contentType,
        entry.name || entry.label || entry.title
      );
    }
  });

  if (Array.isArray(msg?.attachments)) {
    msg.attachments.forEach((entry) => {
      if (entry && typeof entry === 'object') {
        pushItem(
          entry.url || entry.src || entry.downloadUrl,
          entry.type || entry.category || entry.mimeType,
          entry.name || entry.label
        );
      }
    });
  }

  const text = String(msg?.content || '');
  if (text) {
    MEDIA_URL_REGEX.lastIndex = 0;
    let match = MEDIA_URL_REGEX.exec(text);
    while (match) {
      pushItem(match[1]);
      match = MEDIA_URL_REGEX.exec(text);
    }
  }

  return list;
}

function renderFormattedLines(text, showCaret = false) {
  const lines = String(text || '').split('\n');
  return lines.map((line, lineIdx) => {
    const parts = line.split(/(\*\*[^*]+\*\*|`[^`]+`)/g);
    const isLastLine = lineIdx === lines.length - 1;
    return (
      <div key={lineIdx} style={lineIdx > 0 ? { marginTop: '4px' } : undefined}>
        {parts.map((part, pIdx) => {
          if (part.startsWith('**') && part.endsWith('**') && part.length > 4) {
            return <strong key={pIdx}>{part.slice(2, -2)}</strong>;
          }
          if (part.startsWith('`') && part.endsWith('`') && part.length > 2) {
            return (
              <code
                key={pIdx}
                style={{
                  fontFamily: 'ui-monospace, SFMono-Regular, Menlo, monospace',
                  fontSize: '12px',
                  background: 'rgba(15,23,42,0.08)',
                  padding: '1px 4px',
                  borderRadius: '4px',
                }}
              >
                {part.slice(1, -1)}
              </code>
            );
          }
          return <React.Fragment key={pIdx}>{part}</React.Fragment>;
        })}
        {showCaret && isLastLine ? <span className="vc-copilot-caret" aria-hidden="true" /> : null}
      </div>
    );
  });
}

function pickPrompts(...candidates) {
  for (const list of candidates) {
    if (Array.isArray(list) && list.length > 0) {
      return list
        .map((item) => (typeof item === 'string' ? item.trim() : String(item?.label || item?.prompt || '').trim()))
        .filter(Boolean);
    }
  }
  return [];
}

const ACTION_STATUS = { Confirmed: 'Đã thực hiện', Cancelled: 'Đã hủy', Expired: 'Đã quá hạn' };

export function VinaCopilotDrawer({
  apiBase = '',
  botName = 'VinaCore Copilot',
  roleLabel = 'Nhân viên nghiệp vụ',
  providerLabel = 'Hybrid AI',
  suggestedPrompts = [],
  welcomeMessage = 'Xin chào! Tôi có thể tra cứu nhanh hoặc chuẩn bị thao tác nghiệp vụ (luôn có Thẻ Xác Nhận trước khi ghi DB).',
  authToken = null,
  ssoLoginUrl = null,
  defaultOpen = false,
  useClosedShadow = true,
  edgeClient = null,
  onActionConfirmed = null,
  onClientAction = null,
}) {
  const fetchFn = edgeClient?.fetch || secureFetch;
  const storageKey = `vc_copilot_v2::${String(botName || 'VinaCore').toLowerCase().replace(/\s+/g, '_')}`;
  const loadLocalCache = () => {
    try {
      const raw = typeof localStorage !== 'undefined' ? localStorage.getItem(storageKey) : null;
      if (!raw) return null;
      const parsed = JSON.parse(raw);
      if (parsed && Array.isArray(parsed.messages) && parsed.messages.length > 0) return parsed;
    } catch (_err) {
      return null;
    }
    return null;
  };
  const cachedInit = loadLocalCache();

  const [open, setOpen] = useState(defaultOpen);
  const [input, setInput] = useState('');
  const [busy, setBusy] = useState(false);
  const [authLocked, setAuthLocked] = useState(false);
  const [conversationId, setConversationId] = useState(cachedInit?.conversationId || null);
  const [meta, setMeta] = useState(null);
  const [dynamicChips, setDynamicChips] = useState(null);
  const [messages, setMessages] = useState(
    cachedInit?.messages || [{ id: 'welcome', role: 'assistant', content: welcomeMessage }]
  );
  const [streamingState, setStreamingState] = useState(null);
  const [expandedPdfs, setExpandedPdfs] = useState({});
  const [lightboxImage, setLightboxImage] = useState(null);

  const endRef = useRef(null);
  const rafRef = useRef(null);

  const stopStreaming = useCallback(() => {
    if (rafRef.current !== null && typeof cancelAnimationFrame === 'function') {
      cancelAnimationFrame(rafRef.current);
      rafRef.current = null;
    }
    setStreamingState(null);
  }, []);

  const startStreamingReveal = useCallback((msgId, fullText) => {
    if (rafRef.current !== null && typeof cancelAnimationFrame === 'function') {
      cancelAnimationFrame(rafRef.current);
      rafRef.current = null;
    }
    const text = String(fullText || '');

    if (!text || text.length <= 24 || typeof requestAnimationFrame !== 'function') {
      setStreamingState(null);
      return;
    }

    const totalLen = text.length;
    // Tự điều chỉnh tốc độ (~60fps) để phản hồi ngắn ~0.7s, phản hồi dài ~2.2s mượt mà
    const targetDurationMs = Math.min(2400, Math.max(550, totalLen * 6.5));
    const startTs = typeof performance !== 'undefined' ? performance.now() : Date.now();

    setStreamingState({ msgId, shownLen: 1 });

    const tick = (now) => {
      const elapsed = Math.max(0, (now || Date.now()) - startTs);
      const progress = Math.min(1, elapsed / targetDurationMs);
      // Ease-out nhẹ ở đoạn cuối cho cảm giác streaming tự nhiên
      const eased = 1 - Math.pow(1 - progress, 1.35);
      const nextLen = Math.min(totalLen, Math.max(1, Math.round(eased * totalLen)));

      if (nextLen >= totalLen) {
        rafRef.current = null;
        setStreamingState(null);
        return;
      }

      setStreamingState({ msgId, shownLen: nextLen });
      rafRef.current = requestAnimationFrame(tick);
    };

    rafRef.current = requestAnimationFrame(tick);
  }, []);

  useEffect(() => {
    return () => {
      if (rafRef.current !== null && typeof cancelAnimationFrame === 'function') {
        cancelAnimationFrame(rafRef.current);
        rafRef.current = null;
      }
    };
  }, []);

  useEffect(() => {
    try {
      if (typeof localStorage !== 'undefined' && messages.length > 0) {
        localStorage.setItem(
          storageKey,
          JSON.stringify({
            conversationId,
            messages: messages.slice(-40),
          })
        );
      }
    } catch (_err) {
      // Bỏ qua khi trình duyệt tắt localStorage hoặc hết dung lượng
    }
  }, [messages, conversationId, storageKey]);

  const buildHeaders = () => {
    const headers = { 'Content-Type': 'application/json' };
    if (authToken) headers.Authorization = `Bearer ${authToken}`;
    return headers;
  };

  useEffect(() => {
    const onKeyDown = (e) => {
      if (e.altKey && (e.key === 'c' || e.key === 'C')) {
        e.preventDefault();
        setOpen((prev) => !prev);
      }
      if (e.key === 'Escape') {
        if (lightboxImage) {
          setLightboxImage(null);
        } else if (open) {
          setOpen(false);
        }
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open, lightboxImage]);

  useEffect(() => {
    if (!open) return undefined;
    let active = true;
    fetchFn(`${apiBase}/api/v1/copilot/meta`, {
      headers: buildHeaders(),
      credentials: 'include',
    })
      .then((r) => (r.ok ? r.json() : null))
      .then((data) => {
        if (active && data) {
          setMeta(data);
          const unauth =
            data.authenticated === false ||
            (Array.isArray(data.actorRoles) &&
              data.actorRoles.length > 0 &&
              data.actorRoles.every((r) => String(r).toLowerCase() === 'guest'));
          setAuthLocked(unauth);
          if (unauth) {
            try {
              localStorage.removeItem(storageKey);
            } catch (_err) {
              // Bỏ qua lỗi xóa cache cục bộ
            }
            stopStreaming();
            setConversationId(null);
            setDynamicChips(null);
            setMessages([{ id: 'welcome', role: 'assistant', content: welcomeMessage }]);
          } else {
            setMessages((prev) => {
              if (prev.length === 1 && prev[0]?.id === 'welcome') {
                const cleaned = String(prev[0].content || '')
                  .replace(/\s*Đăng nhập tài khoản[^.]*\./i, '')
                  .trim();
                if (cleaned && cleaned !== prev[0].content) {
                  return [{ ...prev[0], content: cleaned }];
                }
              }
              return prev;
            });
          }
        }
      })
      .catch((_err) => {
        // Giữ nguyên trạng thái mặc định nếu endpoint meta chưa phản hồi
      });

    fetchFn(`${apiBase}/api/v1/copilot/history?limit=40`, {
      headers: buildHeaders(),
      credentials: 'include',
    })
      .then((r) => (r.ok ? r.json() : null))
      .then((rows) => {
        if (!active || !Array.isArray(rows) || rows.length === 0) return;
        const latestCid = rows[rows.length - 1]?.conversationId || null;
        if (latestCid) setConversationId((prev) => prev || latestCid);
        setMessages((prev) => {
          if (prev.length > 1) return prev;
          return [
            { id: 'welcome', role: 'assistant', content: welcomeMessage },
            ...rows.map((m, idx) => ({
              id: m.id || `db-${idx}`,
              role: m.role === 'user' ? 'user' : 'assistant',
              content: m.content || '',
              media: m.media || null,
            })),
          ];
        });
      })
      .catch((_err) => {
        // Giữ cache cục bộ nếu không tải được lịch sử DB
      });
    return () => {
      active = false;
    };
  }, [open, apiBase, authToken, roleLabel, storageKey, welcomeMessage, stopStreaming]);

  useEffect(() => {
    endRef.current?.scrollIntoView({ behavior: streamingState ? 'auto' : 'smooth' });
  }, [messages, open, streamingState?.shownLen]);

  const effectiveBotName = meta?.persona?.botName || botName;
  const actorRoles = meta?.actorRoles || [];
  const isGuestActor =
    authLocked ||
    meta?.authenticated === false ||
    (actorRoles.length > 0 && actorRoles.every((r) => String(r).toLowerCase() === 'guest'));
  const hasNoRole =
    actorRoles.length > 0 &&
    actorRoles.every((r) =>
      ['guest', 'locked', 'suspended', 'disabled', 'none'].includes(String(r).toLowerCase())
    );
  const copilotLocked = isGuestActor || hasNoRole;
  const effectiveRole = actorRoles.length ? actorRoles.join(', ') : roleLabel;
  const effectiveProvider = meta?.activeProvider
    ? meta.activeProvider === 'gemini' || meta.activeProvider === 'gemini-gateway'
      ? 'Gemini AI'
      : meta.activeProvider === 'workers-ai'
        ? 'Edge AI'
        : meta.activeProvider === 'openai'
          ? 'OpenAI'
          : 'Tiếng Việt nội bộ'
    : providerLabel;

  const chips = pickPrompts(
    dynamicChips,
    meta?.suggestedPrompts,
    meta?.followUpPrompts,
    meta?.persona?.suggestedPrompts,
    suggestedPrompts
  ).slice(0, 4);

  const dispatchClientAction = (actionData, rawResponse = null, closeDrawer = false) => {
    if (!actionData || typeof actionData !== 'object') return;
    if (actionData.action === 'openVideoStudio' && typeof window !== 'undefined') {
      window.dispatchEvent(new CustomEvent('personalops:open-ai-video', { detail: actionData }));
    }
    onClientAction?.(actionData, rawResponse);
    if (closeDrawer) setOpen(false);
  };

  const sendPrompt = async (text) => {
    const trimmed = (text ?? input).trim();
    if (!trimmed || busy || copilotLocked) return;

    stopStreaming();
    setInput('');
    setMessages((prev) => [...prev, { id: `u-${Date.now()}`, role: 'user', content: trimmed }]);
    setBusy(true);

    try {
      const res = await fetchFn(`${apiBase}/api/v1/copilot/chat`, {
        method: 'POST',
        headers: buildHeaders(),
        credentials: 'include',
        body: JSON.stringify({ message: trimmed, conversationId }),
      });
      const data = await res.json().catch(() => null);
      if (res.status === 401) {
        setAuthLocked(true);
        try {
          localStorage.removeItem(storageKey);
        } catch (_err) {
          // Bỏ qua lỗi xóa cache
        }
      }
      if (data?.conversationId) setConversationId(data.conversationId);

      const rawAction = data?.actionData || null;
      const storedAction = rawAction
        ? (() => {
            const { studioResult: _ignoredStudio, ...light } = rawAction;
            return light;
          })()
        : null;

      const replyText =
        data?.reply ||
        (res.status === 401 || res.status === 403
          ? 'Vui lòng đăng nhập MiniSSO để sử dụng lệnh nghiệp vụ quản trị này.'
          : `Máy chủ phản hồi mã HTTP ${res.status}. Vui lòng thử lại sau giây lát.`);
      const replyId = `b-${Date.now()}`;

      setMessages((prev) => [
        ...prev,
        {
          id: replyId,
          role: 'assistant',
          content: replyText,
          table: data?.table || null,
          pendingAction: data?.pendingAction || null,
          exportLinks: data?.exportLinks || null,
          media: data?.media || data?.attachments || null,
          actionData: storedAction,
          blockedByRbac: Boolean(data?.blockedByRbac) || res.status === 401 || res.status === 403,
        },
      ]);
      startStreamingReveal(replyId, replyText);

      const nextChips = pickPrompts(
        data?.followUpPrompts,
        data?.suggestedPrompts,
        data?.meta?.suggestedPrompts
      );
      if (nextChips.length > 0) {
        setDynamicChips(nextChips);
      }

      if (rawAction?.action === 'openVideoStudio') {
        dispatchClientAction(rawAction, data, false);
      }
    } catch (_err) {
      const errId = `err-${Date.now()}`;
      const errText = 'Lỗi kết nối trợ lý Copilot. Vui lòng thử lại sau.';
      setMessages((prev) => [
        ...prev,
        {
          id: errId,
          role: 'assistant',
          content: errText,
        },
      ]);
      startStreamingReveal(errId, errText);
    } finally {
      setBusy(false);
    }
  };

  const handleConfirm = async (msgId, actionId) => {
    if (busy) return;
    stopStreaming();
    setBusy(true);
    try {
      const res = await fetchFn(`${apiBase}/api/v1/copilot/confirm/${encodeURIComponent(actionId)}`, {
        method: 'POST',
        headers: buildHeaders(),
        credentials: 'include',
      });
      const data = await res.json();
      // 422: máy chủ chưa làm được và cho xác nhận lại.
      const status = res.ok ? 'Confirmed' : res.status === 422 ? 'Pending' : 'Failed';
      const confId = `conf-${Date.now()}`;
      const confText = data?.reply || data?.message || (res.ok ? 'Đã thực hiện.' : 'Chưa thực hiện được.');
      setMessages((prev) =>
        prev
          .map((m) =>
            m.id === msgId && m.pendingAction
              ? { ...m, pendingAction: { ...m.pendingAction, status } }
              : m
          )
          .concat({
            id: confId,
            role: 'assistant',
            content: confText,
            table: data?.table || null,
            exportLinks: data?.exportLinks || null,
            media: data?.media || data?.attachments || null,
          })
      );
      startStreamingReveal(confId, confText);

      const nextChips = pickPrompts(
        data?.followUpPrompts,
        data?.suggestedPrompts,
        data?.meta?.suggestedPrompts
      );
      if (nextChips.length > 0) {
        setDynamicChips(nextChips);
      }
      if (res.ok) onActionConfirmed?.(data);
    } catch (_err) {
      setMessages((prev) => [
        ...prev,
        { id: `cerr-${Date.now()}`, role: 'assistant', content: 'Không thể xác nhận thao tác lúc này.' },
      ]);
    } finally {
      setBusy(false);
    }
  };

  const handleCancel = async (msgId, actionId) => {
    if (busy) return;
    stopStreaming();
    setBusy(true);
    try {
      const res = await fetchFn(`${apiBase}/api/v1/copilot/cancel/${encodeURIComponent(actionId)}`, {
        method: 'POST',
        headers: buildHeaders(),
        credentials: 'include',
      });
      const data = await res.json();
      const cancId = `canc-${Date.now()}`;
      const cancText = data?.reply || data?.message || (res.ok ? 'Đã hủy thao tác.' : 'Chưa hủy được.');
      setMessages((prev) =>
        prev
          .map((m) =>
            m.id === msgId && m.pendingAction
              ? { ...m, pendingAction: { ...m.pendingAction, status: res.ok ? 'Cancelled' : 'Failed' } }
              : m
          )
          .concat({
            id: cancId,
            role: 'assistant',
            content: cancText,
          })
      );
      startStreamingReveal(cancId, cancText);
    } catch (_err) {
      setMessages((prev) => [
        ...prev,
        { id: `canc-err-${Date.now()}`, role: 'assistant', content: 'Không thể hủy thao tác lúc này.' },
      ]);
    } finally {
      setBusy(false);
    }
  };

  const isStreaming = Boolean(streamingState);

  return (
    <VinaSecureShadowHost enabled={useClosedShadow}>
      <button
        type="button"
        className="vc-copilot-fab"
        onClick={() => setOpen((prev) => !prev)}
        aria-label={`Mở ${effectiveBotName} (Alt+C)`}
        title="Trợ lý AI Hành động (Alt+C)"
      >
        <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d="M12 3l1.9 5.1L19 10l-5.1 1.9L12 17l-1.9-5.1L5 10l5.1-1.9L12 3zM19 16l.8 2.2L22 19l-2.2.8L19 22l-.8-2.2L16 19l2.2-.8L19 16z" /></svg>
        <span className="vc-copilot-fab-label">{effectiveBotName}</span>
      </button>

      {open ? (
        <>
          <div
            className="vc-copilot-backdrop"
            aria-hidden="true"
            onClick={() => setOpen(false)}
          />
          <section
            className="vc-copilot-drawer"
            role="dialog"
            aria-label={effectiveBotName}
          >
            <header className="vc-copilot-header">
              <div style={{ width: '100%' }}>
                <div className="vc-copilot-sheet-handle" aria-hidden="true" />
                <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: '8px' }}>
                  <div style={{ minWidth: 0 }}>
                    <div style={{ fontWeight: 700, fontSize: '15px' }}>{effectiveBotName}</div>
                    <div className="vc-copilot-pills">
                      <span className="vc-pill">Vai trò: {effectiveRole}</span>
                      <span className="vc-pill">{effectiveProvider}</span>
                      {meta?.authorizedApiCount > 0 ? (
                        <button
                          type="button"
                          className="vc-pill"
                          style={{
                            cursor: 'pointer',
                            border: '1px solid rgba(255,255,255,0.35)',
                            background: 'rgba(255,255,255,0.14)',
                            color: '#fff',
                          }}
                          onClick={() => sendPrompt('Liệt kê danh sách API tài khoản tôi được phép gọi')}
                          title="Xem toàn bộ API hệ thống được cấp quyền cho tài khoản hiện tại (gắn token đăng nhập)"
                        >
                          API quyền: {meta.authorizedApiCount}
                        </button>
                      ) : null}
                      <span className="vc-pill">Alt+C</span>
                    </div>
                  </div>
                  <div style={{ display: 'flex', alignItems: 'center', gap: '6px', flexShrink: 0 }}>
                    <button
                      type="button"
                      className="vc-pill"
                      style={{
                        cursor: 'pointer',
                        border: '1px solid rgba(255,255,255,0.35)',
                        background: 'rgba(255,255,255,0.12)',
                        color: '#fff',
                      }}
                      onClick={() => {
                        stopStreaming();
                        setConversationId(null);
                        setDynamicChips(null);
                        setExpandedPdfs({});
                        setMessages([{ id: 'welcome', role: 'assistant', content: welcomeMessage }]);
                        try {
                          localStorage.removeItem(storageKey);
                        } catch (_err) {
                          // Bỏ qua lỗi xóa cache
                        }
                      }}
                      title="Bắt đầu hội thoại mới"
                    >
                      + Mới
                    </button>
                    <button
                      type="button"
                      className="vc-sidebar-close"
                      style={{ display: 'inline-flex', alignItems: 'center', justifyContent: 'center' }}
                      onClick={() => setOpen(false)}
                      aria-label="Đóng Copilot"
                    >
                      ✕
                    </button>
                  </div>
                </div>
              </div>
            </header>

            <div className="vc-copilot-messages">
              {copilotLocked ? (
                <div
                  className="vc-msg vc-msg-bot"
                  style={{ borderColor: '#fca5a5', background: '#fef2f2', color: '#7f1d1d' }}
                >
                  <div style={{ fontWeight: 700, marginBottom: '6px' }}>
                    🔒 Yêu cầu đăng nhập &amp; phân quyền
                  </div>
                  <div style={{ fontSize: '13px', lineHeight: 1.5 }}>
                    Bạn đã đăng xuất, chưa có token phiên hợp lệ, hoặc tài khoản chưa được cấp quyền sử dụng Trợ lý AI Copilot.
                  </div>
                  <div style={{ marginTop: '10px' }}>
                    <a
                      href={ssoLoginUrl || '/api/auth/sso/login'}
                      className="vc-btn vc-btn-primary"
                      style={{ textDecoration: 'none', display: 'inline-block', fontSize: '12.5px' }}
                    >
                      Đăng nhập MiniSSO để sử dụng →
                    </a>
                  </div>
                </div>
              ) : (
                messages.map((m) => {
                  const isThisStreaming = Boolean(streamingState && streamingState.msgId === m.id);
                  const visibleText = isThisStreaming
                    ? String(m.content || '').slice(0, streamingState.shownLen)
                    : m.content;
                  const mediaItems = m.role === 'assistant' ? extractMessageMedia(m) : [];
                  const imageItems = mediaItems.filter((item) => item.kind === 'image');
                  const pdfItems = mediaItems.filter((item) => item.kind === 'pdf');
                  const videoItems = mediaItems.filter((item) => item.kind === 'video');

                  return (
                    <div
                      key={m.id}
                      className={`vc-msg ${m.role === 'user' ? 'vc-msg-user' : 'vc-msg-bot'}`}
                      style={m.blockedByRbac ? { borderColor: '#fca5a5', background: '#fef2f2' } : undefined}
                    >
                      <div>{renderFormattedLines(visibleText, isThisStreaming)}</div>

                      {m.blockedByRbac && isGuestActor && (
                        <div style={{ marginTop: '8px' }}>
                          <a
                            href={ssoLoginUrl || '/login'}
                            className="vc-btn vc-btn-primary"
                            style={{ textDecoration: 'none', display: 'inline-block', fontSize: '12px' }}
                          >
                            Đăng nhập MiniSSO →
                          </a>
                        </div>
                      )}

                      {!isThisStreaming && mediaItems.length > 0 ? (
                        <div className="vc-copilot-media-list">
                          {imageItems.length > 0 ? (
                            <div className="vc-copilot-img-grid">
                              {imageItems.map((img) => (
                                <button
                                  key={img.url}
                                  type="button"
                                  className="vc-copilot-img-btn"
                                  onClick={() => setLightboxImage(img)}
                                  title={`Phóng to ${img.label}`}
                                >
                                  <img src={img.url} alt={img.label} loading="lazy" />
                                </button>
                              ))}
                            </div>
                          ) : null}

                          {pdfItems.map((pdf) => {
                            const pdfKey = `${m.id}::${pdf.url}`;
                            const isOpenPdf = Boolean(expandedPdfs[pdfKey]);
                            return (
                              <div key={pdfKey} className="vc-copilot-pdf-card">
                                <div className="vc-copilot-pdf-bar">
                                  <button
                                    type="button"
                                    className="vc-copilot-pdf-pill"
                                    onClick={() =>
                                      setExpandedPdfs((prev) => ({
                                        ...prev,
                                        [pdfKey]: !prev[pdfKey],
                                      }))
                                    }
                                  >
                                    <span>📄</span>
                                    <span>{isOpenPdf ? 'Ẩn xem trước PDF' : `Xem trước PDF · ${pdf.label}`}</span>
                                  </button>
                                  {isOpenPdf ? (
                                    <a
                                      href={pdf.url}
                                      download={pdf.label}
                                      target="_blank"
                                      rel="noopener noreferrer"
                                      className="vc-btn vc-btn-pdf"
                                      style={{ minHeight: '28px', padding: '3px 10px', fontSize: '12px' }}
                                    >
                                      ⬇ Tải PDF
                                    </a>
                                  ) : null}
                                </div>
                                {isOpenPdf ? (
                                  <object
                                    data={pdf.url}
                                    type="application/pdf"
                                    aria-label={`Xem trước PDF: ${pdf.label}`}
                                    className="vc-copilot-pdf-frame"
                                  >
                                    <a href={pdf.url} target="_blank" rel="noopener noreferrer">
                                      Mở tài liệu PDF trong tab mới
                                    </a>
                                  </object>
                                ) : null}
                              </div>
                            );
                          })}

                          {videoItems.map((vid) => (
                            <div key={vid.url} className="vc-copilot-video-card">
                              <video src={vid.url} controls playsInline preload="metadata" />
                            </div>
                          ))}
                        </div>
                      ) : null}

                      {!isThisStreaming && m.table && m.table.columns?.length ? (
                        <div className="vc-table-wrap" style={{ marginTop: '8px' }}>
                          <table className="vc-table" style={{ fontSize: '12.5px' }}>
                            <thead>
                              <tr>
                                {m.table.columns.map((col) => (
                                  <th key={col}>{col}</th>
                                ))}
                              </tr>
                            </thead>
                            <tbody>
                              {(m.table.rows || []).map((row, rIdx) => (
                                <tr key={rIdx}>
                                  {row.map((cell, cIdx) => (
                                    <td key={cIdx}>{cell}</td>
                                  ))}
                                </tr>
                              ))}
                            </tbody>
                          </table>
                        </div>
                      ) : null}

                      {!isThisStreaming && m.pendingAction ? (
                        <div className="vc-confirm-card">
                          <div style={{ fontWeight: 700, fontSize: '13px', color: '#92400e' }}>
                            Thẻ Xác Nhận Hành Động · {m.pendingAction.displayName}
                          </div>
                          <div style={{ fontSize: '12.5px', color: '#78350f' }}>
                            {m.pendingAction.summary}
                          </div>
                          {m.pendingAction.status === 'Pending' ? (
                            <div className="vc-confirm-actions">
                              <button
                                type="button"
                                className="vc-btn vc-btn-primary"
                                disabled={busy}
                                onClick={() => handleConfirm(m.id, m.pendingAction.actionId)}
                              >
                                Xác nhận thực thi
                              </button>
                              <button
                                type="button"
                                className="vc-btn"
                                disabled={busy}
                                onClick={() => handleCancel(m.id, m.pendingAction.actionId)}
                              >
                                Hủy bỏ
                              </button>
                            </div>
                          ) : (
                            <div style={{ fontSize: '12px', fontWeight: 700, color: m.pendingAction.status === 'Confirmed' ? '#047857' : '#475569' }}>
                              {ACTION_STATUS[m.pendingAction.status] || 'Không thực hiện được'}
                            </div>
                          )}
                        </div>
                      ) : null}

                      {!isThisStreaming && m.actionData?.action === 'openVideoStudio' ? (
                        <div style={{ marginTop: '8px', display: 'flex', flexWrap: 'wrap', gap: '6px' }}>
                          <button
                            type="button"
                            className="vc-btn vc-btn-primary"
                            onClick={() => dispatchClientAction({ ...m.actionData, autoRender: true }, null, true)}
                          >
                            🎬 Mở AI Video Studio &amp; Render .webm ngay
                          </button>
                        </div>
                      ) : null}

                      {!isThisStreaming && m.exportLinks?.length ? (
                        <div className="vc-export-bar" style={{ marginTop: '8px' }}>
                          {m.exportLinks.map((lnk) => (
                            <a
                              key={lnk.url + lnk.label}
                              href={lnk.url}
                              target="_blank"
                              rel="noopener noreferrer"
                              className={`vc-btn ${
                                lnk.format === 'pdf'
                                  ? 'vc-btn-pdf'
                                  : lnk.format === 'xlsx'
                                    ? 'vc-btn-excel'
                                    : 'vc-btn-xml'
                              }`}
                            >
                              {lnk.label}
                            </a>
                          ))}
                        </div>
                      ) : null}
                    </div>
                  );
                })
              )}

              {busy && !copilotLocked ? (
                <div className="vc-msg vc-msg-bot" style={{ opacity: 0.78, fontSize: '12.5px' }}>
                  Đang tra cứu dữ liệu &amp; tạo câu hỏi gợi ý tiếp theo...
                </div>
              ) : null}

              {isStreaming && !copilotLocked ? (
                <div style={{ display: 'flex', justifyContent: 'flex-start' }}>
                  <button
                    type="button"
                    className="vc-copilot-stop-btn"
                    onClick={stopStreaming}
                    aria-label="Dừng hiển thị phản hồi"
                  >
                    <span>⏹</span>
                    <span>Dừng</span>
                  </button>
                </div>
              ) : null}

              {!copilotLocked && !busy && !isStreaming && chips.length > 0 ? (
                <div
                  className="vc-copilot-quick-replies"
                  role="group"
                  aria-label="Gợi ý câu hỏi tiếp theo"
                  style={{
                    display: 'flex',
                    flexWrap: 'wrap',
                    justifyContent: 'flex-end',
                    gap: '7px',
                    marginTop: '6px',
                    padding: '4px 0 2px',
                    overflowX: 'visible',
                  }}
                >
                  {chips.map((prompt) => (
                    <button
                      key={prompt}
                      type="button"
                      onClick={() => sendPrompt(prompt)}
                      style={{
                        border: '1.5px solid var(--vc-brand)',
                        background: '#ffffff',
                        color: 'var(--vc-brand)',
                        borderRadius: '999px',
                        padding: '6px 12px',
                        fontSize: '12.5px',
                        fontWeight: 600,
                        lineHeight: 1.35,
                        cursor: 'pointer',
                        textAlign: 'left',
                        whiteSpace: 'normal',
                        boxShadow: '0 1px 3px color-mix(in srgb, var(--vc-brand) 8%, transparent)',
                        transition: 'background 0.15s ease, transform 0.12s ease',
                      }}
                      onMouseEnter={(e) => {
                        e.currentTarget.style.background = 'var(--vc-brand-soft)';
                      }}
                      onMouseLeave={(e) => {
                        e.currentTarget.style.background = '#ffffff';
                      }}
                    >
                      {prompt}
                    </button>
                  ))}
                </div>
              ) : null}
              <div ref={endRef} />
            </div>

            <form
              className="vc-copilot-footer"
              onSubmit={(e) => {
                e.preventDefault();
                sendPrompt();
              }}
            >
              <input
                type="text"
                className="vc-input"
                style={{ flex: 1, minWidth: 0 }}
                value={input}
                onChange={(e) => setInput(e.target.value)}
                placeholder={
                  copilotLocked
                    ? 'Vui lòng đăng nhập MiniSSO để dùng Copilot...'
                    : 'Nhập lệnh hoặc câu hỏi tiếng Việt...'
                }
                disabled={busy || copilotLocked}
                aria-label="Nhập nội dung chat Copilot"
              />
              {isStreaming ? (
                <button
                  type="button"
                  className="vc-btn"
                  style={{ borderColor: '#fecaca', background: '#fef2f2', color: '#b91c1c' }}
                  onClick={stopStreaming}
                >
                  Dừng
                </button>
              ) : (
                <button
                  type="submit"
                  className="vc-btn vc-btn-primary"
                  disabled={busy || copilotLocked || !input.trim()}
                >
                  {busy ? '...' : 'Gửi'}
                </button>
              )}
            </form>
          </section>

          {lightboxImage ? (
            <div
              className="vc-copilot-lightbox"
              role="dialog"
              aria-modal="true"
              aria-label={`Xem ảnh ${lightboxImage.label}`}
              onClick={(e) => {
                if (e.target === e.currentTarget) setLightboxImage(null);
              }}
            >
              <div
                style={{
                  width: 'min(92vw, 980px)',
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'space-between',
                  gap: '10px',
                  marginBottom: '10px',
                  color: '#ffffff',
                }}
              >
                <span
                  style={{
                    fontWeight: 700,
                    fontSize: '13.5px',
                    overflow: 'hidden',
                    textOverflow: 'ellipsis',
                    whiteSpace: 'nowrap',
                  }}
                >
                  {lightboxImage.label}
                </span>
                <div style={{ display: 'flex', gap: '8px' }}>
                  <a
                    href={lightboxImage.url}
                    download={lightboxImage.label}
                    target="_blank"
                    rel="noopener noreferrer"
                    className="vc-btn vc-btn-primary"
                  >
                    ⬇ Tải ảnh
                  </a>
                  <button
                    type="button"
                    className="vc-btn"
                    onClick={() => setLightboxImage(null)}
                  >
                    ✕ Đóng
                  </button>
                </div>
              </div>
              <img src={lightboxImage.url} alt={lightboxImage.label} />
            </div>
          ) : null}
        </>
      ) : null}
    </VinaSecureShadowHost>
  );
}
