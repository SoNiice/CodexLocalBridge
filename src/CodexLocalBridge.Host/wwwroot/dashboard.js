'use strict';

const $ = id => document.getElementById(id);
const numberFormat = new Intl.NumberFormat(undefined, { maximumFractionDigits: 0 });
const decimalFormat = new Intl.NumberFormat(undefined, { maximumFractionDigits: 1 });
const state = { snapshot: null, samples: [], polling: false, settingsDirty: false, captureDirty: false, managementBusy: false, management: null, discovered: [], editingModel: null, capture: null, inspectRequest: null, inspectTab: 'overview', logText: '', saving: false, probing: false, probes: [], view: 'overview' };
const viewTitles = { overview: 'Overview', activity: 'Activity', models: 'Models', backend: 'Backend', settings: 'Settings', diagnostics: 'Diagnostics', logs: 'Logs' };
const probeTitles = { native: 'Native function', goals: 'Goal namespace', agents: 'Multi-agent namespace' };

function number(value) {
    return typeof value === 'number' && Number.isFinite(value) ? numberFormat.format(value) : '—';
}

function decimal(value) {
    return typeof value === 'number' && Number.isFinite(value) ? decimalFormat.format(value) : '—';
}

function bytes(value) {
    if (typeof value !== 'number' || !Number.isFinite(value)) return '—';
    const units = ['B', 'KB', 'MB', 'GB', 'TB'];
    let index = 0;
    while (value >= 1000 && index < units.length - 1) { value /= 1000; index++; }
    return `${decimal(value)} ${units[index]}`;
}

function gib(value) {
    return typeof value === 'number' && Number.isFinite(value) ? `${(value / 1073741824).toFixed(1)} GiB` : '—';
}

function ms(value) {
    if (typeof value !== 'number' || !Number.isFinite(value)) return '—';
    if (value >= 60000) return `${Math.floor(value / 60000)}m ${Math.floor(value / 1000) % 60}s`;
    if (value >= 1000) return `${(value / 1000).toFixed(2)}s`;
    return `${Math.round(value)}ms`;
}

function uptime(seconds) {
    if (!Number.isFinite(seconds)) return '—';
    const days = Math.floor(seconds / 86400);
    const hours = Math.floor(seconds / 3600) % 24;
    const minutes = Math.floor(seconds / 60) % 60;
    if (days) return `${days}d ${hours}h`;
    if (hours) return `${hours}h ${minutes}m`;
    return `${minutes}m ${Math.floor(seconds) % 60}s`;
}

function setText(id, value) { $(id).textContent = value; }
function element(tag, text, className) {
    const result = document.createElement(tag);
    if (text !== undefined) result.textContent = text;
    if (className) result.className = className;
    return result;
}

function emptyRow(body, columns, message) {
    const row = element('tr');
    const cell = element('td', message, 'empty');
    cell.colSpan = columns;
    row.append(cell);
    body.replaceChildren(row);
}

function switchView(view) {
    if (!Object.hasOwn(viewTitles, view)) return;
    state.view = view;
    for (const [key, title] of Object.entries(viewTitles)) {
        $('view-' + key).hidden = key !== view;
        document.querySelectorAll(`.nav-item[data-view="${key}"]`).forEach(button => {
            button.classList.toggle('selected', key === view);
            if (key === view) button.setAttribute('aria-current', 'page');
            else button.removeAttribute('aria-current');
        });
    }
    setText('pageTitle', viewTitles[view]);
    history.replaceState(null, '', '#' + view);
    window.scrollTo({ top: 0, behavior: 'instant' });
    if (view === 'models' || view === 'settings') refreshManagement(view === 'models');
    if (view === 'backend') refreshBackendStatus();
    if (view === 'logs') refreshLogs();
}

function modelState(model, backend) {
    if (!model.isLocal) return { text: 'In catalog', tone: 'live' };
    if (!backend.runningModelsAvailable) return { text: 'Unknown', tone: 'wait' };
    const running = backend.runningModels.find(entry => entry.model === model.id);
    if (!running) return { text: 'Unloaded', tone: '' };
    const current = running.state.toLowerCase();
    return { text: current === 'ready' || current === 'running' ? 'Loaded' : running.state, tone: current === 'ready' || current === 'running' ? 'good' : 'wait' };
}

function requestTone(status) {
    if (status === 'Completed') return 'good';
    if (['HttpError', 'Failed', 'TimedOut'].includes(status)) return 'bad';
    if (status === 'Receiving response') return 'live';
    if (status.startsWith('Waiting')) return 'wait';
    return '';
}

function formatStatus(status) {
    return { HttpError: 'HTTP error', TimedOut: 'Timed out' }[status] || status;
}

function requestCell(request) {
    const cell = element('td');
    const id = element('button', request.id.slice(0, 10), 'request-link');
    id.type = 'button';
    id.title = 'Inspect request ' + request.id;
    id.addEventListener('click', () => openInspector(request));
    const time = new Date(request.startedAt);
    cell.append(id, element('small', Number.isNaN(time.getTime()) ? '—' : time.toLocaleTimeString()));
    return cell;
}

function routeCell(request) {
    const cell = element('td');
    cell.append(element('span', request.route === 'local' ? 'Local' : 'Cloud', 'route-tag ' + request.route));
    if (request.model) { const label = element('small', request.model); label.title = request.model; cell.append(label); }
    return cell;
}

function statusCell(request) {
    const cell = element('td');
    cell.append(element('span', formatStatus(request.status), 'table-status ' + requestTone(request.status)));
    if (request.httpStatus !== null && request.httpStatus !== undefined) cell.append(element('small', `HTTP ${request.httpStatus}`));
    return cell;
}

function renderRequests(bodyId, requests, kind) {
    const body = $(bodyId);
    if (!requests.length) {
        emptyRow(body, kind === 'history' ? 7 : 6, kind === 'active' ? 'No active requests.' : 'No matching requests.');
        return;
    }
    const fragment = document.createDocumentFragment();
    for (const request of requests) {
        const row = element('tr');
        row.append(requestCell(request), routeCell(request), statusCell(request));
        if (kind === 'active') row.append(element('td', ms(request.headersMs)));
        row.append(element('td', ms(request.firstBodyMs)), element('td', ms(request.durationMs)));
        if (kind !== 'active') row.append(element('td', bytes(request.forwardedBytes)));
        if (kind === 'history') row.append(element('td', number(request.inference?.totalTokens)));
        fragment.append(row);
    }
    body.replaceChildren(fragment);
}

function renderHistory() {
    if (!state.snapshot) return;
    const stats = state.snapshot.statistics;
    const query = $('requestSearch').value.trim().toLowerCase();
    const route = $('routeFilter').value;
    const status = $('statusFilter').value;
    const combined = [...new Map([...(state.snapshot.history || []), ...stats.recentRequests].map(request => [request.id, request])).values()].sort((a, b) => Date.parse(b.startedAt) - Date.parse(a.startedAt));
    const filtered = combined.filter(request => (route === 'all' || request.route === route) && (status === 'all' || request.status === status) && (!query || `${request.id} ${request.model || ''} ${request.status}`.toLowerCase().includes(query)));
    renderRequests('historyTable', filtered, 'history');
    renderRequests('activeTable', stats.activeRequests, 'active');
    renderRequests('overviewRequests', [...stats.activeRequests, ...stats.recentRequests].slice(0, 8), 'overview');
    setText('activeCount', `${number(stats.local.active + stats.cloud.active)} active`);
}

function bar(label, value, percent, color, detail) {
    const row = element('div', undefined, 'hardware-row');
    const heading = element('div', undefined, 'bar-row');
    heading.append(element('span', label), element('strong', value));
    const progress = element('progress', undefined, `progress ${color || ''}`);
    progress.max = 100;
    progress.value = Number.isFinite(percent) ? Math.min(100, Math.max(0, percent)) : 0;
    progress.setAttribute('aria-label', label);
    row.append(heading, progress);
    if (detail) row.append(element('div', detail, 'hardware-meta'));
    return row;
}

function renderHardware(telemetry) {
    const hardware = telemetry.hardware;
    const rows = [];
    rows.push(bar('CPU utilization', hardware.cpuPercent == null ? 'Unavailable' : `${decimal(hardware.cpuPercent)}%`, hardware.cpuPercent, 'green'));
    const memoryPercent = hardware.memoryTotalBytes > 0 && hardware.memoryUsedBytes != null ? hardware.memoryUsedBytes / hardware.memoryTotalBytes * 100 : null;
    rows.push(bar('System memory', memoryPercent == null ? 'Unavailable' : `${gib(hardware.memoryUsedBytes)} / ${gib(hardware.memoryTotalBytes)}`, memoryPercent, 'blue'));
    if (hardware.gpus.length === 0) rows.push(bar('GPU memory', 'Unavailable', null, '', 'No supported NVIDIA telemetry returned.'));
    for (const gpu of hardware.gpus) {
        const vramPercent = gpu.memoryTotalMiB > 0 && gpu.memoryUsedMiB != null ? gpu.memoryUsedMiB / gpu.memoryTotalMiB * 100 : null;
        const detail = [gpu.utilizationPercent == null ? null : `GPU ${decimal(gpu.utilizationPercent)}%`, gpu.temperatureCelsius == null ? null : `${decimal(gpu.temperatureCelsius)}°C`, gpu.powerWatts == null ? null : `${decimal(gpu.powerWatts)} W`].filter(Boolean).join(' · ');
        rows.push(bar(gpu.name, vramPercent == null ? 'Unavailable' : `${(gpu.memoryUsedMiB / 1024).toFixed(1)} / ${(gpu.memoryTotalMiB / 1024).toFixed(1)} GiB`, vramPercent, '', detail || 'GPU memory telemetry'));
    }
    $('hardwareRows').replaceChildren(...rows);
    setText('hardwareSource', hardware.gpuSource === 'nvidia-smi' ? 'NVIDIA SMI' : 'System');
    const age = telemetry.sampledAt ? Math.max(0, Math.floor((Date.now() - new Date(telemetry.sampledAt).getTime()) / 1000)) : null;
    setText('hardwareTimestamp', age == null ? 'Waiting for first sample.' : `Sampled ${age}s ago. Unavailable metrics are not estimated.`);
}

function renderChart(stats) {
    const now = Date.now();
    const previous = state.samples.at(-1);
    if (!previous || now - previous.at >= 1200) state.samples.push({ at: now, local: stats.local.active, cloud: stats.cloud.active });
    state.samples = state.samples.filter(sample => now - sample.at <= 60000).slice(-31);
    const max = Math.max(2, ...state.samples.map(sample => Math.max(sample.local, sample.cloud)));
    const x = sample => 40 + (Math.max(0, 60000 - (now - sample.at)) / 60000) * 508;
    const y = value => 170 - value / max * 156;
    const points = key => state.samples.map(sample => `${x(sample).toFixed(1)},${y(sample[key]).toFixed(1)}`).join(' ');
    $('localLine').setAttribute('points', points('local'));
    $('cloudLine').setAttribute('points', points('cloud'));
    const first = state.samples[0];
    const last = state.samples.at(-1);
    $('localArea').setAttribute('d', first && last ? `M${x(first)},170 L${state.samples.map(sample => `${x(sample)},${y(sample.local)}`).join(' L')} L${x(last)},170 Z` : '');
    setText('chartMax', number(max));
    setText('chartWindow', '60 seconds ago');
}

function renderModels() {
    if (!state.snapshot) return;
    const { models, telemetry } = state.snapshot;
    const backend = telemetry.backend;
    const filter = $('modelFilter').value;
    const visible = models.filter(model => filter === 'all' || (filter === 'local' ? model.isLocal : !model.isLocal));
    const table = $('modelTable');
    if (!visible.length) emptyRow(table, 6, 'No models in this catalog view.');
    else {
        const fragment = document.createDocumentFragment();
        for (const model of visible) {
            const row = element('tr');
            const name = element('td');
            name.append(element('strong', model.name), element('small', model.id));
            const route = element('td');
            route.append(element('span', model.isLocal ? 'Local' : 'Cloud', 'route-tag ' + (model.isLocal ? 'local' : 'cloud')));
            const status = element('td');
            const current = modelState(model, backend);
            status.append(element('span', current.text, 'table-status ' + current.tone));
            row.append(name, route, status, element('td', number(model.contextWindow)), element('td', number(model.compactAt)), element('td', model.defaultReasoningLevel || '—'));
            fragment.append(row);
        }
        table.replaceChildren(fragment);
    }
    const running = $('runningTable');
    if (!backend.runningModels.length) emptyRow(running, 2, backend.runningModelsAvailable ? 'No running models reported.' : 'Running-model status unavailable.');
    else {
        const fragment = document.createDocumentFragment();
        for (const model of backend.runningModels) {
            const row = element('tr');
            row.append(element('td', model.model), element('td', model.state));
            fragment.append(row);
        }
        running.replaceChildren(fragment);
    }
    setText('localModelCount', number(models.filter(model => model.isLocal).length));
    setText('cloudModelCount', number(models.filter(model => !model.isLocal).length));
    setText('backendStatus', backend.reachable == null ? 'Unknown' : backend.reachable ? (backend.status === 'Online' ? 'Online' : 'Reachable') : 'Offline');
    setText('backendUrl', backend.status + ' · ' + state.snapshot.backend);
    try {
        const url = new URL(state.snapshot.backendUi);
        if (url.protocol === 'http:' && url.hostname === '127.0.0.1' && url.pathname === '/ui/') {
            $('backendUiLink').href = url.href;
            $('backendUiLink').removeAttribute('aria-disabled');
        }
    } catch { $('backendUiLink').setAttribute('aria-disabled', 'true'); }
}

