// The audio version of a page. .github/scripts/docs-audio.py stamps every
// block of a narrated page that has audio (a heading, a paragraph, a list
// item, an alert) with data-audio, the name of its file. A page without a
// stamped block gets no reader. Code listings and tables carry no audio, so
// the reading steps over them.
//
// The reader plays the blocks one after the other, marks the one being read
// and keeps it in view. While it is open, a click on a block reads from there,
// Space plays or pauses, the left and right arrows step a block and Escape
// closes. The speed is remembered, and so is the block reached on each page.

const strings = {
    en: {
        listen: 'Listen to this page',
        region: 'Audio version of the page',
        play: 'Play',
        pause: 'Pause',
        previous: 'Previous paragraph',
        next: 'Next paragraph',
        speed: 'Playback speed',
        close: 'Close the reader',
        hint: 'Space: play or pause · ← →: paragraph · click a paragraph to read from there',
    },
    fr: {
        listen: 'Écouter cette page',
        region: 'Version audio de la page',
        play: 'Lecture',
        pause: 'Pause',
        previous: 'Paragraphe précédent',
        next: 'Paragraphe suivant',
        speed: 'Vitesse de lecture',
        close: 'Fermer le lecteur',
        hint: 'Espace : lecture ou pause · ← → : paragraphe · clic sur un paragraphe : lire à partir de là',
    },
};

const rates = [0.7, 0.85, 1, 1.15, 1.3, 1.5];

// Storage is refused in some private modes: the reader then works without
// remembering anything.
function stored(key) {
    try {
        return localStorage.getItem(key);
    } catch {
        return null;
    }
}

function store(key, value) {
    try {
        if (value === null) {
            localStorage.removeItem(key);
        } else {
            localStorage.setItem(key, value);
        }
    } catch {
        // Nothing to remember with.
    }
}

function icon(name) {
    const i = document.createElement('i');
    i.className = 'bi bi-' + name;
    i.setAttribute('aria-hidden', 'true');
    return i;
}

// A button that shows an icon alone says what it does in its label.
function iconButton(className, name, label) {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = className;
    button.title = label;
    button.setAttribute('aria-label', label);
    button.append(icon(name));
    return button;
}

