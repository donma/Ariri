/* Monaco loader for the Data editor.
 *
 * The editor is loaded from a CDN as a progressive enhancement. Everything here degrades to the plain
 * <textarea> that already exists in the page, so the control plane keeps working with no network:
 *   - the CDN script is fetched with a timeout and a hard failure is caught, not thrown;
 *   - if Monaco never becomes available, `available` stays false and the caller keeps using the textarea;
 *   - the worker URLs are configured explicitly because the bundled AMD build does not know its own path.
 *
 * Monaco is deliberately first-party-hostile-free: no language workers are downloaded beyond what the
 * JSON language service needs, and the editor only ever holds a string, never HTML.
 */

(function () {
    'use strict';

    const CDN_BASE = 'https://cdn.jsdelivr.net/npm/monaco-editor@0.52.2/min/vs';
    const LOAD_TIMEOUT_MS = 6000;

    const state = {
        loading: null,
        available: false,
        editor: null,
        theme: null,
        hostId: 'ed-data-monaco',
        textareaId: 'ed-data',
        hintId: 'ed-data-hint',
        onDirty: null,
    };

    function hint(message) {
        const node = document.getElementById(state.hintId);
        if (node) {
            node.textContent = message || '';
        }
    }

    /** Loads the AMD loader and Monaco itself. Resolves to true only when the editor is usable. */
    function load() {
        if (state.loading) {
            return state.loading;
        }

        state.loading = new Promise((resolve) => {
            let settled = false;
            const finish = (ok) => {
                if (settled) {
                    return;
                }
                settled = true;
                state.available = ok;
                hint(ok ? '' : '無法載入 Monaco（離線或 CDN 被封鎖），已改用純文字編輯器。');
                resolve(ok);
            };

            // A CDN that never answers must not hang the editor forever.
            const timer = setTimeout(() => finish(false), LOAD_TIMEOUT_MS);

            const script = document.createElement('script');
            script.src = CDN_BASE + '/loader.js';
            script.async = true;
            script.onerror = () => {
                clearTimeout(timer);
                finish(false);
            };
            script.onload = () => {
                if (typeof window.require !== 'function') {
                    clearTimeout(timer);
                    finish(false);
                    return;
                }

                window.require.config({ paths: { vs: CDN_BASE } });

                // Monaco's JSON language service normally spawns a worker from a blob URL. Pointing it at
                // the CDN copy keeps the CSP simple and avoids a cross-origin blob. A failure here only
                // costs validation, so it must not make the whole editor unavailable.
                window.MonacoEnvironment = {
                    getWorkerUrl: function () {
                        return 'data:text/javascript;charset=utf-8,' + encodeURIComponent(
                            'self.MonacoEnvironment={baseUrl:"' + CDN_BASE + '/"};'
                            + 'importScripts("' + CDN_BASE + '/base/worker/workerMain.js");');
                    },
                };

                try {
                    window.require(['vs/editor/editor.main'], function () {
                        clearTimeout(timer);
                        finish(true);
                    }, function () {
                        clearTimeout(timer);
                        finish(false);
                    });
                } catch {
                    clearTimeout(timer);
                    finish(false);
                }
            };

            document.head.appendChild(script);
        });

        return state.loading;
    }

    /** Resolves the theme Monaco should use, matching the page rather than guessing. */
    function currentTheme() {
        if (state.theme === 'light' || state.theme === 'dark') {
            return state.theme;
        }

        const explicit = document.documentElement.getAttribute('data-theme');
        if (explicit === 'light' || explicit === 'dark') {
            return explicit;
        }

        return window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches
            ? 'dark'
            : 'light';
    }

    /** Creates the editor once, then reuses it. */
    function ensure() {
        if (state.editor || !state.available) {
            return state.editor;
        }

        const host = document.getElementById(state.hostId);
        if (!host || typeof window.monaco === 'undefined') {
            return null;
        }

        state.theme = currentTheme();
        state.editor = window.monaco.editor.create(host, {
            value: '',
            language: 'json',
            theme: state.theme === 'light' ? 'vs' : 'vs-dark',
            automaticLayout: true,
            minimap: { enabled: false },
            scrollBeyondLastLine: false,
            fontSize: 12.5,
            fontFamily: '"JetBrains Mono", "SFMono-Regular", ui-monospace, Menlo, Consolas, monospace',
            tabSize: 2,
            renderWhitespace: 'selection',
            wordWrap: 'on',
            lineNumbers: 'on',
            padding: { top: 10, bottom: 10 },
        });

        state.editor.onDidChangeModelContent(() => {
            if (state.onDirty) {
                state.onDirty();
            }
        });

        return state.editor;
    }

    /** Switches between Monaco and the textarea for the current theme. */
    function applyTheme(theme) {
        // Remember the choice even when the editor does not exist yet: the control plane applies the
        // theme before the modal is ever opened, so a lost value would leave the editor on its default.
        state.theme = theme === 'light' ? 'light' : 'dark';

        if (state.editor && window.monaco) {
            window.monaco.editor.setTheme(state.theme === 'light' ? 'vs' : 'vs-dark');
        }
    }

    /**
     * Prepares the editor for a value. Returns true when Monaco is in use, so the caller knows which
     * element to read on save.
     */
    async function attach(value, onDirty) {
        state.onDirty = onDirty || null;
        const ok = await load();

        const textarea = document.getElementById(state.textareaId);
        const host = document.getElementById(state.hostId);
        if (!ok || !textarea || !host) {
            // Monaco unavailable: leave the textarea visible and owning the value.
            if (host) {
                host.hidden = true;
            }
            if (textarea) {
                textarea.hidden = false;
            }
            return false;
        }

        const editor = ensure();
        if (!editor) {
            return false;
        }

        // ensure() may have created the editor with a theme resolved from the page; re-assert the
        // remembered theme so a toggle that happened before the modal opened still wins.
        if (state.theme) {
            window.monaco.editor.setTheme(state.theme === 'light' ? 'vs' : 'vs-dark');
        }

        host.hidden = false;
        textarea.hidden = true;
        editor.setValue(value || '');
        // Focus after layout so the cursor lands in the visible editor.
        setTimeout(() => editor.focus(), 30);
        return true;
    }

    /**
     * Current editor text, or null when the textarea is in charge. The caller treats null as
     * "read the textarea instead", so this must only return a string when Monaco really owns the value.
     */
    function read() {
        const textarea = document.getElementById(state.textareaId);
        const monacoOwnsValue = state.available && state.editor !== null && textarea !== null && textarea.hidden;
        return monacoOwnsValue ? state.editor.getValue() : null;
    }

    function dispose() {
        if (state.editor) {
            const model = state.editor.getModel();
            state.editor.dispose();
            // The model is created implicitly by setValue; dispose it so repeated open/close does not leak.
            if (model) {
                model.dispose();
            }
            state.editor = null;
        }
    }

    window.AririMonaco = {
        load: load,
        attach: attach,
        read: read,
        applyTheme: applyTheme,
        dispose: dispose,
        get available() {
            return state.available;
        },
    };
})();