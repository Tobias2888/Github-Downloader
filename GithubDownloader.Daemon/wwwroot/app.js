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

    async function apiRequest(path, { method, body } = {}) {
        if (method === undefined) method = body !== undefined ? 'POST' : 'GET';
        const options = { method, headers: {} };
        if (body !== undefined) {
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
        setTimeout(() => {
            toast.style.opacity = '0';
            toast.style.transition = 'opacity 0.3s ease';
            setTimeout(() => toast.remove(), 300);
        }, 3500);
    }

    const ICONS = {
        details: '<line x1="4" y1="21" x2="4" y2="14"/><line x1="4" y1="10" x2="4" y2="3"/><line x1="12" y1="21" x2="12" y2="12"/><line x1="12" y1="8" x2="12" y2="3"/><line x1="20" y1="21" x2="20" y2="16"/><line x1="20" y1="12" x2="20" y2="3"/><line x1="1" y1="14" x2="7" y2="14"/><line x1="9" y1="8" x2="15" y2="8"/><line x1="17" y1="16" x2="23" y2="16"/>',
        changelog: '<path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/><line x1="16" y1="13" x2="8" y2="13"/><line x1="16" y1="17" x2="8" y2="17"/>',
        delete: '<polyline points="3 6 5 6 21 6"/><path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6m3 0V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2"/>',
        update: '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/>',
        folder: '<path d="M22 19a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h5l2 3h9a2 2 0 0 1 2 2z"/>',
        arrow: '<line x1="5" y1="12" x2="19" y2="12"/><polyline points="12 5 19 12 12 19"/>',
    };

    function icon(name, size = 16) {
        return `<svg width="${size}" height="${size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${ICONS[name]}</svg>`;
    }

    function iconButton(action, url, label, extraClass = '') {
        return `<button class="btn-icon ${extraClass}" type="button" data-action="${action}" data-url="${escapeHtml(url)}" title="${label}" aria-label="${label}">${icon(action)}</button>`;
    }

    // A stable color per repository owner, for the monogram next to its name.
    function monogram(name) {
        const text = String(name || '?');
        let hash = 0;
        for (const char of text.split('/')[0]) hash = (hash * 31 + char.charCodeAt(0)) >>> 0;
        return `<span class="monogram" style="--hue:${hash % 360}" aria-hidden="true">${escapeHtml(text.replace(/^.*\//, '').charAt(0).toUpperCase() || '?')}</span>`;
    }

    function repoTitle(name) {
        const [owner, ...rest] = String(name || '').split('/');
        if (rest.length === 0) return `<span class="repo-title">${escapeHtml(owner)}</span>`;
        return `<span class="repo-owner">${escapeHtml(owner)}/</span><span class="repo-title">${escapeHtml(rest.join('/'))}</span>`;
    }

    function versionCell(current, latest, hasUpdate) {
        const from = current || '—';
        if (!hasUpdate || !latest || latest === current) return `<span class="tag tag-current">${escapeHtml(latest || from)}</span>`;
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

    function repoGithubLink(repo) {
        if (repo.gitHubLink) return repo.gitHubLink;
        return `https://github.com/${repo.name || ''}`;
    }

    function repoBaseUrl(url) {
        return (url || '')
            .replace('api.github.com/repos/', 'github.com/')
            .replace(/\/releases\/latest\/?$/, '');
    }

    function selectedAssetName(source) {
        const names = source?.assetNames || [];
        if (names.length === 0) return '';
        const index = Number.isInteger(source.downloadAssetIndex) ? source.downloadAssetIndex : -1;
        return index >= 0 && index < names.length ? names[index] : '';
    }

    /* ---------- Activity / progress ---------- */

    const activity = {
        panel: null, logs: null, bar: null, title: null, status: null,
        count: null, percent: null, spinner: null, headerSpinner: null, pill: null, pillText: null,
        pollTimer: null, runningCount: 0, ownsPolling: false,
    };

    function initActivity() {
        activity.panel = $('activityPanel');
        activity.logs = $('activityLogs');
        activity.bar = $('activityBar');
        activity.title = $('activityTitle');
        activity.status = $('activityStatus');
        activity.count = $('activityCount');
        activity.percent = $('activityPercent');
        activity.spinner = $('activitySpinner');
        activity.headerSpinner = $('headerSpinner');
        activity.pill = $('activityReopen');
        activity.pillText = $('activityPillText');

        $('activityClose').addEventListener('click', () => {
            activity.panel.classList.remove('visible');
            updateActivityPill();
        });
        $('activityToggle').addEventListener('click', () => {
            activity.panel.classList.toggle('collapsed');
        });
        if (activity.pill) {
            activity.pill.addEventListener('click', () => {
                activity.panel.classList.remove('collapsed');
                activity.panel.classList.add('visible');
                updateActivityPill();
            });
        }
    }

    function updateActivityPill() {
        if (!activity.pill) return;
        const running = activity.runningCount > 0;
        const visible = activity.panel.classList.contains('visible');
        activity.pill.hidden = !(running && !visible);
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
    }

    function renderActivityLogs(logs) {
        const existing = activity.logs.childElementCount;
        if (logs.length < existing) {
            activity.logs.innerHTML = '';
            logs.forEach(appendActivityLog);
            return;
        }
        for (let i = existing; i < logs.length; i++) appendActivityLog(logs[i]);
        if (logs.length > existing) activity.logs.scrollTop = activity.logs.scrollHeight;
    }

    function setActivityState(state) {
        if (!state) return;
        if (state.title) activity.title.textContent = state.title;
        activity.status.textContent = state.status || '';
        $('activityTransfer').textContent = state.transfer?.displayText || '';
        activity.count.textContent = state.totalItems > 0
            ? `${state.completedItems} / ${state.totalItems}`
            : '';

        if (activity.percent) {
            activity.percent.textContent = (!state.indeterminate && state.percent != null)
                ? `${Math.round(state.percent)}%`
                : '';
        }

        if (!state.indeterminate && state.percent != null) {
            activity.bar.classList.remove('indeterminate');
            activity.bar.style.width = `${Math.max(0, Math.min(100, state.percent))}%`;
        } else {
            activity.bar.classList.add('indeterminate');
            activity.bar.style.width = '';
        }

        renderActivityLogs(state.logs || []);
        activity.panel.classList.toggle('running', !!state.isRunning);
        activity.spinner.hidden = !state.isRunning;

        if (activity.pillText) {
            activity.pillText.textContent = state.status || state.title || 'Working...';
        }
        updateActivityPill();
    }

    function startProgressPolling() {
        stopProgressPolling();
        activity.pollTimer = setInterval(async () => {
            try {
                const state = await apiRequest('updates/progress');
                if (!state) return;

                if (state.isRunning) {
                    setActivityState(state);
                    return;
                }

                // A restored operation (not driven by withProgress) has finished.
                if (!activity.ownsPolling) {
                    stopProgressPolling();
                    setActivityState({ ...state, isRunning: false });
                    finishActivity(state.success !== false);
                    setActivityRunning(false);
                }
            } catch { /* ignore */ }
        }, 400);
    }

    function finishActivity(success) {
        $('activityTransfer').textContent = '';
        activity.bar.classList.remove('indeterminate');
        activity.bar.style.width = '100%';
        activity.spinner.hidden = true;
        activity.panel.classList.remove('running');
        activity.panel.classList.add(success ? 'success' : 'error');
    }

    function stopProgressPolling() {
        if (activity.pollTimer) {
            clearInterval(activity.pollTimer);
            activity.pollTimer = null;
        }
    }

    function setActivityRunning(running) {
        activity.runningCount = Math.max(0, activity.runningCount + (running ? 1 : -1));
        const busy = activity.runningCount > 0;
        if (activity.headerSpinner) activity.headerSpinner.hidden = !busy;
        updateActivityPill();
    }

    async function withProgress(title, work) {
        activity.panel.classList.remove('collapsed', 'success', 'error');
        activity.panel.classList.add('visible', 'running');
        activity.title.textContent = title;
        activity.status.textContent = 'Starting...';
        $('activityTransfer').textContent = '';
        activity.count.textContent = '';
        activity.logs.innerHTML = '';
        activity.bar.classList.remove('indeterminate');
        activity.bar.style.width = '0%';
        activity.spinner.hidden = false;
        activity.ownsPolling = true;
        setActivityRunning(true);
        startProgressPolling();

        try {
            const result = await work();
            stopProgressPolling();
            $('activityTransfer').textContent = '';

            try {
                const state = await apiRequest('updates/progress');
                if (state) setActivityState({ ...state, isRunning: false });
            } catch { /* ignore */ }

            activity.bar.classList.remove('indeterminate');
            activity.bar.style.width = '100%';
            activity.spinner.hidden = true;
            activity.panel.classList.remove('running');
            activity.panel.classList.add('success');
            return result;
        } catch (err) {
            stopProgressPolling();
            $('activityTransfer').textContent = '';
            activity.bar.classList.remove('indeterminate');
            activity.bar.style.width = '100%';
            activity.spinner.hidden = true;
            activity.panel.classList.remove('running');
            activity.panel.classList.add('error');
            activity.status.textContent = err.message;
            appendActivityLog({ timestamp: new Date().toISOString(), message: err.message, level: 'error' });
            throw err;
        } finally {
            activity.ownsPolling = false;
            setActivityRunning(false);
        }
    }

    async function restoreActivityIfRunning() {
        try {
            const state = await apiRequest('updates/progress');
            if (!state || !state.isRunning) return;

            activity.panel.classList.remove('collapsed', 'success', 'error');
            activity.panel.classList.add('visible', 'running');
            activity.ownsPolling = false;
            setActivityState(state);
            setActivityRunning(true);
            startProgressPolling();
        } catch { /* ignore */ }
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
    let updates = [];
    let currentRepo = null;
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

    /* ---------- Status / Health ---------- */

    async function refreshHealth() {
        const text = $('statusText');
        try {
            const health = await apiRequest('health');
            text.textContent = `${health.repoCount} ${health.repoCount === 1 ? 'repository' : 'repositories'}`;
            $('appVersion').textContent = `v${health.version}`;
        } catch {
            text.textContent = 'Offline';
        }
    }

    /* ---------- Repositories ---------- */

    async function loadRepos() {
        const data = await apiRequest('repositories');
        repos = data?.repos ?? [];
        renderReposTable();
        renderConfigPreview();
    }

    function renderReposTable() {
        const tbody = $('repoTableBody');
        const empty = $('emptyRepos');
        const hasRepos = repos.length > 0;
        tbody.innerHTML = '';
        empty.style.display = hasRepos ? 'none' : 'flex';
        $('repoTableContainer').hidden = !hasRepos;
        $('repoStats').hidden = !hasRepos;

        const outdated = repos.filter(r => !r.isUpToDate).length;
        $('statTracked').textContent = String(repos.length);
        $('statUpdates').textContent = String(outdated);
        $('statCurrent').textContent = String(repos.length - outdated);
        if (!hasRepos) return;

        for (const repo of repos) {
            const tr = document.createElement('tr');
            const isUpToDate = repo.isUpToDate;
            const assetFallback = repo.assetRule
                ? ((repo.assetRuleMatches || []).length > 1 ? 'Multiple assets match the rule' : 'No asset matches the rule')
                : 'No asset selected';
            tr.className = isUpToDate ? '' : 'has-update';
            tr.innerHTML = `
                <td class="cell-repo">
                    <div class="repo-cell">
                        ${monogram(repo.name || repo.url)}
                        <div class="repo-name">
                            <a class="repo-name-link" href="${escapeHtml(repoGithubLink(repo))}" target="_blank" rel="noopener" title="${escapeHtml(repo.url)}">${repoTitle(repo.name || repo.url)}</a>
                            <span class="path" title="${escapeHtml(repo.downloadPath)}">${icon('folder', 12)}<span>${escapeHtml(repo.downloadPath || '—')}</span></span>
                        </div>
                    </div>
                </td>
                <td class="cell-version" data-label="Version">${versionCell(repo.currentVersion || repo.currentInstallTag, repo.tag, !isUpToDate)}</td>
                <td class="cell-status" data-label="Status">
                    ${isUpToDate
                        ? '<span class="status status-ok">Up to date</span>'
                        : '<span class="status status-update">Update available</span>'}
                </td>
                <td class="cell-asset" data-label="Asset">${assetCell(selectedAssetName(repo), assetFallback)}</td>
                <td class="cell-actions">
                    <div class="row-actions">
                        <button class="btn ${isUpToDate ? 'btn-secondary' : 'btn-primary'} btn-row" type="button" data-action="update" data-url="${escapeHtml(repo.url)}">${icon('update', 15)}<span>Update</span></button>
                        ${iconButton('details', repo.url, 'Details and settings')}
                        ${iconButton('changelog', repo.url, 'Changelog')}
                        ${iconButton('delete', repo.url, 'Remove', 'btn-icon-danger')}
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
            const result = await withProgress('Checking for updates', async () => {
                const response = await apiRequest('updates/search', { body: { repoUrls: null } });
                return response;
            });
            updates = result?.updates ?? [];
            renderUpdatesTable();
            createToast(`Checked ${result?.totalChecked ?? 0} repositories`, updates.some(u => u.hasUpdate) ? 'info' : 'success');
            await loadRepos();
        } catch (err) {
            createToast(`Check failed: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    function renderUpdatesTable() {
        const tbody = $('updatesTableBody');
        const empty = $('emptyUpdates');
        const available = updates.filter(u => u.hasUpdate);
        tbody.innerHTML = '';
        empty.style.display = available.length === 0 ? 'flex' : 'none';
        $('updatesTableContainer').hidden = available.length === 0;
        if (available.length === 0) return;

        for (const update of available) {
            const repo = repos.find(r => r.url === update.repoUrl);
            const selectedAsset = selectedAssetName(repo) || selectedAssetName(update);
            const tr = document.createElement('tr');
            tr.className = 'has-update';
            tr.innerHTML = `
                <td class="cell-repo">
                    <div class="repo-cell">
                        ${monogram(update.repoName)}
                        <div class="repo-name">
                            <a class="repo-name-link" href="${escapeHtml(repoBaseUrl(update.repoUrl))}" target="_blank" rel="noopener">${repoTitle(update.repoName)}</a>
                        </div>
                    </div>
                </td>
                <td class="cell-version" data-label="Version">${versionCell(update.currentTag, update.latestTag, true)}</td>
                <td class="cell-asset" data-label="Asset">${assetCell(selectedAsset, 'No asset selected')}</td>
                <td class="cell-actions">
                    <div class="row-actions">
                        <button class="btn btn-success btn-row" type="button" data-action="update" data-url="${escapeHtml(update.repoUrl)}">${icon('update', 15)}<span>Update</span></button>
                        ${iconButton('changelog', update.repoUrl, 'Changelog')}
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

    async function updateRepos(urls) {
        const { needed, password } = await getRootPasswordIfNeeded();
        if (needed && password === null) return;

        const result = await withProgress('Updating repositories', async () => {
            const response = await apiRequest('updates/install', { body: { repoUrls: urls, downloadAnyways: false, password } });
            return response;
        });
        createToast(result?.message || 'Update complete', 'success');
        (result?.installedAssets || []).forEach(a =>
            appendActivityLog({ timestamp: new Date().toISOString(), message: `${a.repoName}: ${a.assetName} → ${a.localPath}`, level: 'success' }));
        await loadRepos();
        await refreshHealth();
    }

    /* ---------- Add repo modal ---------- */

    function openAddRepoModal() {
        $('repoUrl').value = '';
        $('repoOwner').value = '';
        $('repoName').value = '';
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
            let repo;
            if (method === 'name') {
                const owner = $('repoOwner').value.trim();
                const name = $('repoName').value.trim();
                if (!owner || !name) throw new Error('Owner and repository name are required');
                repo = await apiRequest('repositories/by-name', { method: 'POST', body: { publisherName: owner, repoName: name } });
            } else {
                const url = $('repoUrl').value.trim();
                if (!url) throw new Error('A repository URL is required');
                repo = await apiRequest('repositories', { method: 'POST', body: { repoUrl: url } });
            }
            createToast(`Added repository: ${repo.name}`, 'success');
            closeAddRepoModal();
            switchTab('repositories');
            await loadRepos();
            await refreshHealth();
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
        const selectedAssetIndex = repo.downloadAssetIndex;

        body.innerHTML = `
            <div>
                <div class="detail-section-title">Repository</div>
                <p class="repo-desc">${escapeHtml(repo.description || 'No description available')}</p>
                <p class="repo-desc">
                    <a href="${escapeHtml(repoGithubLink(repo))}" target="_blank" rel="noopener" style="color:var(--accent)">View on GitHub</a>
                    ${repo.releaseDate ? ` · Released ${escapeHtml(repo.releaseDate.replace('T', ' ').replace('Z', ''))}` : ''}
                </p>
            </div>

            <div>
                <div class="detail-section-title">Version</div>
                <div class="field-row">
                    <span style="color:var(--text-muted); font-size:13px">Target release tag</span>
                    <select id="detailTargetTag" style="max-width:60%">
                        ${repo.tags.map(t => `<option value="${escapeHtml(t)}" ${t === repo.targetTag ? 'selected' : ''}>${escapeHtml(t)}</option>`).join('')}
                    </select>
                </div>
                <div class="field-row">
                    <label for="detailReleaseChannel">Release channel</label>
                    <select id="detailReleaseChannel">
                        <option value="stable" ${!repo.includePrereleases ? 'selected' : ''}>Stable releases only</option>
                        <option value="prerelease" ${repo.includePrereleases ? 'selected' : ''}>Stable releases and pre-releases</option>
                    </select>
                </div>
                <p class="hint">An explicit tag overrides the channel. Save and check to refresh; installation requires Update.</p>
                ${repo.hasRelease === false ? `<p class="repo-desc">${escapeHtml(repo.releaseStatus || '')}</p>` : ''}
                <div class="field-row" style="margin-top:10px">
                    <span style="color:var(--text-muted); font-size:13px">Asset to download</span>
                    <select id="detailAssetIndex" style="max-width:60%">
                        <option value="-1" ${selectedAssetIndex < 0 ? 'selected' : ''}>— select an asset —</option>
                        ${(repo.assetNames || []).map((a, i) => `<option value="${i}" ${i === selectedAssetIndex ? 'selected' : ''}>${escapeHtml(a)}</option>`).join('')}
                    </select>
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
                <p class="repo-desc" style="margin-top:8px">
                    <span class="tag tag-current">${escapeHtml(repo.currentVersion || repo.currentInstallTag || '—')}</span>
                    <span class="tag tag-update">${escapeHtml(repo.tag || '—')}</span>
                </p>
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
                    const preview = await apiRequest(`repositories/${encodeURIComponent(repo.url)}/asset-rule-preview`, {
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

    function collectRepoDetailsBody() {
        return {
            downloadPath: $('detailDownloadPath').value,
            targetTag: $('detailTargetTag').value,
            includePrereleases: $('detailReleaseChannel').value === 'prerelease',
            downloadAssetIndex: $('detailAssetRule').value.length > 0 ? null : parseInt($('detailAssetIndex').value, 10),
            assetRule: $('detailAssetRule').value,
            saveFileAnyway: $('detailSaveAnyway').checked,
            autoExtract: $('detailAutoExtract').checked,
            newFileName: $('detailNewFileName').value,
            excludedFromDownloadAll: $('detailExcluded').checked,
        };
    }

    async function saveRepoDetails() {
        if (!currentRepo) return;
        const repo = currentRepo;

        const body = collectRepoDetailsBody();

        const btn = document.querySelector('#repoDetailsModal .modal-footer .btn-primary');
        setBusy(btn, true, 'Saving...');
        try {
            await apiRequest(`repositories/${encodeURIComponent(repo.url)}`, { method: 'PUT', body });
            const searchResult = await withProgress('Updating repository details', async () => {
                return await apiRequest('updates/search', { body: { repoUrls: [repo.url] } });
            });
            createToast('Repository updated', 'success');
            hideModal('repoDetailsModal');
            await loadRepos();

            const info = searchResult?.updates?.[0];
            if (info) {
                const index = updates.findIndex(u => u.repoUrl === repo.url);
                if (index >= 0) updates[index] = info;
                else updates.push(info);
                renderUpdatesTable();
            }
        } catch (err) {
            createToast(`Failed to update repository: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    async function reinstallRepo() {
        if (!currentRepo) return;
        const repo = currentRepo;

        const btn = $('reinstallRepo');
        setBusy(btn, true, 'Reinstalling...');
        try {
            const { needed, password } = await getRootPasswordIfNeeded();
            if (needed && password === null) return;

            await apiRequest(`repositories/${encodeURIComponent(repo.url)}`, { method: 'PUT', body: collectRepoDetailsBody() });
            const result = await withProgress('Reinstalling repository', async () => {
                await apiRequest('updates/search', { body: { repoUrls: [repo.url] } });
                return await apiRequest('updates/install', { body: { repoUrls: [repo.url], downloadAnyways: true, password } });
            });
            createToast(`Reinstalled ${repo.name || repo.url}`, 'success');
            (result?.installedAssets || []).forEach(a =>
                appendActivityLog({ timestamp: new Date().toISOString(), message: `${a.repoName}: ${a.assetName} → ${a.localPath}`, level: 'success' }));
            hideModal('repoDetailsModal');
            await loadRepos();
            await refreshHealth();
        } catch (err) {
            createToast(`Failed to reinstall repository: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    async function reinstallAllRepos() {
        const urls = repos.map(r => r.url);
        if (urls.length === 0) {
            createToast('No repositories to reinstall', 'info');
            return;
        }
        if (!confirmDialog(`Re-download and reinstall all ${urls.length} repositories?`)) return;

        const btn = $('reinstallAllBtn');
        setBusy(btn, true, 'Reinstalling...');
        try {
            const { needed, password } = await getRootPasswordIfNeeded();
            if (needed && password === null) return;

            const result = await withProgress('Reinstalling all repositories', async () => {
                await apiRequest('updates/search', { body: { repoUrls: urls } });
                return await apiRequest('updates/install', { body: { repoUrls: urls, downloadAnyways: true, password } });
            });
            createToast(result?.message || 'Reinstall complete', 'success');
            (result?.installedAssets || []).forEach(a =>
                appendActivityLog({ timestamp: new Date().toISOString(), message: `${a.repoName}: ${a.assetName} → ${a.localPath}`, level: 'success' }));
            await loadRepos();
            await refreshHealth();
        } catch (err) {
            createToast(`Failed to reinstall repositories: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    /* ---------- Changelog modal ---------- */

    function openChangelog(repoUrl, changelog) {
        const repo = repos.find(r => r.url === repoUrl);
        const baseUrl = repo ? repoGithubLink(repo) : repoBaseUrl(repoUrl);
        $('changelogTitle').textContent = `Changelog — ${repo?.name || repoUrl}`;
        Changelog.render($('changelogContent'), changelog, baseUrl);
        showModal('changelogModal');
        document.querySelector('#changelogModal .modal-body').scrollTo(0, 0);
    }

    /* ---------- Config tab ---------- */

    async function exportConfig() {
        const path = $('exportPath').value.trim();
        const btn = $('exportConfigBtn');
        setBusy(btn, true, 'Exporting...');
        try {
            const result = await apiRequest('config/export', { method: 'POST', body: { destinationPath: path } });
            createToast(result?.message || 'Configuration exported', 'success');
        } catch (err) {
            createToast(`Export failed: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    async function importConfig() {
        const path = $('importPath').value.trim();
        const btn = $('importConfigBtn');
        setBusy(btn, true, 'Importing...');
        try {
            const result = await apiRequest('config/import', { method: 'POST', body: { sourcePath: path } });
            createToast(result?.message || 'Configuration imported', 'success');
            await loadRepos();
            await refreshHealth();
            switchTab('repositories');
        } catch (err) {
            createToast(`Import failed: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    /* ---------- Settings tab ---------- */

    async function loadSettingsInfo() {
        try {
            const info = await apiRequest('settings/info');
            $('infoVersion').textContent = info.version;
            $('infoRepoCount').textContent = String(info.repoCount);
            $('appVersion').textContent = `v${info.version}`;
        } catch { /* keep defaults */ }
    }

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

    async function savePat() {
        const pat = $('patInput').value.trim();
        if (!pat) {
            createToast('Please enter a personal access token', 'error');
            return;
        }
        const btn = $('savePatBtn');
        setBusy(btn, true, 'Saving...');
        try {
            await apiRequest('settings/pat', { method: 'POST', body: { pat } });
            $('patInput').value = '';
            $('removePatBtn').disabled = false;
            createToast('Personal access token saved', 'success');
        } catch (err) {
            createToast(`Failed to save token: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    async function removePat() {
        const btn = $('removePatBtn');
        setBusy(btn, true, 'Removing...');
        try {
            await apiRequest('settings/pat', { method: 'DELETE' });
            $('removePatBtn').disabled = true;
            createToast('Personal access token removed', 'info');
        } catch (err) {
            createToast(`Failed to remove token: ${err.message}`, 'error');
        } finally {
            setBusy(btn, false);
        }
    }

    async function clearAllData() {
        if (!confirmDialog('This will remove all tracked repositories and cached files. This action is irreversible. Continue?')) return;
        const btn = $('clearAllDataBtn');
        setBusy(btn, true, 'Clearing...');
        try {
            const result = await apiRequest('settings/clear-data', { method: 'POST' });
            createToast(result?.message || 'All data cleared', 'success');
            repos = [];
            updates = [];
            renderReposTable();
            renderUpdatesTable();
            renderConfigPreview();
            await loadSettingsInfo();
            await loadCrashReports();
            await refreshHealth();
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

    /* ---------- Event delegation ---------- */

    function handleRowAction(action, url, sourceElement) {
        switch (action) {
            case 'details': {
                const repo = repos.find(r => r.url === url);
                if (repo) openRepoDetails(repo);
                break;
            }
            case 'changelog': {
                const repo = repos.find(r => r.url === url);
                const update = updates.find(u => u.repoUrl === url);
                const changelog = repo?.latestChangelog ?? update?.changelog;
                openChangelog(url, changelog);
                break;
            }
            case 'update': {
                const repoEntry = repos.find(r => r.url === url);
                createToast(`Updating ${repoEntry?.name || url}...`, 'info');
                updateRepos([url]);
                break;
            }
            case 'delete': {
                deleteRepo(url);
                break;
            }
            default:
                break;
        }
    }

    async function deleteRepo(url) {
        const repo = repos.find(r => r.url === url);
        if (!confirmDialog(`Remove "${repo?.name || url}" from tracking?`)) return;
        try {
            await apiRequest(`repositories/${encodeURIComponent(url)}`, { method: 'DELETE' });
            createToast('Repository removed', 'success');
            await loadRepos();
            await refreshHealth();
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
            handleRowAction(btn.dataset.action, btn.dataset.url, btn);
        });

        $('updatesTableBody').addEventListener('click', (e) => {
            const btn = e.target.closest('[data-action]');
            if (!btn) return;
            handleRowAction(btn.dataset.action, btn.dataset.url, btn);
        });

        $('checkAllUpdatesBtn').addEventListener('click', checkAllUpdates);
        $('updateAllBtn').addEventListener('click', () => {
            const urls = repos.map(r => r.url);
            if (urls.length === 0) {
                createToast('No repositories to update', 'info');
                return;
            }
            updateRepos(urls);
        });

        $('closeRepoDetailsModal').addEventListener('click', () => hideModal('repoDetailsModal'));
        $('closeRepoDetails').addEventListener('click', () => hideModal('repoDetailsModal'));
        document.querySelector('#repoDetailsModal .modal-footer .btn-primary').addEventListener('click', saveRepoDetails);
        $('reinstallRepo').addEventListener('click', reinstallRepo);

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
        $('removePatBtn').addEventListener('click', removePat);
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

        $('modalOverlay').addEventListener('click', () => {
            if (passwordResolver) settlePassword(null);
            document.querySelectorAll('.modal').forEach(m => m.classList.remove('open'));
            $('modalOverlay').classList.remove('visible');
        });

        document.addEventListener('keydown', (e) => {
            if (e.key === 'Escape') {
                if (passwordResolver) settlePassword(null);
                document.querySelectorAll('.modal').forEach(m => m.classList.remove('open'));
                $('modalOverlay').classList.remove('visible');
            }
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

        await restoreActivityIfRunning();

        await refreshHealth();
        await loadSettingsInfo();
        await loadCrashReports();

        try {
            const patStatus = await apiRequest('settings/pat');
            $('removePatBtn').disabled = !patStatus?.hasPat;
        } catch { /* ignore */ }

        try {
            await loadRepos();
        } catch (err) {
            createToast(`Failed to load repositories: ${err.message}`, 'error');
        }
    }

    document.addEventListener('DOMContentLoaded', init);
})();
