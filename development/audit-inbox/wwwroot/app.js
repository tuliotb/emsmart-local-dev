const $ = id => document.getElementById(id);
const form = $('filters');
const POLL_MS = 3000;
const LAYOUT_KEY = 'audit-inbox.layout.v1';
const DENSITY_KEY = 'audit-inbox.density';
const RANGES = { '15m': 15 * 60e3, '1h': 60 * 60e3, '24h': 24 * 60 * 60e3 };
const FACETS = ['entity', 'action', 'field'];

// ---------------------------------------------------------------------------
// Small DOM helpers

function el(tag, props = {}, ...children) {
    const element = document.createElement(tag);
    for (const [key, value] of Object.entries(props)) {
        if (value === undefined || value === null || value === false) {
            continue;
        }
        if (key === 'class') {
            element.className = value;
        }
        else if (key === 'dataset') {
            Object.assign(element.dataset, value);
        }
        else if (key.startsWith('on')) {
            element.addEventListener(key.slice(2), value);
        }
        else {
            element.setAttribute(key, value === true ? '' : value);
        }
    }
    element.append(...children.flat().filter(child => child !== null && child !== undefined && child !== false));
    return element;
}

function svg(markup) {
    const template = document.createElement('template');
    template.innerHTML = markup.trim();
    return template.content.firstChild;
}

const ARROW = '<svg class="arrow" viewBox="0 0 12 12" aria-hidden="true"><path d="M3 4.5 6 7.5l3-3" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/></svg>';

let toastTimer;
function toast(message) {
    $('toast').textContent = message;
    $('toast').hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { $('toast').hidden = true; }, 1600);
}

async function copy(value, label) {
    try {
        await navigator.clipboard.writeText(value);
        toast(`Copied ${label}`);
    }
    catch {
        toast('Clipboard is unavailable in this browser context');
    }
}

function storageGet(key) {
    try {
        return localStorage.getItem(key);
    }
    catch {
        return null;
    }
}

function storageSet(key, value) {
    try {
        localStorage.setItem(key, value);
    }
    catch {
        // Layout preferences are a convenience; ignore storage failures.
    }
}

async function getJson(url, signal) {
    const response = await fetch(url, { signal });
    if (!response.ok) {
        let message = await response.text();
        try {
            message = JSON.parse(message).error ?? message;
        }
        catch {
            // Keep the raw text.
        }
        throw new Error(`Request failed (${response.status}): ${message}`);
    }
    return response.json();
}

// ---------------------------------------------------------------------------
// Formatting

function formatTime(iso) {
    return new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
}

function formatRelative(iso) {
    const date = new Date(iso);
    const seconds = Math.round((Date.now() - date) / 1000);
    if (seconds < 45) {
        return 'just now';
    }
    if (seconds < 3600) {
        return `${Math.round(seconds / 60)}m ago`;
    }
    if (new Date().toDateString() === date.toDateString()) {
        return `${Math.round(seconds / 3600)}h ago`;
    }
    return date.toLocaleDateString([], { month: 'short', day: 'numeric', year: 'numeric' });
}

function formatFull(iso) {
    return new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'medium' });
}

// Highlight only the part that changed, so "35.1200 → 35.1234" reads at a glance.
function diff(before, after) {
    if (before === null && after === null) {
        return el('span', { class: 'dash', title: 'Value not extracted from details' }, '—');
    }
    if (before === null) {
        return el('span', { class: 'diff' }, el('span', { class: 'to' }, 'set'), el('span', { class: `v new${after === 'null' ? ' null' : ''}` }, el('span', { class: 'chg' }, after)));
    }
    let start = 0;
    while (start < before.length && start < after.length && before[start] === after[start]) {
        start++;
    }
    let end = 0;
    while (end < before.length - start && end < after.length - start
        && before[before.length - 1 - end] === after[after.length - 1 - end]) {
        end++;
    }
    const part = (value, cls) => {
        const span = el('span', { class: `v ${cls}${value === 'null' ? ' null' : ''}` });
        const head = value.slice(0, start);
        const middle = value.slice(start, value.length - end);
        const tail = value.slice(value.length - end);
        if (head) {
            span.append(el('span', { class: 'same' }, head));
        }
        span.append(el('span', { class: 'chg' }, middle || '\u200b'));
        if (tail) {
            span.append(el('span', { class: 'same' }, tail));
        }
        return span;
    };
    return el('span', { class: 'diff' }, part(before, 'old'), el('span', { class: 'to', 'aria-label': 'changed to' }, '→'), part(after, 'new'));
}

