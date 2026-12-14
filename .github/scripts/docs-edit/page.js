// What .github/scripts/docs-edit.py adds to every page it serves.
//
// Each block of the article that docfx built from a line of Markdown (it keeps
// the line on the block while that server builds the site) gets a pencil. The
// pencil opens the Markdown of the block in place of the block; saving writes
// it back to the file, and the page reloads once the server has rebuilt it, at
// the same place. Inside the side-by-side view (/_edit/), the page also tells
// the view where it is scrolled and which block is under the mouse, and
// follows the other columns.

const API = '/_edit/api/';
const PLACE_KEY = 'docs-edit-place:' + location.pathname;
// The line of the viewport the columns line up on, below the top so that the
// heading of the section being read is in it.
const READ_LINE = 80;

const article = document.querySelector('article');
const pageLang = (document.documentElement.lang || 'en').split('-')[0];
const folders = (document.querySelector('meta[name="docs-edit-langs"]')?.content ?? 'en').split(',');
const siteRoot = new URL(document.querySelector('meta[name="docfx:rel"]')?.content || './', location.href);
const pagePath = location.pathname.slice(siteRoot.pathname.length);
const framed = (() => {
    try {
        return window.parent !== window && window.parent.location.pathname.startsWith('/_edit/');
    } catch {
        return false;
    }
})();

// In the side-by-side view, one column speaks at a time: a column whose
// reader starts says so, and the view pauses the reader of the others.
if (framed) {
    const play = HTMLMediaElement.prototype.play;
    HTMLMediaElement.prototype.play = function (...args) {
        window.parent.postMessage({ source: 'docs-edit', type: 'reading' }, location.origin);
        return play.apply(this, args);
    };
}

const reducedMotion = matchMedia('(prefers-reduced-motion: reduce)');

const KINDS = {
    H1: 'heading', H2: 'heading', H3: 'heading', H4: 'heading', H5: 'heading', H6: 'heading',
    P: 'paragraph', PRE: 'code', TABLE: 'table', BLOCKQUOTE: 'quote', HR: 'rule',
};
const ALERT = 'div.NOTE, div.TIP, div.IMPORTANT, div.WARNING, div.CAUTION';
// What the site's scripts and this one put into an article.
const ADDED = '.translation-notice, .reader-listen, .docs-edit-box, script, style';

let units = null;
let byElement = new Map();
let editor = null;
let opening = false;
let hovered = null;
let hideTimer = 0;
let quietUntil = 0;
let pencilsOn = localStorage.getItem('docs-edit-pencils') !== 'off';

history.scrollRestoration = 'manual';

// The blocks that can be edited, in the order of the page: the children of the
// article that carry a Markdown line, a list item by item, and the children of
// each column of a row (docfx's :::row::: and :::column::: blocks, which it
// renders as section.row and div.column) as if they stood in the article. Each
// knows the
// section it sits in (the id of the heading above it, the English one on a
// translated page) and its rank there, which is how the columns of the
// side-by-side view find each other's blocks.
function collect() {
    if (units) {
        return units;
    }
    units = [];
    byElement = new Map();
    if (!article) {
        return units;
    }
    let section = '';
    let index = 0;
    let previous = null;
    const place = (el, unit) => {
        if (unit.kind === 'heading' && el.id) {
            section = el.id;
            index = 0;
        } else {
            index++;
        }
        Object.assign(unit, { el, section, index });
        units.push(unit);
        byElement.set(el, unit);
    };
    const add = (el, kind) => {
        const source = el.tagName === 'PRE' ? el.querySelector(':scope > code') : el;
        const file = source?.getAttribute('sourcefile');
        const line = Number(source?.getAttribute('sourcestartlinenumber'));
        if (file && file.endsWith('.md') && line) {
            previous = { kind, file, line };
            place(el, previous);
        } else if (!source?.hasAttribute('sourcefile') && previous && !el.matches(ADDED)) {
            // Raw HTML (a diagram and its alt text) gets no line from docfx:
            // the server finds it after the block before it.
            place(el, { kind: 'html', file: previous.file, line: 0, after: previous });
        }
    };
    const walk = container => {
        for (const child of container.children) {
            if (child.matches('section.row')) {
                for (const column of child.querySelectorAll(':scope > div.column')) {
                    walk(column);
                }
            } else if (child.matches('ul, ol')) {
                for (const item of child.children) {
                    if (item.tagName === 'LI') {
                        add(item, 'item');
                    }
                }
            } else if (child.matches(ALERT)) {
                add(child, 'quote');
            } else {
                add(child, KINDS[child.tagName] ?? 'html');
            }
        }
    };
    walk(article);
    return units;
}

