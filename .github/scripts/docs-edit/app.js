// The side-by-side view of .github/scripts/docs-edit.py: one page of the site
// in each language, a column each. The pages run page.js, which edits them and
// tells this view where they are; the view keeps the columns on the same page
// and at the same place, relays the builds the server reports, and shows the
// state of each translation against the English page.

const LABELS = { en: 'English', fr: 'Français', zh: '简体中文' };

const pageLabel = document.getElementById('page');
const builds = document.getElementById('builds');
const notice = document.getElementById('notice');
const grid = document.getElementById('columns');
const sync = document.getElementById('sync');
const pencils = document.getElementById('pencils');
const langButtons = document.getElementById('langs');

const columns = new Map();
const chips = new Map();
let page = new URLSearchParams(location.search).get('page') || localStorage.getItem('docs-edit-page') || 'index.html';
let statusAsked = 0;
let statusTimer = 0;

sync.checked = localStorage.getItem('docs-edit-sync') !== 'off';
pencils.checked = localStorage.getItem('docs-edit-pencils') !== 'off';

function element(tag, className, text) {
    const el = document.createElement(tag);
    if (className) {
        el.className = className;
    }
    if (text !== undefined) {
        el.textContent = text;
    }
    return el;
}

function button(className, text) {
    const b = element('button', className, text);
    b.type = 'button';
    return b;
}

const urlOf = (lang, path) => (lang === 'en' ? '/' : `/${lang}/`) + path;

function post(column, message) {
    column.frame.contentWindow?.postMessage({ source: 'docs-edit', ...message }, location.origin);
}

function showNotice(text, level = 'info') {
    notice.className = `edit-notice alert alert-${level}`;
    notice.replaceChildren(element('span', '', text));
    const close = button('btn-close', '');
    close.setAttribute('aria-label', 'Close');
    close.addEventListener('click', () => {
        notice.hidden = true;
    });
    notice.append(close);
    notice.hidden = false;
}

// ---------------------------------------------------------------------------
// Columns

function makeColumn(lang) {
    const section = element('section', 'edit-column');
    section.dataset.lang = lang;
    const head = element('div', 'edit-column-head');
    const state = element('span', 'badge edit-state');
    state.hidden = true;
    const more = button('btn btn-sm btn-link edit-more', 'What changed');
    more.hidden = true;
    more.setAttribute('aria-expanded', 'false');
    const stampButton = button('btn btn-sm btn-outline-primary edit-stamp', 'Mark up to date');
    stampButton.hidden = true;
    head.append(element('span', 'edit-lang', LABELS[lang] ?? lang), state, more, stampButton);
    const panel = element('div', 'edit-panel');
    panel.hidden = true;
    const frame = document.createElement('iframe');
    frame.title = LABELS[lang] ?? lang;
    section.append(head, panel, frame);
    grid.append(section);

    const column = { lang, section, state, more, stampButton, panel, frame, page };
    frame.src = urlOf(lang, page);
    more.addEventListener('click', () => {
        panel.hidden = !panel.hidden;
        more.setAttribute('aria-expanded', String(!panel.hidden));
    });
    stampButton.addEventListener('click', () => stamp(column));
    columns.set(lang, column);

    const toggle = button('btn btn-outline-secondary', LABELS[lang] ?? lang);
    toggle.setAttribute('aria-pressed', 'true');
    toggle.addEventListener('click', () => {
        const visible = [...columns.values()].filter(c => !c.section.hidden);
        if (!section.hidden && visible.length === 1) {
            return;
        }
        section.hidden = !section.hidden;
        toggle.setAttribute('aria-pressed', String(!section.hidden));
        toggle.classList.toggle('active', !section.hidden);
        layout();
    });
    toggle.classList.add('active');
    column.toggle = toggle;
    langButtons.append(toggle);
}

function layout() {
    const visible = [...columns.values()].filter(c => !c.section.hidden);
    grid.style.gridTemplateColumns = `repeat(${visible.length}, minmax(0, 1fr))`;
    localStorage.setItem('docs-edit-langs', JSON.stringify(visible.map(c => c.lang)));
}

function setPage(path, from, hash = '') {
    page = path;
    pageLabel.textContent = path;
    document.title = `${path}: docs side by side`;
    history.replaceState(null, '', '?page=' + encodeURIComponent(path));
    localStorage.setItem('docs-edit-page', path);
    for (const column of columns.values()) {
        if (column !== from && column.page !== path) {
            column.page = path;
            column.frame.src = urlOf(column.lang, path) + hash;
        }
    }
    refreshStatus();
}