function highlightJson(value) {
    const pre = el('pre', { class: 'code' });
    const pattern = /("(?:\\.|[^"\\])*")(\s*:)?|\b(true|false|null)\b|(-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)/g;
    let last = 0;
    for (const match of value.matchAll(pattern)) {
        pre.append(value.slice(last, match.index));
        if (match[1]) {
            pre.append(el('span', { class: match[2] ? 'k' : 's' }, match[1]));
            if (match[2]) {
                pre.append(match[2]);
            }
        }
        else if (match[3]) {
            pre.append(el('span', { class: 'b' }, match[3]));
        }
        else {
            pre.append(el('span', { class: 'n' }, match[4]));
        }
        last = match.index + match[0].length;
    }
    pre.append(value.slice(last));
    return pre;
}

function pretty(text) {
    try {
        return JSON.stringify(JSON.parse(text), null, 2);
    }
    catch {
        return null;
    }
}

// ---------------------------------------------------------------------------
// Columns

// A chip adds its value as a filter when clicked.
function chip(name, value, label = value, cls = '') {
    if (!value) {
        return el('span', { class: 'dash' }, '—');
    }
    return el('button', {
        type: 'button', class: `chip ${cls}`.trim(), title: `Filter by ${name}: ${value}`,
        dataset: { filter: name, value }
    }, label);
}

const COLUMNS = [
    {
        key: 'time', label: 'Time', sort: 'time', width: 118,
        cell: row => [el('span', { class: 'nowrap', title: formatFull(row.timestamp) }, formatTime(row.timestamp)),
            el('span', { class: 'sub' }, formatRelative(row.timestamp))]
    },
    {
        key: 'record', label: 'Record', sort: 'entity', width: 210,
        cell: row => row.decodeError
            ? ['Undecodable message']
            : [el('span', { class: 'nowrap' }, chip('entity', row.entity), ' ', chip('entityId', row.entityId, `#${row.entityId}`, 'id')),
                el('span', { class: 'sub', title: row.identifier }, row.identifier)]
    },
    {
        key: 'action', label: 'Action', sort: 'action', width: 92,
        cell: row => [chip('action', row.action, row.action, 'action')]
    },
    {
        key: 'field', label: 'Field', sort: 'field', width: 140,
        cell: row => [chip('field', row.field)]
    },
    {
        key: 'change', label: 'Change', width: 260,
        cell: row => [diff(row.before, row.after)]
    },
    {
        key: 'user', label: 'User', sort: 'user', width: 170,
        cell: row => [chip('user', row.source),
            row.userId ? el('span', { class: 'sub' }, `User ${row.userId}`) : null]
    },
    {
        key: 'details', label: 'Details', width: 380,
        cell: row => [el('span', { class: 'clip', title: row.decodeError || row.details }, row.decodeError || row.details)]
    },
    {
        key: 'id', label: 'Capture', sort: 'id', width: 84, hidden: true,
        cell: row => [el('span', { class: 'num' }, `#${row.id}`)]
    }
];
const byKey = Object.fromEntries(COLUMNS.map(column => [column.key, column]));

function defaultLayout() {
    return {
        order: COLUMNS.map(column => column.key),
        hidden: COLUMNS.filter(column => column.hidden).map(column => column.key),
        widths: {}
    };
}