function unitFrom(target) {
    collect();
    for (let el = target; el && el !== article; el = el.parentElement) {
        const unit = byElement.get(el);
        if (unit) {
            return unit;
        }
    }
    return null;
}

function nextLine(unit) {
    const all = collect();
    for (let i = all.indexOf(unit) + 1; i < all.length; i++) {
        if (all[i].file === unit.file && all[i].line) {
            return all[i].line;
        }
    }
    return 0;
}

function find(section, index) {
    return collect().find(u => u.section === section && u.index === index) ?? null;
}

// The file a block comes from, as the server names it: relative to docs/.
const docsPath = file => (pageLang === 'en' ? '' : pageLang + '/') + file;

function tell(message) {
    if (framed) {
        window.parent.postMessage({ source: 'docs-edit', ...message }, location.origin);
    }
}

function scrollInstant(top) {
    quietUntil = performance.now() + 300;
    window.scrollTo({ top, behavior: 'instant' });
}

// ---------------------------------------------------------------------------
// Messages

const toasts = document.createElement('div');
toasts.className = 'docs-edit-toasts';
toasts.setAttribute('aria-live', 'polite');

function toast(text, level = 'secondary', seconds = 6) {
    const box = document.createElement('div');
    box.className = `alert alert-${level} docs-edit-toast`;
    box.textContent = text;
    box.dataset.level = level;
    box.dataset.until = String(Date.now() + seconds * 1000);
    toasts.append(box);
    setTimeout(() => box.remove(), seconds * 1000);
}

// ---------------------------------------------------------------------------
// The pencil

const pencil = document.createElement('button');
pencil.type = 'button';
pencil.className = 'btn btn-sm docs-edit-pencil';
pencil.title = 'Edit the Markdown of this block';
pencil.setAttribute('aria-label', 'Edit the Markdown of this block');
pencil.innerHTML = '<i class="bi bi-pencil" aria-hidden="true"></i>';
pencil.hidden = true;

function hover(unit) {
    if (editor || opening) {
        return;
    }
    clearTimeout(hideTimer);
    if (hovered !== unit) {
        hovered?.el.classList.remove('docs-edit-hover');
        hovered = unit;
        unit.el.classList.add('docs-edit-hover');
        // While the page is read aloud, the other columns mark the block
        // being read, not the one under the mouse.
        if (!readerOpen()) {
            tell({ type: 'unit', section: unit.section, index: unit.index, scroll: false });
        }
    }
    const r = unit.el.getBoundingClientRect();
    pencil.style.top = `${r.top + window.scrollY - 12}px`;
    pencil.style.left = `${r.right + window.scrollX - 26}px`;
    pencil.hidden = false;
}

function unhover() {
    hovered?.el.classList.remove('docs-edit-hover');
    hovered = null;
    pencil.hidden = true;
    if (!editor && !readerOpen()) {
        tell({ type: 'unit-clear' });
    }
}

function scheduleUnhover() {
    clearTimeout(hideTimer);
    hideTimer = setTimeout(unhover, 400);
}

// ---------------------------------------------------------------------------
// The editor

