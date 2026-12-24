import './styles/vinacore-responsive.css';
import './styles/vinacore-promax.css';
import './styles/vinacore-blocks.css';
import './smooth/vinaSmoothMotion.css';
import './effects/vinaEffects.css';
import './styles/vinacore-skin.css';
import { installVinaSmoothRuntime } from './smooth/vinaSmoothRuntime.js';
import { installVinaEffectsRuntime } from './effects/vinaEffectsStore.js';

if (typeof window !== 'undefined' && typeof document !== 'undefined') {
  try {
    installVinaSmoothRuntime();
    installVinaEffectsRuntime();
  } catch {
    // Non-blocking safeguard for non-standard runtimes
  }
}

export {
  installVinaSmoothRuntime,
  withVinaViewTransition,
  createSmoothDebouncer,
} from './smooth/vinaSmoothRuntime.js';
export {
  VinaCountUp,
  VinaSpotlightCard,
  VinaLedMatrixTicker,
  VinaEffectsBackdrop,
  VinaEffectsButton,
  useVinaEffects,
} from './effects/VinaEffects.jsx';
export {
  VINA_EFFECT_PRESETS,
  getEffectsConfig,
  setEffectsConfig,
  subscribeEffectsConfig,
  installVinaEffectsRuntime,
} from './effects/vinaEffectsStore.js';

export { VinaAppShell, VinaMobileDrawer } from './components/VinaMobileDrawer.jsx';
export { VinaExportBar } from './components/VinaExportBar.jsx';
export { VinaDataGrid } from './components/VinaDataGrid.jsx';
export { VinaSavedViewsBar } from './components/VinaSavedViewsBar.jsx';
export { VinaFloatingBulkBar } from './components/VinaFloatingBulkBar.jsx';
export { VinaAuditDiffDrawer, computeVinaFieldDiffs } from './components/VinaAuditDiffDrawer.jsx';
export {
  VinaKpiStrip,
  VinaListToolbar,
  VinaEmptyState,
  VinaSkeletonTable,
} from './components/VinaKpiStrip.jsx';
export {
  VinaConsentCheckbox,
  VINACORE_CONSENT_POLICY_VERSION,
  validateVinaConsentState,
  submitVinaConsent
} from './components/VinaConsentCheckbox.jsx';
export { VinaCopilotDrawer } from './components/VinaCopilotDrawer.jsx';
export { VinaAppRail, VINACORE_RAIL_APPS } from './components/VinaAppRail.jsx';
export {
  VinaAppSwitcherButton,
  VinaNotifBell,
  VinaRowDetailHost,
  openVinaPdfPreview,
  openVinaMediaZoom
} from './components/VinaTopbarHub.jsx';
export { VinaAvatar, VinaImageUploader, VinaImageLightbox } from './components/VinaImageUploader.jsx';
export {
  IMAGE_ACCEPT,
  MEDIA_ACCEPT,
  uploadVinaMedia,
  deleteVinaMedia,
} from './media/vinaMedia.js';
export { VinaI18nProvider, useVinaI18n, VinaLanguageSwitcher } from './i18n/VinaI18nProvider.jsx';
export { useDraftState } from './hooks/useDraftState.js';
export { VinaSecureShadowHost } from './components/VinaSecureShadowHost.jsx';
export { VinaWorkflowMap } from './components/VinaWorkflowMap.jsx';
export { VinaSkyTopbar } from './components/VinaSkyTopbar.jsx';
export {
  VinaUniversalMediaHub,
  VinaUniversalMediaButton,
  VinaUniversalMediaModal,
} from './components/VinaUniversalMediaHub.jsx';
export { VinaCrossAppIntegrationsButton } from './components/VinaCrossAppIntegrations.jsx';
export {
  VinaScreenRbacButton,
  VinaScreenAccessOverlay,
  useVinaScreenRbac,
  canUserAccessScreen,
} from './components/VinaScreenRbac.jsx';
export {
  VinaPageExportProvider,
  useVinaPageExportContext,
  useVinaPageExport
} from './components/VinaPageExportContext.jsx';
export {
  isOnSsoHost,
  getSsoAuthority,
  setSsoAuthority,
  onSsoAuthorityChange,
  ssoUrl
} from './config/ssoAuthority.js';
export {
  RENDER_ORIGIN_MAP,
  normalizeVinaAppSlug,
  detectCurrentVinaAppSlug,
  buildVercelAppUrl,
  markAppEdgeTarget,
  getCachedAppEdgeTarget,
  resolveSmartAppUrl,
  resolveSmartRenderFallbackUrl,
  probeAndCacheVercelFirst,
  lazyPrewarmRenderApp,
  resolvePreferredSsoUiOrigin,
} from './config/appEdgeRouter.js';
export {
  createVinaEdgeClient,
  secureFetch,
  handshakeEdgeSession,
  encryptPayloadWithSession,
  decryptPayloadWithSession,
  clearEdgeSessionCache,
  extractUpstreamPath,
  isDirectOriginEnvironment
} from './security/vinaEdgeClient.js';
