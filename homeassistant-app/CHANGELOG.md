# Changelog

Versions are NeoHub build numbers; each app release wraps the NeoHub image of
the same build.

## Unreleased

- Initial Home Assistant app: runs NeoHub with ingress (web UI in the sidebar),
  exposes the panel port (3072) and the WebSocket API (8080), persists settings
  in the app config directory, and registers discovery for the DSC Neo
  integration.