async function openEditor(unit) {
    if (editor) {
        if (editor.dirty() || editor.saving) {
            editor.text.focus();
            return;
        }
        closeEditor();
    }
    unhover();
    const query = new URLSearchParams({ lang: pageLang, file: unit.file, line: unit.line, kind: unit.kind, next: nextLine(unit) });
    if (unit.after) {
        query.set('prev', unit.after.line);
        query.set('prevkind', unit.after.kind);
    }
    let block;
    opening = true;
    try {
        const response = await fetch(API + 'block?' + query);
        block = await response.json();
        if (!response.ok) {
            throw new Error(block.error);
        }
    } catch (error) {
        toast(String(error.message || error), 'warning');
        return;
    } finally {
        opening = false;
    }

    const box = document.createElement('div');
    box.className = 'docs-edit-box';
    box.setAttribute('role', 'group');
    const where = `${block.file}, ${block.start === block.end ? 'line ' + block.start : `lines ${block.start} to ${block.end}`}`;
    box.setAttribute('aria-label', 'Markdown of ' + where);
    const head = document.createElement('div');
    head.className = 'docs-edit-where';
    head.textContent = where;
    const text = document.createElement('textarea');
    text.className = 'form-control docs-edit-text';
    text.lang = document.documentElement.lang;
    text.spellcheck = true;
    text.value = block.text;
    const save = document.createElement('button');
    save.type = 'button';
    save.className = 'btn btn-primary btn-sm';
    save.textContent = 'Save';
    const cancel = document.createElement('button');
    cancel.type = 'button';
    cancel.className = 'btn btn-outline-secondary btn-sm';
    cancel.textContent = 'Cancel';
    const hint = document.createElement('span');
    hint.className = 'docs-edit-hint';
    hint.textContent = 'Ctrl+Enter saves, Esc cancels';
    const state = document.createElement('span');
    state.className = 'docs-edit-state';
    state.setAttribute('role', 'status');
    const foot = document.createElement('div');
    foot.className = 'docs-edit-foot';
    foot.append(save, cancel, hint, state);
    box.append(head, text, foot);

    unit.el.classList.add('docs-edit-hidden');
    unit.el.after(box);
    editor = {
        unit, box, text, block, state, saving: false,
        dirty: () => text.value !== block.text,
        busy(on, message) {
            text.readOnly = on;
            save.disabled = on;
            cancel.disabled = on;
            state.textContent = message ?? '';
        },
    };
    fit(text);
    text.addEventListener('input', () => fit(text));
    text.addEventListener('keydown', event => {
        // The page's own shortcuts (the reader's Space and arrows) stay out of the text.
        event.stopPropagation();
        if ((event.ctrlKey || event.metaKey) && (event.key === 'Enter' || event.key === 's')) {
            event.preventDefault();
            saveEditor();
        } else if (event.key === 'Escape') {
            event.preventDefault();
            cancelEditor();
        }
    });
    save.addEventListener('click', saveEditor);
    cancel.addEventListener('click', cancelEditor);
    text.focus({ preventScroll: true });
    const r = box.getBoundingClientRect();
    if (r.top < 0 || r.bottom > window.innerHeight) {
        box.scrollIntoView({ block: 'nearest' });
    }
    tell({ type: 'unit', section: unit.section, index: unit.index, scroll: true });
}

// The text area grows with what it holds, so the block keeps its place in
// the reading instead of becoming a box to scroll.
function fit(text) {
    text.style.height = 'auto';
    text.style.height = `${text.scrollHeight + 2}px`;
}

function closeEditor() {
    if (!editor) {
        return;
    }
    editor.box.remove();
    editor.unit.el.classList.remove('docs-edit-hidden');
    editor = null;
    tell({ type: 'unit-clear' });
}

function cancelEditor() {
    if (editor?.saving) {
        return;
    }
    if (editor?.dirty() && !confirm('Drop the changes to this block?')) {
        return;
    }
    closeEditor();
}

async function saveEditor() {
    if (!editor || editor.saving) {
        return;
    }
    if (!editor.dirty()) {
        closeEditor();
        return;
    }
    const current = editor;
    current.busy(true, 'Saving…');
    try {
        const response = await fetch(API + 'block', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json', 'X-Docs-Edit': '1' },
            body: JSON.stringify({
                lang: pageLang, file: current.unit.file, start: current.block.start, end: current.block.end,
                token: current.block.token, text: current.text.value,
            }),
        });
        const result = await response.json();
        if (!response.ok) {
            throw new Error(result.error);
        }
        if (result.unchanged) {
            closeEditor();
            return;
        }
        current.saving = true;
        current.busy(true, 'Saved, rebuilding the page…');
        // A build always follows a save; this only catches a server that went away.
        current.timer = setTimeout(() => {
            if (editor === current) {
                current.saving = false;
                current.busy(false, 'No build came back: is docs-edit.py still running?');
            }
        }, 90000);
    } catch (error) {
        current.busy(false, String(error.message || error));
    }
}

