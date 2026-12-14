const states = new Map();
const SEVEN_DAYS_MS = 7 * 86400_000;
let preferred;

function keyFor(attemptId, userId) {
    return `examops:attempt:${userId || 0}:${attemptId}:draft`;
}

function legacyKeyFor(attemptId) {
    return `examops:attempt:${attemptId}:draft`;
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

export function init(attemptId, dotNet, userId) {
    destroy(attemptId);
    const state = { dotNet, userId, hasUnsaved: false, pendingConnection: null, pendingVisibility: false, timer: null, destroyed: false };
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
    window.addEventListener('online', state.online);
    window.addEventListener('offline', state.offline);
    document.addEventListener('visibilitychange', state.visibility);
    window.addEventListener('beforeunload', state.beforeUnload);
    state.timer = window.setInterval(() => {
        if (state.pendingConnection !== null) notifyConnection(state.pendingConnection);
        if (state.pendingVisibility) notifyVisibility();
    }, 5000);
    notifyConnection(navigator.onLine);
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

export function clearDraft(attemptId, userId) {
    const sources = [];
    try { sources.push(window.localStorage); } catch { /* 存储不可用 */ }
    try { sources.push(window.sessionStorage); } catch { /* 存储不可用 */ }
    for (const source of sources) {
        try { source.removeItem(keyFor(attemptId, userId)); } catch { /* 存储不可用 */ }
        try { source.removeItem(legacyKeyFor(attemptId)); } catch { /* 存储不可用 */ }
    }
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
    window.removeEventListener('beforeUnload', state.beforeUnload);
    states.delete(attemptId);
}