window.addEventListener('message', event => {
    if (event.origin !== location.origin || event.data?.source !== 'docs-edit') {
        return;
    }
    const from = [...columns.values()].find(c => c.frame.contentWindow === event.source);
    if (!from) {
        return;
    }
    const message = event.data;
    const others = [...columns.values()].filter(c => c !== from);
    if (message.type === 'page') {
        if (message.lang !== from.lang) {
            // A way out of the column's language the page could not catch.
            from.frame.src = urlOf(from.lang, message.page);
            return;
        }
        from.page = message.page;
        if (message.page !== page) {
            setPage(message.page, from);
        }
    } else if (message.type === 'navigate') {
        from.page = null;
        setPage(message.page, null, message.hash || '');
    } else if (message.type === 'scrolled' && sync.checked) {
        for (const column of others) {
            post(column, { type: 'scroll-to', section: message.section, frac: message.frac });
        }
    } else if (message.type === 'unit') {
        for (const column of others) {
            post(column, {
                type: 'peer', section: message.section, index: message.index,
                scroll: message.scroll && sync.checked, follow: Boolean(message.follow),
            });
        }
    } else if (message.type === 'reading') {
        for (const column of others) {
            post(column, { type: 'hush' });
        }
    } else if (message.type === 'unit-clear') {
        for (const column of others) {
            post(column, { type: 'peer-clear' });
        }
    }
});

// ---------------------------------------------------------------------------
// The state of the translations

function refreshStatus() {
    clearTimeout(statusTimer);
    statusTimer = setTimeout(loadStatus, 200);
}

async function loadStatus() {
    const asked = ++statusAsked;
    let data;
    try {
        const response = await fetch('/_edit/api/status?page=' + encodeURIComponent(page));
        data = await response.json();
    } catch {
        return;
    }
    if (asked !== statusAsked) {
        return;
    }
    for (const column of columns.values()) {
        renderStatus(column, data.source ? data.langs[column.lang] : null);
    }
}

const STATES = {
    reference: ['Reference', 'text-bg-secondary', 'The English page, which the translations follow'],
    ok: ['In step with English', 'text-bg-success', 'Stamped from the English page as it is now'],
    stale: ['English changed', 'text-bg-warning', 'The English page changed since this translation was stamped'],
    unstamped: ['Not stamped', 'text-bg-warning', 'No source_hash: nothing tells which English version this follows'],
    missing: ['Not translated', 'text-bg-danger', 'This language has no such page'],
};

function renderStatus(column, info) {
    const { state, more, stampButton, panel } = column;
    state.hidden = more.hidden = stampButton.hidden = true;
    panel.replaceChildren();
    if (!info) {
        panel.hidden = true;
        return;
    }
    const [text, className, title] = STATES[info.state] ?? [info.state, 'text-bg-secondary', ''];
    state.textContent = text;
    state.className = `badge edit-state ${className}`;
    state.title = `${title} (${info.file})`;
    state.hidden = false;
    stampButton.textContent = info.state === 'unstamped' ? 'Stamp' : 'Mark up to date';
    stampButton.hidden = !(info.state === 'stale' || info.state === 'unstamped');
    stampButton.title = `Record that ${info.file} now follows the English page as it is (docs-i18n.py stamp)`;

    const problems = info.problems ?? [];
    if (info.diff) {
        panel.append(element('p', 'edit-panel-title',
            'What the English page changed since this translation was stamped. Carry it over, then mark the page up to date.'));
        const diff = element('pre', 'edit-diff');
        const signs = { add: '+', del: '-', same: ' ', hunk: '' };
        for (const line of info.diff) {
            const row = element('span', `edit-diff-${line.kind}`, signs[line.kind]);
            for (const [text, changed] of line.parts) {
                row.append(changed ? element('mark', '', text) : text);
            }
            row.append('\n');
            diff.append(row);
        }
        panel.append(diff);
    } else if (info.state === 'stale') {
        panel.append(element('p', 'edit-panel-title',
            'The English text this translation was stamped from is not in the repository: compare with the English column.'));
    }
    if (problems.length > 0) {
        panel.append(element('p', 'edit-panel-title', 'Where this page is not shaped like the English one (docs-i18n.py check):'));
        const list = element('ul', 'edit-problems');
        for (const problem of problems) {
            list.append(element('li', '', (problem.line ? `line ${problem.line}: ` : '') + problem.message));
        }
        panel.append(list);
    }
    if (panel.childElementCount > 0) {
        more.textContent = info.diff || info.state === 'stale'
            ? 'What changed' + (problems.length ? ` (+${problems.length})` : '')
            : `${problems.length} difference${problems.length > 1 ? 's' : ''}`;
        more.hidden = false;
    } else {
        panel.hidden = true;
    }
    more.setAttribute('aria-expanded', String(!panel.hidden));
}

