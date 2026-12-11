import React, { useCallback, useEffect, useRef, useState } from 'react'
import { Icon } from './Ui'
import { VinaImageLightbox } from '../vinacore-ui/index.js'

const INK_OPTIONS = [
  { id: 'black', label: 'Mực đen', color: '#0f172a' },
  { id: 'blue', label: 'Mực xanh', color: '#1d4ed8' }
]

const WIDTH_OPTIONS = [
  { id: 'thin', label: 'Mỏng', width: 1.8 },
  { id: 'medium', label: 'Vừa', width: 2.8 },
  { id: 'bold', label: 'Đậm', width: 4.4 }
]

/**
 * Bảng trắng vẽ chữ ký tay trực tuyến (mặc định nền trắng #ffffff, nét mực đen #0f172a).
 * Hỗ trợ chuột, cảm ứng & bút cảm ứng (Pointer Events + touch-action: none), Hoàn tác, Xóa vẽ lại, Xuất PNG & Lightbox xem phóng to.
 */
export function SignaturePad({
  value = '',
  onChange = null,
  height = 196,
  title = 'Bảng trắng ký tay trực tuyến',
  subtitle = 'Dùng chuột hoặc ngón tay vẽ chữ ký lên bảng trắng — nét chữ mặc định màu đen sắc nét.',
  signerLabel = '',
  compact = false
}) {
  const canvasRef = useRef(null)
  const strokesRef = useRef([])
  const activeStrokeRef = useRef(null)
  const drawingRef = useRef(false)

  const [inkColor, setInkColor] = useState('#0f172a')
  const [lineWidth, setLineWidth] = useState(2.8)
  const [strokeCount, setStrokeCount] = useState(0)
  const [previewUrl, setPreviewUrl] = useState(value || '')
  const [lightboxOpen, setLightboxOpen] = useState(false)

  useEffect(() => {
    if (value !== undefined) setPreviewUrl(value || '')
  }, [value])

  const redrawCanvas = useCallback((strokes) => {
    const canvas = canvasRef.current
    if (!canvas) return
    const ctx = canvas.getContext('2d')
    const dpr = window.devicePixelRatio || 1
    const rect = canvas.getBoundingClientRect()
    const w = Math.max(260, Math.round(rect.width || 560))
    const h = height
    if (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr)) {
      canvas.width = Math.round(w * dpr)
      canvas.height = Math.round(h * dpr)
    }
    ctx.save()
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0)
    // Pure white board background (#ffffff)
    ctx.fillStyle = '#ffffff'
    ctx.fillRect(0, 0, w, h)

    for (const s of strokes) {
      if (!s.points || s.points.length === 0) continue
      ctx.save()
      ctx.strokeStyle = s.color
      ctx.fillStyle = s.color
      ctx.lineWidth = s.width
      ctx.lineCap = 'round'
      ctx.lineJoin = 'round'
      if (s.points.length === 1) {
        const p = s.points[0]
        ctx.beginPath()
        ctx.arc(p.x, p.y, Math.max(1.2, s.width / 2), 0, Math.PI * 2)
        ctx.fill()
      } else {
        ctx.beginPath()
        ctx.moveTo(s.points[0].x, s.points[0].y)
        for (let i = 1; i < s.points.length - 1; i++) {
          const midX = (s.points[i].x + s.points[i + 1].x) / 2
          const midY = (s.points[i].y + s.points[i + 1].y) / 2
          ctx.quadraticCurveTo(s.points[i].x, s.points[i].y, midX, midY)
        }
        const last = s.points[s.points.length - 1]
        ctx.lineTo(last.x, last.y)
        ctx.stroke()
      }
      ctx.restore()
    }
    ctx.restore()
  }, [height])

  useEffect(() => {
    redrawCanvas(strokesRef.current)
    const onResize = () => redrawCanvas(strokesRef.current)
    window.addEventListener('resize', onResize)
    return () => window.removeEventListener('resize', onResize)
  }, [redrawCanvas])

  const emitPng = useCallback(() => {
    const canvas = canvasRef.current
    if (!canvas) return
    if (strokesRef.current.length === 0) {
      setPreviewUrl('')
      onChange?.('')
      return
    }
    const url = canvas.toDataURL('image/png')
    setPreviewUrl(url)
    onChange?.(url)
  }, [onChange])

  const getPoint = (e) => {
    const canvas = canvasRef.current
    const rect = canvas.getBoundingClientRect()
    return {
      x: Math.max(0, Math.min(rect.width, e.clientX - rect.left)),
      y: Math.max(0, Math.min(rect.height, e.clientY - rect.top))
    }
  }

  const handlePointerDown = (e) => {
    if (e.button !== undefined && e.button !== 0 && e.pointerType === 'mouse') return
    e.preventDefault()
    const canvas = canvasRef.current
    if (!canvas) return
    try { canvas.setPointerCapture(e.pointerId) } catch { /* ignore */ }
    drawingRef.current = true
    const pt = getPoint(e)
    const stroke = { color: inkColor, width: lineWidth, points: [pt] }
    activeStrokeRef.current = stroke
    strokesRef.current = [...strokesRef.current, stroke]
    redrawCanvas(strokesRef.current)
  }

  const handlePointerMove = (e) => {
    if (!drawingRef.current || !activeStrokeRef.current) return
    e.preventDefault()
    const pt = getPoint(e)
    const pts = activeStrokeRef.current.points
    const prev = pts[pts.length - 1]
    if (!prev || Math.hypot(pt.x - prev.x, pt.y - prev.y) >= 1.2) {
      pts.push(pt)
      redrawCanvas(strokesRef.current)
    }
  }

  const finishStroke = (e) => {
    if (!drawingRef.current) return
    drawingRef.current = false
    activeStrokeRef.current = null
    try { canvasRef.current?.releasePointerCapture?.(e.pointerId) } catch { /* ignore */ }
    setStrokeCount(strokesRef.current.length)
    emitPng()
  }

  const handleUndo = () => {
    if (strokesRef.current.length === 0) return
    strokesRef.current = strokesRef.current.slice(0, -1)
    setStrokeCount(strokesRef.current.length)
    redrawCanvas(strokesRef.current)
    emitPng()
  }

  const handleClear = () => {
    strokesRef.current = []
    activeStrokeRef.current = null
    setStrokeCount(0)
    redrawCanvas([])
    setPreviewUrl('')
    onChange?.('')
  }

  const activeImg = previewUrl

  return (
    <div className={`sigpad-box ${compact ? 'sigpad-compact' : ''}`}>
      <div className="sigpad-head">
        <div>
          <div className="sigpad-title">
            <Icon name="pen" size={14} /> <span>{title}</span>
          </div>
          {!compact && subtitle && <div className="muted" style={{ fontSize: 11.5 }}>{subtitle}</div>}
        </div>
        <div className="sigpad-controls">
          <div className="sigpad-seg" role="group" aria-label="Màu mực ký">
            {INK_OPTIONS.map(opt => (
              <button
                key={opt.id}
                type="button"
                className={`sigpad-seg-btn ${inkColor === opt.color ? 'active' : ''}`}
                onClick={() => setInkColor(opt.color)}
                title={opt.label}
              >
                <span className="sigpad-dot" style={{ background: opt.color }} />
                <span>{opt.label}</span>
              </button>
            ))}
          </div>
          <div className="sigpad-seg" role="group" aria-label="Độ dày nét bút">
            {WIDTH_OPTIONS.map(opt => (
              <button
                key={opt.id}
                type="button"
                className={`sigpad-seg-btn ${lineWidth === opt.width ? 'active' : ''}`}
                onClick={() => setLineWidth(opt.width)}
              >
                {opt.label}
              </button>
            ))}
          </div>
        </div>
      </div>

      <div className="sigpad-board-wrap">
        <canvas
          ref={canvasRef}
          data-testid="signature-pad-canvas"
          className="sigpad-canvas"
          style={{ height }}
          onPointerDown={handlePointerDown}
          onPointerMove={handlePointerMove}
          onPointerUp={finishStroke}
          onPointerCancel={finishStroke}
        />
        <div className="sigpad-baseline" aria-hidden="true">
          <span>{signerLabel ? `Ký và ghi rõ họ tên: ${signerLabel}` : 'Ký tên trực tiếp bằng nét mực đen trên bảng trắng'}</span>
        </div>
        {strokeCount === 0 && (
          <div className="sigpad-placeholder" aria-hidden="true">
            <Icon name="pen" size={18} />
            <span>Nhấn giữ chuột hoặc chạm tay để vẽ chữ ký tại đây</span>
          </div>
        )}
      </div>

      <div className="sigpad-foot">
        <div className="row" style={{ gap: 6 }}>
          <button type="button" className="btn ghost xs" disabled={strokeCount === 0} onClick={handleUndo}>
            <Icon name="undo" size={13} /> Hoàn tác
          </button>
          <button type="button" className="btn gray xs" disabled={strokeCount === 0 && !activeImg} onClick={handleClear}>
            <Icon name="trash" size={13} /> Xóa vẽ lại
          </button>
          {activeImg && (
            <button type="button" className="btn ghost xs" onClick={() => setLightboxOpen(true)}>
              <Icon name="zoom-in" size={13} /> Xem ảnh chữ ký
            </button>
          )}
        </div>
        <div className="muted" style={{ fontSize: 11.5 }}>
          {strokeCount > 0 ? `Đã vẽ ${strokeCount} nét · Nền trắng / Mực ${inkColor === '#0f172a' ? 'đen' : 'xanh'} (PNG)` : 'Chưa có nét ký'}
        </div>
      </div>

      <VinaImageLightbox
        open={lightboxOpen}
        src={activeImg}
        title={signerLabel ? `Chữ ký tay — ${signerLabel}` : 'Chữ ký tay trực tuyến (PNG)'}
        subtitle="Nền trắng độ phân giải cao · Có thể phóng to 150%/200% hoặc tải PNG về máy"
        fileName={`chu-ky-tay-${signerLabel || 'minisign'}.png`}
        onClose={() => setLightboxOpen(false)}
      />
    </div>
  )
}