// ---------------------------------------------------------------------------
// Reloading at the same place

function placeOf(unit, el) {
    return { section: unit.section, index: unit.index, offset: el.getBoundingClientRect().top };
}

function topPlace() {
    const first = collect().find(u => {
        const r = u.el.getBoundingClientRect();
        return r.height > 0 && r.bottom > 0;
    });
    return first ? placeOf(first, first.el) : { y: window.scrollY };
}

function reloadKeepingPlace(extra = {}) {
    const place = editor ? placeOf(editor.unit, editor.box) : topPlace();
    // A message still on screen (the warning of the last build) outlives the
    // reload the audio of an edit brings a few seconds later.
    const kept = [...toasts.children].map(t => ({ text: t.textContent, level: t.dataset.level, until: Number(t.dataset.until) }));
    sessionStorage.setItem(PLACE_KEY, JSON.stringify({ ...place, flash: Boolean(editor?.saving), toasts: kept, ...extra }));
    if (editor) {
        clearTimeout(editor.timer);
        // The text is in the file now: nothing to ask before leaving.
        editor.saving = true;
    }
    location.reload();
}

function restorePlace() {
    const raw = sessionStorage.getItem(PLACE_KEY);
    if (!raw) {
        return;
    }
    sessionStorage.removeItem(PLACE_KEY);
    const place = JSON.parse(raw);
    const unit = place.section !== undefined ? find(place.section, place.index) : null;
    if (unit) {
        scrollInstant(unit.el.getBoundingClientRect().top + window.scrollY - place.offset);
        if (place.flash) {
            unit.el.classList.add('docs-edit-flash');
            setTimeout(() => unit.el.classList.remove('docs-edit-flash'), 2500);
        }
    } else if (place.y !== undefined) {
        scrollInstant(place.y);
    }
    for (const kept of place.toasts ?? []) {
        if (kept.until > Date.now() + 500) {
            toast(kept.text, kept.level, (kept.until - Date.now()) / 1000);
        }
    }
    for (const warning of place.warnings ?? []) {
        toast(`${warning.code}${warning.line ? ' (line ' + warning.line + ')' : ''}: ${warning.message}`, 'warning', 15);
    }
    if (place.audio) {
        toast('The audio of the edited blocks is ready.', 'success', 4);
    }
}

// ---------------------------------------------------------------------------
// Builds

function readerOpen() {
    return document.documentElement.classList.contains('reader-open');
}

function onEvent(event) {
    if (event.type === 'notice' && !framed) {
        toast(event.message, 'info', 10);
    }
    if (event.lang !== pageLang) {
        return;
    }
    if (event.type === 'building' && editor?.saving) {
        editor.state.textContent = 'Saved, rebuilding the page…';
    } else if (event.type === 'built') {
        if (!event.ok) {
            if (editor?.saving) {
                editor.saving = false;
                clearTimeout(editor.timer);
                editor.busy(false, 'The build failed: ' + event.error);
            } else if (!framed) {
                toast('The build failed: ' + event.error, 'danger', 15);
            }
            return;
        }
        const mine = event.changed.includes('*') || event.changed.includes(pagePath)
            || (editor?.saving && event.files.includes(docsPath(editor.unit.file)));
        if (!mine) {
            return;
        }
        if (editor && !editor.saving && editor.dirty()) {
            editor.state.textContent = 'The page was rebuilt from a change made elsewhere: saving checks the file first.';
            return;
        }
        const files = new Set(collect().map(u => docsPath(u.file)));
        const warnings = event.warnings.filter(w => files.has(w.file));
        reloadKeepingPlace({ warnings });
    } else if (event.type === 'audio' && event.pages.includes(pagePath) && !editor && !readerOpen()) {
        reloadKeepingPlace({ audio: true });
    }
}

function listen() {
    if (framed) {
        return;
    }
    const source = new EventSource(API + 'events');
    source.addEventListener('message', message => onEvent(JSON.parse(message.data)));
}

// ---------------------------------------------------------------------------
// The side-by-side view