function settingsFromForm() {
    const settings = {
        namespaceMode: $('namespaceMode').value,
        toolProfile: $('toolProfile').value,
        firstByteTimeoutSeconds: Number($('localTimeout').value),
        cloudFirstByteTimeoutSeconds: Number($('cloudTimeout').value),
        logHistoryItems: $('verboseHistory').checked,
        port: Number($('bridgePort').value),
        backend: $('bridgeBackendUrl').value.trim(),
        requireCatalogChecksum: $('requireChecksum').checked
    };
    if ($('bridgeApiKeyRemove').checked)
        settings.backendApiKey = '';
    else if ($('bridgeApiKey').value !== '')
        settings.backendApiKey = $('bridgeApiKey').value;
    return settings;
}

function renderSettings() {
    if (!state.snapshot) return;
    const snapshot = state.snapshot;
    if (!state.settingsDirty && !state.saving) {
        $('namespaceMode').value = snapshot.settings.namespaceMode;
        $('toolProfile').value = snapshot.settings.toolProfile;
        $('localTimeout').value = snapshot.settings.firstByteTimeoutSeconds;
        $('cloudTimeout').value = snapshot.settings.cloudFirstByteTimeoutSeconds;
        $('verboseHistory').checked = snapshot.settings.logHistoryItems;
        $('bridgePort').value = snapshot.port;
        $('bridgeBackendUrl').value = snapshot.backend;
        $('requireChecksum').checked = snapshot.requireCatalogChecksum;
        $('bridgeApiKey').value = '';
        $('bridgeApiKeyRemove').checked = false;
        $('bridgeApiKey').placeholder = snapshot.backendApiKeySet ? 'Configured - leave empty to keep' : 'Not configured';
        $('bridgeApiKeyState').textContent = snapshot.backendApiKeySet ? 'configured' : '';
        $('bridgeApiKeyRemoveRow').hidden = !snapshot.backendApiKeySet;
    }
    const override = Object.keys(snapshot.settings).some(key => snapshot.settings[key] !== snapshot.configuredSettings[key]);
    setText('settingsState', state.settingsDirty ? 'Unsaved changes' : override ? 'Saved runtime settings' : 'Startup configuration');
}

function render(snapshot) {
    const previous = state.snapshot;
    if (previous && snapshot.statistics.uptimeSeconds < previous.statistics.uptimeSeconds) {
        state.samples = [];
        state.settingsDirty = false;
    }
    state.snapshot = snapshot;
    const { statistics: stats, telemetry, models, settings } = snapshot;
    const local = stats.local;
    const cloud = stats.cloud;
    const backend = telemetry.backend;
    const model = models.find(entry => entry.isLocal && backend.runningModels.some(running => running.model === entry.id)) || models.find(entry => entry.isLocal);
    setText('sideVersion', 'v' + snapshot.version);
    setText('modelName', model?.name || 'No prepared local model');
    setText('modelId', model?.id || snapshot.mode);
    const current = model ? modelState(model, backend) : { text: 'Not configured', tone: 'wait' };
    setText('modelStatus', current.text);
    $('modelStatus').className = 'status-pill ' + (current.tone === 'good' ? '' : current.tone === 'wait' ? 'warning' : 'muted');
    setText('heroProfile', settings.toolProfile);
    setText('heroContext', model ? number(model.contextWindow) : '—');
    setText('heroCompact', model ? number(model.compactAt) : '—');
    setText('heroUptime', uptime(stats.uptimeSeconds));
    setText('localRequests', number(local.started));
    setText('localCompleted', `${number(local.completed)} completed · ${number(local.cancelled)} cancelled`);
    setText('cloudRequests', number(cloud.started));
    setText('cloudCompleted', `${number(cloud.completed)} completed · ${number(cloud.cancelled)} cancelled`);
    setText('activeRequests', number(local.active + cloud.active));
    setText('activeBreakdown', `${number(local.active)} local · ${number(cloud.active)} cloud`);
    setText('firstBody', ms(local.averageFirstBodyMs));
    setText('firstBodySamples', `${number(local.firstBodySamples)} measured samples`);
    setText('peakLocal', number(local.peakActive));
    setText('localErrors', number(local.upstreamHttpErrors + local.failed + local.timedOut));
    setText('restoredCalls', number(local.restoredCalls));
    const incoming = local.originalKnownBytes;
    const forwarded = local.forwardedKnownBytes;
    const maximum = Math.max(incoming, forwarded, 1);
    const comparable = incoming > 0 && local.unknownOriginalSizes === 0 && local.unknownForwardedSizes === 0;
    const reduction = comparable ? (1 - forwarded / incoming) * 100 : null;
    setText('incomingBytes', bytes(incoming));
    setText('forwardedBytes', bytes(forwarded));
    $('incomingBar').value = incoming / maximum * 100;
    $('forwardedBar').value = forwarded / maximum * 100;
    setText('reduction', reduction == null ? '—' : reduction >= 0 ? `${decimal(reduction)}% less` : `${decimal(-reduction)}% more`);
    setText('efficiencyNote', comparable ? 'Known incoming and forwarded bytes since startup. Not a token count.' : 'Reduction unavailable until comparable request sizes are recorded.');
    const inference = stats.recentRequests.find(request => request.route === 'local' && request.inference)?.inference;
    setText('inferenceStatus', inference ? 'Upstream reported' : 'Unavailable');
    setText('promptSpeed', inference?.promptTokensPerSecond == null ? '—' : `${decimal(inference.promptTokensPerSecond)} t/s`);
    setText('generationSpeed', inference?.generationTokensPerSecond == null ? '—' : `${decimal(inference.generationTokensPerSecond)} t/s`);
    setText('inputTokens', number(inference?.inputTokens));
    setText('outputTokens', number(inference?.outputTokens));
    renderHardware(telemetry);
    renderChart(stats);
    renderHistory();
    renderModels();
    renderSettings();
    renderCaptureSettings();
    renderDiagnosticModels();
    if (state.view === 'backend') updateBackendControls();
    setText('lastUpdated', 'Updated ' + new Date().toLocaleTimeString());
}

function setConnection(connected) {
    $('connectionError').hidden = connected;
    $('connectionStatus').className = 'status-pill' + (connected ? '' : ' error');
    $('connectionStatus').querySelector('.dot').className = 'dot' + (connected ? '' : ' offline');
    $('sideDot').className = 'dot' + (connected ? '' : ' offline');
    setText('connectionLabel', connected ? 'Bridge online' : 'Disconnected');
    setText('sideStatus', connected ? 'Bridge online' : 'Disconnected');
    $('applySettings').disabled = !connected || state.saving;
    $('resetSettings').disabled = !connected || state.saving;
    document.querySelectorAll('[data-probe]').forEach(button => { button.disabled = !connected || state.probing; });
}

async function refresh() {
    if (state.polling) return;
    state.polling = true;
    try {
        const response = await fetch('/api/dashboard/snapshot', { cache: 'no-store', signal: AbortSignal.timeout(6000) });
        if (!response.ok) throw new Error('Dashboard HTTP ' + response.status);
        render(await response.json());
        setConnection(true);
    } catch {
        setConnection(false);
    } finally { state.polling = false; }
}

async function post(path, body) {
    if (!state.snapshot) throw new Error('Bridge connection is not ready.');
    const headers = { 'X-Bridge-Session': state.snapshot.sessionToken };
    const options = { method: 'POST', headers, cache: 'no-store', signal: AbortSignal.timeout(130000) };
    if (body !== undefined) {
        headers['Content-Type'] = 'application/json';
        options.body = JSON.stringify(body);
    }
    const response = await fetch(path, options);
    if (!response.ok) {
        let error = `Request failed (HTTP ${response.status}).`;
        try { const json = await response.json(); if (typeof json.error === 'string') error = json.error; } catch { }
        throw new Error(error);
    }
    return await response.json();
}

async function applySettings(reset = false) {
    if (state.saving || !state.snapshot) return;
    if (!reset && !$('settingsForm').reportValidity()) return;
    state.saving = true;
    $('applySettings').disabled = true;
    $('resetSettings').disabled = true;
    setText('settingsMessage', 'Applying…');
    $('settingsMessage').className = 'form-message';
    try {
        const updated = await post(reset ? '/api/dashboard/settings/reset' : '/api/dashboard/settings', reset ? undefined : settingsFromForm());
        state.snapshot.settings = updated.settings;
        state.settingsDirty = false;
        if (updated.restart) {
            await restartAndReload(updated.restartPort);
            return;
        }
        setText('settingsMessage', reset ? 'Restored startup settings.' : 'Saved. Changes are active.');
        await refresh();
    } catch (error) {
        setText('settingsMessage', error.message);
        $('settingsMessage').className = 'form-message bad';
    } finally {
        state.saving = false;
        renderSettings();
        $('applySettings').disabled = false;
        $('resetSettings').disabled = false;
    }
}

async function runProbe(kind) {
    if (state.probing) return;
    state.probing = true;
    document.querySelectorAll('[data-probe]').forEach(button => { button.disabled = true; });
    setText('probeStatus', 'Running ' + probeTitles[kind]);
    let result;
    try { result = await post('/api/dashboard/probe/' + kind + ($('probeModel').value ? '?model=' + encodeURIComponent($('probeModel').value) : '')); }
    catch (error) { result = { passed: false, message: error.message, durationMs: null }; }
    state.probes.unshift({ kind, ...result });
    state.probes = state.probes.slice(0, 12);
    const fragment = document.createDocumentFragment();
    for (const probe of state.probes) {
        const item = element('div', undefined, 'probe-result');
        const heading = element('div', undefined, 'probe-result-header');
        heading.append(element('strong', probeTitles[probe.kind]), element('span', probe.passed ? 'Passed' : 'Not verified', 'table-status ' + (probe.passed ? 'good' : 'bad')));
        item.append(heading, element('p', probe.message), element('small', [probe.model, ms(probe.durationMs)].filter(Boolean).join(' · ')));
        if (probe.checks?.length) { const list = element('ul', undefined, 'probe-checks'); for (const check of probe.checks) list.append(element('li', check)); item.append(list); }
        fragment.append(item);
    }
    $('probeResults').replaceChildren(fragment);
    state.probing = false;
    setText('probeStatus', 'Idle');
    document.querySelectorAll('[data-probe]').forEach(button => { button.disabled = false; });
    await refresh();
}

for (const button of document.querySelectorAll('[data-view]')) button.addEventListener('click', () => switchView(button.dataset.view));
for (const id of ['requestSearch', 'routeFilter', 'statusFilter']) $(id).addEventListener('input', renderHistory);
$('modelFilter').addEventListener('change', renderModels);
$('refreshButton').addEventListener('click', refresh);
$('settingsForm').addEventListener('input', () => { state.settingsDirty = true; setText('settingsState', 'Unsaved changes'); });
$('settingsForm').addEventListener('submit', event => { event.preventDefault(); applySettings(); });
$('resetSettings').addEventListener('click', () => applySettings(true));

for (const button of document.querySelectorAll('[data-probe]')) button.addEventListener('click', () => runProbe(button.dataset.probe));
$('applySettings').disabled = true;
$('resetSettings').disabled = true;
document.querySelectorAll('[data-probe]').forEach(button => { button.disabled = true; });


async function managementGet(path) {
    if (!state.snapshot) throw new Error('Bridge connection is not ready.');
    const response = await fetch('/api/dashboard/' + path, { headers: { 'X-Bridge-Session': state.snapshot.sessionToken }, cache: 'no-store', signal: AbortSignal.timeout(15000) });
    if (!response.ok) {
        let error = 'Request failed (HTTP ' + response.status + ').';
        try { const json = await response.json(); if (typeof json.error === 'string') error = json.error; } catch { }
        throw new Error(error);
    }
    return await response.json();
}

function message(id, text, failed = false) {
    setText(id, text);
    $(id).className = 'form-message' + (failed ? ' bad' : '');
}

function renderIntegration() {
    const data = state.management;
    if (!data) return;
    setText('integrationStatus', data.inconsistent ? 'Repair required' : data.installed ? 'Installed' : data.prepared ? 'Catalog prepared' : 'Not configured');
    setText('codexProcess', data.codexRunning ? 'Running — close before changes' : 'Not detected');
    setText('nativeCliStatus', data.cliAvailable ? 'Available' : 'Not found');
    setText('backupStatus', data.backupAvailable ? 'Available' : 'No native backup yet');
    for (const button of document.querySelectorAll('[data-integration]')) {
        const action = button.dataset.integration;
        button.disabled = state.managementBusy || (action === 'restore' && !data.backupAvailable) || (['install', 'seal'].includes(action) && !data.prepared) || (action === 'install' && !data.cliAvailable);
    }
}