async function stamp(column) {
    column.stampButton.disabled = true;
    try {
        const response = await fetch('/_edit/api/stamp', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', 'X-Docs-Edit': '1' },
            body: JSON.stringify({ lang: column.lang, page }),
        });
        const result = await response.json();
        if (!response.ok) {
            throw new Error(result.error);
        }
        column.panel.hidden = true;
        refreshStatus();
    } catch (error) {
        showNotice(`${LABELS[column.lang] ?? column.lang}: ${error.message || error}`, 'warning');
    } finally {
        column.stampButton.disabled = false;
    }
}

// ---------------------------------------------------------------------------
// Builds

function chip(lang) {
    if (!chips.has(lang)) {
        const b = button('btn btn-sm edit-build', '');
        b.dataset.state = 'idle';
        b.addEventListener('click', () => {
            if (b.details) {
                showNotice(b.details, b.dataset.state === 'failed' ? 'danger' : 'warning');
            }
        });
        builds.append(b);
        chips.set(lang, b);
    }
    return chips.get(lang);
}

function renderBuild(event) {
    const b = chip(event.lang);
    const name = event.lang.toUpperCase();
    b.details = '';
    if (event.type === 'building') {
        b.dataset.state = 'building';
        b.replaceChildren(element('span', 'spinner-border spinner-border-sm', ''), ` ${name}`);
        b.title = `${name}: building (${event.kind === 'full' ? 'the whole language' : 'its articles'})`;
        return;
    }
    if (!event.ok) {
        b.dataset.state = 'failed';
        b.replaceChildren(element('i', 'bi bi-x-circle', ''), ` ${name}`);
        b.details = `${name}: the build failed. ${event.error}`;
        b.title = b.details;
        return;
    }
    const warnings = event.warnings ?? [];
    b.dataset.state = warnings.length ? 'warned' : 'ok';
    b.replaceChildren(element('i', warnings.length ? 'bi bi-exclamation-triangle' : 'bi bi-check-circle', ''),
        ` ${name} ${event.seconds} s`);
    b.details = warnings.map(w => `${w.file}${w.line ? ':' + w.line : ''}: ${w.code}, ${w.message}`).join('\n');
    b.title = `${name}: built in ${event.seconds} s` + (warnings.length ? `, ${warnings.length} warning(s)\n${b.details}` : '');
}

function onServerEvent(event) {
    if (event.type === 'hello') {
        if (columns.size === 0) {
            const kept = JSON.parse(localStorage.getItem('docs-edit-langs') || 'null');
            for (const lang of event.langs) {
                makeColumn(lang);
                if (Array.isArray(kept) && kept.length > 0 && !kept.includes(lang)) {
                    columns.get(lang).toggle.click();
                }
            }
            layout();
            setPage(page, null);
        }
        for (const latest of event.latest) {
            renderBuild(latest);
        }
        return;
    }
    if (event.type === 'building' || event.type === 'built') {
        renderBuild(event);
    }
    if (event.type === 'built' && event.ok) {
        refreshStatus();
    } else if (event.type === 'notice') {
        showNotice(event.message);
    }
    for (const column of columns.values()) {
        post(column, { type: 'event', event });
    }
}

new EventSource('/_edit/api/events').addEventListener('message', message => onServerEvent(JSON.parse(message.data)));

// ---------------------------------------------------------------------------
// Switches

sync.addEventListener('change', () => localStorage.setItem('docs-edit-sync', sync.checked ? 'on' : 'off'));

pencils.addEventListener('change', () => {
    localStorage.setItem('docs-edit-pencils', pencils.checked ? 'on' : 'off');
    for (const column of columns.values()) {
        post(column, { type: 'pencils', on: pencils.checked });
    }
});

// The theme is the site's own setting: the columns follow it through the
// storage event a change raises in every other page of the site.
function applyTheme(value) {
    const dark = value === 'dark' || (value === 'auto' && matchMedia('(prefers-color-scheme: dark)').matches);
    document.documentElement.setAttribute('data-bs-theme', dark ? 'dark' : 'light');
}

document.getElementById('theme').addEventListener('click', () => {
    const next = document.documentElement.getAttribute('data-bs-theme') === 'dark' ? 'light' : 'dark';
    localStorage.setItem('theme', next);
    applyTheme(next);
});

window.addEventListener('storage', event => {
    if (event.key === 'theme') {
        applyTheme(event.newValue ?? 'auto');
    }
});
