/* Ariri control plane
 *
 * Design goals: no build step, no framework, offline-friendly (CDN is a progressive enhancement),
 * light/dark themes, responsive down to 360px.
 *
 * Security notes:
 *  - the session lives in an HttpOnly cookie; this file never sees or stores it;
 *  - every mutating request echoes the per-session CSRF token from the header below;
 *  - all data is inserted with textContent (never innerHTML) so stored payloads cannot inject markup.
 */

(function () {
    'use strict';

    const CSRF_HEADER = 'X-Ariri-CSRF';
    const state = {
        csrf: null,
        user: null,
        mustChangePassword: false,
        tables: [],
        activeTable: null,
        rows: [],
        total: 0,
        skip: 0,
        take: 50,
        groupPrefix: '',
        idPrefix: '',
        theme: 'auto',
        secretMasks: {},
    };

    // ---------------------------------------------------------------- infrastructure

    class ApiError extends Error {
        constructor(status, code, body) {
            super(code || ('HTTP ' + status));
            this.status = status;
            this.code = code;
            this.body = body;
        }
    }

    /** True for auth calls, which must surface their own error instead of bouncing to the login page. */
    function isAuthEndpoint(path) {
        return path === '/api/cp/auth/login' || path === '/api/cp/auth/me';
    }

    async function api(method, path, body) {
        const headers = { 'Accept': 'application/json' };
        if (body !== undefined) {
            headers['Content-Type'] = 'application/json';
        }
        if (state.csrf && method !== 'GET') {
            headers[CSRF_HEADER] = state.csrf;
        }

        const response = await fetch(path, {
            method,
            headers,
            credentials: 'same-origin',
            body: body === undefined ? undefined : JSON.stringify(body),
        });

        // A 401 from anywhere except the auth endpoints means the session is gone. The login endpoint
        // itself must return its own error ("invalid credentials"), otherwise a wrong password would
        // show "not authenticated" and the attempt counter would never be visible.
        if (response.status === 401 && !isAuthEndpoint(path)) {
            state.user = null;
            showLogin();
            throw new ApiError(401, 'not_authenticated', null);
        }

        let payload = null;
        const text = await response.text();
        if (text) {
            try {
                payload = JSON.parse(text);
            } catch {
                payload = { raw: text };
            }
        }

        if (!response.ok) {
            throw new ApiError(response.status, payload && (payload.error || payload.message), payload);
        }

        return payload;
    }

    const $ = (selector) => document.querySelector(selector);
    const $$ = (selector) => Array.from(document.querySelectorAll(selector));

    function el(tag, className, text) {
        const node = document.createElement(tag);
        if (className) {
            node.className = className;
        }
        if (text !== undefined && text !== null) {
            node.textContent = String(text);
        }
        return node;
    }

    let toastTimer = null;
    function toast(message, kind) {
        const host = $('#toast');
        host.textContent = message;
        host.className = 'toast show ' + (kind || 'ok');
        clearTimeout(toastTimer);
        toastTimer = setTimeout(() => {
            host.className = 'toast';
        }, 4200);
    }

    function fmtTime(ms) {
        if (!ms) {
            return '—';
        }
        const d = new Date(Number(ms));
        // Compact form on purpose: toLocaleString() produces "2026/12/11 下午 1:30:16", which is long
        // enough to overflow a narrow table column. Full value stays available in the title tooltip.
        const pad = (n) => String(n).padStart(2, '0');
        return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())} `
            + `${pad(d.getHours())}:${pad(d.getMinutes())}`;
    }

    function fmtTimeFull(ms) {
        return ms ? new Date(Number(ms)).toLocaleString() : '—';
    }

    function fmtBytes(bytes) {
        if (bytes === null || bytes === undefined) {
            return '—';
        }
        const units = ['B', 'KB', 'MB', 'GB'];
        let value = Number(bytes);
        let index = 0;
        while (value >= 1024 && index < units.length - 1) {
            value /= 1024;
            index++;
        }
        return value.toFixed(index === 0 ? 0 : 1) + ' ' + units[index];
    }

    // ---------------------------------------------------------------- theme

    function applyTheme() {
        const root = document.documentElement;
        if (state.theme === 'auto') {
            root.removeAttribute('data-theme');
        } else {
            root.setAttribute('data-theme', state.theme);
        }
        const button = $('#theme-toggle');
        if (button) {
            button.textContent = state.theme === 'auto' ? '🌗' : state.theme === 'dark' ? '🌙' : '☀️';
            button.title = '主題：' + (state.theme === 'auto' ? '跟隨系統' : state.theme === 'dark' ? '深色' : '淺色');
        }

        // Monaco keeps its own theme; keep it in step or the editor would stay dark on a light page.
        if (window.AririMonaco) {
            window.AririMonaco.applyTheme(resolvedTheme());
        }

        try {
            localStorage.setItem('ariri.cp.theme', state.theme);
        } catch {
            /* private mode */
        }
    }

    /** "auto" follows the OS, so resolve it to the theme actually rendered. */
    function resolvedTheme() {
        if (state.theme === 'auto') {
            return window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches
                ? 'dark'
                : 'light';
        }

        return state.theme;
    }

    function cycleTheme() {
        state.theme = state.theme === 'auto' ? 'light' : state.theme === 'light' ? 'dark' : 'auto';
        applyTheme();
    }

    function loadTheme() {
        try {
            state.theme = localStorage.getItem('ariri.cp.theme') || 'auto';
        } catch {
            state.theme = 'auto';
        }
        applyTheme();
    }

    // ---------------------------------------------------------------- auth views

    function showLogin() {
        $('#app').hidden = true;
        $('#login-view').hidden = false;
        $('#force-password-view').hidden = true;
        $('#login-error').textContent = '';
        const input = $('#login-user');
        if (input && !input.value) {
            input.value = 'admin';
        }
        $('#login-password').focus();
    }

    function showForcePassword() {
        $('#app').hidden = true;
        $('#login-view').hidden = true;
        $('#force-password-view').hidden = false;
        $('#force-password-error').textContent = '';
        $('#fp-current').value = '';
        $('#fp-new').value = '';
        $('#fp-confirm').value = '';
        $('#fp-current').focus();
    }

    function showApp() {
        $('#login-view').hidden = true;
        $('#force-password-view').hidden = true;
        $('#app').hidden = false;
        $('#who').textContent = state.user || '';
    }

    // ---------------------------------------------------------------- navigation

    const views = ['data', 'cache', 'secrets', 'tester', 'audit', 'docs'];

    const viewTitles = {
        data: '資料',
        cache: '快取',
        secrets: '簽章設定',
        tester: 'API 測試',
        audit: '稽核',
        docs: '文件',
    };

    function showView(name) {
        views.forEach((view) => {
            const section = $('#view-' + view);
            if (section) {
                section.hidden = view !== name;
            }
        });
        $$('.nav-item').forEach((item) => {
            item.classList.toggle('active', item.dataset.view === name);
        });

        // Keep the top bar in sync with the active tab, otherwise it always reads "資料".
        const title = $('#view-title');
        if (title) {
            title.textContent = viewTitles[name] || name;
        }

        // Any revealed secret must be re-masked as soon as the operator navigates away.
        if (name !== 'secrets') {
            maskAllSecrets();
        }

        if (name === 'data') {
            loadTables();
        } else if (name === 'cache') {
            loadCache();
        } else if (name === 'secrets') {
            loadSecrets();
        } else if (name === 'tester') {
            loadTesterCatalogue();
        } else if (name === 'audit') {
            loadAudit();
        } else if (name === 'docs') {
            loadDocs();
        }

        // Deep link so a reload keeps the current tab.
        try {
            history.replaceState(null, '', '#/' + name);
        } catch {
            /* ignore */
        }
    }

    /** Reads the view name from the hash, falling back to "data" for unknown or missing values. */
    function viewFromHash() {
        const raw = location.hash.startsWith('#/') ? location.hash.slice(2) : '';
        return views.includes(raw) ? raw : 'data';
    }

    // ---------------------------------------------------------------- data browser

    // Table names are user-controlled, so the last selection is remembered by name and validated
    // against the live list on every load: a stale name must never be trusted as a table.
    const ACTIVE_TABLE_KEY = 'ariri.cp.activeTable';
    const PINNED_TABLES_KEY = 'ariri.cp.pinnedTables';

    function loadPinnedTables() {
        try {
            const raw = localStorage.getItem(PINNED_TABLES_KEY);
            return new Set(raw ? JSON.parse(raw) : []);
        } catch {
            return new Set();
        }
    }

    function savePinnedTables(pinned) {
        try {
            localStorage.setItem(PINNED_TABLES_KEY, JSON.stringify([...pinned]));
        } catch {
            /* private mode */
        }
    }

    function rememberActiveTable(name) {
        try {
            localStorage.setItem(ACTIVE_TABLE_KEY, name || '');
        } catch {
            /* private mode */
        }
    }

    /** Applies the search box, pinning and the sort order to the raw table list. */
    function sortedTables() {
        const query = ($('#table-search')?.value || '').trim().toLowerCase();
        const pinned = loadPinnedTables();
        const mode = $('#table-sort')?.value || 'name';

        let rows = state.tables.slice();

        if (query) {
            rows = rows.filter((table) => table.name.toLowerCase().includes(query));
        }

        rows.sort((a, b) => {
            // Pinned tables always float to the top, then the chosen order decides.
            const pa = pinned.has(a.name) ? 0 : 1;
            const pb = pinned.has(b.name) ? 0 : 1;
            if (pa !== pb) {
                return pa - pb;
            }

            switch (mode) {
                case 'rows':
                    return (b.rowCount - a.rowCount) || a.name.localeCompare(b.name);
                case 'rows-asc':
                    return (a.rowCount - b.rowCount) || a.name.localeCompare(b.name);
                case 'created':
                    return (b.createdAtUnixMs - a.createdAtUnixMs) || a.name.localeCompare(b.name);
                default:
                    return a.name.localeCompare(b.name);
            }
        });

        return rows;
    }

    function renderTables() {
        const list = $('#tables');
        list.textContent = '';

        const pinned = loadPinnedTables();
        const total = state.tables.length;
        const shown = sortedTables();

        const countLabel = $('#tables-count');
        if (countLabel) {
            countLabel.textContent = shown.length === total
                ? `資料表 ${total}`
                : `資料表 ${shown.length} / ${total}`;
        }

        if (total === 0) {
            list.append(el('li', 'muted table-empty', '尚無資料表'));
            return;
        }

        if (shown.length === 0) {
            list.append(el('li', 'muted table-empty', `找不到符合「${$('#table-search').value}」的資料表`));
            return;
        }

        shown.forEach((table) => {
            const isActive = table.name === state.activeTable;
            const isPinned = pinned.has(table.name);
            const item = el('li', 'table-item' + (isActive ? ' active' : '') + (isPinned ? ' pinned' : ''));
            item.dataset.name = table.name;

            const name = el('span', 'table-name', table.name);
            name.title = table.name;

            const badge = el('span', 'badge' + (table.rowCount === 0 ? ' badge-zero' : ''), String(table.rowCount));
            badge.title = `${table.rowCount} 筆`;

            // Pin toggle: keeps the tables an operator uses most at the top of a long list.
            const pin = el('button', 'pin-btn' + (isPinned ? ' on' : ''), isPinned ? '★' : '☆');
            pin.type = 'button';
            pin.title = isPinned ? '取消釘選' : '釘選到最上方';
            pin.setAttribute('aria-pressed', isPinned ? 'true' : 'false');
            pin.addEventListener('click', (event) => {
                event.stopPropagation();
                const set = loadPinnedTables();
                if (set.has(table.name)) {
                    set.delete(table.name);
                } else {
                    set.add(table.name);
                }
                savePinnedTables(set);
                renderTables();
            });

            item.append(pin, name, badge);
            item.addEventListener('click', () => selectTable(table.name));
            list.append(item);
        });
    }

    function selectTable(name) {
        state.activeTable = name;
        state.skip = 0;
        state.groupPrefix = '';
        state.idPrefix = '';
        $('#group-filter').value = '';
        $('#id-filter').value = '';
        rememberActiveTable(name);
        renderTables();
        loadRows();
    }

    /** Creates a table from the sidebar. Names are normalised the same way as the API does. */
    async function createTablePrompt() {
        const raw = window.prompt('新資料表名稱（會自動轉小寫）');
        if (!raw || !raw.trim()) {
            return;
        }

        const name = raw.trim();
        try {
            await api('POST', '/api/cp/table?name=' + encodeURIComponent(name), {});
            toast(`已建立資料表「${name.toLowerCase()}」`, 'ok');
            state.activeTable = name.toLowerCase();
            rememberActiveTable(state.activeTable);
            await loadTables();
        } catch (error) {
            const message = error.status === 500 && error.body && error.body.message
                ? error.body.message
                : error.message;
            toast('建立失敗：' + message, 'error');
        }
    }

    async function loadTables() {
        const list = $('#tables');
        if (state.tables.length === 0) {
            list.textContent = '';
            list.append(el('li', 'muted table-empty', '載入中…'));
        }

        try {
            const payload = await api('GET', '/api/cp/tables');
            state.tables = payload.tables || [];
        } catch (error) {
            list.textContent = '';
            list.append(el('li', 'muted table-empty', '無法載入資料表：' + error.message));
            return;
        }

        // Keep the current selection if it still exists; otherwise restore the remembered one, then
        // fall back to the first table so the grid is never left blank.
        const exists = (name) => name && state.tables.some((table) => table.name === name);

        if (!exists(state.activeTable)) {
            let remembered = '';
            try {
                remembered = localStorage.getItem(ACTIVE_TABLE_KEY) || '';
            } catch {
                /* private mode */
            }

            state.activeTable = exists(remembered)
                ? remembered
                : (state.tables.length > 0 ? sortedTables()[0].name : null);
            rememberActiveTable(state.activeTable);
        }

        renderTables();

        if (state.activeTable) {
            loadRows();
        }
    }

    function renderRows() {
        const body = $('#rows-body');
        body.textContent = '';

        if (!state.activeTable) {
            $('#rows-empty').hidden = false;
            $('#rows-empty').textContent = '請先選擇一個資料表';
            $('#rows-table').hidden = true;
            return;
        }

        $('#rows-table').hidden = false;
        $('#rows-empty').hidden = state.rows.length !== 0;
        if (state.rows.length === 0) {
            $('#rows-empty').textContent = '沒有符合條件的資料';
        }

        state.rows.forEach((row) => {
            const tr = el('tr');

            const groupCell = el('td', 'mono key-cell', row.group);
            groupCell.title = row.group;
            const idCell = el('td', 'mono key-cell', row.id);
            idCell.title = row.id;

            tr.append(groupCell);
            tr.append(idCell);
            tr.append(el('td', 'num col-len', String(row.dataLength)));
            tr.append(el('td', 'muted col-ext', row.hasExt ? '是' : '—'));
            const timeCell = el('td', 'muted time-cell col-time', fmtTime(row.updatedAtUnixMs));
            timeCell.title = fmtTimeFull(row.updatedAtUnixMs);
            tr.append(timeCell);

            const actions = el('td', 'actions');
            const edit = el('button', 'btn small', '編輯');
            edit.addEventListener('click', () => openEditor(row.group, row.id));
            const remove = el('button', 'btn small danger', '刪除');
            remove.addEventListener('click', () => deleteRow(row.group, row.id));
            const evict = el('button', 'btn small ghost', '清快取');
            evict.addEventListener('click', () => invalidateCache(row.group, row.id));
            actions.append(edit, remove, evict);
            tr.append(actions);
            body.append(tr);
        });

        const from = state.total === 0 ? 0 : state.skip + 1;
        const to = Math.min(state.skip + state.take, state.total);
        $('#rows-summary').textContent = `${from}–${to} / 共 ${state.total}`;
        $('#prev-page').disabled = state.skip <= 0;
        $('#next-page').disabled = state.skip + state.take >= state.total;
    }

    async function loadRows() {
        if (!state.activeTable) {
            renderRows();
            return;
        }

        const query = new URLSearchParams({
            table: state.activeTable,
            skip: String(state.skip),
            take: String(state.take),
        });
        if (state.groupPrefix) {
            query.set('groupPrefix', state.groupPrefix);
        }
        if (state.idPrefix) {
            query.set('idPrefix', state.idPrefix);
        }

        try {
            const payload = await api('GET', '/api/cp/rows?' + query.toString());
            state.rows = payload.rows || [];
            state.total = payload.total || 0;
        } catch (error) {
            state.rows = [];
            state.total = 0;
            if (error.status === 404) {
                toast('資料表不存在', 'error');
            } else {
                toast('載入失敗：' + error.message, 'error');
            }
        }

        renderRows();
    }

    // ---------------------------------------------------------------- row editor

    async function openEditor(group, id) {
        const isNew = !group && !id;
        $('#editor-title').textContent = isNew ? '新增資料' : '編輯資料';
        $('#ed-table').value = state.activeTable || '';
        $('#ed-group').value = group || '';
        $('#ed-id').value = id || '';
        $('#ed-group').disabled = !isNew;
        $('#ed-id').disabled = !isNew;
        $('#ed-data').value = '';
        $('#ed-ext1').value = '';
        $('#ed-ext2').value = '';
        $('#ed-ext3').value = '';
        $('#ed-meta').textContent = '';
        $('#editor-error').textContent = '';

        $('#editor').hidden = false;

        let dataValue = '';
        if (!isNew) {
            try {
                const query = new URLSearchParams({ table: state.activeTable, group, id });
                const payload = await api('GET', '/api/cp/row?' + query.toString());
                dataValue = payload.data || '';
                $('#ed-ext1').value = payload.ext1 || '';
                $('#ed-ext2').value = payload.ext2 || '';
                $('#ed-ext3').value = payload.ext3 || '';
                $('#ed-meta').textContent = '最後更新：' + fmtTime(payload.updatedAtUnixMs) +
                    '　快取：' + (payload.isCached ? '有' : '無');
            } catch (error) {
                $('#editor-error').textContent = '載入失敗：' + error.message;
            }
        }

        // The textarea is the source of truth when Monaco is unavailable; keep it in sync either way so
        // a save that happens before Monaco finishes loading still submits what the user can see.
        $('#ed-data').value = dataValue;

        // Monaco is a progressive enhancement: the await resolves once it is ready or has failed.
        await enhanceDataEditor(dataValue);
    }

    /**
     * Upgrades the Data field to Monaco when the CDN is reachable. Never blocks saving: on any failure
     * the textarea stays visible and keeps working.
     */
    async function enhanceDataEditor(initialValue) {
        if (!window.AririMonaco) {
            return;
        }

        try {
            const used = await window.AririMonaco.attach(initialValue, validateJsonIndicator);
            if (used) {
                // Keep the textarea mirror updated so a save reads the same text from either surface.
                validateJsonIndicator();
            }
        } catch {
            // Any unexpected Monaco failure is non-fatal: the textarea is already populated.
        }
    }

    /** Reads whatever surface owns the Data field. */
    function readDataValue() {
        const fromMonaco = window.AririMonaco ? window.AririMonaco.read() : null;
        return fromMonaco !== null ? fromMonaco : $('#ed-data').value;
    }

    /** Non-blocking JSON check: shows a hint but never prevents saving arbitrary text. */
    function validateJsonIndicator() {
        const raw = readDataValue();
        const meta = $('#ed-data-hint');
        if (!meta) {
            return;
        }

        if (!raw || !raw.trim()) {
            meta.textContent = '';
            return;
        }

        try {
            JSON.parse(raw);
            meta.textContent = '✓ 合法 JSON';
            meta.className = 'hint ok-text';
        } catch (error) {
            // Legacy values are often plain strings, so this is informational only.
            meta.textContent = '非 JSON（仍可儲存為純文字）';
            meta.className = 'hint';
        }
    }

    function closeEditor() {
        $('#editor').hidden = true;
        if (window.AririMonaco) {
            window.AririMonaco.dispose();
        }
    }

    async function saveEditor() {
        const payload = {
            table: $('#ed-table').value.trim(),
            group: $('#ed-group').value,
            id: $('#ed-id').value,
            data: readDataValue(),
            ext1: $('#ed-ext1').value || null,
            ext2: $('#ed-ext2').value || null,
            ext3: $('#ed-ext3').value || null,
        };

        if (!payload.table || !payload.group || !payload.id) {
            $('#editor-error').textContent = 'Table / Group / Id 皆為必填。';
            return;
        }
        if (!payload.data) {
            $('#editor-error').textContent = 'Data 不可為空（與 legacy API 規則一致）。';
            return;
        }

        try {
            await api('POST', '/api/cp/row', payload);
            closeEditor();
            toast('已儲存', 'ok');
            await loadTables();
            await loadRows();
        } catch (error) {
            $('#editor-error').textContent = '儲存失敗：' + error.message;
        }
    }

    async function deleteRow(group, id) {
        if (!window.confirm(`確定刪除 ${group} / ${id}？此操作無法復原。`)) {
            return;
        }

        const query = new URLSearchParams({ table: state.activeTable, group, id });
        try {
            await api('DELETE', '/api/cp/row?' + query.toString());
            toast('已刪除', 'ok');
            await loadTables();
            await loadRows();
        } catch (error) {
            toast('刪除失敗：' + error.message, 'error');
        }
    }

    async function invalidateCache(group, id) {
        const query = new URLSearchParams({ table: state.activeTable, group, id });
        try {
            const payload = await api('DELETE', '/api/cp/cache?' + query.toString());
            toast(payload.removed ? '已清除該筆快取' : '該筆不在快取中', 'ok');
        } catch (error) {
            toast('清除失敗：' + error.message, 'error');
        }
    }

    // ---------------------------------------------------------------- cache view

    async function loadCache() {
        const body = $('#cache-body');
        body.textContent = '';

        try {
            const payload = await api('GET', '/api/cp/cache?skip=0&take=100');
            $('#cache-enabled').textContent = payload.enabled ? '已啟用' : '已停用';
            $('#cache-count').textContent = String(payload.count ?? 0);
            $('#cache-bytes').textContent = fmtBytes(payload.estimatedBytes);

            const entries = payload.entries || [];
            if (entries.length === 0) {
                $('#cache-empty').hidden = false;
            } else {
                $('#cache-empty').hidden = true;
            }

            entries.forEach((entry) => {
                const tr = el('tr');

                const tableCell = el('td', 'mono key-cell', entry.table);
                tableCell.title = entry.table;
                const groupCell = el('td', 'mono key-cell', entry.group);
                groupCell.title = entry.group;
                const idCell = el('td', 'mono key-cell', entry.id);
                idCell.title = entry.id;

                tr.append(tableCell);
                tr.append(groupCell);
                tr.append(idCell);
                tr.append(el('td', 'num col-len', String(entry.dataLength)));
                tr.append(el('td', 'num col-size', fmtBytes(entry.estimatedBytes)));
                tr.append(el('td', 'num col-age', entry.lastAccessAgeSeconds + 's'));
                tr.append(el('td', 'num col-age', entry.expiresInSeconds + 's'));

                const actions = el('td', 'actions');
                const evict = el('button', 'btn small ghost', '失效');
                evict.addEventListener('click', async () => {
                    const query = new URLSearchParams({ table: entry.table, group: entry.group, id: entry.id });
                    try {
                        await api('DELETE', '/api/cp/cache?' + query.toString());
                        toast('已失效', 'ok');
                        loadCache();
                    } catch (error) {
                        toast('失效失敗：' + error.message, 'error');
                    }
                });
                actions.append(evict);
                tr.append(actions);
                body.append(tr);
            });
        } catch (error) {
            $('#cache-empty').hidden = false;
            $('#cache-empty').textContent = '無法載入快取資訊：' + error.message;
        }
    }

    // ---------------------------------------------------------------- secrets view

    // Revealed secrets live only in memory, are re-masked after a timeout, and are wiped whenever the
    // secrets view is left. Nothing is written to storage, so a reload always starts masked.
    const revealedSecrets = new Map(); // canonical name -> { value, timer }
    const REVEAL_TIMEOUT_MS = 30000;

    function maskAllSecrets() {
        revealedSecrets.forEach((entry) => clearTimeout(entry.timer));
        revealedSecrets.clear();

        $$('[data-secret]').forEach((node) => {
            const name = node.dataset.secret;
            const masked = state.secretMasks[name];
            node.textContent = masked || '—';
        });

        $$('[data-reveal]').forEach((button) => {
            button.textContent = '👁';
            button.title = '顯示';
            button.setAttribute('aria-pressed', 'false');
        });

        $$('[data-copy]').forEach((button) => {
            button.hidden = true;
        });
    }

    function applyMaskedValues(payload) {
        state.secretMasks = {
            hashToken: payload.hashToken,
            signatureSalt: payload.signatureSalt,
            clearToken: payload.clearToken,
        };

        maskAllSecrets();
    }

    async function toggleReveal(name, button) {
        const node = document.querySelector(`[data-secret="${name}"]`);
        if (!node) {
            return;
        }

        // Hide if already showing.
        if (revealedSecrets.has(name)) {
            const entry = revealedSecrets.get(name);
            clearTimeout(entry.timer);
            revealedSecrets.delete(name);
            node.textContent = state.secretMasks[name] || '—';
            button.textContent = '👁';
            button.title = '顯示';
            button.setAttribute('aria-pressed', 'false');
            const copy = document.querySelector(`[data-copy="${name}"]`);
            if (copy) {
                copy.hidden = true;
            }
            return;
        }

        try {
            const payload = await api('GET', '/api/cp/secrets/reveal?name=' + encodeURIComponent(name));
            node.textContent = payload.value;
            button.textContent = '🙈';
            button.title = '隱藏';
            button.setAttribute('aria-pressed', 'true');

            const copy = document.querySelector(`[data-copy="${name}"]`);
            if (copy) {
                copy.hidden = false;
            }

            // Auto re-mask so a secret is never left on screen indefinitely.
            const timer = setTimeout(() => {
                if (!revealedSecrets.has(name)) {
                    return;
                }

                revealedSecrets.delete(name);
                node.textContent = state.secretMasks[name] || '—';
                button.textContent = '👁';
                button.title = '顯示';
                button.setAttribute('aria-pressed', 'false');
                if (copy) {
                    copy.hidden = true;
                }
            }, REVEAL_TIMEOUT_MS);

            revealedSecrets.set(name, { value: payload.value, timer });
        } catch (error) {
            toast('無法顯示：' + error.message, 'error');
        }
    }

    async function copySecret(name) {
        const entry = revealedSecrets.get(name);
        if (!entry) {
            return;
        }

        await copyText(entry.value, name);
    }

    function wireSecrets() {
        $$('[data-reveal]').forEach((button) => {
            button.addEventListener('click', () => toggleReveal(button.dataset.reveal, button));
        });

        $$('[data-copy]').forEach((button) => {
            button.addEventListener('click', () => copySecret(button.dataset.copy));
        });
    }

    async function loadSecrets() {
        try {
            const payload = await api('GET', '/api/cp/secrets');
            applyMaskedValues(payload);

            const warnings = [];
            if (payload.hashTokenIsSample) {
                warnings.push('HashToken');
            }
            if (payload.signatureSaltIsSample) {
                warnings.push('Signature Salt');
            }
            if (payload.clearTokenIsSample) {
                warnings.push('Clear Token');
            }

            const banner = $('#sec-warning');
            if (warnings.length > 0) {
                banner.hidden = false;
                banner.textContent = '⚠ 仍使用 GitHub 上的公開樣板值：' + warnings.join('、') + '。上線前請務必更換。';
            } else {
                banner.hidden = true;
            }

            const overlap = $('#sec-overlap');
            if (payload.overlapActive) {
                overlap.hidden = false;
                overlap.textContent = `輪替重疊視窗開放中（至 ${fmtTime(payload.overlapUntilUnixMs)}）。期間新舊值皆可使用。`;
            } else {
                overlap.hidden = true;
            }

            if (payload.previousHashToken) {
                $('#sec-prev').textContent =
                    `舊值仍接受：HashToken ${payload.previousHashToken}／Salt ${payload.previousSignatureSalt || '—'}` +
                    (payload.previousClearToken ? `／ClearToken ${payload.previousClearToken}` : '');
            } else {
                $('#sec-prev').textContent = '';
            }

            $('#rot-overlap').value = '3600';
        } catch (error) {
            toast('無法載入簽章設定：' + error.message, 'error');
        }
    }

    async function rotateSecrets() {
        const hashToken = $('#rot-hash').value.trim();
        const clearToken = $('#rot-clear').value.trim();
        const signatureSalt = $('#rot-salt').value.trim();
        const overlap = parseInt($('#rot-overlap').value, 10);

        if (!hashToken && !clearToken && !signatureSalt) {
            $('#rotate-error').textContent = '請至少填入一項要更換的值。';
            return;
        }
        if (!Number.isFinite(overlap) || overlap < 0) {
            $('#rotate-error').textContent = '重疊秒數必須是 0 或正整數。';
            return;
        }

        const warning = overlap === 0
            ? '重疊視窗為 0：舊值會「立即失效」，所有尚未更新的 client 會馬上簽章失敗。確定要繼續？'
            : `確定要更換？舊值會在 ${overlap} 秒後失效，請在此期間更新所有 client。`;
        if (!window.confirm(warning)) {
            return;
        }

        try {
            await api('POST', '/api/cp/secrets/rotate', {
                hashToken: hashToken || null,
                clearToken: clearToken || null,
                signatureSalt: signatureSalt || null,
                overlapSeconds: overlap,
            });
            $('#rotate-error').textContent = '';
            $('#rot-hash').value = '';
            $('#rot-clear').value = '';
            $('#rot-salt').value = '';
            toast('已更換，舊值仍在重疊視窗內有效', 'ok');
            await loadSecrets();
        } catch (error) {
            $('#rotate-error').textContent = '更換失敗：' + error.message;
        }
    }

    async function closeOverlap() {
        if (!window.confirm('立即關閉重疊視窗？舊值會馬上失效，尚未更新的 client 將無法通過驗證。')) {
            return;
        }
        try {
            await api('POST', '/api/cp/secrets/overlap/close', {});
            toast('重疊視窗已關閉', 'ok');
            await loadSecrets();
        } catch (error) {
            toast('關閉失敗：' + error.message, 'error');
        }
    }

    // ---------------------------------------------------------------- API tester

    const tester = {
        catalogue: null,
        selected: null,
        group: null,
        lastResponse: '',
    };

    /** Fills the endpoint picker from the server-side catalogue, grouped by section. */
    async function loadTesterCatalogue() {
        const select = $('#test-endpoint');
        if (tester.catalogue) {
            return;
        }

        select.textContent = '';
        try {
            const payload = await api('GET', '/api/cp/api-catalogue');
            tester.catalogue = payload.groups || [];

            tester.catalogue.forEach((group) => {
                const optgroup = document.createElement('optgroup');
                optgroup.label = group.name;
                (group.endpoints || []).forEach((endpoint) => {
                    const option = document.createElement('option');
                    option.value = endpoint.id;
                    // The name already describes the action; prefixing the verb again produced
                    // "GET GET /api/Op". Show a read/write marker instead.
                    const marker = endpoint.access === 'write' ? '寫入' : '讀取';
                    option.textContent = `[${marker}] ${endpoint.name}`;
                    optgroup.append(option);
                });
                select.append(optgroup);
            });

            if (select.options.length > 0) {
                select.selectedIndex = 0;
                selectEndpoint(select.value);
            }
        } catch (error) {
            select.append(el('option', '', '無法載入 API 清單'));
            $('#test-error').textContent = '載入 API 清單失敗：' + error.message;
        }
    }

    function findEndpoint(id) {
        for (const group of tester.catalogue || []) {
            const found = (group.endpoints || []).find((endpoint) => endpoint.id === id);
            if (found) {
                return found;
            }
        }
        return null;
    }

    function selectEndpoint(id) {
        const endpoint = findEndpoint(id);
        if (!endpoint) {
            return;
        }

        tester.selected = endpoint;
        tester.group = findGroup(id);
        $('#test-method').textContent = endpoint.method;
        $('#test-method').dataset.method = endpoint.method;
        $('#test-path').textContent = endpoint.path;
        $('#test-endpoint-help').textContent = endpoint.description || '';

        // Explain how this request is authenticated; that is why the list is grouped.
        const authNote = $('#test-auth');
        if (authNote) {
            const session = endpoint.path.startsWith('/api/cp');
            authNote.textContent = session ? '需要登入 session + CSRF（自動帶入）' : 'MD5 簽章，不需登入';
            authNote.className = 'tester-auth ' + (session ? 'session' : 'signature');
        }
        $('#test-error').textContent = '';
        $('#test-response').textContent = '尚未送出請求。';
        $('#test-status').hidden = true;
        $('#test-duration').textContent = '';
        $('#test-response-copy').hidden = true;

        renderTestFields(endpoint);
        updateCurlPreview();
    }

    /** The group an endpoint belongs to, used to explain how the request is authenticated. */
    function findGroup(id) {
        for (const group of tester.catalogue || []) {
            if ((group.endpoints || []).some((endpoint) => endpoint.id === id)) {
                return group;
            }
        }
        return null;
    }

    /** Builds one input per declared field, plus the derived signature field when required. */
    function renderTestFields(endpoint) {
        const host = $('#test-fields');
        host.textContent = '';

        (endpoint.fields || []).forEach((field) => {
            const wrap = el('div', 'field' + (field.multiline ? ' field-wide' : ''));
            const label = el('label', '', field.name + (field.required ? ' *' : ''));
            label.setAttribute('for', 'tf-' + field.name);

            let input;
            if (field.multiline) {
                input = document.createElement('textarea');
                input.className = 'textarea textarea-sm';
                input.rows = 4;
            } else {
                input = document.createElement('input');
                input.className = 'input mono';
                input.type = field.kind === 'number' ? 'number' : 'text';
            }

            input.id = 'tf-' + field.name;
            input.dataset.field = field.name;
            input.dataset.query = field.query ? '1' : '';
            input.dataset.derived = field.derived ? '1' : '';
            if (field.placeholder) {
                input.placeholder = field.placeholder;
            }
            if (field.readOnly) {
                input.readOnly = true;
            }

            // Pre-fill the documented default (legacy tables default to maindata) so the operator does
            // not have to type it on every request.
            if (field.defaultValue) {
                input.value = field.defaultValue;
            }

            // Every edit invalidates the signature and refreshes the cURL preview.
            input.addEventListener('input', () => {
                if (endpoint.signed && !field.derived) {
                    scheduleSignatureRefresh();
                }
                updateCurlPreview();
            });

            wrap.append(label, input);
            if (field.help) {
                wrap.append(el('span', 'hint', field.help));
            }
            host.append(wrap);
        });

        if (endpoint.signed) {
            scheduleSignatureRefresh();
        }
    }

    let signatureTimer = null;
    function scheduleSignatureRefresh() {
        clearTimeout(signatureTimer);
        signatureTimer = setTimeout(refreshSignature, 220);
    }

    /** Asks the server to sign the current payload, so the browser never holds the secrets. */
    async function refreshSignature() {
        const endpoint = tester.selected;
        if (!endpoint || !endpoint.signed) {
            return;
        }

        const signInput = document.querySelector('[data-field="Sign"]');
        if (!signInput) {
            return;
        }

        const value = (name) => document.querySelector(`[data-field="${name}"]`)?.value || '';

        try {
            const payload = await api('POST', '/api/cp/secrets/sign', {
                kind: endpoint.signKind,
                table: value('Table'),
                group: value('Group'),
                id: value('Id'),
            });
            signInput.value = payload.sign;
            updateCurlPreview();
        } catch (error) {
            signInput.value = '（無法計算簽章：' + error.message + '）';
        }
    }

    /** Whether the endpoint takes a body at all (GET/DELETE here are query-only). */
    function endpointHasBody(endpoint) {
        if (endpoint.method === 'GET') {
            return false;
        }

        return (endpoint.fields || []).some((field) => !field.query);
    }

    function collectRequest(endpoint) {
        const query = new URLSearchParams();
        const body = {};

        (endpoint.fields || []).forEach((field) => {
            const input = document.querySelector(`[data-field="${field.name}"]`);
            if (!input) {
                return;
            }

            const raw = input.value;
            if (raw === '') {
                // Keep required empties out so the server's own validation is what the operator sees.
                return;
            }

            if (field.query) {
                query.set(field.name, raw);
            } else {
                body[field.name] = raw;
            }
        });

        return { query, body, hasBody: endpointHasBody(endpoint) };
    }

    function buildUrl(endpoint, query) {
        const qs = query.toString();
        return qs ? endpoint.path + '?' + qs : endpoint.path;
    }

    /** Renders a copy-pasteable cURL equivalent of the current form state. */
    function updateCurlPreview() {
        const endpoint = tester.selected;
        if (!endpoint) {
            $('#test-curl').textContent = '';
            return;
        }

        const origin = window.location.origin;
        const { query, body, hasBody } = collectRequest(endpoint);
        const url = origin + buildUrl(endpoint, query);
        const needsSession = endpoint.path.startsWith('/api/cp');

        const lines = [`curl -s -X ${endpoint.method} '${url}'`];

        if (hasBody) {
            lines[lines.length - 1] += ' \\';
            lines.push(`  -H 'Content-Type: application/json'`);
            if (needsSession) {
                lines[lines.length - 1] += ' \\';
                lines.push(`  -H 'X-Ariri-CSRF: <登入後取得>' \\`);
                lines.push(`  -b 'ariri_cp_session=<登入後的 session>' \\`);
            }
            lines.push(`  -d '${JSON.stringify(body)}'`);
        }

        lines.push('');
        if (needsSession) {
            lines.push('# 此介面需要登入 session：請在瀏覽器 DevTools 的 Network 面板複製任一');
            lines.push('# /api/cp 請求的 Cookie 與 X-Ariri-CSRF，或直接用本頁測試器。');
        } else {
            lines.push('# 此介面不需要登入，簽章已包含在請求中，貼上即可執行。');
        }

        $('#test-curl').textContent = lines.join('\n');
    }

    async function sendTestRequest() {
        const endpoint = tester.selected;
        if (!endpoint) {
            return;
        }

        $('#test-error').textContent = '';
        const sendButton = $('#test-send');
        sendButton.disabled = true;
        sendButton.textContent = '傳送中…';

        const { query, body, hasBody } = collectRequest(endpoint);
        const url = buildUrl(endpoint, query);
        const started = performance.now();

        try {
            const headers = { 'Accept': 'application/json' };
            const init = {
                method: endpoint.method,
                headers,
                credentials: 'same-origin',
            };

            if (hasBody) {
                headers['Content-Type'] = 'application/json';
                init.body = JSON.stringify(body);
            }

            // The tester is part of the app, so it must obey the same CSRF rule as every other mutation.
            if (endpoint.method !== 'GET' && endpoint.path.startsWith('/api/cp') && state.csrf) {
                headers['X-Ariri-CSRF'] = state.csrf;
            }

            const response = await fetch(url, init);
            const elapsed = Math.round(performance.now() - started);
            const text = await response.text();

            let pretty = text;
            try {
                pretty = JSON.stringify(JSON.parse(text), null, 2);
            } catch {
                // Plain-text legacy responses are shown verbatim, which is exactly what a client sees.
            }

            tester.lastResponse = pretty;
            $('#test-response').textContent = pretty || '（空回應）';

            const status = $('#test-status');
            status.hidden = false;
            status.textContent = `${response.status} ${response.statusText}`;
            status.className = 'status-pill ' + (response.ok ? 'ok' : 'bad');
            $('#test-duration').textContent = `${elapsed} ms`;
            $('#test-response-copy').hidden = false;
        } catch (error) {
            $('#test-response').textContent = '請求失敗：' + error.message;
            $('#test-status').hidden = true;
            $('#test-error').textContent = '無法送出請求。若這是控制台 API，請確認仍在登入狀態。';
        } finally {
            sendButton.disabled = false;
            sendButton.textContent = '送出';
        }
    }

    function wireTester() {
        $('#test-endpoint').addEventListener('change', (event) => selectEndpoint(event.target.value));
        $('#test-send').addEventListener('click', sendTestRequest);
        $('#test-curl-copy').addEventListener('click', () => copyText($('#test-curl').textContent, 'cURL'));
        $('#test-response-copy').addEventListener('click', () => copyText(tester.lastResponse, '回應'));
    }

    // ---------------------------------------------------------------- audit view

    async function loadAudit() {
        const body = $('#audit-body');
        body.textContent = '';
        try {
            const payload = await api('GET', '/api/cp/audit?limit=200');
            const entries = payload.entries || [];
            $('#audit-empty').hidden = entries.length !== 0;

            entries.forEach((entry) => {
                const tr = el('tr');
                tr.append(el('td', 'muted', fmtTime(entry.atUnixMs)));
                tr.append(el('td', 'mono', entry.actor));
                tr.append(el('td', 'mono', entry.action));
                tr.append(el('td', 'mono', [entry.targetTable, entry.targetGroup, entry.targetId].filter(Boolean).join(' / ') || '—'));
                tr.append(el('td', entry.result === 'success' ? 'ok-text' : 'muted', entry.result));
                tr.append(el('td', 'muted small-cell', entry.detail || ''));
                body.append(tr);
            });
        } catch (error) {
            $('#audit-empty').hidden = false;
            $('#audit-empty').textContent = '無法載入稽核：' + error.message;
        }
    }

    // ---------------------------------------------------------------- docs view

    let docsCache = { markdown: '', openapi: '' };

    async function loadDocs() {
        if (docsCache.markdown) {
            $('#docs-content').textContent = docsCache.markdown;
            $('#openapi-content').textContent = docsCache.openapi;
            return;
        }

        try {
            const response = await fetch('/cp/docs/agent-guide.md', { credentials: 'same-origin', cache: 'no-cache' });
            docsCache.markdown = response.ok ? await response.text() : '（文件尚未部署）';
            const spec = await fetch('/cp/docs/openapi.json', { credentials: 'same-origin', cache: 'no-cache' });
            docsCache.openapi = spec.ok ? await spec.text() : '（OpenAPI 尚未部署）';
            $('#docs-content').textContent = docsCache.markdown;
            $('#openapi-content').textContent = docsCache.openapi;
        } catch (error) {
            $('#docs-content').textContent = '載入失敗：' + error.message;
        }
    }

    async function copyText(text, label) {
        try {
            await navigator.clipboard.writeText(text);
            toast(label + ' 已複製', 'ok');
        } catch {
            // Clipboard API requires a secure context; fall back to a selectable textarea.
            const area = document.createElement('textarea');
            area.value = text;
            document.body.append(area);
            area.select();
            document.execCommand('copy');
            area.remove();
            toast(label + ' 已複製', 'ok');
        }
    }

    function downloadText(text, filename, mime) {
        const blob = new Blob([text], { type: mime || 'text/plain;charset=utf-8' });
        const url = URL.createObjectURL(blob);
        const anchor = document.createElement('a');
        anchor.href = url;
        anchor.download = filename;
        document.body.append(anchor);
        anchor.click();
        anchor.remove();
        URL.revokeObjectURL(url);
    }

    // ---------------------------------------------------------------- wiring

    function wire() {
        $('#theme-toggle').addEventListener('click', cycleTheme);

        $('#login-form').addEventListener('submit', async (event) => {
            event.preventDefault();
            $('#login-error').textContent = '';
            try {
                const payload = await api('POST', '/api/cp/auth/login', {
                    userName: $('#login-user').value.trim(),
                    password: $('#login-password').value,
                });
                state.csrf = payload.csrfToken;
                state.user = payload.userName;
                state.mustChangePassword = payload.mustChangePassword;
                $('#login-password').value = '';
                if (state.mustChangePassword) {
                    showForcePassword();
                } else {
                    showApp();
                    showView(viewFromHash());
                }
            } catch (error) {
                if (error.status === 423) {
                    $('#login-error').textContent = '帳號已暫時鎖定，請稍後再試。';
                } else if (error.body && error.body.remainingAttempts !== undefined) {
                    $('#login-error').textContent = `帳號或密碼錯誤（剩餘 ${error.body.remainingAttempts} 次）`;
                } else {
                    $('#login-error').textContent = '登入失敗：' + error.message;
                }
            }
        });

        $('#force-password-form').addEventListener('submit', async (event) => {
            event.preventDefault();
            $('#force-password-error').textContent = '';

            if ($('#fp-new').value !== $('#fp-confirm').value) {
                $('#force-password-error').textContent = '兩次輸入的新密碼不一致。';
                return;
            }

            try {
                await api('POST', '/api/cp/auth/password', {
                    currentPassword: $('#fp-current').value,
                    newPassword: $('#fp-new').value,
                });
                state.mustChangePassword = false;
                toast('密碼已更新', 'ok');
                showApp();
                showView('data');
            } catch (error) {
                $('#force-password-error').textContent = (error.body && error.body.message) || ('更新失敗：' + error.message);
            }
        });

        $('#logout').addEventListener('click', async () => {
            try {
                await api('POST', '/api/cp/auth/logout', {});
            } catch {
                /* already gone */
            }
            state.csrf = null;
            state.user = null;
            showLogin();
        });

        $$('.nav-item').forEach((item) => {
            item.addEventListener('click', () => showView(item.dataset.view));
        });

        $('#group-filter').addEventListener('input', () => {
            state.groupPrefix = $('#group-filter').value;
            state.skip = 0;
            clearTimeout(window.__cpFilterTimer);
            window.__cpFilterTimer = setTimeout(loadRows, 250);
        });

        $('#id-filter').addEventListener('input', () => {
            state.idPrefix = $('#id-filter').value;
            state.skip = 0;
            clearTimeout(window.__cpFilterTimer);
            window.__cpFilterTimer = setTimeout(loadRows, 250);
        });

        $('#prev-page').addEventListener('click', () => {
            state.skip = Math.max(0, state.skip - state.take);
            loadRows();
        });

        $('#next-page').addEventListener('click', () => {
            state.skip += state.take;
            loadRows();
        });

        $('#new-row').addEventListener('click', () => {
            if (!state.activeTable) {
                toast('請先選擇或建立一個資料表', 'error');
                return;
            }
            openEditor('', '');
        });

        // Table sidebar tools: search, sort and create.
        $('#table-search').addEventListener('input', renderTables);
        $('#table-sort').addEventListener('change', renderTables);
        $('#table-new').addEventListener('click', createTablePrompt);
        $('#editor-cancel').addEventListener('click', closeEditor);
        $('#editor-save').addEventListener('click', saveEditor);

        $('#cache-clear-table').addEventListener('click', async () => {
            if (!state.activeTable) {
                toast('請先在「資料」頁選擇資料表', 'error');
                return;
            }
            if (!window.confirm(`清除「${state.activeTable}」的全部快取？`)) {
                return;
            }
            try {
                const payload = await api('POST', '/api/cp/cache/invalidate-table?table=' + encodeURIComponent(state.activeTable), {});
                toast(`已清除 ${payload.removed} 筆快取`, 'ok');
                await loadCache();
            } catch (error) {
                toast('清除失敗：' + error.message, 'error');
            }
        });

        wireSecrets();
        wireTester();
        $('#rotate-submit').addEventListener('click', rotateSecrets);
        $('#overlap-close').addEventListener('click', closeOverlap);

        $('#docs-copy').addEventListener('click', () => copyText(docsCache.markdown, 'Markdown 文件'));
        $('#docs-download').addEventListener('click', () => downloadText(docsCache.markdown, 'ariri-agent-guide.md', 'text/markdown;charset=utf-8'));
        $('#openapi-copy').addEventListener('click', () => copyText(docsCache.openapi, 'OpenAPI'));
        $('#openapi-download').addEventListener('click', () => downloadText(docsCache.openapi, 'ariri-openapi.json', 'application/json'));

        $('#password-change-form').addEventListener('submit', async (event) => {
            event.preventDefault();
            const message = $('#settings-password-msg');
            message.textContent = '';
            if ($('#set-new').value !== $('#set-confirm').value) {
                message.textContent = '兩次輸入的新密碼不一致。';
                return;
            }
            try {
                await api('POST', '/api/cp/auth/password', {
                    currentPassword: $('#set-current').value,
                    newPassword: $('#set-new').value,
                });
                $('#set-current').value = '';
                $('#set-new').value = '';
                $('#set-confirm').value = '';
                message.textContent = '已更新。';
                toast('密碼已更新', 'ok');
            } catch (error) {
                message.textContent = (error.body && error.body.message) || ('更新失敗：' + error.message);
            }
        });
    }

    // ---------------------------------------------------------------- boot

    async function boot() {
        loadTheme();
        wire();

        try {
            const payload = await api('GET', '/api/cp/auth/me');
            state.csrf = payload.csrfToken;
            state.user = payload.userName;
            state.mustChangePassword = payload.mustChangePassword;
            if (state.mustChangePassword) {
                showForcePassword();
            } else {
                showApp();
                showView(viewFromHash());
            }
        } catch {
            showLogin();
        }
    }

    document.addEventListener('DOMContentLoaded', boot);
})();
