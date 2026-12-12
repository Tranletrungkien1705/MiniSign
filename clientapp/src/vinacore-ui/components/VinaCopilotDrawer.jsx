import React, { useEffect, useRef, useState } from 'react';
import { VinaSecureShadowHost } from './VinaSecureShadowHost.jsx';
import { secureFetch } from '../security/vinaEdgeClient.js';

function renderFormattedLines(text) {
  const lines = String(text || '').split('\n');
  return lines.map((line, lineIdx) => {
    const parts = line.split(/(\*\*[^*]+\*\*|`[^`]+`)/g);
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
                  borderRadius: '4px'
                }}
              >
                {part.slice(1, -1)}
              </code>
            );
          }
          return <React.Fragment key={pIdx}>{part}</React.Fragment>;
        })}
      </div>
    );
  });
}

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
  onClientAction = null
}) {
  const fetchFn = edgeClient?.fetch || secureFetch;
  const storageKey = `vc_copilot_v2::${String(botName || 'VinaCore').toLowerCase().replace(/\s+/g, '_')}`;
  const loadLocalCache = () => {
    try {
      const raw = typeof localStorage !== 'undefined' ? localStorage.getItem(storageKey) : null;
      if (!raw) return null;
      const parsed = JSON.parse(raw);
      if (parsed && Array.isArray(parsed.messages) && parsed.messages.length > 0) return parsed;
    } catch {}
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
  const endRef = useRef(null);

  useEffect(() => {
    try {
      if (typeof localStorage !== 'undefined' && messages.length > 0) {
        localStorage.setItem(storageKey, JSON.stringify({
          conversationId,
          messages: messages.slice(-40)
        }));
      }
    } catch {}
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
      if (e.key === 'Escape' && open) {
        setOpen(false);
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open]);

  useEffect(() => {
    if (!open) return;
    let active = true;
    fetchFn(`${apiBase}/api/v1/copilot/meta`, {
      headers: buildHeaders(),
      credentials: 'include'
    })
      .then((r) => (r.ok ? r.json() : null))
      .then((data) => {
        if (active && data) {
          setMeta(data);
          const unauth = data.authenticated === false ||
            (Array.isArray(data.actorRoles) && data.actorRoles.length > 0 && data.actorRoles.every((r) => String(r).toLowerCase() === 'guest'));
          setAuthLocked(unauth);
          if (unauth) {
            try { localStorage.removeItem(storageKey); } catch {}
            setConversationId(null);
            setDynamicChips(null);
            setMessages([{ id: 'welcome', role: 'assistant', content: welcomeMessage }]);
          } else {
            // Strip any stale "Đăng nhập tài khoản..." nudge from initial welcome message once authenticated
            setMessages((prev) => {
              if (prev.length === 1 && prev[0]?.id === 'welcome') {
                const cleaned = String(prev[0].content || '').replace(/\s*Đăng nhập tài khoản[^.]*\./i, '').trim();
                if (cleaned && cleaned !== prev[0].content) {
                  return [{ ...prev[0], content: cleaned }];
                }
              }
              return prev;
            });
          }
        }
      })
      .catch(() => {});

    fetchFn(`${apiBase}/api/v1/copilot/history?limit=40`, {
      headers: buildHeaders(),
      credentials: 'include'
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
              content: m.content || ''
            }))
          ];
        });
      })
      .catch(() => {});
    return () => { active = false; };
  }, [open, apiBase, authToken, roleLabel]);

  useEffect(() => {
    endRef.current?.scrollIntoView({ behavior: 'smooth' });
  }, [messages, open]);

  const effectiveBotName = meta?.persona?.botName || botName;
  const actorRoles = meta?.actorRoles || [];
  const isGuestActor = authLocked || meta?.authenticated === false ||
    (actorRoles.length > 0 && actorRoles.every((r) => String(r).toLowerCase() === 'guest'));
  const hasNoRole = actorRoles.length > 0 && actorRoles.every((r) => ['guest', 'locked', 'suspended', 'disabled', 'none'].includes(String(r).toLowerCase()));
  const copilotLocked = isGuestActor || hasNoRole;
  const effectiveRole = actorRoles.length ? actorRoles.join(', ') : roleLabel;
  const effectiveProvider = meta?.activeProvider
    ? (meta.activeProvider === 'gemini' || meta.activeProvider === 'gemini-gateway'
        ? 'Gemini AI'
        : meta.activeProvider === 'workers-ai'
          ? 'Edge AI'
          : meta.activeProvider === 'openai'
            ? 'OpenAI'
            : 'Tiếng Việt nội bộ')
    : providerLabel;
  const baseChips = suggestedPrompts?.length
    ? suggestedPrompts
    : (meta?.persona?.suggestedPrompts?.length ? meta.persona.suggestedPrompts : []);
  const chips = (Array.isArray(dynamicChips) && dynamicChips.length > 0 ? dynamicChips : baseChips).slice(0, 4);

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

    setInput('');
    setMessages((prev) => [...prev, { id: `u-${Date.now()}`, role: 'user', content: trimmed }]);
    setBusy(true);

    try {
      const res = await fetchFn(`${apiBase}/api/v1/copilot/chat`, {
        method: 'POST',
        headers: buildHeaders(),
        credentials: 'include',
        body: JSON.stringify({ message: trimmed, conversationId })
      });
      const data = await res.json().catch(() => null);
      if (res.status === 401) {
        setAuthLocked(true);
        try { localStorage.removeItem(storageKey); } catch {}
      }
      if (data?.conversationId) setConversationId(data.conversationId);

      const rawAction = data?.actionData || null;
      const storedAction = rawAction
        ? (() => {
            const { studioResult, ...light } = rawAction;
            return light;
          })()
        : null;

      setMessages((prev) => [
        ...prev,
        {
          id: `b-${Date.now()}`,
          role: 'assistant',
          content: data?.reply || (res.status === 401 || res.status === 403
            ? 'Vui lòng đăng nhập MiniSSO để sử dụng lệnh nghiệp vụ quản trị này.'
            : `Máy chủ phản hồi mã HTTP ${res.status}. Vui lòng thử lại sau giây lát.`),
          table: data?.table || null,
          pendingAction: data?.pendingAction || null,
          exportLinks: data?.exportLinks || null,
          actionData: storedAction,
          blockedByRbac: Boolean(data?.blockedByRbac) || res.status === 401 || res.status === 403
        }
      ]);

      if (Array.isArray(data?.suggestedPrompts) && data.suggestedPrompts.length > 0) {
        setDynamicChips(data.suggestedPrompts);
      }

      if (rawAction?.action === 'openVideoStudio') {
        dispatchClientAction(rawAction, data, false);
      }
    } catch {
      setMessages((prev) => [
        ...prev,
        {
          id: `err-${Date.now()}`,
          role: 'assistant',
          content: 'Lỗi kết nối trợ lý Copilot. Vui lòng thử lại sau.'
        }
      ]);
    } finally {
      setBusy(false);
    }
  };

  const handleConfirm = async (msgId, actionId) => {
    if (busy) return;
    setBusy(true);
    try {
      const res = await fetchFn(`${apiBase}/api/v1/copilot/confirm/${encodeURIComponent(actionId)}`, {
        method: 'POST',
        headers: buildHeaders(),
        credentials: 'include'
      });
      const data = await res.json();
      setMessages((prev) =>
        prev
          .map((m) =>
            m.id === msgId && m.pendingAction
              ? { ...m, pendingAction: { ...m.pendingAction, status: 'Confirmed' } }
              : m
          )
          .concat({
            id: `conf-${Date.now()}`,
            role: 'assistant',
            content: data?.reply || 'Đã xác nhận thực thi.',
            table: data?.table || null,
            exportLinks: data?.exportLinks || null
          })
      );
      onActionConfirmed?.(data);
    } catch {
      setMessages((prev) => [
        ...prev,
        { id: `cerr-${Date.now()}`, role: 'assistant', content: 'Không thể xác nhận thao tác lúc này.' }
      ]);
    } finally {
      setBusy(false);
    }
  };

  const handleCancel = async (msgId, actionId) => {
    if (busy) return;
    setBusy(true);
    try {
      const res = await fetchFn(`${apiBase}/api/v1/copilot/cancel/${encodeURIComponent(actionId)}`, {
        method: 'POST',
        headers: buildHeaders(),
        credentials: 'include'
      });
      const data = await res.json();
      setMessages((prev) =>
        prev
          .map((m) =>
            m.id === msgId && m.pendingAction
              ? { ...m, pendingAction: { ...m.pendingAction, status: 'Cancelled' } }
              : m
          )
          .concat({
            id: `canc-${Date.now()}`,
            role: 'assistant',
            content: data?.reply || 'Đã hủy thao tác.'
          })
      );
    } finally {
      setBusy(false);
    }
  };

  return (
    <VinaSecureShadowHost enabled={useClosedShadow}>
      <button
        type="button"
        className="vc-copilot-fab"
        onClick={() => setOpen((prev) => !prev)}
        aria-label={`Mở ${effectiveBotName} (Alt+C)`}
        title="Trợ lý AI Hành động (Alt+C)"
      >
        <span>✦</span>
        <span>{effectiveBotName}</span>
      </button>

      {open ? (
        <section
          className="vc-copilot-drawer"
          role="dialog"
          aria-label={effectiveBotName}
        >
          <header className="vc-copilot-header">
            <div>
              <div style={{ fontWeight: 700, fontSize: '15px' }}>{effectiveBotName}</div>
              <div className="vc-copilot-pills">
                <span className="vc-pill">Vai trò: {effectiveRole}</span>
                <span className="vc-pill">{effectiveProvider}</span>
                {meta?.authorizedApiCount > 0 ? (
                  <button
                    type="button"
                    className="vc-pill"
                    style={{ cursor: 'pointer', border: '1px solid rgba(255,255,255,0.35)', background: 'rgba(255,255,255,0.14)', color: '#fff' }}
                    onClick={() => sendPrompt('Liệt kê danh sách API tài khoản tôi được phép gọi')}
                    title="Xem toàn bộ API hệ thống được cấp quyền cho tài khoản hiện tại (gắn token đăng nhập)"
                  >
                    API quyền: {meta.authorizedApiCount}
                  </button>
                ) : null}
                <span className="vc-pill">Alt+C</span>
              </div>
            </div>
            <div style={{ display: 'flex', alignItems: 'center', gap: '6px' }}>
              <button
                type="button"
                className="vc-pill"
                style={{ cursor: 'pointer', border: '1px solid rgba(255,255,255,0.35)', background: 'rgba(255,255,255,0.12)', color: '#fff' }}
                onClick={() => {
                  setConversationId(null);
                  setDynamicChips(null);
                  setMessages([{ id: 'welcome', role: 'assistant', content: welcomeMessage }]);
                  try { localStorage.removeItem(storageKey); } catch {}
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
            ) : messages.map((m) => (
              <div
                key={m.id}
                className={`vc-msg ${m.role === 'user' ? 'vc-msg-user' : 'vc-msg-bot'}`}
                style={m.blockedByRbac ? { borderColor: '#fca5a5', background: '#fef2f2' } : undefined}
              >
                <div>{renderFormattedLines(m.content)}</div>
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

                {m.table && m.table.columns?.length ? (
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

                {m.pendingAction ? (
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
                      <div style={{ fontSize: '12px', fontWeight: 700, color: '#047857' }}>
                        Trạng thái: {m.pendingAction.status}
                      </div>
                    )}
                  </div>
                ) : null}

                {m.actionData?.action === 'openVideoStudio' ? (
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

                {m.exportLinks?.length ? (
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
            ))}
            {busy && !copilotLocked ? (
              <div className="vc-msg vc-msg-bot" style={{ opacity: 0.78, fontSize: '12.5px' }}>
                Đang tra cứu dữ liệu &amp; tạo câu hỏi gợi ý tiếp theo...
              </div>
            ) : null}

            {!copilotLocked && !busy && chips.length > 0 ? (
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
                  overflowX: 'visible'
                }}
              >
                {chips.map((prompt) => (
                  <button
                    key={prompt}
                    type="button"
                    onClick={() => sendPrompt(prompt)}
                    style={{
                      border: '1.5px solid #00703c',
                      background: '#ffffff',
                      color: '#00703c',
                      borderRadius: '999px',
                      padding: '6px 12px',
                      fontSize: '12.5px',
                      fontWeight: 600,
                      lineHeight: 1.35,
                      cursor: 'pointer',
                      textAlign: 'left',
                      whiteSpace: 'normal',
                      boxShadow: '0 1px 3px rgba(0, 112, 60, 0.08)',
                      transition: 'background 0.15s ease, transform 0.12s ease'
                    }}
                    onMouseEnter={(e) => { e.currentTarget.style.background = '#ecfdf5'; }}
                    onMouseLeave={(e) => { e.currentTarget.style.background = '#ffffff'; }}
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
              placeholder={copilotLocked ? 'Vui lòng đăng nhập MiniSSO để dùng Copilot...' : 'Nhập lệnh hoặc câu hỏi tiếng Việt...'}
              disabled={busy || copilotLocked}
              aria-label="Nhập nội dung chat Copilot"
            />
            <button type="submit" className="vc-btn vc-btn-primary" disabled={busy || copilotLocked || !input.trim()}>
              {busy ? '...' : 'Gửi'}
            </button>
          </form>
        </section>
      ) : null}
    </VinaSecureShadowHost>
  );
}
