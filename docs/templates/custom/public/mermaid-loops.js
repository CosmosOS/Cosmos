// Mermaid draws the arrow from a node back to itself below the node in a
// top-down flowchart, over the labels there, and the room it keeps for the
// arrow pushes the next node aside. A diagram that needs such a loop leaves
// the arrow out of its Mermaid source and names it in a comment, which
// Mermaid ignores:
//
//     %% loop: run "called again"
//
// drawLoops then draws it once Mermaid has rendered the diagram: an arrow that
// leaves the right side of the node and comes back to it, the label beside it.
// The arrow and the label take the classes Mermaid gives its own, so the light
// and the dark theme color them alike. The theme renders a diagram again when
// the site theme changes, which drops the loops, so every render is watched.

const svgNS = 'http://www.w3.org/2000/svg';
const loopLine = /^[ \t]*%%[ \t]*loop:[ \t]*([A-Za-z0-9_-]+)(?:[ \t]+"([^"]*)")?[ \t]*$/gm;
// How far right of the node the loop goes.
const reach = 44;

// The source the theme keeps on the diagram, which it stored as HTML.
function sourceOf(pre) {
    const text = document.createElement('textarea');
    text.innerHTML = pre.getAttribute('data-mermaid') ?? '';
    return text.value;
}

// A box in the coordinates of `space`, from an element drawn anywhere in the
// same SVG.
function boxIn(space, element) {
    const box = element.getBBox();
    const toSpace = space.getCTM().inverse().multiply(element.getCTM());
    const corner = (x, y) => new DOMPoint(x, y).matrixTransform(toSpace);
    const a = corner(box.x, box.y);
    const b = corner(box.x + box.width, box.y + box.height);
    return { left: Math.min(a.x, b.x), top: Math.min(a.y, b.y), right: Math.max(a.x, b.x), bottom: Math.max(a.y, b.y) };
}

// A label like the ones Mermaid put on the diagram's arrows, or plain text
// when the diagram has none to copy. Returns its width and height.
function addLabel(svg, edgeLabels, model, text, x, y) {
    if (model) {
        const label = model.cloneNode(true);
        label.querySelectorAll('[id], [data-id]').forEach(e => {
            e.removeAttribute('id');
            e.removeAttribute('data-id');
        });
        const leaf = [...label.querySelectorAll('*')].reverse().find(e => e.children.length === 0 && e.textContent.trim() !== '');
        const frame = label.querySelector('foreignObject');
        const inner = label.querySelector('g.label');
        if (leaf && frame && inner) {
            leaf.textContent = text;
            frame.setAttribute('width', '400');
            edgeLabels.appendChild(label);
            const content = frame.firstElementChild;
            const width = content.offsetWidth;
            const height = content.offsetHeight;
            frame.setAttribute('width', String(width));
            frame.setAttribute('height', String(height));
            inner.setAttribute('transform', `translate(${-width / 2}, ${-height / 2})`);
            label.setAttribute('transform', `translate(${x + width / 2}, ${y})`);
            return { width, height };
        }
    }
    const plain = document.createElementNS(svgNS, 'text');
    plain.setAttribute('x', String(x));
    plain.setAttribute('y', String(y));
    plain.setAttribute('dominant-baseline', 'middle');
    plain.setAttribute('class', 'edgeLabel');
    plain.textContent = text;
    edgeLabels.appendChild(plain);
    const box = plain.getBBox();
    return { width: box.width, height: box.height };
}

function drawLoops(pre) {
    const svg = pre.querySelector(':scope > svg');
    if (!svg || svg.dataset.loops) {
        return;
    }
    svg.dataset.loops = 'drawn';
    const loops = [...sourceOf(pre).matchAll(loopLine)];
    const edgePaths = svg.querySelector('g.edgePaths');
    const edgeLabels = svg.querySelector('g.edgeLabels') ?? edgePaths;
    const arrow = edgePaths?.querySelector('path[marker-end]');
    if (loops.length === 0 || !arrow) {
        return;
    }
    const model = [...edgeLabels.querySelectorAll('g.edgeLabel')].find(l => l.textContent.trim() !== '');
    const view = svg.viewBox.baseVal;
    let right = view.x + view.width;
    for (const [, id, text] of loops) {
        // Mermaid names a node's group <diagram>-flowchart-<id>-<index>.
        const node = [...svg.querySelectorAll('g.node')].find(n => new RegExp(`-flowchart-${id}-\\d+$`).test(n.id));
        if (!node) {
            continue;
        }
        const box = boxIn(edgePaths, node);
        const x = box.right;
        const height = box.bottom - box.top;
        const from = box.top + height * 0.2;
        const to = box.bottom - height * 0.2;
        const path = document.createElementNS(svgNS, 'path');
        path.setAttribute('d', `M${x},${from} C${x + reach},${from - 12} ${x + reach},${to + 12} ${x + 3},${to}`);
        path.setAttribute('class', arrow.getAttribute('class') ?? '');
        path.setAttribute('style', `${arrow.getAttribute('style') ?? ''};fill:none`);
        path.setAttribute('marker-end', arrow.getAttribute('marker-end'));
        edgePaths.appendChild(path);
        right = Math.max(right, x + reach + 2);
        if (text) {
            const size = addLabel(svg, edgeLabels, model, text, x + reach + 6, (box.top + box.bottom) / 2);
            right = Math.max(right, x + reach + 6 + size.width + 4);
        }
    }
    if (right > view.x + view.width) {
        const width = right - view.x;
        svg.setAttribute('viewBox', `${view.x} ${view.y} ${width} ${view.height}`);
        if (svg.style.maxWidth) {
            svg.style.maxWidth = `${width}px`;
        }
    }
}

export function initMermaidLoops() {
    const run = () => document.querySelectorAll('pre.mermaid[data-mermaid]').forEach(drawLoops);
    new MutationObserver(run).observe(document.body, { childList: true, subtree: true });
    run();
}