// Where the page is scrolled, as the section at the reading line and how far
// into it: the same text sits at about the same fraction of its section in
// every language, whatever the length of the translation.
function sectionPlace() {
    const line = window.scrollY + READ_LINE;
    const headings = collect().filter(u => u.kind === 'heading' && u.section);
    let at = -1;
    for (let i = 0; i < headings.length; i++) {
        if (headings[i].el.getBoundingClientRect().top + window.scrollY <= line) {
            at = i;
        }
    }
    const top = at === -1 ? 0 : headings[at].el.getBoundingClientRect().top + window.scrollY;
    const next = at + 1 < headings.length
        ? headings[at + 1].el.getBoundingClientRect().top + window.scrollY
        : document.documentElement.scrollHeight;
    return { section: at === -1 ? '' : headings[at].section, frac: (line - top) / Math.max(1, next - top) };
}

function scrollToSection(section, frac) {
    const headings = collect().filter(u => u.kind === 'heading' && u.section);
    const at = section === '' ? -1 : headings.findIndex(u => u.section === section);
    if (section !== '' && at === -1) {
        return;
    }
    const top = at === -1 ? 0 : headings[at].el.getBoundingClientRect().top + window.scrollY;
    const next = at + 1 < headings.length
        ? headings[at + 1].el.getBoundingClientRect().top + window.scrollY
        : document.documentElement.scrollHeight;
    scrollInstant(top + frac * (next - top) - READ_LINE);
}

let peer = null;

// follow: the block is the one another column reads aloud. The reader keeps
// that block in the middle of its column, so this column does the same.
function showPeer(section, index, scroll, follow) {
    peer?.el.classList.remove('docs-edit-peer', 'docs-edit-read');
    peer = find(section, index);
    if (!peer) {
        return;
    }
    peer.el.classList.add('docs-edit-peer');
    peer.el.classList.toggle('docs-edit-read', Boolean(follow));
    const r = peer.el.getBoundingClientRect();
    if (scroll && follow) {
        quietUntil = performance.now() + 1200;
        window.scrollTo({
            top: r.top + window.scrollY - (window.innerHeight - r.height) / 2,
            behavior: reducedMotion.matches ? 'instant' : 'smooth',
        });
    } else if (scroll && (r.top < 0 || r.bottom > window.innerHeight)) {
        scrollInstant(r.top + window.scrollY - window.innerHeight / 3);
    }
}

// The reader marks the block it reads with reader-current. Each time the mark
// moves, the other columns are told, and this column stops reporting its
// scrolling while the reader brings the block to the middle: the others
// follow the block, not the scroll.
function watchReader() {
    let reading = null;
    new MutationObserver(() => {
        const current = article.querySelector('.reader-current');
        if (current === reading) {
            return;
        }
        reading = current;
        // The block another column read before is no longer the one to follow.
        if (current) {
            peer?.el.classList.remove('docs-edit-peer', 'docs-edit-read');
            peer = null;
        }
        const unit = current ? unitFrom(current) : null;
        if (unit) {
            quietUntil = performance.now() + 1200;
            tell({ type: 'unit', section: unit.section, index: unit.index, scroll: true, follow: true });
        } else {
            tell({ type: 'unit-clear' });
        }
    }).observe(article, { subtree: true, attributes: true, attributeFilter: ['class'] });
}

// Another column started to read: this one pauses, and keeps its place.
function hush() {
    const toggle = document.querySelector('.reader-toggle');
    if (toggle?.querySelector('.bi-pause-fill')) {
        toggle.click();
    }
}

function onParentMessage(event) {
    if (event.source !== window.parent || event.origin !== location.origin || event.data?.source !== 'docs-edit') {
        return;
    }
    const message = event.data;
    if (message.type === 'event') {
        onEvent(message.event);
    } else if (message.type === 'scroll-to') {
        scrollToSection(message.section, message.frac);
    } else if (message.type === 'peer') {
        showPeer(message.section, message.index, message.scroll, message.follow);
    } else if (message.type === 'hush') {
        hush();
    } else if (message.type === 'peer-clear') {
        peer?.el.classList.remove('docs-edit-peer', 'docs-edit-read');
        peer = null;
    } else if (message.type === 'pencils') {
        pencilsOn = message.on;
        if (!pencilsOn) {
            unhover();
        }
    }
}

