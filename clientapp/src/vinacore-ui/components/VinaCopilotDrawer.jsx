import React, { useEffect, useRef, useState } from 'react';
import { VinaSecureShadowHost } from './VinaSecureShadowHost.jsx';
import { secureFetch } from '../security/vinaEdgeClient.js';

export function VinaCopilotDrawer({
  apiBase = '',
  botName = 'VinaCore Copilot',
  roleLabel = 'Nhân viên nghiệp vụ',
  providerLabel = 'Hybrid AI',
  suggestedPrompts = [],
  welcomeMessage = 'Xin chào! Tôi có thể tra cứu nhanh hoặc chuẩn bị thao tác nghiệp vụ (luôn có Thẻ Xác Nhận trước khi ghi DB).',
  authToken = null,
  defaultOpen = false,
  useClosedShadow = true,
  edgeClient = null,
  onActionConfirmed = null
}) {
  const fetchFn = edgeClient?.fetch || secureFetch;
  const [open, setOpen] = useState(defaultOpen);
  const [input, setInput] = useState('');
  const [busy, setBusy] = useState(false);
  const [conversationId, setConversationId] = useState(null);
  const [meta, setMeta] = useState(null);
  const [messages, setMessages] = useState([
    { id: 'welcome', role: 'assistant', content: welcomeMessage }
  ]);
  const endRef = useRef(null);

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
    if (!open || meta) return;
    fetchFn(`${apiBase}/api/v1/copilot/meta`, {
      headers: buildHeaders(),
      credentials: 'include'
    })
      .then((r) => (r.ok ? r.json() : null))
      .then((data) => {
        if (data) setMeta(data);
      })
      .catch(() => {});
  }, [open, apiBase, meta]);

  useEffect(() => {
    endRef.current?.scrollIntoView({ behavior: 'smooth' });
  }, [messages, open]);

  const effectiveBotName = meta?.persona?.botName || botName;
  const effectiveRole = meta?.actorRoles?.length ? meta.actorRoles.join(', ') : roleLabel;
  const effectiveProvider = meta?.activeProvider
    ? (meta.activeProvider === 'gemini'
        ? 'Gemini'
        : meta.activeProvider === 'openai'
          ? 'OpenAI'
          : 'Tiếng Việt nội bộ')
    : providerLabel;
  const chips = meta?.persona?.suggestedPrompts?.length ? meta.persona.suggestedPrompts : suggestedPrompts;

  const sendPrompt = async (text) => {
    const trimmed = (text ?? input).trim();
    if (!trimmed || busy) return;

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
      const data = await res.json();
      if (data?.conversationId) setConversationId(data.conversationId);

      setMessages((prev) => [
        ...prev,
        {
          id: `b-${Date.now()}`,
          role: 'assistant',
          content: data?.reply || 'Không nhận được phản hồi từ máy chủ.',
          table: data?.table || null,
          pendingAction: data?.pendingAction || null,
          exportLinks: data?.exportLinks || null,
          blockedByRbac: Boolean(data?.blockedByRbac)
        }
      ]);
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
                <span className="vc-pill">Alt+C</span>
              </div>
            </div>
            <button
              type="button"
              className="vc-sidebar-close"
              style={{ display: 'inline-flex', alignItems: 'center', justifyContent: 'center' }}
              onClick={() => setOpen(false)}
              aria-label="Đóng Copilot"
            >
              ✕
            </button>
          </header>

          {chips.length > 0 ? (
            <div className="vc-copilot-prompts">
              {chips.map((prompt) => (
                <button
                  key={prompt}
                  type="button"
                  className="vc-prompt-chip"
                  onClick={() => sendPrompt(prompt)}
                >
                  {prompt}
                </button>
              ))}
            </div>
          ) : null}

          <div className="vc-copilot-messages">
            {messages.map((m) => (
              <div
                key={m.id}
                className={`vc-msg ${m.role === 'user' ? 'vc-msg-user' : 'vc-msg-bot'}`}
                style={m.blockedByRbac ? { borderColor: '#fca5a5', background: '#fef2f2' } : undefined}
              >
                <div>{m.content}</div>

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
              placeholder="Nhập lệnh hoặc câu hỏi tiếng Việt..."
              disabled={busy}
              aria-label="Nhập nội dung chat Copilot"
            />
            <button type="submit" className="vc-btn vc-btn-primary" disabled={busy || !input.trim()}>
              {busy ? '...' : 'Gửi'}
            </button>
          </form>
        </section>
      ) : null}
    </VinaSecureShadowHost>
  );
}
