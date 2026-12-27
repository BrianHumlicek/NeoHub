# NeoHub

Run [NeoHub](https://github.com/BrianHumlicek/NeoHub) as a Home Assistant app: a
management and integration bridge for DSC PowerSeries Neo alarm panels over the
ITv2/TLink protocol. The app runs the NeoHub web UI inside Home Assistant (via
ingress) and exposes the WebSocket API that the DSC Neo integration uses.

## Installation

1. In Home Assistant, go to Settings, Add-ons, Add-on Store.
2. Open the menu (top right), Repositories, and add:
   `https://github.com/BrianHumlicek/NeoHub`
3. Install the **NeoHub** app, then start it. Open the web UI from the sidebar.

## Point your panel at NeoHub

On the communicator, set the integration server to this app's host and port
**3072** (section `[851]`). See the NeoHub README and docs for the full panel
programming. Once the panel connects, it appears in the NeoHub web UI.

## Using it from Home Assistant

The app registers discovery, so the **DSC Neo** integration (installed
separately) should offer to configure itself automatically. If it does not,
add the integration manually and point it at this app's host with port **8080**.

## Ports

- **3072** - the DSC panel connects here (the communicator's integration server).
- **8080** - the NeoHub web UI and WebSocket API. The web UI is also available
  through the sidebar via ingress; port 8080 is exposed so the DSC Neo
  integration (which may run outside this container) can reach the WebSocket API.

## Settings storage

NeoHub stores its settings (panel connections, access codes, and so on) in the
app's configuration directory, so they survive restarts and updates.

## Support

Issues and questions: https://github.com/BrianHumlicek/NeoHub/issues