// A link to a page of another language would put that language in this
// column: the view moves every column to that page instead.
function languageOf(url) {
    const first = url.pathname.split('/').filter(s => s !== '')[0];
    return folders.includes(first) && first !== 'en' ? first : 'en';
}

function onLinkClick(event) {
    const link = event.target.closest?.('a[href]');
    if (!link || event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey) {
        return;
    }
    const url = new URL(link.href, location.href);
    if (url.origin !== location.origin || languageOf(url) === pageLang) {
        return;
    }
    event.preventDefault();
    const root = languageOf(url) === 'en' ? '/' : `/${languageOf(url)}/`;
    tell({ type: 'navigate', page: url.pathname.slice(root.length), hash: url.hash });
}

// ---------------------------------------------------------------------------

function start() {
    document.body.append(pencil, toasts);
    if (framed) {
        document.documentElement.classList.add('docs-edit-framed');
        window.addEventListener('message', onParentMessage);
        document.addEventListener('click', onLinkClick, true);
        if (article) {
            watchReader();
        }
        let queued = false;
        window.addEventListener('scroll', () => {
            if (queued || performance.now() < quietUntil) {
                return;
            }
            queued = true;
            requestAnimationFrame(() => {
                queued = false;
                tell({ type: 'scrolled', ...sectionPlace() });
            });
        }, { passive: true });
    } else {
        const link = document.createElement('a');
        link.className = 'btn btn-sm btn-outline-secondary docs-edit-open';
        link.href = '/_edit/?page=' + encodeURIComponent(pagePath);
        link.innerHTML = '<i class="bi bi-layout-three-columns" aria-hidden="true"></i> Side by side';
        document.body.append(link);
    }
    // The theme of a column follows a change made in another one.
    window.addEventListener('storage', event => {
        if (event.key === 'theme') {
            const value = event.newValue ?? 'auto';
            const dark = value === 'dark' || (value === 'auto' && matchMedia('(prefers-color-scheme: dark)').matches);
            document.documentElement.setAttribute('data-bs-theme', dark ? 'dark' : 'light');
        } else if (event.key === 'docs-edit-pencils' && !framed) {
            pencilsOn = event.newValue !== 'off';
        }
    });
    if (article) {
        article.addEventListener('mouseover', event => {
            if (!pencilsOn || editor) {
                return;
            }
            const unit = unitFrom(event.target);
            if (unit) {
                hover(unit);
            }
        });
        article.addEventListener('mouseleave', scheduleUnhover);
        pencil.addEventListener('mouseenter', () => clearTimeout(hideTimer));
        pencil.addEventListener('mouseleave', scheduleUnhover);
        pencil.addEventListener('click', () => hovered && openEditor(hovered));
    }
    window.addEventListener('beforeunload', event => {
        if (editor && !editor.saving && editor.dirty()) {
            event.preventDefault();
        }
    });
    listen();
    tell({ type: 'page', lang: pageLang, page: pagePath, title: document.title, editable: collect().length > 0 });
}

// The blocks are found again whenever the article changes: the theme moves
// the English heading ids onto the headings of a translated page after this
// script has loaded, and the sections are named after those ids.
if (article) {
    new MutationObserver(() => {
        units = null;
    }).observe(article, { childList: true, subtree: true, attributes: true, attributeFilter: ['id'] });
}

// The theme loads main.js on its own time, after the page's load event at
// times. Its language selector is the last thing it adds to every page.
function themeStarted() {
    return new Promise(resolve => {
        if (document.querySelector('.language-select')) {
            resolve();
            return;
        }
        const observer = new MutationObserver(() => {
            if (document.querySelector('.language-select')) {
                observer.disconnect();
                resolve();
            }
        });
        observer.observe(document.body, { childList: true, subtree: true });
        setTimeout(() => {
            observer.disconnect();
            resolve();
        }, 4000);
    });
}

// Once the theme has run and the images have their size, so that a place
// restored is the place that was left.
async function ready() {
    await themeStarted();
    requestAnimationFrame(() => requestAnimationFrame(() => {
        units = null;
        start();
        restorePlace();
    }));
}

if (document.readyState === 'complete') {
    ready();
} else {
    window.addEventListener('load', ready, { once: true });
}