function loadLayout() {
    const fallback = defaultLayout();
    try {
        const saved = JSON.parse(storageGet(LAYOUT_KEY));
        if (!saved) {
            return fallback;
        }
        // Keep saved order for known columns and append any columns added since.
        const order = saved.order.filter(key => byKey[key]);
        for (const key of fallback.order) {
            if (!order.includes(key)) {
                order.push(key);
            }
        }
        return { order, hidden: (saved.hidden ?? []).filter(key => byKey[key]), widths: saved.widths ?? {} };
    }
    catch {
        return fallback;
    }
}

let layout = loadLayout();
const saveLayout = () => storageSet(LAYOUT_KEY, JSON.stringify(layout));
const visibleColumns = () => layout.order.filter(key => !layout.hidden.includes(key)).map(key => byKey[key]);
const widthOf = column => layout.widths[column.key] ?? column.width;

// ---------------------------------------------------------------------------
// State

const state = {
    rows: [],
    total: 0,
    cursor: null,
    sort: 'id',
    dir: 'desc',
    selectedId: null,
    seen: new Set(),
    primed: false,
    paused: false,
    generation: 0,
    request: null,
    facets: null
};

// ---------------------------------------------------------------------------
// Filters and URL state

function filterParams() {
    const params = new URLSearchParams();
    const data = new FormData(form);
    for (const name of ['search', 'entity', 'entityId', 'action', 'field', 'user']) {
        const value = (data.get(name) ?? '').trim();
        if (value) {
            params.set(name, value);
        }
    }
    if (data.get('errors')) {
        params.set('errors', 'true');
    }
    const range = data.get('range');
    if (RANGES[range]) {
        params.set('from', new Date(Date.now() - RANGES[range]).toISOString());
    }
    else if (range === 'custom') {
        for (const name of ['from', 'to']) {
            if (data.get(name)) {
                params.set(name, new Date(data.get(name)).toISOString());
            }
        }
    }
    return params;
}

// The hash keeps the raw form values so a reload or shared link restores the view.
function writeHash() {
    const params = new URLSearchParams();
    for (const [name, value] of new FormData(form)) {
        if (value) {
            params.set(name, value);
        }
    }
    if (state.sort !== 'id' || state.dir !== 'desc') {
        params.set('sort', state.sort);
        params.set('dir', state.dir);
    }
    const hash = params.toString();
    history.replaceState(null, '', hash ? `#${hash}` : location.pathname);
}

function readHash() {
    const params = new URLSearchParams(location.hash.slice(1));
    clearForm();
    for (const [name, value] of params) {
        const field = form.elements[name];
        if (!field) {
            continue;
        }
        if (field.type === 'checkbox') {
            field.checked = value === 'true' || value === 'on';
        }
        else {
            if (field.tagName === 'SELECT') {
                ensureOption(field, value);
            }
            field.value = value;
        }
    }
    state.sort = params.get('sort') ?? 'id';
    state.dir = params.get('dir') ?? 'desc';
    syncFormChrome();
}

function ensureOption(select, value) {
    if (value && ![...select.options].some(option => option.value === value)) {
        select.append(el('option', { value }, value));
    }
}

function syncFormChrome() {
    for (const field of form.elements) {
        if (field.name && field.type !== 'checkbox' && field.name !== 'search') {
            field.classList.toggle('active', Boolean(field.value));
        }
    }
    form.querySelector('.custom-range').hidden = form.elements.range.value !== 'custom';
}

function hasFilters() {
    return [...new FormData(form)].some(([, value]) => value);
}

function applyFilters() {
    syncFormChrome();
    writeHash();
    state.primed = false;
    refresh();
}

