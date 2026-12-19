# Codex Local Bridge

Run your local llama-swap models side by side with your existing cloud route, and keep Codex pointed at one simple OpenAI-compatible endpoint.

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%20x64-0078d6)
![Runtime](https://img.shields.io/badge/.NET-10-512bd4)
![Release](https://img.shields.io/github/v/release/SoNiice/CodexLocalBridge)

Codex Local Bridge is a small Windows tray application that listens on `127.0.0.1` and speaks the OpenAI-compatible API that Codex expects. Requests for local models are translated and forwarded to your [llama-swap](https://github.com/mostlygeek/llama-swap) server with per-model compatibility handling; requests for cloud models keep using your existing upstream route unchanged. Everything stays on your machine: the bridge is loopback-only, has no telemetry and stores its state in your local user profile.

![Request flow](docs/images/architecture.svg)

## Screenshots

| Dashboard | llama-swap configuration |
| --- | --- |
| ![Dashboard](docs/screenshots/dashboard.png) | ![Configuration](docs/screenshots/backend.png) |

## Features

- **One endpoint for everything.** Codex talks to `http://127.0.0.1:47110/v1/`. The bridge decides per model whether a request goes to a local llama-swap model or to the cloud route.
- **Local compatibility where it matters.** Per-model adapters translate what the running llama-server actually offers into the tools and schemas Codex expects. Aliases, call IDs, schemas and arguments are preserved; the bridge never executes tools itself, Codex stays in charge of authorization.
- **A dashboard, not a config file graveyard.** Manage models, llama-swap connection, Codex integration, request history and diagnostics from a local web dashboard with a session token and strict loopback guards.
- **Guided llama-swap editing.** Browse, search and edit your llama-swap YAML with format-preserving edits, backups, presets and an explicit save. Drafts never touch the file.
- **Tray-first.** No console window, no browser to babysit. Start, stop and restart llama-swap from the tray, open the dashboard in one click, optional start with Windows.
- **Automatic updates.** The bridge checks the GitHub releases page for a newer version, shows a notification, and installs updates for you with a verified, checksum-checked download. Say "Not now" and it leaves you alone until the next version.
- **Honest diagnostics.** Telemetry shows real process and system information. No invented queue depths or fake throughput numbers, and clear timing separation between upstream, bridge and browser.

## Requirements

- Windows 10 or 11, x64. The published application is self-contained; no .NET runtime installation is needed.
- A running [llama-swap](https://github.com/mostlygeek/llama-swap) instance with at least one local model, if you want local inference.
- Codex installed and configured to use an OpenAI-compatible provider.
- Administrator rights are **not** required. Everything installs and runs in user space.

## Installation

1. Download the latest `CodexLocalBridge-<version>-win-x64.zip` from the [releases page](https://github.com/SoNiice/CodexLocalBridge/releases/latest).
2. Extract the zip into a permanent folder, for example `C:\Tools\CodexLocalBridge`. Keep the folder contents together; the application expects its files side by side.
3. Start `CodexLocalBridge.exe`. A tray icon appears in the notification area.
4. Open the dashboard from the tray menu (**Open dashboard**) or by double-clicking the tray icon.

The dashboard is only reachable from this computer at `http://127.0.0.1:47110/`.

## First-run setup

### 1. Connect llama-swap

In the dashboard, open **Settings** and point the bridge at your llama-swap URL, for example `http://127.0.0.1:47100/v1/`. The URL accepts any host and an optional port, so DNS-rewritten addresses such as `https://swap.internal/v1/` work too. If you protected llama-swap with an API key, enter it here; the bridge then sends it as a Bearer token on every llama-swap request. When no key is set, no Authorization header is sent at all.

Use the **llama-swap** page to inspect your configuration file, register models and start or stop llama-swap itself. If the bridge should manage the llama-swap process, pick the executable and its YAML file once via the tray menu (**llama-swap > Configure llama-swap…**).

### 2. Register models with Codex

In **Settings > Codex integration**, register the models you want Codex to see and install the integration into your Codex configuration. The dashboard shows exactly what changed; undoing the integration removes it again.

### 3. Point Codex at the bridge

Codex should use the bridge endpoint `http://127.0.0.1:47110/v1/` with the API key you configured for Codex. From this point on, every model in your Codex catalog is served by the bridge: local models through llama-swap, cloud models through your existing route.

## Automatic updates

The bridge checks `https://github.com/SoNiice/CodexLocalBridge` for a newer release on startup and every six hours. When an update exists you will see a notification in the dashboard and a tray balloon.

- **Install update** downloads the release archive, verifies its SHA-256 checksum, stages it locally, restarts the bridge and reopens the dashboard on the new version.
- **Not now** hides that version; a newer release is offered again.
- No network, a private repository or a missing release simply means the check is skipped. The bridge keeps running on its current version.

Update downloads are restricted to GitHub hosts over HTTPS, never use a proxy or cookies, and are checksum-verified before anything is copied.

## Where things are stored

| What | Location |
| --- | --- |
| Settings, catalog, logs | `%LOCALAPPDATA%\CodexLocalBridge` |
| Startup configuration | `appsettings.json` next to the executable |
| Update staging | `%LOCALAPPDATA%\CodexLocalBridge\Updates` |

Replacing the program folder during an update is safe: settings, catalog and logs live in your user profile, not next to the executable.

## Security model

- The HTTP listener binds to `127.0.0.1` only and rejects requests from other hosts.
- The dashboard requires an exact loopback Host header, same-origin checks for mutations and a per-session mutation token.
- Cloud forwarding is isolated from local adaptation: fixed cloud host, no redirects, no proxy, no cookies.
- Prompt and response inspection is opt-in, local and memory-only. Nothing is ever uploaded.
- The application never asks for or stores your Codex account credentials beyond the local integration it manages for you.

See [SECURITY.md](SECURITY.md) for reporting vulnerabilities.

## Build from source

Requirements: .NET 10 SDK (see `global.json`) and Windows for the tray application.

```powershell
dotnet build CodexLocalBridge.slnx
dotnet test --solution CodexLocalBridge.slnx --no-build
dotnet format CodexLocalBridge.slnx
```

Publish a self-contained distribution:

```powershell
dotnet publish src/CodexLocalBridge.Windows/CodexLocalBridge.Windows.csproj -c Release -r win-x64 --self-contained true -o artifacts/windows-x64
```

Run the headless host during development with `dotnet run --project src/CodexLocalBridge.Host --no-launch-profile`.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) and [AGENTS.md](AGENTS.md). Keep changes focused, preserve protocol compatibility and add regression tests for protocol changes.

## License

Copyright (C) 2026 Marcel 'SoNiice' Weber

This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version. See [LICENSE](LICENSE) for the full text.