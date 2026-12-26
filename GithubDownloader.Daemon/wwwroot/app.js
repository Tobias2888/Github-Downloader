'use strict';

(() => {
    const $ = (id) => document.getElementById(id);

    /* ---------- Utilities ---------- */

    function escapeHtml(value) {
        return String(value ?? '')
            .replaceAll('&', '&amp;')
            .replaceAll('<', '&lt;')
            .replaceAll('>', '&gt;')
            .replaceAll('"', '&quot;')
            .replaceAll("'", '&#39;');
    }

    // Names this page to the daemon, which asks it the questions of the jobs it started.
    // randomUUID does not exist on pages opened over plain HTTP from another computer.
    const clientId = Array.from(crypto.getRandomValues(new Uint8Array(16)), (byte) => byte.toString(16).padStart(2, '0')).join('');

    async function apiRequest(path, { method, body, file } = {}) {
        if (method === undefined) method = body !== undefined || file ? 'POST' : 'GET';
        const options = { method, headers: { 'X-Ghd-Client-Id': clientId } };
        if (file) {
            options.headers['Content-Type'] = 'application/octet-stream';
            options.body = file;
        } else if (body !== undefined) {
            options.headers['Content-Type'] = 'application/json';
            options.body = JSON.stringify(body);
        }
        const res = await fetch(`/api/${path}`, options);
        if (res.status === 401) {
            window.location.replace('/login.html');
            throw new Error('Not logged in');
        }
        if (!res.ok) {
            let detail = `Request failed (${res.status})`;
            try {
                const data = await res.json();
                if (data && data.error) detail = data.error;
                if (data && data.details) detail += `: ${data.details}`;
            } catch { /* ignore */ }
            throw new Error(detail);
        }
        if (res.status === 204) return null;
        try {
            return await res.json();
        } catch {
            return null;
        }
    }

    function createToast(message, type = 'info') {
        const container = $('toastContainer');
        const toast = document.createElement('div');
        toast.className = `toast ${type}`;
        toast.textContent = message;
        container.appendChild(toast);
        // Long messages say what to do, so there has to be time to read them.
        setTimeout(() => {
            toast.style.opacity = '0';
            toast.style.transition = 'opacity 0.3s ease';
            setTimeout(() => toast.remove(), 300);
        }, Math.max(3500, message.length * 60));
    }

    const ICONS = {
        details: '<line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/>',
        changelog: '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/><line x1="16" y1="13" x2="8" y2="13"/><line x1="16" y1="17" x2="8" y2="17"/>',
        delete: '<polyline points="3 6 5 6 21 6"/><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/>',
        update: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/>',
        folder: '<path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/>',
        skip: '<circle cx="12" cy="12" r="10"/><line x1="4.93" y1="4.93" x2="19.07" y2="19.07"/>',
        arrow: '<line x1="5" y1="12" x2="19" y2="12"/><polyline points="12 5 19 12 12 19"/>',
    };

    function icon(name, size = 16) {
        return `<svg width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICONS[name]}</svg>`;
    }

    function iconButton(action, id, label, extraClass = '') {
        return `<button class="btn-icon ${extraClass}" type="button" data-action="${action}" data-id="${escapeHtml(id)}" title="${label}" aria-label="${label}">${icon(action)}</button>`;
    }

    // Names outside GitHub start with their host and can have groups: gitlab.com/group/subgroup/project.
    function splitName(name) {
        const text = String(name || '');
        const end = text.lastIndexOf('/');
        return end < 0 ? ['', text] : [text.slice(0, end), text.slice(end + 1)];
    }

    // A stable color per repository owner, for the monogram next to its name.
    function monogram(name) {
        const [owner, title] = splitName(name);
        let hash = 0;
        for (const char of owner || title || '?') hash = (hash * 31 + char.charCodeAt(0)) >>> 0;
        return `<span class="monogram" style="--hue:${hash % 360}" aria-hidden="true">${escapeHtml(title.charAt(0).toUpperCase() || '?')}</span>`;
    }

    function repoTitle(name) {
        const [owner, title] = splitName(name);
        return `${owner ? `<span class="repo-owner">${escapeHtml(owner)}/</span>` : ''}<span class="repo-title">${escapeHtml(title)}</span>`;
    }

    function versionCell(current, latest, hasUpdate) {
        const from = current || '—';
        if (!hasUpdate) return `<span class="tag tag-current">${escapeHtml(from)}</span>`;
        return `<span class="version-change"><span class="tag">${escapeHtml(from)}</span>${icon('arrow', 14)}<span class="tag tag-update">${escapeHtml(latest)}</span></span>`;
    }

    function assetCell(name, fallback) {
        return name
            ? `<span class="asset-chip selected" title="${escapeHtml(name)}">${escapeHtml(name)}</span>`
            : `<span class="muted-text">${escapeHtml(fallback)}</span>`;
    }

    function confirmDialog(message) {
        return window.confirm(message);
    }

    // The web page of a repository, on whichever platform. Without a saved one it follows from the address of its API.
    function repoLink(repo) {
        const link = repo.gitHubLink || (repo.provider === 'GitHub'
            ? repo.url.replace('api.github.com/repos/', 'github.com/').replace(/\/releases\/latest\/?$/, '')
            : repo.url.replace(/\/api\/(v4\/projects|v1\/repos)\//, '/'));
        return /^https?:\/\//i.test(link) ? link : '#';
    }

    function selectedAssetName(source) {
        const names = source?.assetNames || [];
        if (names.length === 0) return '';
        const index = Number.isInteger(source.downloadAssetIndex) ? source.downloadAssetIndex : -1;
        return index >= 0 && index < names.length ? names[index] : '';
    }

    /* ---------- Activity / progress ---------- */

    // All unfinished jobs and some finished ones, by ID, no matter which interface started them.
    const jobs = new Map();
    const jobWaiters = new Map();
    const activity = { panel: null, logs: null, bar: null, shown: null, failed: null, dismissed: false, lines: new Map() };
    const isOpen = (job) => job.state === 'queued' || job.state === 'running';

    function initActivity() {
        activity.panel = $('activityPanel');
        activity.logs = $('activityLogs');
        activity.bar = $('activityBar');
        $('activityClose').addEventListener('click', () => {
            activity.dismissed = true;
            renderActivity();
        });
        $('activityToggle').addEventListener('click', () => activity.panel.classList.toggle('collapsed'));
        $('activityReopen').addEventListener('click', () => {
            activity.dismissed = false;
            activity.panel.classList.remove('collapsed');
            renderActivity();
        });
        $('activityCancel').addEventListener('click', () => { if (activity.shown) cancelJob(activity.shown.id); });
        $('activityQueue').addEventListener('click', (e) => {
            const button = e.target.closest('[data-job]');
            if (button) cancelJob(button.dataset.job);
        });
        $('activityOpenLog').addEventListener('click', () => openLog(activity.failed));
    }

    async function cancelJob(id) {
        try {
            await apiRequest(`jobs/${encodeURIComponent(id)}/cancel`, { method: 'POST' });
        } catch (err) {
            createToast(err.message, 'error');
        }
    }

    function appendActivityLog(entry) {
        const line = document.createElement('div');
        line.className = `activity-log ${entry.level || 'info'}`;
        const time = document.createElement('span');
        time.className = 't';
        time.textContent = new Date(entry.timestamp).toLocaleTimeString([], { hour12: false });
        const message = document.createElement('span');
        message.className = 'm';
        message.textContent = entry.message;
        line.append(time, message);
        activity.logs.appendChild(line);
        while (activity.logs.childElementCount > 1000) activity.logs.firstChild.remove();
        activity.logs.scrollTop = activity.logs.scrollHeight;
    }

    // Takes the new state of one job. Its log holds only new lines, or all of them after a reconnect.
    function applyJob(job) {
        const known = jobs.get(job.id);
        if (isOpen(job) && !known && ![...jobs.values()].some(isOpen)) {
            // The log goes on from job to job until none is left, so the reason of a failure stays readable.
            activity.logs.innerHTML = '';
            activity.lines.clear();
            activity.failed = null;
            activity.dismissed = job.origin === 'auto';
        }
        jobs.set(job.id, job);
        for (const entry of job.progress.logs) {
            if (entry.sequence <= (activity.lines.get(job.id) || 0)) continue;
            activity.lines.set(job.id, entry.sequence);
            appendActivityLog(entry);
        }
        if (job.state === 'failed' && (!known || isOpen(known))) activity.failed = job.id;
        for (const old of [...jobs.values()].filter((other) => !isOpen(other)).slice(0, -10)) jobs.delete(old.id);

        renderActivity();
        if (job.prompt && job.prompt.id !== openPrompt?.promptId) showPrompt(job);
        if (openPrompt?.jobId === job.id && !job.prompt) closePrompt();
        if (!isOpen(job) && known && isOpen(known)) {
            jobWaiters.get(job.id)?.(job);
            jobWaiters.delete(job.id);
            document.dispatchEvent(new CustomEvent('jobfinished'));
        }
    }

    function renderActivity() {
        const open = [...jobs.values()].filter(isOpen);
        const job = open.find((other) => other.state === 'running') || open[0]
            || [...jobs.values()].filter((other) => activity.lines.has(other.id)).pop();
        activity.shown = job || null;
        const visible = !!job && !activity.dismissed;
        const running = open.length > 0;
        $('headerSpinner').hidden = !running;
        activity.panel.classList.toggle('visible', visible);
        $('activityReopen').hidden = !running || visible;
        if (!job) return;

        const progress = job.progress;
        const waiting = job.waitingForInput && !job.prompt;
        const origin = { cli: 'terminal', desktop: 'desktop app', web: 'web UI' }[job.origin];
        $('activityTitle').textContent = job.title;
        $('activityPillText').textContent = job.title;
        $('activityStatus').textContent = job.state === 'queued' ? 'Waiting...'
            : waiting ? `Waiting for an answer in the ${origin}`
            : job.state === 'cancelled' ? 'Cancelled'
            : job.state === 'succeeded' ? 'Completed'
            : job.error || progress.status || '';
        $('activityTransfer').textContent = job.state === 'running' ? progress.transfer?.displayText || '' : '';
        $('activityCount').textContent = progress.totalItems > 1 ? `${progress.completedItems} / ${progress.totalItems}` : '';
        const percent = !isOpen(job) ? 100 : !progress.indeterminate && progress.percent != null ? progress.percent : null;
        $('activityPercent').textContent = job.state === 'running' && percent !== null ? `${Math.round(percent)}%` : '';
        activity.bar.classList.toggle('indeterminate', percent === null);
        activity.bar.style.width = percent === null ? '' : `${Math.max(0, Math.min(100, percent))}%`;
        $('activitySpinner').hidden = !running;
        activity.panel.classList.toggle('running', running);
        activity.panel.classList.toggle('success', !running && job.state === 'succeeded' && !activity.failed);
        activity.panel.classList.toggle('error', !running && (job.state !== 'succeeded' || !!activity.failed));

        const queued = open.filter((other) => other !== job);
        $('activityQueue').hidden = queued.length === 0;
        $('activityQueue').innerHTML = queued.length === 0 ? '' : '<div class="activity-queue-title">Waiting</div>' + queued.map((other) =>
            `<div class="activity-queue-item"><span>${escapeHtml(other.title)}</span><button class="btn btn-secondary btn-small" type="button" data-job="${escapeHtml(other.id)}">Cancel</button></div>`).join('');
        $('activityFooter').hidden = !running && !activity.failed;
        $('activityCancel').hidden = !isOpen(job);
        $('activityFailure').textContent = activity.failed ? `Job ${activity.failed} failed.` : '';
        $('activityOpenLog').hidden = !activity.failed;
    }

    // Starts a job and returns its last state once it has ended in any way. Its progress arrives as events.
    async function runJob(request) {
        const job = await apiRequest('jobs', { body: request });
        // The events may have been faster than this answer.
        if (!jobs.has(job.id)) applyJob(job);
        activity.dismissed = false;
        activity.panel.classList.remove('collapsed');
        renderActivity();
        const current = jobs.get(job.id);
        const ended = isOpen(current) ? await new Promise((resolve) => jobWaiters.set(job.id, resolve)) : current;
        if (ended.state === 'failed') throw new Error(ended.error || 'The operation failed.');
        return ended;
    }

    /* ---------- Questions of a job ---------- */

    let openPrompt = null;

    function showPrompt(job) {
        openPrompt = { jobId: job.id, promptId: job.prompt.id };
        $('promptText').textContent = `Which file starts the app? The files were extracted to ${job.prompt.text}`;
        $('promptChoice').innerHTML = job.prompt.choices.map((choice) => `<option value="${escapeHtml(choice)}">${escapeHtml(choice)}</option>`).join('')
            + '<option value="">Another file...</option>';
        $('promptPath').value = `${job.prompt.text.replace(/\/$/, '')}/`;
        updatePromptPath();
        showModal('promptModal');
    }

    function updatePromptPath() {
        $('promptPathGroup').hidden = $('promptChoice').value !== '';
    }

    function closePrompt() {
        openPrompt = null;
        hideModal('promptModal');
    }

    async function answerPrompt(answer) {
        if (!openPrompt) return;
        const { jobId, promptId } = openPrompt;
        try {
            await apiRequest(`jobs/${encodeURIComponent(jobId)}/answer`, { body: { promptId, answer } });
            closePrompt();
        } catch (err) {
            createToast(err.message, 'error');
        }
    }

    /* ---------- Live state ---------- */

    let status = null;
    let settings = null;
    let connection = null;

    // Opens an event connection that starts again by itself, and leaves for the login page once the session has ended.
    function connect(path, handlers, { onOpen, onLost } = {}) {
        let source = null;
        let retry = null;
        const open = () => {
            source = new EventSource(`/api/${path}`);
            for (const [name, handler] of Object.entries(handlers)) source.addEventListener(name, (event) => handler(JSON.parse(event.data)));
            source.onopen = () => onOpen?.();
            source.onerror = () => {
                onLost?.();
                if (source.readyState !== EventSource.CLOSED) return;
                // The browser gives up after an error status, which can be an ended session.
                apiRequest('daemon').catch(() => { });
                retry = setTimeout(open, 3000);
            };
        };
        open();
        return { close: () => { clearTimeout(retry); source.close(); } };
    }

    function connectEvents() {
        connection = connect(`events?clientId=${clientId}`, {
            snapshot: applySnapshot,
            repos: applyRepos,
            repo: (repo) => applyRepos(repos.map((other) => (other.id === repo.id ? repo : other))),
            settings: applySettings,
            job: applyJob,
            status: applyStatus,
        }, { onLost: () => { $('statusText').textContent = 'Connection lost. Trying again...'; } });
        window.addEventListener('pagehide', () => connection.close());
        // The browser can keep the page and show it again with the back button.
        window.addEventListener('pageshow', (event) => { if (event.persisted) window.location.reload(); });
    }

    function applySnapshot(snapshot) {
        applyStatus(snapshot.status);
        applySettings(snapshot.settings);
        applyRepos(snapshot.repos);
        // The daemon forgets its jobs when it restarts.
        for (const job of [...jobs.values()].filter((other) => isOpen(other) && !snapshot.jobs.some((known) => known.id === other.id))) {
            const error = 'The connection to the service was lost. A package that was being installed is still finished; see History.';
            applyJob({ ...job, state: 'failed', error, waitingForInput: false, prompt: null,
                progress: { ...job.progress, logs: [{ timestamp: new Date().toISOString(), message: error, level: 'error', sequence: (activity.lines.get(job.id) || 0) + 1 }] } });
        }
        // Jobs that ended before this page was opened are no news.
        for (const job of snapshot.jobs) if (isOpen(job) || (jobs.has(job.id) && isOpen(jobs.get(job.id)))) applyJob(job);
    }

    function applyRepos(list) {
        repos = list;
        const count = `${repos.length} ${repos.length === 1 ? 'repository' : 'repositories'}`;
        $('statusText').textContent = count;
        $('infoRepoCount').textContent = String(repos.length);
        const shown = currentRepo && findRepo(currentRepo.id);
        if (shown) {
            refreshRepoDetails(shown);
        } else if (currentRepo) {
            currentRepo = null;
            hideModal('repoDetailsModal');
        }
        renderReposTable();
        renderUpdatesTable();
        renderConfigPreview();
    }

    function applyStatus(value) {
        const keyringChanged = status !== null && status.keyringLocked !== value.keyringLocked;
        const crashReportsChanged = status !== null && status.crashReports !== value.crashReports;
        status = value;
        const server = status.mode === 'server';
        $('appVersion').textContent = `v${status.version}`;
        $('infoVersion').textContent = status.version;
        $('infoMode').textContent = server ? 'Server (whole computer)' : 'User';
        $('patStorage').textContent = server ? 'Stored on the server in files only root can read.' : 'Stored in the keyring of the user.';
        $('keyringNotice').hidden = !status.keyringLocked;
        showWebAccess();
        if (crashReportsChanged) loadCrashReports();
        if (keyringChanged) loadTokens();
    }

    // A field the user is working on keeps its value.
    function setValue(id, value) {
        const element = $(id);
        if (element === document.activeElement) return;
        if (element.type === 'checkbox') element.checked = value;
        else element.value = String(value);
    }

    function applySettings(value) {
        settings = value;
        setValue('settingAutoCheck', settings.autoCheckForUpdates);
        setValue('settingInterval', settings.checkForUpdatesInterval);
        setValue('settingDownloadPath', settings.globalDownloadPath);
        setValue('settingLogsToKeep', settings.logsToKeep);
        setValue('settingAssetRule', settings.defaultAssetRule);
    }

    async function changeSetting(name, value) {
        if (settings[name] === value) return;
        try {
            settings = await apiRequest('settings', { method: 'PATCH', body: { [name]: value } });
            createToast('Setting saved', 'success');
        } catch (err) {
            createToast(`The setting was not saved: ${err.message}`, 'error');
        }
        applySettings(settings);
    }

    /* ---------- Web access ---------- */

    function showWebAccess() {
        setValue('webPort', status.web.port);
        setValue('webAccess', status.web.access);
        $('webAddresses').textContent = status.web.addresses.join('\n');
        $('webError').textContent = status.web.error || '';
    }

    async function saveWebAccess() {
        const port = parseInt($('webPort').value, 10);
        const access = $('webAccess').value;
        const change = {};
        if (port !== status.web.port) change.port = port;
        if (access !== status.web.access) change.access = access;
        if (Object.keys(change).length === 0) return;

        const here = ['localhost', '127.0.0.1', '[::1]'].includes(location.hostname);
        const warnings = [];
        if (change.access === 'network') warnings.push('Allow access from the network? The connection is not encrypted, so others in the network could read your password. Use an HTTPS reverse proxy outside of a network you trust.');
        if (change.access === 'local' && !here) warnings.push('This page will stop working on this device, because the web UI will only be reachable from the computer it runs on.');
        if (change.port) warnings.push(`The address changes to port ${change.port}. You may have to log in again.`);
        if (!confirmDialog(warnings.join('\n\n'))) { showWebAccess(); return; }

        const btn = $('saveWebBtn');
        setBusy(btn, true, 'Saving...');
        try {
            await apiRequest('daemon/web', { method: 'PATCH', body: change });
            createToast('Web access changed', 'success');
            // Behind a reverse proxy the page has another port, which stays.
            if (change.port && location.port === String(status.web.port)) setTimeout(() => { location.port = String(change.port); }, 800);
        } catch (err) {
            createToast(err.message, 'error');
        } finally {
            setBusy(btn, false);
            showWebAccess();
        }
    }

    async function turnOffWeb() {
        if (!confirmDialog('Turn off the web UI? This page stops working. To turn it on again, use the desktop app or run "ghd daemon web on" on the computer.')) return;
        try {
            await apiRequest('daemon/web', { method: 'PATCH', body: { enabled: false } });
            connection.close();
            $('statusText').textContent = 'The web UI is turned off.';
        } catch (err) {
            createToast(err.message, 'error');
        }
    }

    /* ---------- Log ---------- */

    let logConnection = null;
    let logTimer = null;

    function openLog(job) {
        $('logJob').value = job || '';
        showModal('logModal');
        followLog();
    }

    function closeLog() {
        logConnection?.close();
        logConnection = null;
        hideModal('logModal');
    }

    function followLog() {
        logConnection?.close();
        const list = $('logEntries');
        const parameters = new URLSearchParams({ limit: 500, level: $('logLevel').value });
        if ($('logJob').value.trim()) parameters.set('job', $('logJob').value.trim());
        logConnection = connect(`logs/follow?${parameters}`, {
            log: (entry) => {
                const atEnd = list.scrollTop + list.clientHeight >= list.scrollHeight - 40;
                const line = document.createElement('div');
                line.className = `log-line ${entry.level.toLowerCase()}`;
                line.textContent = `${new Date(entry.time).toLocaleString([], { hour12: false })}  ${entry.jobId ? `[${entry.jobId}] ` : ''}${entry.text}`;
                list.appendChild(line);
                while (list.childElementCount > 3000) list.firstChild.remove();
                if (atEnd) list.scrollTop = list.scrollHeight;
            },
            // A new connection sends the last lines again.
        }, { onOpen: () => list.replaceChildren() });
    }

    function setBusy(button, busy, busyText) {
        if (!button) return;
        if (busy) {
            if (button.dataset.originalHtml === undefined) button.dataset.originalHtml = button.innerHTML;
            button.innerHTML = `<span class="spinner"></span><span>${escapeHtml(busyText || '')}</span>`;
            button.disabled = true;
        } else {
            if (button.dataset.originalHtml !== undefined) button.innerHTML = button.dataset.originalHtml;
            delete button.dataset.originalHtml;
            button.disabled = false;
        }
    }

    /* ---------- State ---------- */

    let repos = [];
    let currentRepo = null;
    let shownRelease = '';
    const findRepo = (id) => repos.find((repo) => repo.id === id);
    let rootStatus = { isLinux: false, isRoot: false, requiresPassword: false };
    let passwordResolver = null;

    /* ---------- Tabs ---------- */

    function switchTab(tabName, { updateUrl = true } = {}) {
        if (!$(`${tabName}-panel`)) tabName = 'repositories';
        document.querySelectorAll('.tab').forEach((t) => {
            const active = t.dataset.tab === tabName;
            t.classList.toggle('active', active);
            if (active) t.setAttribute('aria-current', 'page'); else t.removeAttribute('aria-current');
        });
        document.querySelectorAll('.tab-panel').forEach((p) => p.classList.toggle('active', p.id === `${tabName}-panel`));
        // Keeps the tab on reload and lets the back button (or gesture) on phones return to the previous tab.
        if (updateUrl && location.hash !== `#${tabName}`) history.pushState(null, '', `#${tabName}`);
        window.scrollTo({ top: 0 });
        document.dispatchEvent(new CustomEvent('tabchange', { detail: tabName }));
    }

    /* ---------- Repositories ---------- */

    function renderReposTable() {
        const tbody = $('repoTableBody');
        const empty = $('emptyRepos');
        const hasRepos = repos.length > 0;
        tbody.innerHTML = '';
        empty.style.display = hasRepos ? 'none' : 'flex';
        $('repoTableContainer').hidden = !hasRepos;
        $('repoStats').hidden = !hasRepos;

        const states = repos.map(repoState);
        $('statTracked').textContent = String(repos.length);
        $('statUpdates').textContent = String(states.filter((state) => state === 'update').length);
        $('statCurrent').textContent = String(states.filter((state) => state === 'current').length);
        if (!hasRepos) return;

        for (const repo of repos) {
            const tr = document.createElement('tr');
            const state = repoState(repo);
            const assetFallback = repo.assetRule
                ? ((repo.assetRuleMatches || []).length > 1 ? 'Multiple assets match the rule' : 'No asset matches the rule')
                : 'No asset selected';
            tr.className = repo.hasUpdate ? 'has-update' : '';
            tr.innerHTML = `
                <td class="cell-repo">
                    <div class="repo-cell">
                        ${monogram(repo.name || repo.url)}
                        <div class="repo-name">
                            <a class="repo-name-link" href="${escapeHtml(repoLink(repo))}" target="_blank" rel="noopener" title="${escapeHtml(repo.url)}">${repoTitle(repo.name || repo.url)}</a>
                            <span class="path" title="${escapeHtml(repo.downloadPath)}">${icon('folder', 12)}<span>${escapeHtml(repo.downloadPath || '—')}</span></span>
                        </div>
                    </div>
                </td>
                <td class="cell-version" data-label="Version">${versionCell(repo.currentVersion, repo.tag, repo.hasUpdate)}${state === 'skipped' ? ` <span class="tag tag-skipped">${escapeHtml(repo.tag)}</span>` : ''}</td>
                <td class="cell-status" data-label="Status">
                    ${state === 'update' ? '<span class="status status-update">Update available</span>'
                        : state === 'skipped' ? '<span class="status status-skipped">Version skipped</span>'
                        : state === 'current' ? '<span class="status status-ok">Up to date</span>'
                        : '<span class="status status-none">No release</span>'}
                </td>
                <td class="cell-asset" data-label="Asset">${assetCell(selectedAssetName(repo), assetFallback)}</td>
                <td class="cell-actions">
                    <div class="row-actions">
                        <button class="btn ${repo.hasUpdate ? 'btn-primary' : 'btn-secondary'} btn-row" type="button" data-action="update" data-id="${escapeHtml(repo.id)}">${icon('update', 15)}<span>Update</span></button>
                        ${iconButton('details', repo.id, 'Details and settings')}
                        ${iconButton('changelog', repo.id, 'Changelog')}
                        ${iconButton('delete', repo.id, 'Remove', 'btn-icon-danger')}
                    </div>
                </td>`;

            tbody.appendChild(tr);
        }
    }

    /* ---------- Config preview ---------- */

    async function renderConfigPreview() {
        const preview = $('configPreview');
        try {
            preview.textContent = JSON.stringify(repos, null, 2);
        } catch {
            preview.textContent = 'Failed to load configuration';
        }
    }

    /* ---------- Updates ---------- */

    async function checkAllUpdates() {
        const btn = $('checkAllUpdatesBtn');
        setBusy(btn, true, 'Checking...');
        try {
            const job = await runJob({ kind: 'search' });
            const available = repos.filter(hasUpdate).length;
            if (job.state === 'succeeded') createToast(available === 0 ? 'Everything is up to date' : `${available} ${available === 1 ? 'update' : 'updates'} available`, available ? 'info' : 'success');
        } catch (err) {
            createToast(`Check failed: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    const hasUpdate = (repo) => repo.hasUpdate;
    const repoState = (repo) => repo.hasUpdate ? 'update' : repo.isOfferedVersionSkipped ? 'skipped' : repo.tag ? 'current' : 'none';

    function renderUpdatesTable() {
        const tbody = $('updatesTableBody');
        const empty = $('emptyUpdates');
        const available = repos.filter(hasUpdate);
        tbody.innerHTML = '';
        empty.style.display = available.length === 0 ? 'flex' : 'none';
        $('updatesTableContainer').hidden = available.length === 0;
        if (available.length === 0) return;

        for (const repo of available) {
            const tr = document.createElement('tr');
            tr.className = 'has-update';
            tr.innerHTML = `
                <td class="cell-repo">
                    <div class="repo-cell">
                        ${monogram(repo.name)}
                        <div class="repo-name">
                            <a class="repo-name-link" href="${escapeHtml(repoLink(repo))}" target="_blank" rel="noopener">${repoTitle(repo.name)}</a>
                        </div>
                    </div>
                </td>
                <td class="cell-version" data-label="Version">${versionCell(repo.currentVersion || repo.currentInstallTag, repo.tag, true)}</td>
                <td class="cell-asset" data-label="Asset">${assetCell(selectedAssetName(repo), 'No asset selected')}</td>
                <td class="cell-actions">
                    <div class="row-actions">
                        <button class="btn btn-success btn-row" type="button" data-action="update" data-id="${escapeHtml(repo.id)}">${icon('update', 15)}<span>Update</span></button>
                        ${iconButton('changelog', repo.id, 'Changelog')}
                    </div>
                </td>`;
            tbody.appendChild(tr);
        }
    }

    /* ---------- Root password ---------- */

    function requestRootPassword() {
        const input = $('rootPasswordInput');
        const error = $('passwordError');
        input.value = '';
        error.style.display = 'none';
        error.textContent = '';
        $('modalOverlay').classList.add('visible');
        $('passwordModal').classList.add('open');
        input.focus();

        return new Promise((resolve) => {
            passwordResolver = resolve;
        });
    }

    function settlePassword(value) {
        if (!passwordResolver) return;
        const resolve = passwordResolver;
        passwordResolver = null;
        hideModal('passwordModal');
        resolve(value);
    }

    async function getRootPasswordIfNeeded() {
        try {
            rootStatus = await apiRequest('updates/rootstatus');
        } catch { /* keep last known status */ }

        if (!rootStatus?.requiresPassword) return { needed: false, password: null };

        const password = await requestRootPassword();
        return { needed: true, password };
    }

    function submitPassword() {
        const input = $('rootPasswordInput');
        const value = input.value;
        if (!value) {
            const error = $('passwordError');
            error.textContent = 'Please enter your password.';
            error.style.display = 'block';
            input.focus();
            return;
        }
        settlePassword(value);
    }

    /* ---------- Update ---------- */

    // A skipped version is only installed if the user confirms it. Returns what to add to the job, or null to stop.
    function confirmSkipped(tag, isSkipped) {
        if (!isSkipped) return {};
        return confirmDialog(`${tag} is marked as skipped. Install it anyway?`) ? { allowSkipped: true } : null;
    }

    // Without IDs, all repositories that are not excluded.
    async function installRepos(request, done) {
        const { needed, password } = await getRootPasswordIfNeeded();
        if (needed && password === null) return false;
        try {
            const job = await runJob({ ...request, password });
            if (job.state !== 'succeeded') return false;
            const count = job.results.filter((result) => result.status === 'Succeeded').length;
            // A message tells why a repository was left out, such as a skipped version.
            const reason = job.results.find((result) => result.status === 'Skipped' && result.message)?.message;
            if (count === 0 && reason) createToast(`Nothing was installed. ${reason}`, 'info');
            else createToast(count > 0 ? done : 'Everything is up to date', 'success');
            return true;
        } catch (err) {
            createToast(err.message, 'error');
            return false;
        }
    }

    /* ---------- Add repo modal ---------- */

    function openAddRepoModal() {
        $('repoUrl').value = '';
        $('repoProvider').value = '';
        $('repoOwner').value = '';
        $('repoName').value = '';
        $('repoServer').value = '';
        showModal('addRepoModal');
        $('repoUrl').focus();
    }

    function closeAddRepoModal() {
        hideModal('addRepoModal');
    }

    async function submitAddRepo() {
        const method = document.querySelector('input[name="addMethod"]:checked').value;
        const btn = $('confirmAddRepo');
        setBusy(btn, true, 'Adding...');
        try {
            const provider = $('repoProvider').value || null;
            let repo;
            if (method === 'name') {
                const owner = $('repoOwner').value.trim();
                const name = $('repoName').value.trim();
                if (!owner || !name) throw new Error('Owner and repository name are required');
                repo = await apiRequest('repositories/by-name', { method: 'POST', body: { publisherName: owner, repoName: name, provider, server: $('repoServer').value.trim() || null } });
            } else {
                const url = $('repoUrl').value.trim();
                if (!url) throw new Error('A repository URL is required');
                repo = await apiRequest('repositories', { method: 'POST', body: { repoUrl: url, provider } });
            }
            createToast(`Added repository: ${repo.name}`, 'success');
            closeAddRepoModal();
            switchTab('repositories');
        } catch (err) {
            createToast(`Failed to add repository: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    /* ---------- Details modal ---------- */

    function openRepoDetails(repo) {
        currentRepo = repo;
        $('repoDetailsTitle').textContent = repo.name || repo.url;

        const body = $('repoDetailsBody');

        body.innerHTML = `
            <div>
                <div class="detail-section-title">Repository</div>
                <p class="repo-desc">${escapeHtml(repo.description || 'No description available')}</p>
                <p class="repo-desc">
                    <a href="${escapeHtml(repoLink(repo))}" target="_blank" rel="noopener" style="color:var(--accent)">View on ${escapeHtml(repo.provider)}</a>
                    ${repo.releaseDate ? ` · Released ${escapeHtml(repo.releaseDate.replace('T', ' ').replace('Z', ''))}` : ''}
                </p>
            </div>

            <div>
                <div class="detail-section-title">Version</div>
                <div class="version-list" id="detailVersions"></div>
                <div class="field-row">
                    <span style="color:var(--text-muted); font-size:13px">Target release tag</span>
                    <select id="detailTargetTag" style="max-width:60%"></select>
                </div>
                <div class="field-row">
                    <label for="detailReleaseChannel">Release channel</label>
                    <select id="detailReleaseChannel">
                        <option value="stable" ${!repo.includePrereleases ? 'selected' : ''}>Stable releases only</option>
                        <option value="prerelease" ${repo.includePrereleases ? 'selected' : ''}>Stable releases and pre-releases</option>
                    </select>
                </div>
                <p class="hint">An explicit tag overrides the channel. Save and check to refresh; installation requires Update.</p>
                <div class="field-row" style="margin-top:10px">
                    <span style="color:var(--text-muted); font-size:13px">Asset to download</span>
                    <select id="detailAssetIndex" style="max-width:60%"></select>
                </div>
                <div class="form-group" style="margin-top:12px">
                    <div class="field-row">
                        <label for="detailAssetRule">Asset rule</label>
                        <button type="button" id="detailResetAssetRule" class="btn btn-secondary btn-small"
                                title="Restore the default asset rule for this server">Reset to default</button>
                    </div>
                    <textarea id="detailAssetRule" rows="3" placeholder="*linux*x64*.AppImage">${escapeHtml(repo.assetRule || '')}</textarea>
                    <p class="hint">Separate case-sensitive globs with spaces or newlines: * matches any text, ? one character, {x64,amd64} either alias. Prefix a pattern with ! to exclude assets. Every inclusion must match; exclusions always win. At least one inclusion is required. Clear to select a file manually.</p>
                    <p id="detailAssetRuleStatus" class="repo-desc" role="status" aria-live="polite">${escapeHtml(repo.assetSelectionStatus)}</p>
                    <ul id="detailAssetRuleMatches"></ul>
                </div>
            </div>

            <div>
                <div class="detail-section-title">Download Settings</div>
                <label class="checkbox-label field-row" style="justify-content:space-between">
                    <span>Save file anyway</span>
                    <span class="switch"><input type="checkbox" id="detailSaveAnyway" ${repo.saveFileAnyway ? 'checked' : ''}><span class="slider"></span></span>
                </label>
                <label class="checkbox-label field-row" style="justify-content:space-between; margin-top:12px">
                    <span>Auto-extract</span>
                    <span class="switch"><input type="checkbox" id="detailAutoExtract" ${repo.autoExtract ? 'checked' : ''}><span class="slider"></span></span>
                </label>
                <p class="hint">Auto-extract saves a repository folder inside Download Location. The archive file is not kept.</p>
                <div class="form-group" style="margin-top:12px">
                    <label for="detailDownloadPath">Download location</label>
                    <input type="text" id="detailDownloadPath" value="${escapeHtml(repo.downloadPath || '')}">
                </div>
                <div class="form-group" style="margin-top:12px">
                    <label for="detailNewFileName">Rename file (leave empty to keep original name)</label>
                    <input type="text" id="detailNewFileName" placeholder="new-filename.ext" value="${escapeHtml(repo.newFileName || '')}">
                </div>
                <label class="checkbox-label field-row" style="justify-content:space-between; margin-top:12px">
                    <span>Exclude from Update All</span>
                    <span class="switch"><input type="checkbox" id="detailExcluded" ${repo.excludedFromDownloadAll ? 'checked' : ''}><span class="slider"></span></span>
                </label>
            </div>`;

        showVersions(repo, repo.targetTag);
        showAssets(repo);
        shownRelease = describeRelease(repo);

        const ruleInput = $('detailAssetRule');
        const assetSelect = $('detailAssetIndex');
        const status = $('detailAssetRuleStatus');
        const matchesList = $('detailAssetRuleMatches');
        let previewVersion = 0;
        let previewTimer;
        const showMatches = (matches) => {
            matchesList.replaceChildren(...matches.map(name => {
                const item = document.createElement('li');
                item.textContent = name;
                return item;
            }));
        };
        assetSelect.disabled = ruleInput.value.length > 0;
        showMatches(repo.assetRuleMatches || []);
        ruleInput.addEventListener('input', () => {
            const version = ++previewVersion;
            clearTimeout(previewTimer);
            assetSelect.disabled = ruleInput.value.length > 0;
            if (!assetSelect.disabled) {
                // Restore the saved manual index when the rule is cleared.
                assetSelect.value = String(repo.savedDownloadAssetIndex);
                status.textContent = 'Select a file manually, or enter an asset rule.';
                showMatches([]);
                return;
            }
            status.textContent = 'Checking rule…';
            previewTimer = setTimeout(async () => {
                try {
                    const preview = await apiRequest(`repositories/${encodeURIComponent(repo.id)}/asset-rule-preview`, {
                        body: { assetRule: ruleInput.value },
                    });
                    if (version !== previewVersion || !ruleInput.isConnected) return;
                    status.textContent = preview.status;
                    showMatches(preview.matches);
                } catch (err) {
                    if (version === previewVersion && ruleInput.isConnected) status.textContent = `Preview unavailable: ${err.message}`;
                }
            }, 180);
        });
        $('detailResetAssetRule').addEventListener('click', () => {
            ruleInput.value = repo.defaultAssetRule;
            ruleInput.dispatchEvent(new Event('input'));
        });
        showModal('repoDetailsModal');
    }

    // Installed, offered and skipped versions, each with its own label. The selected target may not be saved yet.
    function showVersions(repo, selectedTag) {
        const installed = repo.currentVersion;
        const skipped = repo.skippedTags;
        const mark = (tag) => tag === installed ? ' (installed)' : skipped.includes(tag) ? ' (skipped)' : '';
        $('detailTargetTag').innerHTML = repo.tags.map((tag) => `<option value="${escapeHtml(tag)}">${escapeHtml(tag + mark(tag))}</option>`).join('');
        $('detailTargetTag').value = selectedTag;

        const row = (label, content, button = '') => `<div class="version-row"><span class="version-label">${label}</span><span class="version-value">${content}</span>${button}</div>`;
        const offered = repo.isOfferedVersionSkipped
            ? `<span class="tag tag-skipped">${escapeHtml(repo.tag)}</span> <span class="muted-text">Marked as skipped. It is only installed if you confirm it.</span>`
            : repo.tag ? `<span class="tag ${repo.hasUpdate ? 'tag-update' : 'tag-current'}">${escapeHtml(repo.tag)}</span>${repo.hasUpdate ? '' : ' <span class="muted-text">Already installed</span>'}`
            : `<span class="muted-text">${escapeHtml(repo.releaseStatus || 'No release')}</span>`;
        $('detailVersions').innerHTML = row('Installed', installed ? `<span class="tag tag-current">${escapeHtml(installed)}</span>` : '<span class="muted-text">No version</span>')
            + row('Offered', offered, repo.hasUpdate ? `<button class="btn btn-secondary btn-small" type="button" data-skip="${escapeHtml(repo.tag)}" title="Do not offer this version any more">${icon('skip', 14)}<span>Skip this version</span></button>` : '')
            + skipped.map((tag) => row('Skipped', `<span class="tag tag-skipped">${escapeHtml(tag)}</span>${tag === installed ? ' <span class="muted-text">Installed anyway</span>' : ''}`,
                `<button class="btn btn-secondary btn-small" type="button" data-unskip="${escapeHtml(tag)}" title="Offer ${escapeHtml(tag)} again">Allow again</button>`)).join('');
    }

    function showAssets(repo) {
        $('detailAssetIndex').innerHTML = '<option value="-1">— select an asset —</option>'
            + repo.assetNames.map((name, index) => `<option value="${index}">${escapeHtml(name)}</option>`).join('');
        $('detailAssetIndex').value = String(repo.downloadAssetIndex);
    }

    const describeRelease = (repo) => JSON.stringify([repo.tag, repo.tags, repo.currentVersion, repo.skippedTags, repo.releaseStatus, repo.assetNames]);

    // Skipping a version offers another one while the dialog is open. Everything entered in it is kept, except a
    // selected file: the other release has its own.
    function refreshRepoDetails(repo) {
        if (describeRelease(repo) === shownRelease) return;
        shownRelease = describeRelease(repo);
        showVersions(repo, $('detailTargetTag').value);
        if (JSON.stringify(repo.assetNames) === JSON.stringify(currentRepo.assetNames)) return;
        const { assetNames, downloadAssetIndex, savedDownloadAssetIndex } = repo;
        Object.assign(currentRepo, { assetNames, downloadAssetIndex, savedDownloadAssetIndex });
        showAssets(currentRepo);
        $('detailAssetRule').dispatchEvent(new Event('input'));
    }

    async function changeSkipped(button) {
        const { skip, unskip } = button.dataset;
        button.disabled = true;
        try {
            await apiRequest(`repositories/${encodeURIComponent(currentRepo.id)}`, { method: 'PATCH', body: skip ? { skipTag: skip } : { unskipTag: unskip } });
            createToast(skip ? `${skip} will not be offered any more` : `${unskip} can be offered again`, 'success');
        } catch (err) {
            button.disabled = false;
            createToast(err.message, 'error');
        }
    }

    // Only what was changed here, so that a change made elsewhere meanwhile is kept.
    function collectRepoChanges(repo) {
        const rule = $('detailAssetRule').value;
        const values = {
            downloadPath: $('detailDownloadPath').value,
            targetTag: $('detailTargetTag').value || repo.targetTag,
            includePrereleases: $('detailReleaseChannel').value === 'prerelease',
            assetRule: rule,
            saveFileAnyway: $('detailSaveAnyway').checked,
            autoExtract: $('detailAutoExtract').checked,
            newFileName: $('detailNewFileName').value,
            excludedFromDownloadAll: $('detailExcluded').checked,
        };
        const changes = Object.fromEntries(Object.entries(values).filter(([name, value]) => value !== repo[name]));
        const index = parseInt($('detailAssetIndex').value, 10);
        // Another version or channel has other files, so the position means nothing there.
        const otherRelease = 'targetTag' in changes || 'includePrereleases' in changes;
        if (rule.length === 0 && index >= 0 && !otherRelease && ('assetRule' in changes || index !== repo.downloadAssetIndex)) changes.downloadAssetIndex = index;
        return changes;
    }

    async function saveRepoChanges(repo) {
        const changes = collectRepoChanges(repo);
        if (Object.keys(changes).length > 0) await apiRequest(`repositories/${encodeURIComponent(repo.id)}`, { method: 'PATCH', body: changes });
    }

    async function saveRepoDetails() {
        if (!currentRepo) return;
        const repo = currentRepo;
        const btn = $('saveRepoDetails');
        setBusy(btn, true, 'Saving...');
        try {
            await saveRepoChanges(repo);
            createToast('Repository updated', 'success');
            hideModal('repoDetailsModal');
        } catch (err) {
            createToast(`Failed to update repository: ${err.message}`, 'error');
            return;
        } finally {
            setBusy(btn, false);
        }
        try {
            await runJob({ kind: 'search', repoUrls: [repo.id] });
        } catch (err) {
            createToast(`Check failed: ${err.message}`, 'error');
        }
    }

    async function reinstallRepo() {
        if (!currentRepo) return;
        const repo = currentRepo;
        const { tag, isOfferedVersionSkipped, skippedTags, currentVersion } = findRepo(repo.id);
        const { targetTag = repo.targetTag, includePrereleases } = collectRepoChanges(repo);
        // Another version or channel is looked up first. Which one "latest" then means is not known yet.
        const isOtherRelease = targetTag !== repo.targetTag || (targetTag === 'latest' && includePrereleases !== undefined);
        const confirmed = isOtherRelease ? confirmSkipped(targetTag, targetTag !== currentVersion && skippedTags.includes(targetTag))
            : confirmSkipped(tag, isOfferedVersionSkipped);
        if (!confirmed) return;
        // A check would replace a skipped newest version, which was just confirmed, by an older one.
        const checkFirst = isOtherRelease || targetTag !== 'latest' || !confirmed.allowSkipped;
        const btn = $('reinstallRepo');
        setBusy(btn, true, 'Reinstalling...');
        try {
            await saveRepoChanges(repo);
            if (await installRepos({ kind: 'reinstall', repoUrls: [repo.id], checkFirst, ...confirmed }, `Reinstalled ${repo.name || repo.url}`)) hideModal('repoDetailsModal');
        } catch (err) {
            createToast(`Failed to update repository: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    async function reinstallAllRepos() {
        if (repos.length === 0) {
            createToast('No repositories to reinstall', 'info');
            return;
        }
        if (!confirmDialog(`Re-download and reinstall all ${repos.length} repositories?`)) return;
        const btn = $('reinstallAllBtn');
        setBusy(btn, true, 'Reinstalling...');
        try {
            await installRepos({ kind: 'reinstall', checkFirst: true, skipExcluded: false }, 'Reinstall complete');
        } finally {
            setBusy(btn, false);
        }
    }

    /* ---------- Changelog modal ---------- */

    function openChangelog(repo) {
        $('changelogTitle').textContent = `Changelog — ${repo.name || repo.url}`;
        Changelog.render($('changelogContent'), repo.latestChangelog, repoLink(repo), repo.provider);
        showModal('changelogModal');
        document.querySelector('#changelogModal .modal-body').scrollTo(0, 0);
    }

    /* ---------- Config tab ---------- */

    // Fetched rather than opened as a link, so that a failure shows its reason.
    async function exportConfig() {
        const btn = $('exportConfigBtn');
        setBusy(btn, true, 'Exporting...');
        try {
            const res = await fetch('/api/config/download');
            if (res.status === 401) { window.location.replace('/login.html'); return; }
            if (!res.ok) throw new Error((await res.json().catch(() => null))?.error || `Request failed (${res.status})`);
            const link = document.createElement('a');
            link.href = URL.createObjectURL(await res.blob());
            link.download = 'github-downloader-config.zip';
            link.click();
            setTimeout(() => URL.revokeObjectURL(link.href), 60000);
        } catch (err) {
            createToast(`Export failed: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    async function importConfig() {
        const file = $('importFile').files[0];
        if (!file) {
            createToast('Choose a file first', 'error');
            return;
        }
        if (!confirmDialog(`Replace the current configuration with "${file.name}"?`)) return;
        const btn = $('importConfigBtn');
        setBusy(btn, true, 'Importing...');
        try {
            const result = await apiRequest(`config/upload?name=${encodeURIComponent(file.name)}`, { file });
            createToast(result?.message || 'Configuration imported', 'success');
            $('importFile').value = '';
            switchTab('repositories');
        } catch (err) {
            createToast(`Import failed: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    /* ---------- Settings tab ---------- */

    function describeCrashReports(status) {
        const where = status.customServer ? 'your Crashdesk server' : 'the built-in Crashdesk server';
        if (!status.server && status.level && status.level !== 'off') return 'Nothing is sent: enter a Crashdesk server.';
        switch (status.level) {
            case 'crashes': return `Crash reports are sent to ${where}.`;
            case 'crashesAndLogs': return `Crash reports and logs are sent to ${where}.`;
            case 'off': return 'Nothing is sent.';
            default: return 'Nothing is sent until you choose.';
        }
    }

    function showCrashReports(status) {
        $('crashReportsDetails').textContent = status.details;
        $('crashReportsModalDetails').textContent = status.details;
        $('crashReportsTitle').textContent = status.question;
        $('crashReportsLevel').value = status.level || 'off';
        $('crashReportsServer').value = status.customServer || '';
        $('crashReportsStatus').textContent = describeCrashReports(status);
        document.querySelectorAll('[data-privacy-notice]').forEach((link) => { link.href = status.privacyNotice; });
        $('installationId').hidden = !status.installId;
        $('installationId').textContent = `Installation ID (logs carry it): ${status.installId}`;
    }

    async function loadCrashReports() {
        try {
            const status = await apiRequest('settings/crash-reports');
            showCrashReports(status);
            // Asked once; dismissing the dialog without choosing asks again on the next visit.
            if (status.level === null) showModal('crashReportsModal');
        } catch { /* keep defaults */ }
    }

    async function setCrashReports(level, customServer) {
        try {
            await apiRequest('settings/crash-reports', { method: 'PUT', body: { level, customServer: customServer || null } });
            const status = await apiRequest('settings/crash-reports');
            showCrashReports(status);
            createToast(describeCrashReports(status), 'success');
        } catch (err) {
            createToast(`Failed to save: ${err.message}`, 'error');
        }
    }

    async function loadTokens() {
        let tokens;
        try {
            tokens = await apiRequest('settings/pat');
        } catch { return; /* keep the shown list */ }
        const saved = [...(tokens.hasPat ? [{ name: 'GitHub', address: '' }] : []),
            ...(tokens.servers || []).map(({ provider, address }) => ({ name: `${provider} (${address.replace(/^https:\/\//, '')})`, address }))];
        $('savedTokens').hidden = saved.length === 0;
        $('savedTokenList').innerHTML = saved.map(({ name, address }) => `<div class="info-item"><span>${escapeHtml(name)}</span>`
            + `<button class="btn btn-danger btn-small" type="button" data-server="${escapeHtml(address)}" aria-label="Remove the token for ${escapeHtml(name)}">Remove</button></div>`).join('');
    }

    async function savePat() {
        const pat = $('patInput').value.trim();
        const server = $('patServer').value.trim();
        const provider = $('patProvider').value;
        if (!pat) {
            createToast('Please enter a personal access token', 'error');
            return;
        }
        if (provider && !server) {
            // Otherwise the token would be sent to GitHub.
            createToast(`Enter the address of the ${provider} server`, 'error');
            $('patServer').focus();
            return;
        }
        const btn = $('savePatBtn');
        setBusy(btn, true, 'Saving...');
        try {
            await apiRequest('settings/pat', { method: 'POST', body: { pat, server: server || null, provider: provider || null } });
            $('patInput').value = '';
            $('patServer').value = '';
            $('patProvider').value = '';
            await loadTokens();
            createToast('Personal access token saved', 'success');
        } catch (err) {
            createToast(`Failed to save token: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    async function removePat(btn) {
        const server = btn.dataset.server;
        setBusy(btn, true, 'Removing...');
        try {
            await apiRequest(`settings/pat${server ? `?server=${encodeURIComponent(server)}` : ''}`, { method: 'DELETE' });
            createToast('Personal access token removed', 'info');
        } catch (err) {
            createToast(`Failed to remove token: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
            await loadTokens();
        }
    }

    async function clearAllData() {
        if (!confirmDialog('This will remove all tracked repositories and cached files. This action is irreversible. Continue?')) return;
        const btn = $('clearAllDataBtn');
        setBusy(btn, true, 'Clearing...');
        try {
            const result = await apiRequest('settings/clear-data', { method: 'POST' });
            createToast(result?.message || 'All data cleared', 'success');
            await loadCrashReports();
        } catch (err) {
            createToast(`Failed to clear data: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    /* ---------- Modal helpers ---------- */

    function showModal(id) {
        const overlay = $('modalOverlay');
        overlay.classList.add('visible');
        document.querySelectorAll('.modal').forEach(m => m.classList.remove('open'));
        $(id).classList.add('open');
    }

    function hideModal(id) {
        const overlay = $('modalOverlay');
        $(id).classList.remove('open');
        if (!document.querySelector('.modal.open')) overlay.classList.remove('visible');
    }

    function closeModals() {
        // The job waits for this answer, so it cannot simply be put aside.
        if (openPrompt) return;
        if (passwordResolver) settlePassword(null);
        if (logConnection) closeLog();
        document.querySelectorAll('.modal').forEach(m => m.classList.remove('open'));
        $('modalOverlay').classList.remove('visible');
    }

    /* ---------- Event delegation ---------- */

    function handleRowAction(action, id) {
        const repo = findRepo(id);
        if (!repo) return;
        switch (action) {
            case 'details': {
                openRepoDetails(repo);
                break;
            }
            case 'changelog': {
                openChangelog(repo);
                break;
            }
            case 'update': {
                const confirmed = confirmSkipped(repo.tag, repo.isOfferedVersionSkipped);
                if (confirmed) installRepos({ kind: 'update', repoUrls: [id], ...confirmed }, `Updated ${repo.name || repo.url}`);
                break;
            }
            case 'delete': {
                deleteRepo(repo);
                break;
            }
            default:
                break;
        }
    }

    async function deleteRepo(repo) {
        if (!confirmDialog(`Remove "${repo.name || repo.url}" from tracking?`)) return;
        try {
            await apiRequest(`repositories/${encodeURIComponent(repo.id)}`, { method: 'DELETE' });
            createToast('Repository removed', 'success');
        } catch (err) {
            createToast(`Failed to remove repository: ${err.message}`, 'error');
        }
    }

    /* ---------- Initialization ---------- */

    function bindEvents() {
        document.querySelectorAll('.tab').forEach((tab) => {
            tab.addEventListener('click', () => switchTab(tab.dataset.tab));
        });

        $('addRepoBtn').addEventListener('click', openAddRepoModal);
        $('addFirstRepoBtn').addEventListener('click', openAddRepoModal);
        $('closeAddRepoModal').addEventListener('click', closeAddRepoModal);
        $('cancelAddRepo').addEventListener('click', closeAddRepoModal);
        $('confirmAddRepo').addEventListener('click', submitAddRepo);

        document.querySelectorAll('input[name="addMethod"]').forEach((radio) => {
            radio.addEventListener('change', () => {
                const urlMethod = radio.value === 'url';
                $('urlMethodGroup').style.display = urlMethod ? 'flex' : 'none';
                $('nameMethodGroup').style.display = urlMethod ? 'none' : 'flex';
            });
        });

        $('repoTableBody').addEventListener('click', (e) => {
            const btn = e.target.closest('[data-action]');
            if (!btn) return;
            handleRowAction(btn.dataset.action, btn.dataset.id);
        });

        $('updatesTableBody').addEventListener('click', (e) => {
            const btn = e.target.closest('[data-action]');
            if (!btn) return;
            handleRowAction(btn.dataset.action, btn.dataset.id);
        });

        $('checkAllUpdatesBtn').addEventListener('click', checkAllUpdates);
        $('updateAllBtn').addEventListener('click', () => {
            if (repos.length === 0) {
                createToast('No repositories to update', 'info');
                return;
            }
            installRepos({ kind: 'update' }, 'Update complete');
        });

        $('closeRepoDetailsModal').addEventListener('click', () => hideModal('repoDetailsModal'));
        $('closeRepoDetails').addEventListener('click', () => hideModal('repoDetailsModal'));
        $('saveRepoDetails').addEventListener('click', saveRepoDetails);
        $('reinstallRepo').addEventListener('click', reinstallRepo);
        $('repoDetailsBody').addEventListener('click', (e) => {
            const btn = e.target.closest('[data-skip], [data-unskip]');
            if (btn) changeSkipped(btn);
        });

        $('closeChangelogModal').addEventListener('click', () => hideModal('changelogModal'));
        $('closeChangelog').addEventListener('click', () => hideModal('changelogModal'));

        $('confirmPassword').addEventListener('click', submitPassword);
        $('cancelPassword').addEventListener('click', () => settlePassword(null));
        $('closePasswordModal').addEventListener('click', () => settlePassword(null));
        $('rootPasswordInput').addEventListener('keydown', (e) => {
            if (e.key === 'Enter') {
                e.preventDefault();
                submitPassword();
            }
        });

        $('exportConfigBtn').addEventListener('click', exportConfig);
        $('importConfigBtn').addEventListener('click', importConfig);

        $('savePatBtn').addEventListener('click', savePat);
        $('savedTokenList').addEventListener('click', (e) => {
            const btn = e.target.closest('[data-server]');
            if (btn) removePat(btn);
        });
        $('togglePatVisibility').addEventListener('click', () => {
            const input = $('patInput');
            input.type = input.type === 'password' ? 'text' : 'password';
        });
        $('reinstallAllBtn').addEventListener('click', reinstallAllRepos);
        $('saveCrashReportsBtn').addEventListener('click', async () => {
            const btn = $('saveCrashReportsBtn');
            setBusy(btn, true, 'Saving...');
            try {
                await setCrashReports($('crashReportsLevel').value, $('crashReportsServer').value.trim());
            } finally {
                setBusy(btn, false);
            }
        });
        document.querySelectorAll('[data-crash-level]').forEach((button) => {
            button.addEventListener('click', () => {
                hideModal('crashReportsModal');
                setCrashReports(button.dataset.crashLevel, $('crashReportsServer').value.trim());
            });
        });
        $('clearAllDataBtn').addEventListener('click', clearAllData);

        $('settingAutoCheck').addEventListener('change', (e) => { e.target.blur(); changeSetting('autoCheckForUpdates', e.target.checked); });
        $('settingInterval').addEventListener('change', (e) => { e.target.blur(); changeSetting('checkForUpdatesInterval', parseInt(e.target.value, 10) || settings.checkForUpdatesInterval); });
        $('settingLogsToKeep').addEventListener('change', (e) => { e.target.blur(); changeSetting('logsToKeep', Number.isNaN(parseInt(e.target.value, 10)) ? settings.logsToKeep : parseInt(e.target.value, 10)); });
        $('settingDownloadPath').addEventListener('change', (e) => { e.target.blur(); changeSetting('globalDownloadPath', e.target.value.trim()); });
        $('settingAssetRule').addEventListener('change', (e) => { e.target.blur(); changeSetting('defaultAssetRule', e.target.value); });
        $('saveWebBtn').addEventListener('click', saveWebAccess);
        $('turnOffWebBtn').addEventListener('click', turnOffWeb);
        $('showLogBtn').addEventListener('click', () => openLog(null));
        $('closeLogModal').addEventListener('click', closeLog);
        $('logLevel').addEventListener('change', followLog);
        $('logJob').addEventListener('input', () => { clearTimeout(logTimer); logTimer = setTimeout(followLog, 400); });
        $('promptChoice').addEventListener('change', updatePromptPath);
        $('confirmPrompt').addEventListener('click', () => answerPrompt($('promptChoice').value || $('promptPath').value.trim()));
        $('cancelPrompt').addEventListener('click', () => answerPrompt(null));

        $('modalOverlay').addEventListener('click', closeModals);

        document.addEventListener('keydown', (e) => {
            if (e.key === 'Escape') closeModals();
        });

        $('patInput').addEventListener('input', () => {
            $('savePatBtn').disabled = $('patInput').value.trim().length === 0;
        });
    }

    async function initLogin() {
        $('logoutBtn').addEventListener('click', async () => {
            try {
                await fetch('/api/auth/logout', { method: 'POST' });
            } finally {
                window.location.replace('/login.html');
            }
        });
        try {
            const me = await apiRequest('auth/me');
            const userName = me?.userName ?? '';
            $('currentUser').textContent = userName;
            $('userAvatar').textContent = userName.charAt(0).toUpperCase();
        } catch { /* apiRequest already redirects to the login page */ }
    }

    async function init() {
        initActivity();
        bindEvents();
        switchTab(location.hash.slice(1) || 'repositories', { updateUrl: false });
        window.addEventListener('popstate', () => switchTab(location.hash.slice(1) || 'repositories', { updateUrl: false }));
        await initLogin();
        connectEvents();
        await loadCrashReports();
        await loadTokens();
    }

    document.addEventListener('DOMContentLoaded', init);
})();