function renderDiscovered() {
    const registered = state.management?.registrations || [];
    const rows = new Map(state.discovered.map(model => [model.id, { ...model, discovered: true }]));
    for (const model of registered) if (!rows.has(model.id)) rows.set(model.id, { id: model.id, name: model.name, runtimeContext: null, discovered: false });
    const table = $('discoveredTable');
    if (!rows.size) { emptyRow(table, 4, 'No discovered or registered local models.'); return; }
    const fragment = document.createDocumentFragment();
    for (const model of rows.values()) {
        const row = element('tr');
        const name = element('td');
        name.append(element('strong', model.name), element('small', model.id));
        const registration = registered.find(entry => entry.id === model.id);
        const status = element('td');
        status.append(element('span', registration?.enabled ? 'Enabled' : registration ? 'Disabled' : 'Not registered', 'table-status ' + (registration?.enabled ? 'good' : '')));
        if (!model.discovered) status.append(element('small', 'Not in latest discovery'));
        const action = element('td');
        const button = element('button', registration ? 'Configure' : 'Add to Codex', 'secondary-button');
        button.type = 'button';
        button.addEventListener('click', () => editModel(model, registration));
        action.append(button);
        row.append(name, status, element('td', number(model.runtimeContext)), action);
        fragment.append(row);
    }
    table.replaceChildren(fragment);
}

async function refreshManagement(discover = false) {
    if (!state.snapshot || state.managementBusy) return;
    try {
        state.management = await managementGet('integration');
        renderIntegration();
        if (discover) {
            try {
                state.discovered = await managementGet('discover');
                message('discoveryStatus', `${state.discovered.length} models discovered. ${state.management.registrations.length} local registrations.`);
            } catch (error) {
                state.discovered = [];
                message('discoveryStatus', error.message + ' Existing registrations remain editable.', true);
            }
        }
        renderDiscovered();
    } catch (error) {
        message('integrationMessage', error.message, true);
        if (discover) message('discoveryStatus', error.message, true);
    }
}

function selectedEfforts() {
    return [...$('editEfforts').querySelectorAll('input:checked')].map(input => input.value);
}

function updateEffortOptions(preferred = $('editDefault').value) {
    const efforts = selectedEfforts();
    const select = $('editDefault');
    select.replaceChildren();
    if (!efforts.length) select.append(new Option('No reasoning default', ''));
    for (const effort of efforts) select.append(new Option(effort, effort));
    select.value = efforts.includes(preferred) ? preferred : efforts.includes('low') ? 'low' : efforts[0] || '';
}

function autoCompact() {
    const context = Number($('editContext').value);
    $('editCompact').value = context >= 8192 ? Math.floor(context * 765 / 1000) : '';
}

function editModel(model, registration) {
    state.editingModel = { id: model.id, registered: Boolean(registration) };
    const isQwen = model.id.toLowerCase().startsWith('qwen4:');
    $('modelEditor').hidden = false;
    setText('modelEditorTitle', registration ? 'Edit local model registration' : 'Register existing llama-swap model');
    setText('modelEditorId', model.id);
    $('editName').value = registration?.name || model.name + ' (local)';
    $('editDescription').value = registration?.description || 'Local inference via llama-swap';
    $('editContext').value = registration?.contextWindow || model.runtimeContext || '';
    if (registration?.compactAt) $('editCompact').value = registration.compactAt; else autoCompact();
    $('editAdapter').value = registration?.policy?.adapter || (isQwen ? 'Qwen4' : 'Native');
    $('editProfile').value = registration?.policy?.toolProfile || '';
    $('editNamespace').value = registration?.policy?.namespaceMode || '';
    const levels = registration?.reasoningLevels || (isQwen ? ['none', 'low', 'high', 'xhigh'] : []);
    for (const input of $('editEfforts').querySelectorAll('input')) input.checked = levels.includes(input.value);
    updateEffortOptions(registration?.defaultReasoningLevel || (isQwen ? 'low' : ''));
    $('editVision').checked = registration?.vision || false;
    $('editEnabled').checked = registration?.enabled ?? true;
    $('removeModel').hidden = !registration;
    message('modelMessage', '');
    $('modelEditor').scrollIntoView({ block: 'start', behavior: 'smooth' });
}

async function saveModel(remove = false) {
    if (!state.editingModel || state.managementBusy) return;
    if (!remove && !$('modelForm').reportValidity()) return;
    if (!await confirmAction(remove ? 'Remove this local Codex registration? The llama-swap model and files will remain unchanged.' : 'Save this model to the Codex catalog? Codex must be closed, and all inference must be idle.')) return;
    const id = state.editingModel.id;
    const body = remove ? { id } : {
        id, name: $('editName').value.trim(), description: $('editDescription').value, enabled: $('editEnabled').checked,
        contextWindow: Number($('editContext').value), compactAt: Number($('editCompact').value), reasoningLevels: selectedEfforts(), defaultReasoningLevel: $('editDefault').value || null,
        vision: $('editVision').checked, policy: { adapter: $('editAdapter').value, toolProfile: $('editProfile').value || null, namespaceMode: $('editNamespace').value || null }
    };
    state.managementBusy = true;
    $('saveModel').disabled = $('removeModel').disabled = true;
    message('modelMessage', 'Saving…');
    try {
        const result = await post('/api/dashboard/model/' + (remove ? 'remove' : 'save'), body);
        message('modelMessage', result.message);
        $('modelEditor').hidden = true;
        state.editingModel = null;
        message('discoveryStatus', result.message);
    } catch (error) { message('modelMessage', error.message, true); }
    finally {
        state.managementBusy = false;
        $('saveModel').disabled = $('removeModel').disabled = false;
        await refresh();
        await refreshManagement(true);
    }
}

async function integrationAction(action) {
    if (state.managementBusy) return;
    const descriptions = { install: 'Install or repair the managed Codex provider configuration?', undo: 'Remove the bridge-managed Codex provider configuration? Existing threads may still reference the old provider.', seal: 'Record a checksum for the existing catalog?', restore: 'Restore the most recent catalog backup? Other Codex configuration is not overwritten.' };
    if (!await confirmAction(descriptions[action] + ' Close Codex first.')) return;
    state.managementBusy = true;
    renderIntegration();
    message('integrationMessage', 'Working…');
    try { message('integrationMessage', (await post('/api/dashboard/integration/' + action)).message); }
    catch (error) { message('integrationMessage', error.message, true); }
    finally { state.managementBusy = false; await refresh(); await refreshManagement(); }
}

function renderDiagnosticModels() {
    if (!state.snapshot) return;
    for (const [id, localOnly] of [['probeModel', true], ['smokeModel', false]]) {
        const select = $(id);
        const selected = select.value;
        const models = state.snapshot.models.filter(model => localOnly ? model.isLocal : model.isLocal || model.visibility === 'list');
        const signature = JSON.stringify(models.map(model => [model.id, model.name]));
        if (select.dataset.signature === signature) continue;
        select.dataset.signature = signature;
        select.replaceChildren(new Option(localOnly ? 'Automatic compatible model' : 'Select a model', ''));
        for (const model of models) select.append(new Option(model.name + (model.isLocal ? '' : ' (cloud)'), model.id));
        select.value = models.some(model => model.id === selected) ? selected : '';
    }
}

async function runSmoke() {
    if (state.managementBusy || !$('smokeModel').value) { message('smokeMessage', 'Select a model first.', true); return; }
    const id = $('smokeModel').value;
    const model = state.snapshot.models.find(entry => entry.id === id);
    if (!model) return;
    const allowCloud = $('allowCloudSmoke').checked;
    if (!model.isLocal && !allowCloud) { message('smokeMessage', 'Explicitly allow cloud usage first.', true); return; }
    if (!await confirmAction('Start a silent native Codex CLI smoke test for ' + model.name + '?')) return;
    state.managementBusy = true;
    $('runSmoke').disabled = true;
    message('smokeMessage', 'Running…');
    try { const result = await post('/api/dashboard/integration/test', { id, allowCloud }); message('smokeMessage', result.message, !result.passed); }
    catch (error) { message('smokeMessage', error.message, true); }
    finally { state.managementBusy = false; $('runSmoke').disabled = false; await refresh(); }
}

function renderCaptureSettings() {
    const settings = state.snapshot?.captureSettings;
    if (!settings) return;
    if (!state.captureDirty) {
        $('captureMode').value = settings.mode;
        $('captureLimit').value = String(settings.maxBodyBytes);
        $('captureRetention').value = settings.retention;
    }
    setText('captureStatus', { Metadata: 'Metadata only', Local: 'Capturing local bodies', All: 'Capturing local + cloud bodies', Disabled: 'New history disabled' }[settings.mode] || settings.mode);
}

async function saveCaptureSettings() {
    const mode = $('captureMode').value;
    const maxBodyBytes = Number($('captureLimit').value);
    const retention = Number($('captureRetention').value);
    if (maxBodyBytes * retention * 4 > 64 * 1024 * 1024) { message('captureMessage', 'Reduce retention or body size to fit the 64 MiB capture budget.', true); return; }
    const warning = mode === 'All' ? 'Enable LOCAL AND CLOUD body capture? Bodies may contain sensitive conversation and account-related information.' : mode === 'Local' ? 'Enable local body capture? Captured payloads may include source code and secrets.' : 'Change capture mode?';
    if (!await confirmAction(warning + ' Changing settings clears retained bodies.')) return;
    try {
        state.snapshot.captureSettings = await post('/api/dashboard/capture/settings', { mode, maxBodyBytes, retention });
        state.captureDirty = false;
        state.capture = null;
        renderCaptureSettings();
        message('captureMessage', 'Capture settings saved. Your selection persists across restarts. Previous bodies cleared.');
    } catch (error) { message('captureMessage', error.message, true); }
}

async function clearHistory(bodiesOnly) {
    if (!await confirmAction(bodiesOnly ? 'Clear all retained request and response bodies?' : 'Clear persistent request history and all body captures? Session counters are unchanged.')) return;
    try {
        message('captureMessage', (await post('/api/dashboard/' + (bodiesOnly ? 'capture/clear' : 'history/clear'))).message);
        state.capture = null;
        await refresh();
    } catch (error) { message('captureMessage', error.message, true); }
}

async function openInspector(request) {
    state.inspectRequest = request;
    state.inspectTab = 'overview';
    state.capture = null;
    message('inspectorMessage', '');
    renderInspector();
    if (!$('requestInspector').open) $('requestInspector').showModal();
    await refreshInspector();
}

async function refreshInspector() {
    const id = state.inspectRequest?.id;
    if (!id) return;
    const snapshot = state.snapshot;
    state.inspectRequest = [...(snapshot?.statistics.activeRequests || []), ...(snapshot?.history || []), ...(snapshot?.statistics.recentRequests || [])].find(request => request.id === id) || state.inspectRequest;
    try {
        const capture = await managementGet('capture?id=' + encodeURIComponent(id));
        if (state.inspectRequest?.id !== id) return;
        state.capture = capture;
        message('inspectorMessage', '');
    } catch (error) {
        if (state.inspectRequest?.id !== id) return;
        state.capture = null;
        message('inspectorMessage', error.message);
    }
    renderInspector();
}

function overviewField(label, value) {
    const field = element('div', undefined, 'inspector-field');
    field.append(element('span', label), element('strong', value == null ? '—' : String(value)));
    return field;
}

function renderInspectorOverview(request, capture) {
    const parent = $('inspectOverview');
    const grid = element('div', undefined, 'inspector-grid');
    const reduction = request.originalBytes > 0 && request.forwardedBytes != null ? ((1 - request.forwardedBytes / request.originalBytes) * 100).toFixed(2) + '%' : '—';
    const incomingReasoning = request.details?.requestedEffort ?? (capture ? readReasoning(capture.incoming) : '—');
    const forwardedReasoning = request.details?.appliedEffort ?? (capture ? readReasoning(capture.forwarded) : '—');
    const fields = [['Model', request.model], ['Route', request.route], ['Status', formatStatus(request.status) + (request.httpStatus ? ' · HTTP ' + request.httpStatus : '')], ['Started', new Date(request.startedAt).toLocaleString()], ['Incoming body', bytes(request.originalBytes)], ['Forwarded body', bytes(request.forwardedBytes)], ['Payload reduction', reduction], ['Response bytes', bytes(request.responseBytes)], ['Namespace functions', number(request.namespaceFunctions)], ['Filtered namespaces', number(request.filteredNamespaces)], ['Restored calls', number(request.restoredCalls)], ['Adapter', request.details?.adapter], ['Tool profile / mode', request.details?.toolProfile ? `${request.details.toolProfile} / ${request.details.namespaceMode}` : capture && request.route === 'local' ? `${capture.toolProfile} / ${capture.namespaceMode}` : '—'], ['Upstream HTTP status', request.httpStatus], ['Returned HTTP status', request.returnedHttpStatus], ['Error kind', request.errorKind], ['Requested reasoning', incomingReasoning], ['Forwarded reasoning', forwardedReasoning], ['Input tokens', number(request.inference?.inputTokens)], ['Cached tokens', number(request.inference?.cachedTokens)], ['Output tokens', number(request.inference?.outputTokens)], ['Reasoning tokens', number(request.inference?.reasoningTokens)], ['Total tokens', number(request.inference?.totalTokens)], ['Generation speed', request.inference?.generationTokensPerSecond == null ? '—' : decimal(request.inference.generationTokensPerSecond) + ' t/s']];
    for (const field of fields) grid.append(overviewField(...field));
    parent.replaceChildren(grid, element('h3', 'Request timing', 'inspector-timing-title'));
    const stages = [['Pre-forward processing', request.details?.preparationMs], ['Headers received', request.headersMs], ['First body', request.firstBodyMs], ['Elapsed / total', request.durationMs]];
    for (const [label, value] of stages) {
        const row = element('div', undefined, 'timing-row');
        const bar = element('progress', undefined, 'progress');
        bar.max = Math.max(request.durationMs || 0, request.firstBodyMs || 0, request.headersMs || 0, 1);
        bar.value = value || 0;
        row.append(element('span', label), bar, element('strong', ms(value)));
        parent.append(row);
    }
    parent.append(element('p', 'Pre-forward time includes request-body reading and compatibility adaptation. Other timings are measured from forwarding start. Actual llama-swap queue depth is not measured.', 'field-hint'));
}