let debounce;
form.addEventListener('input', event => {
    if (event.target.tagName === 'INPUT' && event.target.type !== 'checkbox' && event.target.type !== 'datetime-local') {
        clearTimeout(debounce);
        debounce = setTimeout(applyFilters, 250);
    }
});
form.addEventListener('change', event => {
    if (event.target.tagName === 'SELECT' || event.target.type === 'checkbox' || event.target.type === 'datetime-local') {
        applyFilters();
    }
});
form.addEventListener('submit', event => {
    event.preventDefault();
    clearTimeout(debounce);
    applyFilters();
});
$('clear').addEventListener('click', () => {
    clearForm();
    applyFilters();
});

function clearForm() {
    for (const field of form.elements) {
        if (field.type === 'checkbox') {
            field.checked = false;
        }
        else if (field.name) {
            field.value = '';
        }
    }
}

function setFilter(name, value) {
    const field = form.elements[name];
    if (field.tagName === 'SELECT') {
        ensureOption(field, value);
    }
    field.value = value;
    applyFilters();
    toast(`Filtered by ${name === 'entityId' ? 'entity ID' : name}: ${value}`);
}

function showHistory(row) {
    clearForm();
    ensureOption(form.elements.entity, row.entity);
    form.elements.entity.value = row.entity;
    form.elements.entityId.value = row.entityId;
    applyFilters();
}

// ---------------------------------------------------------------------------
// Facets

function renderFacets(facets) {
    for (const name of FACETS) {
        const select = form.elements[name];
        if (document.activeElement === select) {
            continue;
        }
        const current = select.value;
        const placeholder = select.options[0];
        const options = facets[name].map(item => el('option', { value: item.value }, `${item.value}  (${item.count})`));
        select.replaceChildren(placeholder, ...options);
        ensureOption(select, current);
        select.value = current;
    }
    $('users').replaceChildren(...facets.user.map(item => el('option', { value: item.value })));
}

// ---------------------------------------------------------------------------
// Grid rendering

function renderHead() {
    const columns = visibleColumns();
    $('cols').replaceChildren(...columns.map(column => el('col', { style: `width:${widthOf(column)}px` })));
    $('grid').style.width = `${columns.reduce((sum, column) => sum + widthOf(column), 0)}px`;
    $('head').replaceChildren(...columns.map(column => {
        const sorted = column.sort && state.sort === column.sort;
        const th = el('th', {
            scope: 'col', draggable: 'true',
            'aria-sort': sorted ? (state.dir === 'asc' ? 'ascending' : 'descending') : null,
            dataset: { key: column.key }
        });
        const button = el('button', {
            type: 'button', class: `th${column.sort ? ' sortable' : ''}`, tabindex: column.sort ? null : '-1',
            title: column.sort ? `Sort by ${column.label.toLowerCase()}` : 'Drag to reorder'
        }, column.label);
        if (column.sort) {
            button.append(svg(ARROW));
            button.addEventListener('click', () => sortBy(column.sort));
        }
        th.append(button, el('span', { class: 'resize', dataset: { key: column.key }, 'aria-hidden': 'true' }));
        return th;
    }));
    renderColumnMenu();
}

function renderRow(row) {
    const tr = el('tr', {
        dataset: { id: row.id },
        'aria-selected': String(row.id === state.selectedId),
        class: [row.decodeError ? 'bad' : '', state.primed && !state.seen.has(row.id) ? 'fresh' : ''].join(' ').trim() || null
    });
    for (const column of visibleColumns()) {
        tr.append(el('td', {}, ...column.cell(row)));
    }
    return tr;
}

function renderRows() {
    $('records').replaceChildren(...state.rows.map(renderRow));
    for (const row of state.rows) {
        state.seen.add(row.id);
    }
    state.primed = true;
    $('empty').hidden = state.rows.length !== 0;
    $('empty').querySelector('.empty-title').textContent = hasFilters() ? 'No records match these filters' : 'Nothing captured yet';
    $('empty').querySelector('p:last-child').textContent = hasFilters()
        ? 'Loosen a filter or clear them all.'
        : 'Edit a record in the local frontend. It shows up here within a few seconds.';
    $('more').hidden = !state.cursor;
    renderSummary();
}

