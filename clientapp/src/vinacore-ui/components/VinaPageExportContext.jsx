import React, { createContext, useCallback, useContext, useEffect, useId, useMemo, useRef, useState } from 'react';

const VinaPageExportContext = createContext({
  exportConfig: null,
  setExportConfig: () => {},
  registerOwner: () => {},
  updateOwnerHandlers: () => {},
  unregisterOwner: () => {}
});

export function VinaPageExportProvider({ children }) {
  const [meta, setMeta] = useState(null);
  const ownerRef = useRef(null);
  const handlersRef = useRef({ onExportExcel: null, onExportPdf: null });

  const registerOwner = useCallback((ownerId, config) => {
    ownerRef.current = ownerId;
    handlersRef.current = {
      onExportExcel: config?.onExportExcel || null,
      onExportPdf: config?.onExportPdf || null
    };
    if (!config) {
      setMeta((prev) => (prev === null ? prev : null));
      return;
    }
    const nextScreenKey = config.screenKey || '';
    const nextTitle = config.title || '';
    const hasExcel = typeof config.onExportExcel === 'function';
    const hasPdf = typeof config.onExportPdf === 'function';
    setMeta((prev) => {
      if (
        prev &&
        prev.ownerId === ownerId &&
        prev.screenKey === nextScreenKey &&
        prev.title === nextTitle &&
        prev.hasExcel === hasExcel &&
        prev.hasPdf === hasPdf
      ) {
        return prev;
      }
      return { ownerId, screenKey: nextScreenKey, title: nextTitle, hasExcel, hasPdf };
    });
  }, []);

  const updateOwnerHandlers = useCallback((ownerId, config) => {
    if (ownerRef.current !== ownerId) return;
    handlersRef.current = {
      onExportExcel: config?.onExportExcel || null,
      onExportPdf: config?.onExportPdf || null
    };
  }, []);

  const unregisterOwner = useCallback((ownerId) => {
    if (ownerRef.current !== ownerId) return;
    ownerRef.current = null;
    handlersRef.current = { onExportExcel: null, onExportPdf: null };
    setMeta((prev) => (prev === null ? prev : null));
  }, []);

  const setExportConfig = useCallback((config) => {
    registerOwner('__direct__', config);
  }, [registerOwner]);

  const exportConfig = useMemo(() => {
    if (!meta) return null;
    return {
      screenKey: meta.screenKey,
      title: meta.title,
      onExportExcel: meta.hasExcel ? (...args) => handlersRef.current.onExportExcel?.(...args) : null,
      onExportPdf: meta.hasPdf ? (...args) => handlersRef.current.onExportPdf?.(...args) : null
    };
  }, [meta]);

  const ctxValue = useMemo(
    () => ({ exportConfig, setExportConfig, registerOwner, updateOwnerHandlers, unregisterOwner }),
    [exportConfig, setExportConfig, registerOwner, updateOwnerHandlers, unregisterOwner]
  );

  return (
    <VinaPageExportContext.Provider value={ctxValue}>
      {children}
    </VinaPageExportContext.Provider>
  );
}

export function useVinaPageExportContext() {
  return useContext(VinaPageExportContext);
}

/**
 * Registers screen-specific Excel (.xlsx) & PDF (.pdf) export handlers with the active layout toolbar.
 * Stores handler closures in a ref so filter/data updates stay fresh without re-render loops.
 */
export function useVinaPageExport(config) {
  const ownerId = useId();
  const { registerOwner, updateOwnerHandlers, unregisterOwner } = useContext(VinaPageExportContext);
  const latestRef = useRef(config);
  latestRef.current = config;

  useEffect(() => {
    updateOwnerHandlers(ownerId, latestRef.current);
  });

  const screenKey = config?.screenKey || '';
  const title = config?.title || '';
  const hasExcel = typeof config?.onExportExcel === 'function';
  const hasPdf = typeof config?.onExportPdf === 'function';
  const isActive = Boolean(config);

  useEffect(() => {
    registerOwner(ownerId, isActive ? latestRef.current : null);
  }, [ownerId, registerOwner, isActive, screenKey, title, hasExcel, hasPdf]);

  useEffect(() => {
    return () => unregisterOwner(ownerId);
  }, [ownerId, unregisterOwner]);
}
