import React, { useCallback, useEffect, useState } from 'react'

/** Mỗi nguồn tự tải và tự báo lỗi. loaders: { tên: () => Promise } (giữ nguyên tham chiếu giữa các lần vẽ). */
export function useSources(loaders, key = 0) {
  const [state, setState] = useState({})
  const load = useCallback((name) => {
    setState(s => ({ ...s, [name]: { ...s[name], failed: false } }))
    return loaders[name]()
      .then(data => setState(s => ({ ...s, [name]: { data, failed: false } })))
      .catch(err => {
        console.warn('[dashboard]', name, err?.message || err)
        setState(s => ({ ...s, [name]: { ...s[name], failed: true } }))
      })
  }, [loaders])
  useEffect(() => { Object.keys(loaders).forEach(load) }, [loaders, load, key])
  return [name => state[name]?.data, name => ({ ready: state[name]?.data !== undefined, failed: !!state[name]?.failed, onRetry: () => load(name) })]
}

/** Giữ chỗ khi chờ; hỏng thì báo tại chỗ kèm nút thử lại, không hiện số 0 giả. */
export function Part({ ready, failed, onRetry, height = 120, children }) {
  return (
    <>
      {failed && (
        <p className="dash-failed" role="alert">
          {ready ? 'Chưa cập nhật được, đang hiện số liệu cũ.' : 'Không tải được phần này.'}{' '}
          <button type="button" className="dash-link" onClick={onRetry}>Thử lại</button>
        </p>
      )}
      {ready ? children : !failed && <div className="dash-wait" style={{ height }} role="status" aria-label="Đang tải" />}
    </>
  )
}