function renderSummary() {
    const shown = state.rows.length;
    const summary = $('summary');
    summary.replaceChildren();
    if (state.total === 0) {
        summary.append('No records');
    }
    else if (shown >= state.total) {
        summary.append(el('strong', {}, state.total.toLocaleString()), ` ${hasFilters() ? 'matching ' : ''}record${state.total === 1 ? '' : 's'}`);
    }
    else {
        summary.append('Showing ', el('strong', {}, shown.toLocaleString()), ' of ', el('strong', {}, state.total.toLocaleString()),
            ` ${hasFilters() ? 'matching ' : ''}records`);
    }
    if (state.paused) {
        summary.append(', updates paused');
    }
}

$('records').addEventListener('click', event => {
    const target = event.target.closest('[data-filter]');
    if (target) {
        event.stopPropagation();
        setFilter(target.dataset.filter, target.dataset.value);
        return;
    }
    const tr = event.target.closest('tr[data-id]');
    if (tr) {
        openDrawer(Number(tr.dataset.id));
    }
});

// ---------------------------------------------------------------------------
// Sorting, reordering, resizing, visibility

function sortBy(key) {
    if (state.sort === key) {
        state.dir = state.dir === 'asc' ? 'desc' : 'asc';
    }
    else {
        state.sort = key;
        state.dir = key === 'id' || key === 'time' ? 'desc' : 'asc';
    }
    writeHash();
    renderHead();
    state.primed = false;
    refresh();
}

let dragKey = null;
let resizing = null;
const head = $('head');
head.addEventListener('dragstart', event => {
    const th = event.target.closest('th');
    if (resizing || !th) {
        event.preventDefault();
        return;
    }
    dragKey = th.dataset.key;
    th.classList.add('dragging');
    event.dataTransfer.effectAllowed = 'move';
    event.dataTransfer.setData('text/plain', dragKey);
});
head.addEventListener('dragover', event => {
    const th = event.target.closest('th');
    if (!dragKey || !th) {
        return;
    }
    event.preventDefault();
    const rect = th.getBoundingClientRect();
    const after = event.clientX > rect.left + rect.width / 2;
    for (const cell of head.children) {
        cell.classList.remove('drop-before', 'drop-after');
    }
    if (th.dataset.key !== dragKey) {
        th.classList.add(after ? 'drop-after' : 'drop-before');
    }
});
head.addEventListener('drop', event => {
    const th = event.target.closest('th');
    if (!dragKey || !th || th.dataset.key === dragKey) {
        return;
    }
    event.preventDefault();
    const after = th.classList.contains('drop-after');
    const order = layout.order.filter(key => key !== dragKey);
    order.splice(order.indexOf(th.dataset.key) + (after ? 1 : 0), 0, dragKey);
    layout.order = order;
    saveLayout();
    renderHead();
    renderRows();
});
head.addEventListener('dragend', () => {
    dragKey = null;
    for (const cell of head.children) {
        cell.classList.remove('dragging', 'drop-before', 'drop-after');
    }
});

head.addEventListener('pointerdown', event => {
    const handle = event.target.closest('.resize');
    if (!handle) {
        return;
    }
    event.preventDefault();
    const column = byKey[handle.dataset.key];
    resizing = { column, handle, startX: event.clientX, startWidth: widthOf(column) };
    handle.classList.add('active');
    handle.setPointerCapture(event.pointerId);
});
head.addEventListener('pointermove', event => {
    if (!resizing) {
        return;
    }
    const width = Math.max(56, Math.round(resizing.startWidth + event.clientX - resizing.startX));
    layout.widths[resizing.column.key] = width;
    const index = visibleColumns().indexOf(resizing.column);
    $('cols').children[index].style.width = `${width}px`;
    $('grid').style.width = `${visibleColumns().reduce((sum, column) => sum + widthOf(column), 0)}px`;
});
head.addEventListener('pointerup', () => {
    if (!resizing) {
        return;
    }
    resizing.handle.classList.remove('active');
    resizing = null;
    saveLayout();
});
head.addEventListener('dblclick', event => {
    const handle = event.target.closest('.resize');
    if (handle) {
        delete layout.widths[handle.dataset.key];
        saveLayout();
        renderHead();
    }
});

