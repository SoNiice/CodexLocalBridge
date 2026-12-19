# Changelog

## 0.6.3 - reliable line endings for builds and CI

- Added a .gitattributes file that keeps every text file at LF in the repository and in every checkout, so Windows and Linux builds see identical bytes.
- The line-ending preservation test now normalizes its YAML fixture before building CRLF and LF variants, so it passes no matter which line endings the source checkout uses.

## 0.6.2 - dashboard deep links

- The dashboard now tracks the active page in the URL fragment, so a link to a specific page opens that page directly and a reload keeps the current view.

## 0.6.1 - manual update check in the tray

- The tray menu has a "Check for updates" entry that forces an immediate release check and reports the result with a balloon tip; the install entry still appears only when a newer version exists.

## 0.6.0 - GitHub releases and automatic updates

- Added an automatic update check against the GitHub releases of SoNiice/CodexLocalBridge on startup, every six hours and on demand from the dashboard.
- A new version shows a banner in the dashboard and a tray notification; "Not now" only hides that version and a newer release is offered again.
- "Install update" downloads the release archive, verifies its SHA-256 checksum, stages it locally and lets a helper process replace the install directory after the bridge exits, then restarts the application.
- Update downloads are restricted to GitHub hosts over HTTPS, follow at most three redirects and never use a proxy or cookies; a missing repository, a missing checksum asset or no network simply keeps the current version running.
- Dashboard endpoints for update status, check, dismiss and apply follow the existing loopback-only and session-token rules.
- Added a GNU GPLv3 LICENSE, a new public README and repository hygiene files for the GitHub release workflow.

## 0.5.7 — fixed cross-port restart handoff

- The restart handoff navigation between loopback ports is same-site, not cross-origin; the guard now accepts same-site top-level document navigation to the dashboard root so the reload no longer hits a 403.
- Guard rejections now also carry "Cache-Control: no-store" so a stale 403 can never be replayed from the browser cache.
- Regression test corrected to use the real same-site header and covers both same-site and cross-origin navigations.
- Restart dialog spacing: the status text keeps its normal top margin below the heading separator.

## 0.5.6 — fixed restart handoff and locked restart dialog

- The restart dialog can no longer be dismissed by outside clicks or Escape; it stays until the bridge is back or the restart is reported as failed.
- Allowing only cross-origin top-level document navigation to the dashboard root fixes the 403 the browser hit when the old page handed over to the new port; API and asset requests keep their strict same-origin rules.
- Added a regression test for the navigation allowance.

## 0.5.5 — guided bridge restart on settings save

- Saving a bridge port or checksum change now shows a blocking restart dialog that cannot be dismissed while the bridge restarts.
- The dashboard polls the restarting bridge and reloads only once it is ready, on the new port or after a same-port restart.
- Dashboard content security policy allows loopback-only connect targets so the restart probe can reach the new port.

## 0.5.4 — dashboard-managed bridge settings and instant apply

- Bridge listener settings moved out of appsettings.json into the dashboard; the appsettings file keeps only logging and diagnostics.
- Optional llama-swap API key: requests carry no Authorization header when unset and "Bearer <key>" on every llama-swap request when set; the key is stored locally and never echoed to the dashboard.
- llama-swap URL accepts http or https on any host with an optional port, so DNS-rewritten addresses such as https://swap.internal/v1/ work.
- Saved settings apply instantly: llama-swap URL, API key and compatibility settings take effect without a restart; changing the bridge port or checksum enforcement restarts only the bridge host and the dashboard reloads on the new port.
- Settings page reduced to connection/compatibility and Codex integration; the configuration preview, catalog integrity panel and developer verification area were removed.
- Simplified llama-swap configuration explorer for newcomers with search, tree navigation and clearer add/duplicate/remove actions.
- Tray menu: vertically centered labels, state-aware llama-swap start/stop/restart, removed the redundant restart-bridge action and healthy "bridge: running" line.
- Renamed all user-facing "backend" wording to "llama-swap".

## 0.5.3 — advanced configuration studio and modern tray menu

- Format-preserving YAML editing with targeted source edits, duplicate-key validation with locations and an explicit model rename operation.
- Configuration studio styling consistent with the dashboard, per-model category grouping, discovered flag merging and measured `/props` runtime context.
- llama-server help discovery with structured parsing, in-memory caching keyed to the executable and an explicit force-refresh action.
- Inference presets with rename, export and import; backup view, compare, download and configurable retention with pruning on save.
- Modern themed tray context menu with versioned header, custom icons, rounded highlights, theming, high-DPI support and disposal.
- Deterministic regression tests for preservation, rename, presets, backups, retention, discovery parsing and failure handling.

## 0.5.2 — backend configuration and modal improvements

- Consistent outside-click and Escape dismissal, pinned dialog close controls, and nonblocking dashboard confirmations.
- Backend start, stop and restart in the dashboard and restart in the tray, with owned-process safeguards and bridge request maintenance exclusion.
- Full YAML editor plus guided model/section drafts, duplication, deletion and explicit numeric launch flag editing.
- Bounded YAML parsing, stale-revision protection, exact-byte backups, atomic saves and regression tests.
- Preserve v0.5.1 traffic capture settings persistence and the existing model compatibility pipeline.

## 0.5.1 — capture settings persistence

- Persist traffic capture mode, per-body size and retention atomically across restarts.
- Fall back to metadata-only capture if persisted settings are invalid or unreadable.
- Keep captured bodies memory-only and add restart regression tests.

## 0.5.0 — source release candidate

- Tray-only Windows host, optional autostart and direct owned backend launch.
- Native C# model discovery, catalog registration, configuration integration, diagnostics and recovery; removed PowerShell scripts.
- Per-model compatibility policies, persistent settings and request metadata, rotating logs.
- Bounded opt-in HTTP request/response inspection and streaming metrics.
- Corrected .NET 10 testing platform and repository package source configuration.


## 0.4.0 — Phase 4

- Split the bridge into Core, Host and Tests projects in a .NET 10 solution.
- Extract routing, forwarding, configuration, telemetry and security responsibilities.
- Add an embedded responsive dashboard with live statistics, hardware and model status, session settings and diagnostic probes.
- Replace production self-tests with dedicated xUnit regression tests.
- Improve typed catalog and backend configuration errors.
- Add repository formatting, contribution, architecture and CI files.
- Preserve Phase 3.5 namespace aliases, Coding profile default and shared catalog integration.

See `docs/verification.md` for unverified integration scenarios and limitations.
