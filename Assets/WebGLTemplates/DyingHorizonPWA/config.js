// Optional runtime configuration override for split CDN + Cloud Run deployments.
// Leave serverUrl empty for single-origin hosting (auto-resolves ws(s)://<host>/ws).
window.DH_CONFIG = window.DH_CONFIG || {
  serverUrl: ""
};