function renderColumnMenu() {
    $('column-list').replaceChildren(...layout.order.map(key => {
        const input = el('input', { type: 'checkbox', checked: !layout.hidden.includes(key) });
        input.addEventListener('change', () => {
            layout.hidden = input.checked ? layout.hidden.filter(item => item !== key) : [...layout.hidden, key];
            if (visibleColumns().length === 0) {
                layout.hidden = layout.hidden.filter(item => item !== key);
                input.checked = true;
            }
            saveLayout();
            renderHead();
            renderRows();
        });
        return el('li', {}, el('label', {}, input, byKey[key].label));
    }));
}

$('columns-toggle').addEventListener('click', () => {
    const menu = $('columns-menu');
    menu.hidden = !menu.hidden;
    $('columns-toggle').setAttribute('aria-expanded', String(!menu.hidden));
});
document.addEventListener('click', event => {
    if (!event.target.closest('.menu')) {
        $('columns-menu').hidden = true;
        $('columns-toggle').setAttribute('aria-expanded', 'false');
    }
});
$('reset-columns').addEventListener('click', () => {
    layout = defaultLayout();
    saveLayout();
    renderHead();
    renderRows();
});

function setDensity(value) {
    document.body.dataset.density = value;
    for (const button of document.querySelectorAll('[data-density]')) {
        button.setAttribute('aria-pressed', String(button.dataset.density === value));
    }
    storageSet(DENSITY_KEY, value);
}
for (const button of document.querySelectorAll('[data-density]')) {
    button.addEventListener('click', () => setDensity(button.dataset.density));
}

// ---------------------------------------------------------------------------
// Data loading

async function refresh(append = false) {
    state.request?.abort();
    state.request = new AbortController();
    const version = ++state.generation;
    const params = filterParams();
    params.set('sort', state.sort);
    params.set('dir', state.dir);
    if (append && state.cursor) {
        params.set('before', state.cursor);
    }
    $('more').disabled = true;
    try {
        const [data, facets] = await Promise.all([
            getJson(`/api/events?${params}`, state.request.signal),
            append ? null : getJson(`/api/facets?${filterParams()}`, state.request.signal)
        ]);
        if (version !== state.generation) {
            return;
        }
        state.rows = append ? state.rows.concat(data.rows) : data.rows;
        state.total = data.total;
        state.cursor = data.nextCursor;
        if (facets) {
            renderFacets(facets);
        }
        renderRows();
        if (!$('drawer').hidden) {
            updateDrawerNav();
        }
        showError('');
    }
    catch (error) {
        if (error.name !== 'AbortError') {
            showError(error.message);
        }
    }
    finally {
        if (version === state.generation) {
            $('more').disabled = false;
        }
    }
}

function showError(message) {
    $('error').textContent = message;
    $('error').hidden = !message;
}

function setPaused(value) {
    state.paused = value;
    document.body.classList.toggle('paused', value);
    $('pause').textContent = value ? 'Resume' : 'Pause';
    $('pause').setAttribute('aria-pressed', String(value));
    renderSummary();
}

$('pause').addEventListener('click', () => {
    setPaused(!state.paused);
    if (!state.paused) {
        refresh();
    }
});
$('more').addEventListener('click', () => {
    setPaused(true);
    refresh(true);
});

