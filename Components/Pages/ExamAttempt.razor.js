const states = new Map();
const SEVEN_DAYS_MS = 7 * 86400_000;
let preferred;

function keyFor(attemptId, userId) {
    return `examops:attempt:${userId || 0}:${attemptId}:draft`;
}

function legacyKeyFor(attemptId) {
    return `examops:attempt:${attemptId}:draft`;
}

function viewModeKey() {
    return 'examops:attempt:viewMode';
}

function flagsKeyFor(attemptId, userId) {
    return `examops:attempt:${userId || 0}:${attemptId}:flags`;
}

// 优先 localStorage（防杀后台/关标签页）；仅在受限异常时静默回退 sessionStorage。
function preferredStorage() {
    if (preferred !== undefined) return preferred;
    try {
        const storage = window.localStorage;
        const probe = 'examops:storage:probe';
        storage.setItem(probe, '1');
        storage.removeItem(probe);
        preferred = storage;
    } catch {
        try { preferred = window.sessionStorage; } catch { preferred = null; }
    }
    return preferred;
}

function filterAnswers(value) {
    if (!value || typeof value !== 'object' || Array.isArray(value)) return {};
    return Object.fromEntries(Object.entries(value)
        .filter(([key, item]) => /^\d+$/.test(key) && Number(key) > 0 && (item === null || typeof item === 'string')));
}

function cleanupExpiredDrafts() {
    const storage = preferredStorage();
    if (!storage) return;
    try {
        const expired = [];
        const now = Date.now();
        for (let i = 0; i < storage.length; i++) {
            const key = storage.key(i);
            if (!key || !/^examops:attempt:\d+:\d+:draft$/.test(key)) continue;
            let savedAt = null;
            try {
                const value = JSON.parse(storage.getItem(key) || '');
                if (value && typeof value === 'object' && typeof value.savedAt === 'number') savedAt = value.savedAt;
            } catch { /* 损坏项一并清理 */ }
            if (savedAt === null || savedAt > now + 60000 || now - savedAt > SEVEN_DAYS_MS) expired.push(key);
        }
        for (const key of expired) {
            try { storage.removeItem(key); } catch { /* 存储不可用 */ }
        }
    } catch { /* 存储不可用 */ }
}

export function getViewMode() {
    const storage = preferredStorage();
    if (!storage) return 'all';
    try {
        return storage.getItem(viewModeKey()) === 'single' ? 'single' : 'all';
    } catch { return 'all'; }
}

export function setViewMode(mode) {
    const storage = preferredStorage();
    if (!storage) return;
    try {
        storage.setItem(viewModeKey(), mode === 'single' ? 'single' : 'all');
    } catch { /* 存储不可用 */ }
}

export function loadFlags(attemptId, userId) {
    const storage = preferredStorage();
    if (!storage) return [];
    try {
        const value = JSON.parse(storage.getItem(flagsKeyFor(attemptId, userId)) || '[]');
        return Array.isArray(value) ? value.filter(id => Number.isInteger(id) && id > 0) : [];
    } catch { return []; }
}

export function saveFlags(attemptId, userId, ids) {
    const storage = preferredStorage();
    if (!storage) return false;
    try {
        storage.setItem(flagsKeyFor(attemptId, userId), JSON.stringify([...new Set(ids)]));
        return true;
    } catch { return false; }
}

export function clearFlags(attemptId, userId) {
    const sources = [];
    try { sources.push(window.localStorage); } catch { /* 存储不可用 */ }
    try { sources.push(window.sessionStorage); } catch { /* 存储不可用 */ }
    for (const source of sources) {
        try { source.removeItem(flagsKeyFor(attemptId, userId)); } catch { /* 存储不可用 */ }
    }
}

function isVisible(element) {
    if (!element || !element.getClientRects || element.getClientRects().length === 0) return false;
    if (element.hasAttribute('hidden')) return false;
    const style = window.getComputedStyle(element);
    return style.display !== 'none' && style.visibility !== 'hidden';
}