function readReasoning(body) {
    try { const json = JSON.parse(body.text); return json.reasoning?.effort ?? json.reasoning_effort ?? 'Not specified'; } catch { return '—'; }
}

function prettyBody(body) {
    if (!body) return 'No body captured.';
    if (!body.truncated && body.complete) { try { return JSON.stringify(JSON.parse(body.text), null, 2); } catch { } }
    return body.text || '(empty body)';
}

function diffBodies(incoming, forwarded) {
    if (!incoming.complete || !forwarded.complete || incoming.truncated || forwarded.truncated) return 'A complete captured incoming and forwarded JSON body is needed for an exact structural comparison.';
    let left, right;
    try { left = JSON.parse(incoming.text); right = JSON.parse(forwarded.text); }
    catch { return incoming.text === forwarded.text ? 'Captured bytes are identical.' : 'The bodies differ and are not both JSON. Compare Incoming and Forwarded directly.'; }
    const lines = [];
    const preview = value => { const text = JSON.stringify(value) ?? 'undefined'; return text.length > 240 ? text.slice(0, 240) + '…' : text; };
    function compare(a, b, path, depth) {
        if (lines.length >= 400 || Object.is(a, b)) return;
        if (depth > 20) { if (JSON.stringify(a) !== JSON.stringify(b)) lines.push('~ ' + path + ' (deep value changed)'); return; }
        if (Array.isArray(a) && Array.isArray(b)) {
            if (a.length !== b.length) lines.push(`~ ${path}.length: ${a.length} → ${b.length}`);
            for (let i = 0; i < Math.max(a.length, b.length) && lines.length < 400; i++) compare(a[i], b[i], `${path}[${i}]`, depth + 1);
        } else if (a && b && typeof a === 'object' && typeof b === 'object' && !Array.isArray(a) && !Array.isArray(b)) {
            for (const key of new Set([...Object.keys(a), ...Object.keys(b)])) {
                if (lines.length >= 400) break;
                compare(Object.hasOwn(a, key) ? a[key] : undefined, Object.hasOwn(b, key) ? b[key] : undefined, path + '.' + key, depth + 1);
            }
        } else if (a === undefined) lines.push('+ ' + path + ' = ' + preview(b));
        else if (b === undefined) lines.push('- ' + path + ' = ' + preview(a));
        else lines.push('~ ' + path + '\n  - ' + preview(a) + '\n  + ' + preview(b));
    }
    compare(left, right, '$', 0);
    return lines.length ? lines.join('\n') + (lines.length >= 400 ? '\n… comparison limited to 400 changes' : '') : 'No structural changes. JSON formatting may differ.';
}

function eventSummary(capture) {
    const lines = [];
    for (const [label, body] of [['Upstream', capture.upstream], ['Returned', capture.returned]]) {
        lines.push(label + ' SSE frames:');
        const frames = body.text.replaceAll('\r\n', '\n').split('\n\n');
        let count = 0;
        for (const frame of frames) {
            if (count >= 250) { lines.push('… event list limited to 250 frames'); break; }
            const data = frame.split('\n').filter(line => line.startsWith('data:')).map(line => line.slice(5).trimStart()).join('\n');
            if (!data) continue;
            count++;
            try { const event = JSON.parse(data); lines.push(`${count}. ${event.type || 'JSON event'}${event.item?.name ? ' · ' + (event.item.namespace ? event.item.namespace + '.' : '') + event.item.name : ''}`); }
            catch { lines.push(`${count}. ${data === '[DONE]' ? '[DONE]' : 'Non-JSON or incomplete event'}`); }
        }
        if (!count) lines.push('No SSE data frames detected.');
    }
    lines.push('', 'Observed read/write chunks (not individual SSE event timestamps):');
    for (const chunk of capture.chunks) lines.push(`${ms(chunk.elapsedMs)}  ${chunk.direction.padEnd(8)}  ${bytes(chunk.bytes)}`);
    if (capture.chunks.length === 256) lines.push('… chunk timing list limited to 256 entries');
    return lines.join('\n');
}

function renderInspector() {
    const request = state.inspectRequest;
    if (!request) return;
    const capture = state.capture;
    const tab = state.inspectTab;
    setText('inspectTitle', capture ? `${capture.method} ${capture.endpoint}` : request.details ? `${request.details.method} ${request.details.endpoint}` : request.model || 'Request');
    setText('inspectSubtitle', `${request.id} · ${request.route} · ${formatStatus(request.status)}`);
    for (const button of $('inspectorTabs').querySelectorAll('button')) button.classList.toggle('selected', button.dataset.inspect === tab);
    $('inspectOverview').hidden = tab !== 'overview';
    $('inspectCode').hidden = tab === 'overview';
    $('exportInspector').disabled = !capture;
    if (tab === 'overview') {
        setText('inspectNotice', capture ? 'Captured bodies are held in memory. Sensitive header values are redacted; arbitrary body content is not.' : 'Metadata is available even when body capture is off or has expired.');
        renderInspectorOverview(request, capture);
    } else if (!capture) {
        setText('inspectNotice', 'No retained body capture for this request.');
        setText('inspectCode', 'Enable local or cloud capture on Activity before sending a new request.');
    } else if (['incoming', 'forwarded', 'upstream', 'returned'].includes(tab)) {
        const body = capture[tab];
        setText('inspectNotice', `${bytes(body.capturedBytes)} captured / ${bytes(body.observedBytes)} observed · ${body.truncated ? 'Truncated prefix' : body.complete ? 'Complete body' : 'Partial or unfinished body'}${body.base64 ? ' · Binary/invalid UTF-8 bytes preserved as base64 in export' : ''}. Pretty formatting is display-only.`);
        setText('inspectCode', prettyBody(body));
    } else {
        setText('inspectNotice', tab === 'headers' ? 'Application-level headers, not packet captures. Values outside the content-header allowlist are redacted.' : tab === 'diff' ? 'Structural JSON comparison of the retained bodies.' : 'Parsed SSE frame names and observed read/write chunk timings.');
        setText('inspectCode', tab === 'headers' ? JSON.stringify({ incoming: capture.incomingHeaders, forwarded: capture.forwardedHeaders, upstream: capture.upstreamHeaders, returned: capture.returnedHeaders }, null, 2) : tab === 'diff' ? diffBodies(capture.incoming, capture.forwarded) : eventSummary(capture));
    }
}

async function copyInspector() {
    try {
        const content = state.inspectTab === 'overview' ? JSON.stringify(state.inspectRequest, null, 2) : $('inspectCode').textContent;
        await navigator.clipboard.writeText(content);
        message('inspectorMessage', 'Copied.');
    } catch { message('inspectorMessage', 'Clipboard unavailable. Select and copy the text manually.', true); }
}