$('export').addEventListener('click', () => {
    const fields = ['id', 'timestamp', 'entity', 'entityId', 'identifier', 'source', 'userId', 'action', 'field',
        'before', 'after', 'details', 'decodeError'];
    const escape = value => value === null || value === undefined ? '' : `"${String(value).replaceAll('"', '""')}"`;
    const csv = [fields.join(','), ...state.rows.map(row => fields.map(field => escape(row[field])).join(','))].join('\n');
    const link = el('a', {
        href: URL.createObjectURL(new Blob([csv], { type: 'text/csv' })),
        download: `audit-inbox-${new Date().toISOString().slice(0, 19).replaceAll(':', '')}.csv`
    });
    link.click();
    URL.revokeObjectURL(link.href);
    toast(`Exported ${state.rows.length} rows`);
});

async function pollStatus() {
    try {
        const status = await getJson('/api/status');
        $('queue').textContent = status.queueUrl;
        $('queue').dataset.url = status.queueUrl;
        setStatus(status.consumer.state, status.consumer.error ? `${status.consumer.state}: ${status.consumer.error}` : status.consumer.state);
    }
    catch (error) {
        setStatus('Retrying', `Inbox unreachable: ${error.message}`);
    }
}

function setStatus(stateName, label) {
    const status = $('status');
    status.dataset.state = stateName;
    status.title = label;
    status.querySelector('span').textContent = label;
}

async function poll() {
    await pollStatus();
    if (!state.paused) {
        await refresh();
    }
    setTimeout(poll, POLL_MS);
}

$('queue').addEventListener('click', () => {
    if ($('queue').dataset.url) {
        copy($('queue').dataset.url, 'queue URL');
    }
});

// ---------------------------------------------------------------------------
// Drawer

let messageRequest;

function section(title, ...content) {
    const heading = el('h3', {}, typeof title === 'string' ? title : title[0]);
    if (Array.isArray(title)) {
        heading.append(title[1]);
    }
    return el('section', {}, heading, ...content);
}

function copyButton(value, label) {
    return el('button', { type: 'button', class: 'link', onclick: () => copy(value, label) }, 'Copy');
}

function fact(term, ...value) {
    return [el('dt', {}, term), el('dd', {}, ...value)];
}

function openDrawer(id) {
    const row = state.rows.find(item => item.id === id);
    if (!row) {
        return;
    }
    state.selectedId = id;
    for (const tr of $('records').children) {
        tr.setAttribute('aria-selected', String(Number(tr.dataset.id) === id));
    }
    $('records').querySelector(`tr[data-id="${id}"]`)?.scrollIntoView({ block: 'nearest' });

    $('drawer-kicker').textContent = row.decodeError ? 'Decode error' : `${row.action} at ${formatFull(row.timestamp)}`;
    $('drawer-title').textContent = row.decodeError ? 'Undecodable message' : `${row.entity} #${row.entityId}`;

    const body = $('drawer-body');
    body.replaceChildren();
    if (row.decodeError) {
        body.append(section('Error', el('p', { class: 'prose' }, row.decodeError)));
    }
    else {
        if (row.field) {
            body.append(el('div', { class: 'change' },
                el('p', { class: 'field-name' }, row.field),
                row.before === null && row.after === null
                    ? el('p', { class: 'prose', style: 'color:var(--muted)' }, 'Before and after values could not be read from the details text.')
                    : diff(row.before, row.after)));
        }
        const facts = el('dl', { class: 'facts' },
            fact('Record', row.identifier || el('span', { class: 'dash' }, '—')),
            fact('Entity', row.entity, ' ', el('span', { class: 'id' }, `#${row.entityId}`),
                el('button', { type: 'button', class: 'link', onclick: () => showHistory(row) }, 'Show history')),
            fact('User', row.source || el('span', { class: 'dash' }, '—'), row.userId ? el('span', { class: 'id', style: 'color:var(--muted)' }, `  ${row.userId}`) : null),
            fact('Timestamp', el('span', { class: 'id' }, row.timestamp)),
            fact('Captured', el('span', { class: 'id' }, `#${row.id}`), el('span', { style: 'color:var(--muted)' }, `  from message ${row.messageId}`)));
        body.append(section('Summary', facts));
        body.append(section(['Details', copyButton(row.details, 'details')], el('p', { class: 'prose' }, row.details || '—')));
    }
    const decoded = pretty(row.json) ?? row.json;
    body.append(section(['Decoded record', copyButton(decoded, 'decoded record')], highlightJson(decoded)));
    const messageSlot = el('div', {}, el('p', { class: 'prose', style: 'color:var(--muted)' }, 'Loading SQS message…'));
    body.append(section('SQS message', messageSlot));

    $('drawer').hidden = false;
    document.body.classList.add('drawer-open');
    updateDrawerNav();
    loadMessage(row, messageSlot);
}

