// The table of contents of a guide folds the pages that belong together under
// a group: the installation guide over its pages, a page over its companion.
// A group has no page of its own, and the theme only folds or unfolds it when
// its name is clicked. Here its name opens the first page under it instead.
// The theme unfolds the group of the page that is open, so the reader lands on
// that first page with the others listed below it. The arrow in front of the
// name still folds and unfolds without leaving the page.
//
// The first page is read from the table's data, not from the table as it is
// drawn. The filter leaves out the pages whose title does not match, and a
// group found by its own name is drawn with no page under it at all: its name
// still opens its first page.

// The first page under an entry of the data: the first entry that has a page,
// down through any group nested inside.
function firstPage(node) {
    for (const child of node.items ?? []) {
        const href = child.href || firstPage(child);
        if (href) {
            return href;
        }
    }
    return null;
}

// The page the name of each group opens. The table as drawn says nothing of
// an entry but its name, so a group is known by its name and the names of the
// groups it sits in. Two groups of one name side by side would both open the
// first one's page; no guide has any.
function collectGroups(nodes, outer, base, pages) {
    for (const node of nodes ?? []) {
        if (!node.name || !node.items?.length) {
            continue;
        }
        const names = [...outer, node.name];
        const key = JSON.stringify(names);
        const first = node.href ? null : firstPage(node);
        if (first && !pages.has(key)) {
            pages.set(key, new URL(first, base).href);
        }
        collectGroups(node.items, names, base, pages);
    }
}

// The data is toc.json, beside the toc.html the page names: the file the
// theme has just drawn the table from.
async function loadGroupPages() {
    const pages = new Map();
    const tocrel = document.querySelector('meta[name="docfx:tocrel"]')?.content;
    if (tocrel) {
        const url = new URL(tocrel.replace(/\.html$/i, '.json'), location.href);
        const { items } = await (await fetch(url)).json();
        collectGroups(items, [], url, pages);
    }
    return pages;
}

// The names down to a group, as the table shows them.
function namesTo(link) {
    const names = [];
    for (let entry = link.parentElement; entry; entry = entry.parentElement.closest('li')) {
        names.unshift(entry.querySelector(':scope > a')?.textContent ?? '');
    }
    return names;
}

// The theme renders the group's name as a link to "#". Pointing it at the
// first page makes it a real link: the address shows on hover, and it opens in
// a new tab like any other. When the theme draws the table again it keeps the
// links it has and gives them to whichever groups are left to show, with the
// name changed and the address untouched. A link pointed on an earlier pass
// can be another group's by now, so every pass points them all again.
function pointGroupsAtFirstPage(toc, pages) {
    for (const link of toc.querySelectorAll('li.expander > a[href="#"], li.expander > a[data-group]')) {
        const first = pages.get(JSON.stringify(namesTo(link)));
        if (first) {
            link.href = first;
            link.dataset.group = '';
        } else {
            link.setAttribute('href', '#');
            delete link.dataset.group;
        }
    }
}

export function initTocGroups() {
    const toc = document.getElementById('toc');
    if (!toc) {
        return;
    }
    // The theme renders the table after start() runs, and again when a group
    // folds or the filter changes. A pass that only renames the links it
    // keeps changes their text and nothing else, so the text is watched too.
    // The data is asked for once, and only by a table that has a group: the
    // table of the API reference, the largest, has none.
    let pages = null;
    let asked = false;
    const point = async () => {
        if (!pages) {
            if (asked || !toc.querySelector('li.expander > a[href="#"]')) {
                return;
            }
            asked = true;
            try {
                pages = await loadGroupPages();
            } catch {
                // Without the data the names keep the theme's behaviour.
                return;
            }
        }
        pointGroupsAtFirstPage(toc, pages);
    };
    new MutationObserver(point).observe(toc, { childList: true, subtree: true, characterData: true });
    point();

    // The theme listens on the link itself, folds the group and cancels the
    // navigation. Stopping the click on its way down to the link lets the
    // browser follow it. On the first page itself there is nowhere to go: the
    // name unfolds the group if it is folded and never folds it, which is the
    // arrow's job.
    document.addEventListener('click', event => {
        const link = event.target.closest?.('#toc li.expander > a[data-group]');
        if (!link) {
            return;
        }
        if (new URL(link.href).pathname !== location.pathname) {
            event.stopPropagation();
        } else if (link.parentElement.classList.contains('expanded')) {
            event.preventDefault();
            event.stopPropagation();
        }
    }, true);
}
