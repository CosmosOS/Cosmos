// The table of contents of a guide folds the pages that belong together under
// a group: the installation guide over its pages, a page over its companion.
// A group has no page of its own, and the theme only folds or unfolds it when
// its name is clicked. Here its name opens the first page under it instead.
// The theme unfolds the group of the page that is open, so the reader lands on
// that first page with the others listed below it. The arrow in front of the
// name still folds and unfolds without leaving the page.

// The first page of a group, the one its name opens: the first link under it,
// down through any group nested inside.
function firstPage(group) {
    return group.querySelector(':scope > ul a[href]:not([href="#"])');
}

// The theme renders the group's name as a link to "#". Pointing it at the
// first page makes it a real link: the address shows on hover, and it opens in
// a new tab like any other.
function pointGroupsAtFirstPage(toc) {
    for (const link of toc.querySelectorAll('li.expander > a[href="#"]')) {
        const first = firstPage(link.parentElement);
        if (first) {
            link.href = first.href;
            link.dataset.group = '';
        }
    }
}

export function initTocGroups() {
    const toc = document.getElementById('toc');
    if (!toc) {
        return;
    }
    // The theme renders the table after start() runs, and again when a group
    // folds or the filter changes, with new links to "#" each time.
    new MutationObserver(() => pointGroupsAtFirstPage(toc)).observe(toc, { childList: true, subtree: true });
    pointGroupsAtFirstPage(toc);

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