async function loadMessage(row, slot) {
    messageRequest?.abort();
    messageRequest = new AbortController();
    try {
        const message = await getJson(`/api/messages/${row.messageId}`, messageRequest.signal);
        const attributes = pretty(message.attributes) ?? message.attributes;
        // Keep the body as the exact original string, including compressed payloads.
        const compressed = message.body.includes('"CompressedPayload"');
        slot.replaceChildren(
            el('dl', { class: 'facts', style: 'margin-bottom:12px' },
                fact('SQS ID', el('span', { class: 'id' }, message.sqsId), copyButton(message.sqsId, 'SQS ID')),
                fact('Received', formatFull(message.received))),
            el('h3', {}, compressed ? 'Body (compressed, shown as sent)' : 'Body (exact)', copyButton(message.body, 'message body')),
            el('pre', { class: 'code' }, message.body),
            el('h3', { style: 'margin-top:14px' }, 'Attributes'),
            highlightJson(attributes));
    }
    catch (error) {
        if (error.name !== 'AbortError') {
            slot.replaceChildren(el('p', { class: 'prose', style: 'color:var(--before)' }, error.message));
        }
    }
}

function updateDrawerNav() {
    const index = state.rows.findIndex(item => item.id === state.selectedId);
    $('prev').disabled = index <= 0;
    $('next').disabled = index < 0 || index >= state.rows.length - 1;
}

function closeDrawer() {
    $('drawer').hidden = true;
    document.body.classList.remove('drawer-open');
    messageRequest?.abort();
}

function move(offset) {
    if (state.rows.length === 0) {
        return;
    }
    const index = state.rows.findIndex(item => item.id === state.selectedId);
    const next = state.rows[Math.min(state.rows.length - 1, Math.max(0, index < 0 ? 0 : index + offset))];
    openDrawer(next.id);
}

$('close').addEventListener('click', closeDrawer);
$('prev').addEventListener('click', () => move(-1));
$('next').addEventListener('click', () => move(1));

document.addEventListener('keydown', event => {
    const typing = event.target.matches('input, select, textarea');
    if (event.key === 'Escape') {
        if (!$('columns-menu').hidden) {
            $('columns-menu').hidden = true;
        }
        else if (typing) {
            event.target.blur();
        }
        else {
            closeDrawer();
        }
        return;
    }
    if (typing || event.metaKey || event.ctrlKey || event.altKey) {
        return;
    }
    if (event.key === '/') {
        event.preventDefault();
        form.elements.search.focus();
    }
    else if (event.key === 'j' || event.key === 'ArrowDown') {
        event.preventDefault();
        move(1);
    }
    else if (event.key === 'k' || event.key === 'ArrowUp') {
        event.preventDefault();
        move(-1);
    }
    else if (event.key === 'p') {
        $('pause').click();
    }
});

// ---------------------------------------------------------------------------
// Start

setDensity(storageGet(DENSITY_KEY) ?? 'comfortable');
readHash();
renderHead();
window.addEventListener('hashchange', () => {
    readHash();
    renderHead();
    state.primed = false;
    refresh();
});
poll();