function modalOpen() {
    const nodes = document.querySelectorAll('[role="dialog"], .modal-backdrop');
    for (const node of nodes) {
        if (isVisible(node)) return true;
    }
    return false;
}

function isTextEntry(element) {
    if (!element) return false;
    if (element.isContentEditable || element.getAttribute?.('contenteditable') === 'true') return true;
    const tag = element.tagName;
    if (tag === 'TEXTAREA' || tag === 'SELECT') return true;
    if (tag === 'INPUT') {
        const type = (element.type || 'text').toLowerCase();
        return type !== 'radio' && type !== 'checkbox';
    }
    return false;
}

function activeCard(state) {
    return document.querySelector(`.exam-question-card[data-question-index="${state.activeIndex}"]`);
}

function focusCard(index) {
    const card = document.querySelector(`.exam-question-card[data-question-index="${index}"]`);
    if (!card) return;
    const reduce = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    card.scrollIntoView({ behavior: reduce ? 'auto' : 'smooth', block: 'start' });
    const focusable = card.querySelector('input:not([disabled]), button:not([disabled])');
    if (focusable) focusable.focus({ preventScroll: true });
}

function selectOption(state, ordinal) {
    const card = activeCard(state);
    if (!card) return;
    const inputs = [...card.querySelectorAll('input[type="radio"], input[type="checkbox"]')];
    const input = inputs[ordinal];
    if (!input || input.disabled) return;
    input.click();
}

async function navigate(state, delta) {
    // 以答题卡编号数量为准：逐题模式下 DOM 只有一张卡片，而答题卡始终渲染全部题目。
    const count = document.querySelectorAll('.exam-question-jump').length || state.questionCount;
    if (!count) return;
    const next = Math.min(count - 1, Math.max(0, state.activeIndex + delta));
    try {
        await state.dotNet.invokeMethodAsync('SetActiveQuestionAsync', next);
    } catch {
        if (!state.destroyed) return;
    }
    state.activeIndex = next;
    focusCard(next);
}

export function init(attemptId, dotNet, userId, questionCount) {
    destroy(attemptId);
    const state = {
        dotNet, userId, questionCount, activeIndex: 0, hasUnsaved: false,
        pendingConnection: null, pendingVisibility: false, timer: null, destroyed: false
    };
    states.set(attemptId, state);
    cleanupExpiredDrafts();

    const notifyConnection = async online => {
        if (state.destroyed) return;
        try {
            await dotNet.invokeMethodAsync('ConnectionChanged', online);
            state.pendingConnection = null;
        } catch {
            if (!state.destroyed) state.pendingConnection = online;
        }
    };
    const notifyVisibility = async () => {
        if (state.destroyed) return;
        try {
            await dotNet.invokeMethodAsync('PageHidden');
            state.pendingVisibility = false;
        } catch {
            if (!state.destroyed) state.pendingVisibility = true;
        }
    };
    state.online = () => notifyConnection(true);
    state.offline = () => notifyConnection(false);
    state.visibility = () => { if (!state.destroyed && document.visibilityState === 'hidden') notifyVisibility(); };
    state.beforeUnload = event => {
        if (state.destroyed || !state.hasUnsaved) return;
        event.preventDefault();
        event.returnValue = '';
    };
    state.keydown = event => {
        if (state.destroyed || event.ctrlKey || event.metaKey || event.altKey) return;
        if (isTextEntry(document.activeElement) || modalOpen()) return;
        const key = event.key;
        if (/^[1-6]$/.test(key)) {
            selectOption(state, Number(key) - 1);
            event.preventDefault();
        } else if (/^[a-dA-D]$/.test(key)) {
            selectOption(state, key.toUpperCase().charCodeAt(0) - 65);
            event.preventDefault();
        } else if (key === 'ArrowLeft') {
            event.preventDefault();
            navigate(state, -1);
        } else if (key === 'ArrowRight') {
            event.preventDefault();
            navigate(state, 1);
        } else if (key.toLowerCase() === 'f') {
            event.preventDefault();
            dotNet.invokeMethodAsync('ToggleFlagByIndexAsync', state.activeIndex);
        }
    };
    window.addEventListener('online', state.online);
    window.addEventListener('offline', state.offline);
    document.addEventListener('visibilitychange', state.visibility);
    window.addEventListener('beforeunload', state.beforeUnload);
    document.addEventListener('keydown', state.keydown);
    state.timer = window.setInterval(() => {
        if (state.pendingConnection !== null) notifyConnection(state.pendingConnection);
        if (state.pendingVisibility) notifyVisibility();
    }, 5000);
    notifyConnection(navigator.onLine);
}

