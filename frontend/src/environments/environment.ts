export const environment = {
  production: false,
  /** Base URL of the .NET HRMS API (routed through dev-server proxy to http://localhost:5096). */
  apiUrl: '/api',
  /** Disallow demo dummy data fallback. */
  allowOfflineFallback: false,
  /** Skip mandatory profile photo & face biometrics during local dev testing. */
  requireFaceBiometricsOnOnboarding: false,
};