async function exportInspector() {
    if (!state.capture || !await confirmAction('Export this capture? Bodies can contain sensitive source code, conversation history or secrets. Header values are redacted, but body content is not.')) return;
    if (!state.capture || !state.inspectRequest) return;
    const payload = JSON.stringify({ request: state.inspectRequest, capture: state.capture }, null, 2);
    const url = URL.createObjectURL(new Blob([payload], { type: 'application/json' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = 'bridge-request-' + state.inspectRequest.id + '.json';
    link.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

async function refreshLogs() {
    try { state.logText = (await managementGet('logs')).text; renderLogs(); }
    catch (error) { setText('logContent', error.message); }
}

function renderLogs() {
    const query = $('logFilter').value.toLowerCase();
    setText('logContent', state.logText.split('\n').filter(line => !query || line.toLowerCase().includes(query)).join('\n') || 'No matching log lines.');
}

$('discoverModels').addEventListener('click', () => refreshManagement(true));
$('refreshIntegration').addEventListener('click', () => refreshManagement());
$('cancelModel').addEventListener('click', () => { $('modelEditor').hidden = true; state.editingModel = null; });
$('autoCompact').addEventListener('click', autoCompact);
$('editEfforts').addEventListener('change', () => updateEffortOptions());
$('modelForm').addEventListener('submit', event => { event.preventDefault(); saveModel(); });
$('removeModel').addEventListener('click', () => saveModel(true));
for (const button of document.querySelectorAll('[data-integration]')) button.addEventListener('click', () => integrationAction(button.dataset.integration));
$('runSmoke').addEventListener('click', runSmoke);
$('captureForm').addEventListener('input', () => { state.captureDirty = true; });
$('captureForm').addEventListener('submit', event => { event.preventDefault(); saveCaptureSettings(); });
$('clearCaptures').addEventListener('click', () => clearHistory(true));
$('clearHistory').addEventListener('click', () => clearHistory(false));
$('requestInspector').addEventListener('close', () => { state.capture = null; state.inspectRequest = null; setText('inspectCode', ''); $('inspectOverview').replaceChildren(); });
for (const button of $('inspectorTabs').querySelectorAll('button')) button.addEventListener('click', () => { state.inspectTab = button.dataset.inspect; renderInspector(); });
$('refreshInspector').addEventListener('click', refreshInspector);
$('copyInspector').addEventListener('click', copyInspector);
$('exportInspector').addEventListener('click', exportInspector);
$('refreshLogs').addEventListener('click', refreshLogs);
$('logFilter').addEventListener('input', renderLogs);

function initializeDialogs() {
    for (const dialog of document.querySelectorAll('dialog')) {
        if (dialog.id === 'restartDialog') continue;
        let pressedOutside = false;
        const outside = event => {
            const bounds = dialog.getBoundingClientRect();
            return event.target === dialog && (event.clientX < bounds.left || event.clientX > bounds.right || event.clientY < bounds.top || event.clientY > bounds.bottom);
        };
        dialog.addEventListener('pointerdown', event => { pressedOutside = outside(event); });
        dialog.addEventListener('pointercancel', () => { pressedOutside = false; });
        dialog.addEventListener('click', event => {
            if (pressedOutside && outside(event)) dialog.close('cancel');
            pressedOutside = false;
        });
        dialog.addEventListener('cancel', event => {
            event.preventDefault();
            dialog.close('cancel');
        });
        for (const button of dialog.querySelectorAll('[data-dialog-close]'))
            button.addEventListener('click', () => dialog.close('cancel'));
    }
}

async function restartAndReload(port) {
    const dialog = $('restartDialog');
    const samePort = port === state.snapshot.port;
    const oldToken = state.snapshot.sessionToken;
    setText('restartTitle', samePort ? 'Restarting the bridge' : `Restarting the bridge on port ${port}`);
    setText('restartText', samePort
        ? 'The bridge is restarting with the updated settings. This page reloads automatically as soon as the bridge is ready.'
        : `The bridge is restarting on port ${port}. This page reloads automatically as soon as the bridge is ready.`);
    setText('restartProgress', 'Waiting for the bridge…');
    $('closeRestart').hidden = true;
    dialog.showModal();
    const deadline = Date.now() + 45000;
    while (Date.now() < deadline) {
        if (await bridgeReady(port, samePort, oldToken)) {
            window.location.replace('http://127.0.0.1:' + port + '/');
            return;
        }
        await new Promise(resolve => window.setTimeout(resolve, 500));
    }
    setText('restartProgress', 'The bridge did not come back within 45 seconds.');
    setText('restartText', 'Check the bridge logs or open the dashboard from the tray icon.');
    $('closeRestart').hidden = false;
}

async function bridgeReady(port, samePort, oldToken) {
    try {
        if (samePort) {
            const response = await fetch('/api/dashboard/snapshot', { headers: { 'X-Bridge-Session': oldToken }, cache: 'no-store' });
            if (response.status !== 200) return true;
            const body = await response.json();
            return body.sessionToken !== oldToken;
        }
        await fetch('http://127.0.0.1:' + port + '/', { mode: 'no-cors', cache: 'no-store' });
        return true;
    } catch {
        return false;
    }
}

function confirmAction(text) {
    const dialog = $('confirmDialog');
    if (dialog.open) return Promise.resolve(false);
    setText('confirmText', text);
    dialog.returnValue = 'cancel';
    return new Promise(resolve => {
        dialog.addEventListener('close', () => resolve(dialog.returnValue === 'confirm'), { once: true });
        dialog.showModal();
        $('cancelConfirmation').focus();
    });
}

const backendEditor = {
    status: null, file: null, source: '', savedSource: '', inspectedText: null, view: null,
    busy: false, statusBusy: false, fragmentDirty: false, fragmentSource: '', tab: 'visual',
    undo: [], redo: [], arguments: [], pending: new Map(), presets: [], help: '', benchmarks: [], benchmarkBusy: false
};

const backendFieldIds = [['backendModelName', 'name'], ['backendModelTtl', 'ttl'], ['backendModelProxy', 'proxy'], ['backendModelCommand', 'command']];
const quickArgumentIds = [['backendParallel', '--parallel'], ['backendContext', '--ctx-size']];
const studioPanels = { visual: 'studioVisual', source: 'studioSource', changes: 'studioChanges', backups: 'studioBackups' };

function currentBackendText() {
    return yamlStudio.reconcile(backendEditor.source, $('backendYaml').value);
}

function backendHasDraft() {
    return backendEditor.file !== null && ($('backendYaml').value !== yamlStudio.normalize(backendEditor.savedSource) || currentBackendText() !== backendEditor.savedSource);
}

function setBackendSource(text, remember = true) {
    const previous = backendEditor.source;
    if (remember && previous !== text) {
        backendEditor.undo.push(previous);
        if (backendEditor.undo.length > 30) backendEditor.undo.shift();
        backendEditor.redo = [];
    }
    backendEditor.source = text;
    $('backendYaml').value = yamlStudio.normalize(text);
    backendEditor.inspectedText = null;
}

function commitRawDraft() {
    const text = currentBackendText();
    if (text !== backendEditor.source) setBackendSource(text);
    return text;
}

function updateBackendControls() {
    const status = backendEditor.status;
    const reachable = state.snapshot?.telemetry?.backend?.reachable;
    const active = (state.snapshot?.statistics?.local?.active || 0) + (state.snapshot?.statistics?.cloud?.active || 0);
    const configured = status?.available && status.configured;
    const working = backendEditor.busy || backendEditor.benchmarkBusy;
    setText('backendOwnership', status?.owned ? 'Managed by bridge' : reachable ? 'External instance' : 'Not owned');
    setText('backendControlStatus', !status ? 'Waiting for llama-swap status.' : !status.available ? 'Lifecycle management requires the Windows tray application.' : status.owned ? reachable === true ? 'Bridge-started llama-swap is reachable.' : 'Bridge-started process running; listener readiness not confirmed.' : reachable === true ? 'Another llama-swap instance is already running.' : 'No bridge-started llama-swap is running.');
    setText('backendConfigPath', status?.configurationPath || 'Select the configuration from the Windows tray first.');
    $('loadBackendConfig').disabled = !configured || working;
    $('loadBackendConfig').textContent = backendEditor.file ? 'Reload configuration' : 'Load configuration';
    for (const button of document.querySelectorAll('[data-backend-action]'))
        button.disabled = !status?.available || working || active > 0 || (button.dataset.backendAction === 'start' ? !configured || status.owned || reachable === true : !status.owned);
    const loaded = backendEditor.file !== null;
    const matchingPath = loaded && status?.configurationPath === backendEditor.file.path;
    const currentView = backendEditor.view && backendEditor.inspectedText === $('backendYaml').value;
    const guided = currentView && backendEditor.view.structuredEditingAvailable;
    const dirty = backendHasDraft();
    $('backendConfigEditor').hidden = !loaded;
    $('backendGuidedEditor').hidden = !guided;
    $('backendRawOnly').hidden = !!guided;
    $('backendYaml').readOnly = working;
    $('inspectBackendYaml').disabled = !loaded || working;
    $('saveBackendYaml').disabled = !matchingPath || working || active > 0 || backendEditor.fragmentDirty || !dirty;
    $('backendSaveRestart').disabled = $('saveBackendYaml').disabled || !status?.owned;
    for (const control of $('backendGuidedEditor').querySelectorAll('input,select,textarea,button'))
        control.disabled = !guided || working || control.dataset.immutable === 'true';
    $('duplicateBackendEntry').disabled = !guided || working || !$('backendEntry').value;
    $('removeBackendEntry').disabled = !guided || working || !$('backendEntry').value;
    $('backendDiscoverFlags').disabled = !guided || working || $('backendScope').value !== 'model' || !$('backendEntry').value;
    $('backendRefreshFlags').disabled = $('backendDiscoverFlags').disabled;
    $('backendRetention').disabled = !loaded || working;
    $('backendApplyRetention').disabled = !loaded || working;
    $('backendUndo').disabled = !loaded || working || (!backendEditor.undo.length && currentBackendText() === backendEditor.source);
    $('backendRedo').disabled = !loaded || working || !backendEditor.redo.length || currentBackendText() !== backendEditor.source;
    $('backendDiscard').disabled = !loaded || working || (!dirty && !backendEditor.fragmentDirty);
    $('backendReview').disabled = !loaded || working;
    $('backendImport').disabled = !loaded || working;
    $('backendExport').disabled = !loaded || working;
    $('backendRefreshBackups').disabled = !loaded || working;
    $('backendBenchmarkRun').disabled = working || active > 0 || !$('backendBenchmarkModel').value || reachable !== true;
    $('backendBenchmarkRefresh').disabled = working;
    for (const button of $('backendBackups').querySelectorAll('button')) button.disabled = working || !matchingPath;
    const note = !loaded ? '' : !matchingPath ? 'The selected file changed in the tray. Reload before saving.' : backendEditor.fragmentDirty ? 'Selected entry has unapplied changes. Apply to draft before saving.' : dirty ? 'Unsaved configuration draft.' : 'Configuration matches the saved file.';
    setText('backendDraftStatus', note + (loaded && !currentView ? ' Validate the source to refresh visual editing.' : currentView && !guided ? ' This YAML layout requires source editing.' : ''));
    setText('backendSaveState', backendEditor.fragmentDirty ? 'Unapplied entry changes' : dirty ? 'Unsaved draft' : 'No unsaved changes');
    setText('backendChangeCount', dirty ? '•' : '');
}

async function refreshBackendStatus() {
    if (!state.snapshot || backendEditor.statusBusy) return;
    backendEditor.statusBusy = true;
    try {
        backendEditor.status = await managementGet('backend/status');
        updateBackendControls();
        await refreshBackendRuntime();
    } catch (error) {
        backendEditor.status = null;
        updateBackendControls();
        message('backendActionMessage', error.message, true);
    } finally { backendEditor.statusBusy = false; }
}

let lastRuntimeFetch = 0;

async function refreshBackendRuntime() {
    if (state.view !== 'backend' || !state.snapshot?.telemetry?.backend?.reachable || Date.now() - lastRuntimeFetch < 30000) return;
    lastRuntimeFetch = Date.now();
    try {
        const info = await managementGet('backend/runtime');
        if (!info) { setText('backendRuntimeInfo', ''); return; }
        const parts = [];
        if (info.modelPath) parts.push('model ' + info.modelPath);
        if (info.contextTokens != null) parts.push('n_ctx ' + number(info.contextTokens));
        if (info.trainedContextTokens != null) parts.push('trained ' + number(info.trainedContextTokens));
        if (info.parallelSlots != null) parts.push('slots ' + number(info.parallelSlots));
        if (info.gpuLayers != null) parts.push('GPU layers ' + number(info.gpuLayers));
        setText('backendRuntimeInfo', parts.length ? 'Measured from the running llama-swap /props: ' + parts.join(' · ') + '.' : 'llama-swap is reachable but reports no context properties.');
    } catch { setText('backendRuntimeInfo', ''); }
}

function setBackendBusy(value) {
    backendEditor.busy = value;
    updateBackendControls();
}

function backendEntries(scope = $('backendScope').value) {
    return scope === 'model' ? backendEditor.view?.models || [] : backendEditor.view?.sections || [];
}

function renderBackendExplorer() {
    const query = $('backendSearch').value.trim().toLowerCase();
    const tree = $('backendExplorer');
    tree.replaceChildren();
    for (const [scope, label] of [['model', 'MODELS'], ['section', 'GLOBAL SETTINGS']]) {
        const entries = backendEntries(scope).filter(entry => !query || (entry.key + ' ' + (entry.fields?.name || '')).toLowerCase().includes(query));
        const heading = element('div', `${label} · ${entries.length}`, 'studio-tree-heading');
        tree.append(heading);
        for (const entry of entries) {
            const button = element('button', undefined, 'studio-tree-item');
            button.type = 'button';
            button.append(element('strong', entry.fields?.name || entry.key));
            if (entry.fields?.name && entry.fields.name !== entry.key) button.append(element('small', entry.key));
            const selected = $('backendScope').value === scope && $('backendEntry').value === entry.key;
            button.classList.toggle('selected', selected);
            if (selected) button.setAttribute('aria-current', 'true');
            button.addEventListener('click', () => chooseBackendEntry(scope, entry.key));
            tree.append(button);
        }
        if (!entries.length) tree.append(element('p', query ? 'No matching entries.' : 'No entries.', 'studio-tree-empty'));
    }
}

function newModelArguments() {
    const sample = backendEditor.view?.models?.find(entry => entry.arguments?.length)?.arguments || [];
    const result = sample.map(option => ({ ...option, name: option.canonical, present: false, value: null, editable: true }));
    for (const [canonical, value] of [['--parallel', '1'], ['--ctx-size', '32768']]) {
        let option = result.find(item => item.canonical === canonical);
        if (!option) { option = { canonical, name: canonical, label: canonical, category: 'Context & inference', kind: 'value', editable: true }; result.push(option); }
        Object.assign(option, { present: true, value });
    }
    return result;
}

function selectBackendEntry(key = '') {
    const scope = $('backendScope').value;
    const entry = backendEntries().find(item => item.key === key);
    $('backendEntry').value = entry?.key || '';
    $('backendEntry').dataset.previous = entry?.key || '';
    $('backendEntryKey').value = entry?.key || '';
    setText('backendEntryTitle', entry?.fields?.name || entry?.key || (scope === 'model' ? 'New model' : 'New section'));
    const template = 'name: New model\nproxy: "http://127.0.0.1:${PORT}"\nttl: 1800\ncmd: >-\n  llama-server --host 127.0.0.1 --port ${PORT}\n  --model "PATH_TO_MODEL.gguf" --ctx-size 32768 --parallel 1\n';
    backendEditor.fragmentSource = entry?.yaml ?? (scope === 'model' ? template.replace(/\n/g, yamlStudio.lines(backendEditor.source).find(line => line.ending)?.ending || '\n') : '');
    $('backendEntryYaml').value = yamlStudio.normalize(backendEditor.fragmentSource);
    backendEditor.arguments = entry?.arguments || (scope === 'model' ? newModelArguments() : []);
    backendEditor.pending.clear();
    const defaults = scope === 'model' && !entry ? { name: 'New model', ttl: 1800, proxy: 'http://127.0.0.1:${PORT}', command: '' } : {};
    for (const [id, field] of backendFieldIds) {
        $(id).value = entry?.fields?.[field] ?? defaults[field] ?? '';
        $(id).dataset.original = $(id).value;
    }
    for (const [id, name] of quickArgumentIds) {
        const option = backendEditor.arguments.find(item => item.canonical === name);
        $(id).value = option?.editable && option.present ? option.value ?? '' : '';
        $(id).dataset.immutable = option?.editable === false ? 'true' : 'false';
        $(id).dataset.original = $(id).value;
    }
    $('backendInferenceOptions').hidden = scope !== 'model';
    setText('backendCurrentOptions', entry ? `Explicit launch flags: parallel ${entry.parallel ?? 'not detected'} · total context ${entry.contextSize == null ? 'not detected' : number(entry.contextSize)}.` : 'Replace the placeholder command and model path, or duplicate an existing model.');
    backendEditor.fragmentDirty = false;
    backendEditor.help = '';
    setText('backendHelpOutput', 'Read help from the executable in the saved model configuration.');
    $('backendArgumentSearch').value = '';
    renderArgumentRows();
    renderPendingArguments();
    renderBackendExplorer();
    updateContextHint();
    updateBackendControls();
}

function populateBackendEntries(preferred = '', chooseFirst = true) {
    const select = $('backendEntry');
    const entries = backendEntries();
    select.replaceChildren(new Option('New entry', ''));
    for (const entry of entries) select.append(new Option(entry.fields?.name ? `${entry.fields.name} · ${entry.key}` : entry.key, entry.key));
    selectBackendEntry(entries.some(entry => entry.key === preferred) ? preferred : chooseFirst ? entries[0]?.key || '' : '');
}

async function chooseBackendEntry(scope, key = '', chooseFirst = false) {
    if (backendEditor.busy) return;
    if (backendEditor.fragmentDirty && !await confirmAction('Discard unapplied changes to the current entry?')) return;
    $('backendScope').value = scope;
    populateBackendEntries(key, chooseFirst);
    if (!key && !chooseFirst) $('backendEntryKey').focus();
}

function updateContextHint() {
    const parallel = Number($('backendParallel').value);
    const context = Number($('backendContext').value);
    const original = Number($('backendContext').dataset.original);
    const estimate = parallel > 0 && context > 0 ? `Estimated ${number(Math.floor(context / parallel))} tokens per slot if the context is divided evenly; suggested Codex compaction ${number(Math.floor(context / parallel * .765))}. ` : '';
    const warning = original > 0 && context > original ? 'Increasing total context can substantially increase KV cache memory. ' : '';
    setText('backendContextHint', estimate + warning + 'Verify actual /props and /slots; unified KV cache behavior may differ. Clearing a configured value removes its explicit flag.');
}

function queueOption(option, value) {
    if (!option.editable) return;
    let edit = null;
    if (option.kind === 'switch') {
        if (Boolean(value) !== option.present) edit = { name: option.name, operation: value ? 'add-switch' : 'remove-switch', value: null };
    } else if (value === '') {
        if (option.present) edit = { name: option.name, operation: 'remove-value', value: null };
    } else if (!option.present || value !== option.value) {
        edit = { name: option.name, operation: option.present ? 'replace' : 'add-value', value: String(value) };
    }
    if (edit) backendEditor.pending.set(option.name, edit);
    else backendEditor.pending.delete(option.name);
    backendEditor.fragmentDirty = true;
    renderPendingArguments();
    updateBackendControls();
}

function argumentValue(option) {
    const pending = backendEditor.pending.get(option.name);
    if (option.kind === 'switch') return pending ? pending.operation === 'add-switch' : option.present;
    return pending ? pending.operation === 'remove-value' ? '' : pending.value ?? '' : option.value ?? '';
}

function renderArgumentRows() {
    const target = $('backendArguments');
    target.replaceChildren();
    const query = $('backendArgumentSearch').value.trim().toLowerCase();
    const options = backendEditor.arguments.filter(option => !quickArgumentIds.some(([, name]) => name === option.canonical) && (!query || `${option.label} ${option.name} ${option.description} ${option.category}`.toLowerCase().includes(query)));
    for (const category of [...new Set(options.map(option => option.category))]) {
        const group = element('details', undefined, 'studio-group argument-group');
        group.open = !!query || category === 'GPU & memory' || category === 'CPU & threading';
        const items = options.filter(option => option.category === category);
        const summary = element('summary', category);
        summary.append(element('span', `${items.filter(option => option.present).length} configured`));
        group.append(summary);
        const body = element('div', undefined, 'studio-group-body');
        for (const option of items) {
            const row = element('div', undefined, 'argument-row');
            const description = element('div', undefined, 'argument-description');
            description.append(element('strong', option.label), element('code', option.name), element('small', option.description));
            row.append(description);
            const input = document.createElement('input');
            input.setAttribute('aria-label', option.label);
            input.dataset.immutable = option.editable ? 'false' : 'true';
            input.disabled = !option.editable;
            if (option.kind === 'switch') {
                input.type = 'checkbox';
                input.checked = !!argumentValue(option);
                const label = element('label', undefined, 'check-label argument-switch');
                label.append(input, element('span', 'Explicit flag'));
                input.addEventListener('change', () => queueOption(option, input.checked));
                row.append(label);
            } else {
                input.type = 'text';
                input.placeholder = 'llama-swap default';
                input.value = argumentValue(option);
                input.addEventListener('input', () => queueOption(option, input.value));
                row.append(input);
            }
            if (!option.editable) description.append(element('small', 'Complex or repeated value; edit entry YAML.', 'argument-warning'));
            body.append(row);
        }
        group.append(body);
        target.append(group);
    }
    if (!options.length) target.append(element('p', 'No matching guided arguments. Use Custom argument or entry YAML.', 'field-hint'));
}

function renderPendingArguments() {
    const edits = [...backendEditor.pending.values()];
    setText('backendPendingArguments', edits.length ? edits.map(edit => `${edit.name}: ${edit.operation}${edit.value == null ? '' : ' ' + edit.value}`).join(' · ') : 'No queued argument changes.');
}

async function inspectBackendYaml(preferred = $('backendEntry').value) {
    const text = commitRawDraft();
    const view = await post('/api/dashboard/backend/config/inspect', { text });
    if (currentBackendText() !== text) return;
    backendEditor.view = view;
    backendEditor.inspectedText = $('backendYaml').value;
    backendEditor.fragmentDirty = false;
    populateBackendEntries(preferred);
}

async function loadBackendConfig() {
    if (backendEditor.busy || !backendEditor.status?.configured) return;
    if (backendEditor.file && (backendHasDraft() || backendEditor.fragmentDirty) && !await confirmAction('Discard unsaved configuration changes and reload from disk?')) return;
    setBackendBusy(true);
    message('backendConfigMessage', 'Reading configuration…');
    try {
        const file = await managementGet('backend/config');
        backendEditor.file = file;
        backendEditor.undo = [];
        backendEditor.redo = [];
        setBackendSource(file.text, false);
        backendEditor.savedSource = file.text;
        backendEditor.view = null;
        backendEditor.fragmentDirty = false;
        await inspectBackendYaml();
        showStudioTab(backendEditor.view?.structuredEditingAvailable ? 'visual' : 'source');
        message('backendConfigMessage', 'Configuration loaded. Only changed source text will be written.');
        await refreshPresets();
    } catch (error) {
        if (backendEditor.file) showStudioTab('source');
        message('backendConfigMessage', error.message, true);
    } finally { setBackendBusy(false); }
}

async function validateBackendDraft() {
    if (!backendEditor.file || backendEditor.busy) return false;
    if (backendEditor.fragmentDirty && !await confirmAction('Discard unapplied entry changes and validate the full YAML draft?')) return false;
    backendEditor.fragmentDirty = false;
    setBackendBusy(true);
    try {
        await inspectBackendYaml();
        message('backendConfigMessage', 'YAML parsed successfully. llama-swap-specific runtime validation still requires testing.');
        return true;
    } catch (error) {
        backendEditor.view = null;
        backendEditor.inspectedText = null;
        showStudioTab('source');
        message('backendConfigMessage', error.message, true);
        return false;
    } finally { setBackendBusy(false); }
}

async function applyBackendEntry(remove = false) {
    if (backendEditor.busy || backendEditor.inspectedText !== $('backendYaml').value || !backendEditor.view?.structuredEditingAvailable) return;
    const selected = $('backendEntry').value;
    const key = remove ? selected : $('backendEntryKey').value.trim();
    if (!key) { message('backendConfigMessage', 'Enter a model ID or configuration key.', true); return; }
    if (remove && !await confirmAction('Remove ' + key + ' from the draft? This does not save to disk or alter the Codex catalog.')) return;
    const scope = $('backendScope').value;
    const renaming = !remove && scope === 'model' && selected !== '' && key !== selected && backendEntries().some(entry => entry.key === selected);
    if (renaming && !await confirmAction('Rename model ' + selected + ' to ' + key + '? Its configuration content stays unchanged.')) return;
    if (!remove && !renaming && scope === 'model' && quickArgumentIds.some(([id]) => !$(id).checkValidity())) {
        message('backendConfigMessage', 'Enter valid whole-number context and parallel values.', true);
        return;
    }
    let fields = null;
    if (!remove && !renaming && scope === 'model') {
        const changed = {};
        for (const [id, field] of backendFieldIds) {
            const input = $(id);
            if (input.value === input.dataset.original) continue;
            if (!input.checkValidity() || (field === 'ttl' && input.value === '')) { message('backendConfigMessage', 'Enter a valid unload timeout, or remove that field in entry YAML.', true); return; }
            changed[field] = field === 'ttl' ? Number(input.value) : input.value;
        }
        if (Object.keys(changed).length) fields = changed;
    }
    const edit = renaming
        ? { scope: 'model', operation: 'rename', key, valueYaml: null, replaceExisting: false, parallel: null, contextSize: null, fields: null, arguments: null, fromKey: selected }
        : { scope, operation: remove ? 'remove' : 'upsert', key, valueYaml: remove ? null : yamlStudio.reconcile(backendEditor.fragmentSource, $('backendEntryYaml').value), replaceExisting: selected === key, parallel: null, contextSize: null, fields, arguments: remove || scope !== 'model' ? null : [...backendEditor.pending.values()] };
    setBackendBusy(true);
    try {
        const result = await post('/api/dashboard/backend/config/draft', { text: currentBackendText(), edit });
        setBackendSource(result.text);
        backendEditor.view = result.view;
        backendEditor.inspectedText = $('backendYaml').value;
        backendEditor.fragmentDirty = false;
        populateBackendEntries(remove ? '' : key);
        message('backendConfigMessage', 'Draft updated. Review the exact changes before saving.');
    } catch (error) { message('backendConfigMessage', error.message, true); }
    finally { setBackendBusy(false); }
}

function showStudioTab(tab) {
    backendEditor.tab = tab;
    for (const [name, id] of Object.entries(studioPanels)) $(id).hidden = name !== tab;
    for (const button of document.querySelectorAll('[data-studio-tab]')) button.setAttribute('aria-selected', String(button.dataset.studioTab === tab));
    if (tab === 'changes') renderBackendDiff();
    if (tab === 'backups') refreshBackendBackups();
}

async function switchStudioTab(tab) {
    if (backendEditor.busy) return;
    if (tab === 'source' && backendEditor.fragmentDirty) {
        if (!await confirmAction('Discard unapplied entry changes before editing the full YAML source?')) return;
        selectBackendEntry($('backendEntry').value);
    }
    if (tab === 'visual' && backendEditor.inspectedText !== $('backendYaml').value && !await validateBackendDraft()) return;
    showStudioTab(tab);
}

function renderBackendDiff() {
    const target = $('backendDiff');
    const changes = yamlStudio.difference(backendEditor.savedSource, currentBackendText());
    const changed = changes.filter(line => line.type !== 'same');
    const added = changed.filter(line => line.type === 'add').length;
    const removed = changed.length - added;
    setText('backendDiffSummary', changed.length ? `${added} added or changed · ${removed} removed or changed line${removed === 1 ? '' : 's'} · line endings shown at right` : 'No changes.');
    target.replaceChildren();
    if (!changed.length) { target.append(element('p', 'The draft matches the saved source exactly.', 'empty')); return; }
    const showAll = $('backendDiffAll').checked;
    const selected = new Set();
    if (!showAll) for (let i = 0; i < changes.length; i++) if (changes[i].type !== 'same') for (let j = Math.max(0, i - 2); j <= Math.min(changes.length - 1, i + 2); j++) selected.add(j);
    const fragment = document.createDocumentFragment();
    let skipped = false;
    let rendered = 0;
    for (let i = 0; i < changes.length; i++) {
        if (!showAll && !selected.has(i)) { skipped = true; continue; }
        if (rendered++ >= 10000) { fragment.append(element('div', 'Preview truncated after 10,000 rows. Export the draft for a full comparison.', 'studio-diff-gap')); break; }
        if (skipped) { fragment.append(element('div', '··· unchanged lines ···', 'studio-diff-gap')); skipped = false; }
        const change = changes[i];
        const line = change.after || change.before;
        const row = element('div', undefined, 'studio-diff-row ' + change.type);
        row.append(element('span', change.oldLine ?? '', 'diff-number'), element('span', change.newLine ?? '', 'diff-number'), element('span', change.type === 'add' ? '+' : change.type === 'remove' ? '−' : ' ', 'diff-mark'), element('code', line.text || ' ', 'diff-text'), element('span', yamlStudio.endingLabel(line), 'diff-ending'));
        fragment.append(row);
    }
    target.append(fragment);
}

async function saveBackendYaml(restart = false) {
    if (backendEditor.busy || !backendEditor.file || backendEditor.fragmentDirty || !backendHasDraft()) return;
    if (restart && !backendEditor.status?.owned) return;
    if (!await confirmAction((restart ? 'Save the configuration with a backup and restart the owned llama-swap process?' : 'Save the reviewed llama-swap configuration with an exact-byte backup?') + ' Close Codex and other inference clients first. A watching llama-swap may reload immediately. Review all commands before saving.')) return;
    setBackendBusy(true);
    let saved = false;
    try {
        const result = await post('/api/dashboard/backend/config/save', { text: commitRawDraft(), revision: backendEditor.file.revision });
        backendEditor.file = result;
        setBackendSource(result.text, false);
        backendEditor.savedSource = result.text;
        backendEditor.fragmentDirty = false;
        saved = true;
        message('backendConfigMessage', result.backupPath ? `Saved. Backup: ${result.backupPath}` : 'No file changes were needed.');
        await inspectBackendYaml();
        if (restart) message('backendConfigMessage', 'Saved. ' + (await post('/api/dashboard/backend/restart')).message);
        if (backendEditor.tab === 'changes') renderBackendDiff();
        if (backendEditor.tab === 'backups') await refreshBackendBackups();
    } catch (error) { message('backendConfigMessage', (saved ? 'Configuration was saved, but the subsequent operation failed: ' : '') + error.message, true); }
    finally { setBackendBusy(false); await refreshBackendStatus(); }
}

async function moveBackendHistory(redo = false) {
    if (backendEditor.busy) return;
    if (backendEditor.fragmentDirty && !await confirmAction('Discard unapplied entry changes?')) return;
    commitRawDraft();
    const from = redo ? backendEditor.redo : backendEditor.undo;
    const to = redo ? backendEditor.undo : backendEditor.redo;
    if (!from.length) return;
    to.push(backendEditor.source);
    setBackendSource(from.pop(), false);
    backendEditor.fragmentDirty = false;
    await validateBackendDraft();
    if (backendEditor.tab === 'changes') renderBackendDiff();
}

async function replaceBackendDraft(text, reason) {
    if (backendEditor.busy) return;
    if ((backendHasDraft() || backendEditor.fragmentDirty) && !await confirmAction('Replace the current unsaved draft?')) return;
    commitRawDraft();
    setBackendSource(text);
    backendEditor.fragmentDirty = false;
    if (await validateBackendDraft()) message('backendConfigMessage', reason + ' Review and save explicitly to change the file.');
    showStudioTab('changes');
}

async function refreshBackendBackups() {
    if (!backendEditor.file) return;
    const target = $('backendBackups');
    try {
        const [backups, retention] = await Promise.all([managementGet('backend/config/backups'), managementGet('backend/config/retention')]);
        $('backendRetention').value = retention.retention;
        setText('backendRetentionStatus', `Keeps ${retention.retention} newest backup${retention.retention === 1 ? '' : 's'} per file.`);
        target.replaceChildren();
        for (const backup of backups) {
            const row = element('div', undefined, 'studio-backup-row');
            const detail = element('div');
            detail.append(element('strong', new Date(backup.created).toLocaleString()), element('small', `${bytes(backup.bytes)} · ${backup.legacy ? 'Legacy backup; source path not recorded' : 'Selected configuration'}`));
            const actions = element('div', undefined, 'backup-row-actions');
            const load = element('button', 'Load as draft', 'secondary-button');
            load.addEventListener('click', async () => {
                if (backendEditor.busy || !await confirmAction('Load this backup into the draft? It will not be written until you explicitly save.' + (backup.legacy ? ' The source path of this legacy backup is not recorded.' : ''))) return;
                try { await replaceBackendDraft((await post('/api/dashboard/backend/config/backup', { id: backup.id })).text, 'Backup loaded.'); }
                catch (error) { message('backendConfigMessage', error.message, true); }
            });
            const compare = element('button', 'Compare', 'secondary-button');
            const view = element('button', 'View', 'secondary-button');
            const download = element('button', 'Download', 'secondary-button');
            const panel = element('div', undefined, 'backup-panel');
            panel.hidden = true;
            compare.addEventListener('click', async () => {
                if (panel.dataset.loaded === 'compare' && !panel.hidden) { panel.hidden = true; return; }
                panel.replaceChildren(element('p', 'Reading backup…', 'empty'));
                panel.hidden = false;
                try {
                    const text = (await post('/api/dashboard/backend/config/backup', { id: backup.id })).text;
                    panel.dataset.loaded = 'compare';
                    renderComparison(panel, backendEditor.savedSource, text);
                } catch (error) { panel.replaceChildren(element('p', error.message, 'notice warning')); }
            });
            view.addEventListener('click', async () => {
                if (panel.dataset.loaded === 'view' && !panel.hidden) { panel.hidden = true; return; }
                panel.replaceChildren(element('p', 'Reading backup…', 'empty'));
                panel.hidden = false;
                try {
                    const text = (await post('/api/dashboard/backend/config/backup', { id: backup.id })).text;
                    panel.dataset.loaded = 'view';
                    const code = element('pre', text, 'studio-help');
                    panel.replaceChildren(code);
                } catch (error) { panel.replaceChildren(element('p', error.message, 'notice warning')); }
            });
            download.addEventListener('click', async () => {
                try { downloadFile(backup.id, (await post('/api/dashboard/backend/config/backup', { id: backup.id })).text, 'text/yaml;charset=utf-8'); }
                catch (error) { message('backendConfigMessage', error.message, true); }
            });
            actions.append(load, compare, view, download);
            row.append(detail, actions, panel);
            target.append(row);
        }
        if (!backups.length) target.append(element('p', 'No backups for this file yet.', 'empty'));
    } catch (error) { target.replaceChildren(element('p', error.message, 'notice warning')); }
    updateBackendControls();
}

function renderComparison(target, before, after) {
    const changes = yamlStudio.difference(before, after).filter(line => line.type !== 'same');
    target.replaceChildren();
    if (!changes.length) { target.append(element('p', 'Identical to the current draft source.', 'empty')); return; }
    const fragment = document.createDocumentFragment();
    for (const change of changes.slice(0, 2000)) {
        const line = change.after || change.before;
        const row = element('div', undefined, 'studio-diff-row ' + change.type);
        row.append(element('span', change.oldLine ?? '', 'diff-number'), element('span', change.newLine ?? '', 'diff-number'), element('span', change.type === 'add' ? '+' : '−', 'diff-mark'), element('code', line.text || ' ', 'diff-text'));
        fragment.append(row);
    }
    target.append(fragment);
    if (changes.length > 2000) target.append(element('p', 'Comparison truncated after 2,000 changed lines.', 'field-hint'));
}

async function applyBackendRetention() {
    if (!backendEditor.file || backendEditor.busy) return;
    const count = Number($('backendRetention').value);
    if (!Number.isInteger(count) || count < 1 || count > 200) { message('backendConfigMessage', 'Enter a retention count between 1 and 200.', true); return; }
    if (!await confirmAction(`Keep at most ${count} backup${count === 1 ? '' : 's'} per configuration file? Older backups are deleted when the next backup is created.`)) return;
    try {
        const result = await post('/api/dashboard/backend/config/retention', { count });
        setText('backendRetentionStatus', `Keeps ${result.retention} newest backup${result.retention === 1 ? '' : 's'} per file.`);
        message('backendConfigMessage', 'Backup retention updated.');
        await refreshBackendBackups();
    } catch (error) { message('backendConfigMessage', error.message, true); }
}

function downloadFile(name, text, type) {
    const url = URL.createObjectURL(new Blob([text], { type }));
    const link = document.createElement('a');
    link.href = url;
    link.download = name;
    link.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function exportBackendYaml() {
    downloadFile('llama-swap-draft.yaml', currentBackendText(), 'text/yaml;charset=utf-8');
}

async function refreshPresets() {
    try {
        backendEditor.presets = await managementGet('backend/presets');
        renderPresets();
    } catch (error) { message('backendConfigMessage', 'Could not load presets: ' + error.message, true); }
}

function renderPresets(preferred = '') {
    const select = $('backendPresetSelect');
    select.replaceChildren(new Option('Select a preset', ''));
    for (const preset of backendEditor.presets) select.append(new Option(preset.name, preset.name));
    select.value = preferred;
}

async function saveBackendPreset() {
    const name = $('backendPresetName').value.trim();
    const options = backendEditor.arguments.filter(option => option.present && option.editable).map(option => ({ name: option.canonical, kind: option.kind, value: option.kind === 'switch' ? null : option.value }));
    if (!name || !options.length) { message('backendConfigMessage', 'Enter a preset name and select a model with configured simple flags.', true); return; }
    if (backendEditor.fragmentDirty) { message('backendConfigMessage', 'Apply entry changes before saving a preset.', true); return; }
    if (backendEditor.presets.some(preset => preset.name === name) && !await confirmAction('Replace preset ' + name + '?')) return;
    setBackendBusy(true);
    try {
        backendEditor.presets = await post('/api/dashboard/backend/preset/save', { name, options });
        renderPresets(name);
        message('backendConfigMessage', 'Preset saved.');
    } catch (error) { message('backendConfigMessage', error.message, true); }
    finally { setBackendBusy(false); }
}

function applyBackendPreset() {
    const preset = backendEditor.presets.find(item => item.name === $('backendPresetSelect').value);
    if (!preset) { message('backendConfigMessage', 'Choose a saved preset.', true); return; }
    const edits = preset.options.map(saved => ({ saved, option: backendEditor.arguments.find(option => option.canonical === saved.name) }));
    if (edits.some(item => item.option?.editable === false)) { message('backendConfigMessage', 'The selected model contains complex or repeated values for a preset option. Edit those flags in YAML first.', true); return; }
    for (const { saved, option } of edits) {
        const current = option || { name: saved.name, canonical: saved.name, kind: saved.kind, editable: true, present: false, value: null };
        queueOption(current, saved.kind === 'switch' ? true : saved.value ?? '');
        const quick = quickArgumentIds.find(([, canonical]) => canonical === saved.name);
        if (quick) $(quick[0]).value = saved.value ?? '';
    }
    renderArgumentRows();
    updateContextHint();
    updateBackendControls();
    message('backendConfigMessage', 'Preset queued. Apply to draft, then review the changes.');
}

async function removeBackendPreset() {
    const name = $('backendPresetSelect').value;
    if (!name || !await confirmAction('Delete preset ' + name + '?')) return;
    setBackendBusy(true);
    try { backendEditor.presets = await post('/api/dashboard/backend/preset/remove', { name }); renderPresets(); }
    catch (error) { message('backendConfigMessage', error.message, true); }
    finally { setBackendBusy(false); }
}

async function renameBackendPreset() {
    const preset = backendEditor.presets.find(item => item.name === $('backendPresetSelect').value);
    const name = $('backendPresetName').value.trim();
    if (!preset) { message('backendConfigMessage', 'Choose a saved preset to rename.', true); return; }
    if (!name || name === preset.name) { message('backendConfigMessage', 'Enter a different preset name.', true); return; }
    const replacing = backendEditor.presets.some(item => item.name === name);
    if (!await confirmAction((replacing ? 'Replace preset ' + name + ' and delete ' + preset.name + '?' : 'Rename preset ' + preset.name + ' to ' + name + '?'))) return;
    setBackendBusy(true);
    try {
        backendEditor.presets = await post('/api/dashboard/backend/preset/save', { name, options: preset.options });
        backendEditor.presets = await post('/api/dashboard/backend/preset/remove', { name: preset.name });
        renderPresets(name);
        $('backendPresetName').value = '';
        message('backendConfigMessage', 'Preset renamed.');
    } catch (error) { message('backendConfigMessage', error.message, true); }
    finally { setBackendBusy(false); }
}

function exportBackendPresets() {
    const selected = backendEditor.presets.find(item => item.name === $('backendPresetSelect').value);
    const presets = selected ? [selected] : backendEditor.presets;
    if (!presets.length) { message('backendConfigMessage', 'No presets to export.', true); return; }
    downloadFile('llama-swap-presets.json', JSON.stringify(presets, null, 2), 'application/json');
}

async function importBackendPresets(file) {
    if (file.size > 256 * 1024) { message('backendConfigMessage', 'Preset file exceeds 256 KiB.', true); return; }
    let presets;
    try { presets = JSON.parse(await file.text()); }
    catch { message('backendConfigMessage', 'The selected file is not valid JSON.', true); return; }
    if (!Array.isArray(presets) || !presets.length || presets.some(preset => !preset || typeof preset.name !== 'string' || !Array.isArray(preset.options) || !preset.options.length)) {
        message('backendConfigMessage', 'Expected a non-empty array of presets with name and options.', true);
        return;
    }
    if (!await confirmAction('Import ' + presets.length + ' preset(s) from ' + file.name + '? Existing presets with the same names are replaced.')) return;
    setBackendBusy(true);
    try {
        for (const preset of presets) backendEditor.presets = await post('/api/dashboard/backend/preset/save', { name: preset.name, options: preset.options });
        renderPresets(presets[0].name);
        message('backendConfigMessage', presets.length + ' preset(s) imported.');
    } catch (error) { message('backendConfigMessage', error.message, true); }
    finally { setBackendBusy(false); }
}

async function discoverBackendArguments(refresh = false) {
    const model = $('backendEntry').value;
    if (!model || backendEditor.busy) return;
    try {
        const { executable } = await post('/api/dashboard/backend/config/help-path', { model });
        if (!await confirmAction(`Run this saved executable with --help only?\n${executable}\nProceed only if you trust this local llama.cpp binary. No model is intentionally loaded.`)) return;
        setBackendBusy(true);
        setText('backendHelpOutput', 'Reading installed help…');
        const result = await post('/api/dashboard/backend/config/help', { model, executable, refresh });
        backendEditor.help = result.text;
        const added = mergeDiscoveredArguments(result.options || []);
        const when = new Date(result.readAt).toLocaleString();
        setText('backendHelpStatus', `${result.options.length} options parsed${result.cached ? ' (cached)' : ''}, read ${when}. ${added} new ${added === 1 ? 'flag' : 'flags'} added to the argument list.`);
        filterBackendHelp();
    } catch (error) { setText('backendHelpOutput', error.message); setText('backendHelpStatus', ''); }
    finally { setBackendBusy(false); }
}

function mergeDiscoveredArguments(options) {
    const known = new Set();
    for (const option of backendEditor.arguments) {
        known.add(option.canonical);
        known.add(option.name);
        for (const alias of option.aliases || []) known.add(alias);
    }
    let added = 0;
    for (const option of options) {
        if (known.has(option.name) || (option.aliases || []).some(alias => known.has(alias))) continue;
        known.add(option.name);
        backendEditor.arguments.push({
            canonical: option.name, name: option.name, label: option.name, category: 'Advanced arguments',
            kind: option.placeholder ? 'value' : 'switch', value: null, present: false, editable: true,
            description: `${option.description || 'Discovered from the installed llama-server help.'}${option.default ? ` Default: ${option.default}.` : ''}`
        });
        added++;
    }
    if (added) renderArgumentRows();
    return added;
}

function filterBackendHelp() {
    const query = $('backendHelpSearch').value.trim().toLowerCase();
    const lines = backendEditor.help.split('\n');
    const result = query ? lines.filter(line => line.toLowerCase().includes(query)).join('\n') : backendEditor.help;
    setText('backendHelpOutput', result || 'No matching help output.');
}

async function refreshBenchmarkModels() {
    try {
        const models = await managementGet('discover');
        const select = $('backendBenchmarkModel');
        const previous = select.value;
        select.replaceChildren(new Option('Select a model', ''));
        for (const model of models) select.append(new Option(model.name || model.id, model.id));
        if (models.some(model => model.id === previous)) select.value = previous;
        message('backendBenchmarkMessage', `${models.length} advertised local model${models.length === 1 ? '' : 's'}.`);
    } catch (error) { message('backendBenchmarkMessage', error.message, true); }
    updateBackendControls();
}

async function runBackendBenchmark() {
    const model = $('backendBenchmarkModel').value;
    if (!model || backendEditor.busy || backendEditor.benchmarkBusy || !await confirmAction('Run a local benchmark for ' + model + '? It may load the model and will temporarily block other bridge requests. Wait until other inference clients are idle.')) return;
    backendEditor.benchmarkBusy = true;
    updateBackendControls();
    message('backendBenchmarkMessage', 'Running fixed 256-output-token benchmark…');
    try {
        const result = await post('/api/dashboard/backend/benchmark', { model });
        backendEditor.benchmarks.unshift(result);
        backendEditor.benchmarks = backendEditor.benchmarks.slice(0, 20);
        const table = $('backendBenchmarkResults');
        table.replaceChildren();
        for (const item of backendEditor.benchmarks) {
            const row = element('tr');
            row.append(element('td', item.model), element('td', ms(item.firstBodyMilliseconds)), element('td', ms(item.totalMilliseconds)), element('td', `${number(item.metrics?.inputTokens)} / ${number(item.metrics?.outputTokens)}`), element('td', `${decimal(item.metrics?.promptTokensPerSecond)} / ${decimal(item.metrics?.generationTokensPerSecond)}`));
            table.append(row);
        }
        message('backendBenchmarkMessage', 'Benchmark response completed. Missing llama-swap metrics are shown as unavailable.');
    } catch (error) { message('backendBenchmarkMessage', error.message, true); }
    finally { backendEditor.benchmarkBusy = false; updateBackendControls(); }
}

async function backendAction(action) {
    if (backendEditor.busy || backendEditor.benchmarkBusy) return;
    const unsaved = backendHasDraft() || backendEditor.fragmentDirty;
    const text = action === 'start' ? 'Start the configured llama-swap silently?' : action === 'stop' ? 'Stop the bridge-started llama-swap and unload its model?' : 'Restart the bridge-started llama-swap using the saved configuration? Loaded models will be unloaded.';
    if (!await confirmAction(text + ' Close Codex and other inference clients first.' + (unsaved ? ' Unsaved YAML drafts will not be applied.' : ''))) return;
    setBackendBusy(true);
    message('backendActionMessage', 'Working…');
    try { message('backendActionMessage', (await post('/api/dashboard/backend/' + action)).message); }
    catch (error) { message('backendActionMessage', error.message, true); }
    finally { setBackendBusy(false); await refresh(); await refreshBackendStatus(); }
}

initializeDialogs();
$('acceptConfirmation').addEventListener('click', () => $('confirmDialog').close('confirm'));
$('restartDialog').addEventListener('cancel', event => event.preventDefault());
$('closeRestart').addEventListener('click', () => $('restartDialog').close());
$('refreshBackendStatus').addEventListener('click', refreshBackendStatus);
$('loadBackendConfig').addEventListener('click', loadBackendConfig);
$('inspectBackendYaml').addEventListener('click', validateBackendDraft);
$('saveBackendYaml').addEventListener('click', () => saveBackendYaml());
$('backendSaveRestart').addEventListener('click', () => saveBackendYaml(true));
$('backendYaml').addEventListener('input', updateBackendControls);
$('backendScope').addEventListener('change', async () => {
    const next = $('backendScope').value;
    if (backendEditor.fragmentDirty && !await confirmAction('Discard unapplied entry changes?')) { $('backendScope').value = next === 'model' ? 'section' : 'model'; return; }
    populateBackendEntries();
});
$('backendEntry').addEventListener('change', async () => {
    const selected = $('backendEntry').value;
    if (backendEditor.fragmentDirty && !await confirmAction('Discard unapplied entry changes?')) { $('backendEntry').value = $('backendEntry').dataset.previous || ''; return; }
    selectBackendEntry(selected);
});
$('newBackendModel').addEventListener('click', () => chooseBackendEntry('model'));
$('newBackendSection').addEventListener('click', () => chooseBackendEntry('section'));
$('duplicateBackendEntry').addEventListener('click', () => {
    const key = $('backendEntry').value;
    if (!key) return;
    $('backendEntry').value = '';
    $('backendEntry').dataset.previous = '';
    const existing = new Set(backendEntries().map(entry => entry.key));
    let candidate = key + '-copy';
    let index = 2;
    while (existing.has(candidate)) candidate = key + '-copy-' + index++;
    $('backendEntryKey').value = candidate;
    setText('backendEntryTitle', candidate);
    backendEditor.fragmentDirty = true;
    renderBackendExplorer();
    updateBackendControls();
    $('backendEntryKey').focus();
});
for (const id of ['backendEntryKey', 'backendEntryYaml', ...backendFieldIds.map(([id]) => id)]) $(id).addEventListener('input', () => { backendEditor.fragmentDirty = true; updateBackendControls(); });
for (const [id, canonical] of quickArgumentIds) $(id).addEventListener('input', () => {
    const option = backendEditor.arguments.find(item => item.canonical === canonical) || { name: canonical, canonical, kind: 'value', present: false, value: null, editable: true };
    queueOption(option, $(id).value);
    updateContextHint();
});
$('backendSearch').addEventListener('input', renderBackendExplorer);
$('backendArgumentSearch').addEventListener('input', () => { renderArgumentRows(); updateBackendControls(); });
$('backendQueueArgument').addEventListener('click', () => {
    const name = $('backendCustomName').value.trim();
    const operation = $('backendCustomOperation').value;
    const value = ['replace', 'add-value'].includes(operation) ? $('backendCustomValue').value.trim() : null;
    if (!/^--?[a-zA-Z0-9][a-zA-Z0-9_-]*$/.test(name) || (value !== null && !value)) { message('backendConfigMessage', 'Enter a valid flag and its value if required.', true); return; }
    backendEditor.pending.set(name, { name, operation, value });
    backendEditor.fragmentDirty = true;
    renderPendingArguments();
    updateBackendControls();
});
$('applyBackendEntry').addEventListener('click', () => applyBackendEntry());
$('removeBackendEntry').addEventListener('click', () => applyBackendEntry(true));
for (const button of document.querySelectorAll('[data-studio-tab]')) button.addEventListener('click', () => switchStudioTab(button.dataset.studioTab));
$('backendReview').addEventListener('click', () => switchStudioTab('changes'));
$('backendDiffAll').addEventListener('change', renderBackendDiff);
$('backendUndo').addEventListener('click', () => moveBackendHistory());
$('backendRedo').addEventListener('click', () => moveBackendHistory(true));
$('backendDiscard').addEventListener('click', () => replaceBackendDraft(backendEditor.savedSource, 'Saved configuration restored to draft.'));
$('backendExport').addEventListener('click', exportBackendYaml);
$('backendImport').addEventListener('click', () => $('backendImportFile').click());
$('backendImportFile').addEventListener('change', async () => {
    const file = $('backendImportFile').files[0];
    $('backendImportFile').value = '';
    if (!file) return;
    try {
        if (file.size > 1048576) throw new Error('Configuration exceeds 1 MiB.');
        await replaceBackendDraft(new TextDecoder('utf-8', { fatal: true }).decode(await file.arrayBuffer()), 'Imported YAML.');
    } catch (error) { message('backendConfigMessage', error.message, true); }
});
$('backendRefreshBackups').addEventListener('click', refreshBackendBackups);
$('backendSavePreset').addEventListener('click', saveBackendPreset);
$('backendApplyPreset').addEventListener('click', applyBackendPreset);
$('backendRemovePreset').addEventListener('click', removeBackendPreset);
$('backendDiscoverFlags').addEventListener('click', () => discoverBackendArguments());
$('backendRefreshFlags').addEventListener('click', () => discoverBackendArguments(true));
$('backendRenamePreset').addEventListener('click', renameBackendPreset);
$('backendExportPreset').addEventListener('click', exportBackendPresets);
$('backendImportPreset').addEventListener('click', () => $('backendPresetImportFile').click());
$('backendPresetImportFile').addEventListener('change', async () => {
    const file = $('backendPresetImportFile').files[0];
    $('backendPresetImportFile').value = '';
    if (file) await importBackendPresets(file);
});
$('backendApplyRetention').addEventListener('click', applyBackendRetention);
$('backendHelpSearch').addEventListener('input', filterBackendHelp);
$('backendBenchmarkRefresh').addEventListener('click', refreshBenchmarkModels);
$('backendBenchmarkModel').addEventListener('change', updateBackendControls);
$('backendBenchmarkRun').addEventListener('click', runBackendBenchmark);
for (const button of document.querySelectorAll('[data-backend-action]')) button.addEventListener('click', () => backendAction(button.dataset.backendAction));
window.addEventListener('beforeunload', event => { if (backendHasDraft() || backendEditor.fragmentDirty) { event.preventDefault(); event.returnValue = ''; } });
window.addEventListener('keydown', event => {
    if (state.view !== 'backend' || !backendEditor.file || !(event.ctrlKey || event.metaKey) || backendEditor.busy || document.querySelector('dialog[open]')) return;
    if (event.key.toLowerCase() === 's') { event.preventDefault(); saveBackendYaml(); }
    else if (event.shiftKey && event.key.toLowerCase() === 'f') { event.preventDefault(); switchStudioTab('visual').then(() => $('backendSearch').focus()); }
    else if (!['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName) && event.key.toLowerCase() === 'z') { event.preventDefault(); moveBackendHistory(event.shiftKey); }
    else if (!['INPUT', 'TEXTAREA', 'SELECT'].includes(document.activeElement?.tagName) && event.key.toLowerCase() === 'y') { event.preventDefault(); moveBackendHistory(true); }
});
window.setInterval(() => { if (state.view === 'backend') refreshBackendStatus(); }, 5000);

let updateState = null;
let updateApplying = false;

async function refreshUpdates(force = false) {
    try {
        const options = force
            ? { method: 'POST', headers: { 'X-Bridge-Session': state.snapshot?.sessionToken || '' }, cache: 'no-store', signal: AbortSignal.timeout(30000) }
            : { cache: 'no-store', signal: AbortSignal.timeout(5000) };
        const response = await fetch(force ? '/api/dashboard/updates/check' : '/api/dashboard/updates', options);
        if (!response.ok) return;
        updateState = await response.json();
        renderUpdateBanner();
    } catch { }
}

function renderUpdateBanner() {
    const banner = $('updateBanner');
    if (updateApplying) {
        banner.hidden = false;
        return;
    }
    if (updateState?.updateAvailable) {
        setText('updateMessage', 'Codex Local Bridge v' + updateState.availableVersion + ' is available. You are running v' + updateState.currentVersion + '. Installing restarts the bridge for a moment.');
        banner.hidden = false;
    } else {
        banner.hidden = true;
    }
}

async function applyUpdate() {
    if (updateApplying || !updateState?.updateAvailable) return;
    updateApplying = true;
    $('updateApply').disabled = true;
    $('updateDismiss').disabled = true;
    setText('updateMessage', 'Downloading and preparing v' + updateState.availableVersion + '. The bridge will restart by itself and this page will reload.');
    try {
        await post('/api/dashboard/updates/apply');
        await waitForUpdatedBridge();
    } catch (error) {
        updateApplying = false;
        setText('updateMessage', 'Update failed: ' + error.message);
        $('updateApply').disabled = false;
        $('updateDismiss').disabled = false;
    }
}

async function waitForUpdatedBridge() {
    const target = updateState.availableVersion;
    const deadline = Date.now() + 180000;
    while (Date.now() < deadline) {
        await new Promise(resolve => setTimeout(resolve, 1000));
        try {
            const response = await fetch('/api/dashboard/snapshot', { cache: 'no-store', signal: AbortSignal.timeout(3000) });
            if (response.ok) {
                const snapshot = await response.json();
                if (snapshot.version === target) {
                    location.replace('/');
                    return;
                }
            }
        } catch { }
    }
    updateApplying = false;
    setText('updateMessage', 'The update is taking longer than expected. Use the tray menu if the bridge stays down.');
    $('updateApply').disabled = false;
    $('updateDismiss').disabled = false;
}

async function dismissUpdate() {
    try {
        await post('/api/dashboard/updates/dismiss');
        await refreshUpdates();
    } catch (error) {
        setText('updateMessage', 'Could not dismiss the update: ' + error.message);
    }
}

async function checkForUpdates() {
    const button = $('checkUpdates');
    if (button.disabled) return;
    button.disabled = true;
    button.textContent = 'Checking…';
    await refreshUpdates(true);
    button.disabled = false;
    button.textContent = updateState?.updateAvailable ? 'Update available' : 'Check for updates';
}

$('updateApply').addEventListener('click', applyUpdate);
$('updateDismiss').addEventListener('click', dismissUpdate);
$('checkUpdates').addEventListener('click', checkForUpdates);
refreshUpdates();
window.setInterval(refreshUpdates, 30000);

const initialView = location.hash.slice(1);
if (initialView && Object.hasOwn(viewTitles, initialView)) switchView(initialView);

refresh();
window.setInterval(refresh, 2000);