export function focusQuestion(attemptId, index) {
    const state = states.get(attemptId);
    if (!state || state.destroyed) return;
    state.activeIndex = index;
    focusCard(index);
}

export function storeDraft(attemptId, answers, userId) {
    const state = states.get(attemptId);
    const storage = preferredStorage();
    if (!state || !storage) return false;
    try {
        storage.setItem(keyFor(attemptId, userId), JSON.stringify({ savedAt: Date.now(), answers: filterAnswers(answers) }));
        state.hasUnsaved = true;
        return true;
    } catch {
        return false;
    }
}

export function restoreDraft(attemptId, userId) {
    const storage = preferredStorage();
    const key = keyFor(attemptId, userId);
    if (storage) {
        try {
            const raw = storage.getItem(key);
            if (raw) {
                const value = JSON.parse(raw);
                if (value && typeof value === 'object' && value.answers && typeof value.savedAt === 'number'
                    && Date.now() - value.savedAt <= SEVEN_DAYS_MS && value.savedAt <= Date.now() + 60000)
                    return filterAnswers(value.answers);
                storage.removeItem(key);
            }
        } catch {
            try { storage.removeItem(key); } catch { /* 存储不可用 */ }
        }
    }

    // 兼容迁移旧版标签页草稿：读到后立即删除，不留重复副本。
    const legacyKey = legacyKeyFor(attemptId);
    const sources = [];
    try { sources.push(window.sessionStorage); } catch { /* 存储不可用 */ }
    try { sources.push(window.localStorage); } catch { /* 存储不可用 */ }
    for (const source of sources) {
        try {
            const raw = source.getItem(legacyKey);
            if (raw) {
                const answers = filterAnswers(JSON.parse(raw));
                try { source.removeItem(legacyKey); } catch { /* 存储不可用 */ }
                return answers;
            }
        } catch {
            try { source.removeItem(legacyKey); } catch { /* 存储不可用 */ }
        }
    }
    return {};
}

export function clearDraft(attemptId, userId, clearFlagsToo = true) {
    const sources = [];
    try { sources.push(window.localStorage); } catch { /* 存储不可用 */ }
    try { sources.push(window.sessionStorage); } catch { /* 存储不可用 */ }
    for (const source of sources) {
        try { source.removeItem(keyFor(attemptId, userId)); } catch { /* 存储不可用 */ }
        try { source.removeItem(legacyKeyFor(attemptId)); } catch { /* 存储不可用 */ }
    }
    if (clearFlagsToo) clearFlags(attemptId, userId);
    const state = states.get(attemptId);
    if (state) state.hasUnsaved = false;
}

export function destroy(attemptId) {
    const state = states.get(attemptId);
    if (!state) return;
    state.destroyed = true;
    window.clearInterval(state.timer);
    window.removeEventListener('online', state.online);
    window.removeEventListener('offline', state.offline);
    document.removeEventListener('visibilitychange', state.visibility);
    window.removeEventListener('beforeunload', state.beforeUnload);
    document.removeEventListener('keydown', state.keydown);
    states.delete(attemptId);
}