// lang is the language of the page, audioRoot the folder its audio files are
// served from.
export function initReader({ lang, audioRoot }) {
    const article = document.querySelector('article');
    const blocks = article ? [...article.querySelectorAll('[data-audio]')] : [];
    if (blocks.length === 0) {
        return;
    }

    const text = strings[lang] ?? strings.en;
    const positionKey = 'docs-reader-position:' + location.pathname;
    const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
    const audio = new Audio();
    // Fetches the block after the one being read, so that the voice does not
    // stop between two blocks for the time of a download.
    const ahead = new Audio();
    ahead.preload = 'auto';

    let index = 0;
    let loaded = -1;
    let open = false;
    let playing = false;
    let finished = false;
    let failures = 0;
    let rate = Number(stored('docs-reader-rate')) || 1;

    const listen = document.createElement('button');
    listen.type = 'button';
    listen.className = 'btn btn-outline-primary btn-sm';
    listen.append(icon('headphones'), ' ' + text.listen);
    const listenLine = document.createElement('p');
    listenLine.className = 'reader-listen d-print-none';
    listenLine.append(listen);
    const title = article.querySelector('h1');
    if (title) {
        title.after(listenLine);
    } else {
        article.prepend(listenLine);
    }

    const toggleIcon = icon('play-fill');
    const toggleText = document.createElement('span');
    const toggleButton = document.createElement('button');
    toggleButton.type = 'button';
    toggleButton.className = 'btn btn-primary btn-sm reader-toggle';
    toggleButton.append(toggleIcon, ' ', toggleText);
    const previousButton = iconButton('btn btn-outline-secondary btn-sm', 'skip-backward-fill', text.previous);
    const nextButton = iconButton('btn btn-outline-secondary btn-sm', 'skip-forward-fill', text.next);
    const speed = document.createElement('select');
    speed.className = 'form-select form-select-sm';
    speed.setAttribute('aria-label', text.speed);
    for (const value of rates) {
        const option = document.createElement('option');
        option.value = value;
        option.textContent = value.toLocaleString(lang) + '×';
        speed.append(option);
    }
    speed.value = rates.includes(rate) ? rate : 1;
    const position = document.createElement('span');
    position.className = 'reader-position text-secondary';
    const hint = document.createElement('span');
    hint.className = 'reader-hint text-secondary';
    hint.textContent = text.hint;
    const closeButton = document.createElement('button');
    closeButton.type = 'button';
    closeButton.className = 'btn-close';
    closeButton.title = text.close;
    closeButton.setAttribute('aria-label', text.close);

    const controls = document.createElement('div');
    controls.className = 'container-xxl';
    controls.append(toggleButton, previousButton, nextButton, speed, position, hint, closeButton);
    const bar = document.createElement('div');
    bar.className = 'reader-bar border-top d-print-none';
    bar.setAttribute('role', 'region');
    bar.setAttribute('aria-label', text.region);
    bar.hidden = true;
    bar.append(controls);
    document.body.append(bar);

    const url = block => new URL(block.dataset.audio + '.mp3', audioRoot).href;

    // The media keys of a keyboard or a headset drive the reader while it is
    // open, and are given back when it closes.
    function bindMediaKeys(bound) {
        if (!('mediaSession' in navigator)) {
            return;
        }
        navigator.mediaSession.metadata = bound ? new MediaMetadata({ title: document.title }) : null;
        navigator.mediaSession.setActionHandler('play', bound ? play : null);
        navigator.mediaSession.setActionHandler('pause', bound ? pause : null);
        navigator.mediaSession.setActionHandler('previoustrack', bound ? () => step(-1) : null);
        navigator.mediaSession.setActionHandler('nexttrack', bound ? () => step(1) : null);
    }

    // A block inside a collapsed or unselected part of the page (a tab that is
    // not shown) is passed over: it would be read while nothing shows it.
    function neighbour(from, direction) {
        for (let i = from + direction; i >= 0 && i < blocks.length; i += direction) {
            if (blocks[i].getClientRects().length > 0) {
                return i;
            }
        }
        return -1;
    }

    function render() {
        toggleIcon.className = 'bi bi-' + (playing ? 'pause-fill' : 'play-fill');
        toggleText.textContent = playing ? text.pause : text.play;
    }

    function mark(scroll) {
        article.querySelector('.reader-current')?.classList.remove('reader-current');
        const block = blocks[index];
        block.classList.add('reader-current');
        if (scroll) {
            block.scrollIntoView({ block: 'center', behavior: reducedMotion.matches ? 'auto' : 'smooth' });
        }
        position.textContent = `${index + 1} / ${blocks.length}`;
        store(positionKey, block.dataset.audio);
    }

    function play() {
        if (finished) {
            finished = false;
            index = neighbour(-1, 1);
            loaded = -1;
            mark(true);
        }
        if (loaded !== index) {
            audio.src = url(blocks[index]);
            loaded = index;
            const following = neighbour(index, 1);
            if (following !== -1) {
                ahead.src = url(blocks[following]);
            }
        }
        // Loading a file sets the speed back to the default one.
        audio.defaultPlaybackRate = rate;
        audio.playbackRate = rate;
        playing = true;
        // play() is rejected for three reasons. The browser refuses to start a
        // sound: the reader shows itself paused. The file cannot be played:
        // that is the error event's business. A step was taken before the
        // file started: nothing failed.
        audio.play().catch(error => {
            if (error.name === 'NotAllowedError') {
                pause();
            }
        });
        render();
    }

    function pause() {
        audio.pause();
        playing = false;
        render();
    }

    function step(direction) {
        const target = neighbour(index, direction);
        if (target === -1) {
            // Past the last block: the page has been read, and the next
            // reading starts from its top.
            if (direction > 0) {
                pause();
                finished = true;
                store(positionKey, null);
            }
            return;
        }
        finished = false;
        index = target;
        mark(true);
        if (playing) {
            play();
        }
    }

    function show() {
        const reached = blocks.findIndex(block => block.dataset.audio === stored(positionKey));
        index = reached !== -1 && blocks[reached].getClientRects().length > 0 ? reached : neighbour(-1, 1);
        if (index === -1) {
            return;
        }
        open = true;
        bar.hidden = false;
        document.documentElement.classList.add('reader-open');
        bindMediaKeys(true);
        mark(true);
        play();
        // The bar is the last thing in the page: without this, someone using
        // the keyboard would cross the whole article to reach its controls.
        toggleButton.focus({ preventScroll: true });
    }

    function close() {
        pause();
        bindMediaKeys(false);
        open = false;
        bar.hidden = true;
        document.documentElement.classList.remove('reader-open');
        article.querySelector('.reader-current')?.classList.remove('reader-current');
        listen.focus();
    }

    const toggle = () => (playing ? pause() : play());

    audio.addEventListener('ended', () => step(1));
    audio.addEventListener('playing', () => {
        failures = 0;
    });
    // A file that cannot be played costs its block, not the rest of the page.
    // Two in a row is the network rather than a file: the reading stops on
    // the second, the place is kept, and Play tries that block again.
    audio.addEventListener('error', () => {
        if (!playing) {
            return;
        }
        failures++;
        if (failures < 2) {
            step(1);
            return;
        }
        failures = 0;
        loaded = -1;
        pause();
    });

    listen.addEventListener('click', () => (open ? toggle() : show()));
    toggleButton.addEventListener('click', toggle);
    previousButton.addEventListener('click', () => step(-1));
    nextButton.addEventListener('click', () => step(1));
    closeButton.addEventListener('click', close);
    speed.addEventListener('change', () => {
        rate = Number(speed.value);
        audio.defaultPlaybackRate = rate;
        audio.playbackRate = rate;
        store('docs-reader-rate', String(rate));
    });

    // Reading from a block on a click only while the reader is open, and never
    // on a link or while text is being selected: the page keeps its usual
    // behaviour for someone who is not listening.
    article.addEventListener('click', event => {
        if (!open || event.target.closest('a, button, input, select, summary') || String(getSelection()) !== '') {
            return;
        }
        const at = blocks.indexOf(event.target.closest('[data-audio]'));
        if (at === -1) {
            return;
        }
        finished = false;
        index = at;
        loaded = -1;
        mark(false);
        play();
    });

    document.addEventListener('keydown', event => {
        const target = event.target instanceof Element ? event.target : document.body;
        if (!open || event.ctrlKey || event.metaKey || event.altKey
            || target.closest('input, select, textarea, [contenteditable]')) {
            return;
        }
        // On a button or a link, Space keeps its own meaning: it activates it.
        if (event.code === 'Space' && !target.closest('a, button, summary')) {
            event.preventDefault();
            toggle();
        } else if (event.code === 'ArrowRight') {
            event.preventDefault();
            step(1);
        } else if (event.code === 'ArrowLeft') {
            event.preventDefault();
            step(-1);
        } else if (event.code === 'Escape') {
            close();
        }
    });

    render();
}
