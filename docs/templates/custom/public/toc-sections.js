// The table of contents lists the pages of a guide. Under the page that is
// open it also lists that page's sections, one link per second-level heading,
// and marks the one being read. The theme has a panel for this on the right of
// the page, "In this article", which the site turns off (_disableAffix in
// docfx.json) so that the content takes the full width. The sections are
// listed here instead, where the reader already looks for the way around.
//
// Only the articles get the list. A page of the API reference carries the
// kind of its data on <body> and is left alone: its headings are the kinds of
// members a type has, the same few on every page.

// The entry of the page that is open. The theme marks as active every entry
// on the way down to that page, so the groups it sits in are marked too, and
// when the filter hides the page its group is the last one left marked. A
// group is never the page (toc.js sends its name to its first page), so the
// page is the marked entry with nothing under it. An entry that has both a
// page and pages under it gets no list: the user and contributor guides have
// none.
function pageEntry(toc) {
    const leaves = toc.querySelectorAll('li.active:not(.expander)');
    return leaves.length > 0 ? leaves[leaves.length - 1] : null;
}

// The list itself, one link per heading. It is built once and moved to
// wherever the page's entry is, so there is never a second copy to clear.
function buildList(headings) {
    const list = document.createElement('ul');
    list.className = 'page-sections';
    const sections = headings.map(heading => {
        const link = document.createElement('a');
        link.href = '#' + heading.id;
        link.textContent = heading.textContent.trim();
        const item = document.createElement('li');
        item.append(link);
        list.append(item);
        return { heading, link };
    });
    return { list, sections };
}

// The theme brings the page's entry into view in the table before the list
// is added under it, so the list can run past the bottom of the table. Only
// the table is scrolled, never the page, and no further than keeps the
// entry's own name in view.
function reveal(toc, entry, list) {
    const scroller = entry.closest('.overflow-y-auto');
    if (!scroller || !toc.contains(scroller)) {
        return;
    }
    const view = scroller.getBoundingClientRect();
    const hidden = list.getBoundingClientRect().bottom - view.bottom;
    if (hidden > 0) {
        scroller.scrollTop += Math.min(hidden, entry.getBoundingClientRect().top - view.top);
    }
}

// The section being read, or null above the first one.
function sectionBeingRead(sections) {
    // What the top bar covers. On a narrow screen the bar scrolls away with
    // the page and covers nothing.
    const bar = document.querySelector('body > header');
    const top = Math.max(0, bar ? bar.getBoundingClientRect().bottom : 0);

    // At the end of the page the position no longer tells the last sections
    // apart: their headings are on screen together and the page cannot bring
    // the one that was asked for to the top. The address names it, since
    // following a link to a section sets the address.
    const page = document.documentElement;
    if (window.innerHeight + window.scrollY >= page.scrollHeight - 2) {
        const named = sections.find(section => section.link.hash === location.hash);
        const box = named?.heading.getBoundingClientRect();
        if (box && box.bottom > top && box.top < window.innerHeight) {
            return named;
        }
    }

    // Elsewhere, the first heading still on screen starts its section once
    // it is in the upper half of the window. Lower than that, most of what
    // the window shows still belongs to the section before it. A heading
    // counts as on screen until all of it is under the bar, so the one a
    // link has just left against the bar is still the first.
    const next = sections.findIndex(section => section.heading.getBoundingClientRect().bottom > top);
    if (next === -1) {
        return sections[sections.length - 1];
    }
    if (sections[next].heading.getBoundingClientRect().top < (top + window.innerHeight) / 2) {
        return sections[next];
    }
    return next > 0 ? sections[next - 1] : null;
}

// Call this after the translated headings have their English ids (main.js),
// so that the links carry the ids the language selector keeps.
export function initTocSections() {
    const toc = document.getElementById('toc');
    if (!toc || document.body.dataset.yamlMime) {
        return;
    }
    const headings = [...document.querySelectorAll('article h2[id]')];
    if (headings.length === 0) {
        return;
    }
    const { list, sections } = buildList(headings);

    // The theme renders the table after start() runs, and again when a group
    // folds or the filter changes. It reuses the entries it already has: the
    // entry that was the page's can become another page's, with only its
    // class and its text changed, so the classes are watched too. The list
    // sits after everything the theme wrote in the entry, where a later
    // render leaves it alone.
    let revealed = false;
    const place = () => {
        const entry = pageEntry(toc);
        if (!entry) {
            list.remove();
        } else if (list.parentElement !== entry) {
            entry.append(list);
            if (!revealed) {
                revealed = true;
                reveal(toc, entry, list);
            }
        }
    };
    new MutationObserver(place)
        .observe(toc, { childList: true, subtree: true, attributes: true, attributeFilter: ['class'] });
    place();

    // A link followed at the end of the page changes the address and scrolls
    // nothing, so the address is listened to as well.
    let marked = null;
    const mark = () => {
        const current = sectionBeingRead(sections);
        if (current === marked) {
            return;
        }
        marked?.link.removeAttribute('aria-current');
        current?.link.setAttribute('aria-current', 'location');
        marked = current;
    };
    window.addEventListener('scroll', mark, { passive: true });
    window.addEventListener('resize', mark);
    window.addEventListener('hashchange', mark);
    mark();

    // On a narrow screen the table is a panel over the page, and following a
    // link would scroll the page behind it. The panel is closed first. Its
    // close button is clicked because the theme keeps Bootstrap to itself,
    // and the link is followed once the panel is gone: Bootstrap then gives
    // the focus back to the button that opened it, which would scroll the
    // page back up to that button.
    list.addEventListener('click', event => {
        const section = sections.find(candidate => candidate.link === event.target.closest('a'));
        const panel = list.closest('.offcanvas-md');
        const close = panel?.querySelector('[data-bs-dismiss="offcanvas"]');
        if (!section || !close || getComputedStyle(panel).position !== 'fixed') {
            return;
        }
        event.preventDefault();
        panel.addEventListener('hidden.bs.offcanvas', () => {
            if (location.hash === section.link.hash) {
                section.heading.scrollIntoView();
            } else {
                location.hash = section.link.hash;
            }
        }, { once: true });
        close.click();
    });
}
