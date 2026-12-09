import React, { createContext, useCallback, useContext, useEffect, useState } from 'react';

const VinaPageExportContext = createContext({
  exportConfig: null,
  setExportConfig: () => {}
});

export function VinaPageExportProvider({ children }) {
  const [exportConfig, setExportConfig] = useState(null);
  return (
    <VinaPageExportContext.Provider value={{ exportConfig, setExportConfig }}>
      {children}
    </VinaPageExportContext.Provider>
  );
}

export function useVinaPageExportContext() {
  return useContext(VinaPageExportContext);
}

/**
 * Registers screen-specific Excel (.xlsx) & PDF (.pdf) export handlers with the active layout toolbar.
 * Automatically unregisters on unmount so no screen ever accidentally exports another screen's report.
 */
export function useVinaPageExport(config, deps = []) {
  const { setExportConfig } = useContext(VinaPageExportContext);

  const register = useCallback(() => {
    setExportConfig(config || null);
  }, deps); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    register();
    return () => setExportConfig(null);
  }, [register, setExportConfig]);
}
