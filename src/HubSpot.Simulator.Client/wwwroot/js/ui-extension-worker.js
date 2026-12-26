// Isolated Web Worker sandbox for @hubspot/ui-extensions v1.
// Runs extension scripts with no DOM, no window, and no direct network access.

let _context = {};
let _handlers = new Map();
let _modalHandlers = new Map();
let _handlerSeq = 0;
let _rpcSeq = 0;
let _pendingRpc = new Map();
let _renderFn = null;
let _isRendering = false;
let _persistentPropUpdateListeners = [];
let _renderPropUpdateListeners = [];

function rpc(type, payload) {
    return new Promise((resolve, reject) => {
        const id = `rpc_${++_rpcSeq}`;
        _pendingRpc.set(id, { resolve, reject });
        self.postMessage({ kind: 'rpc', id, type, payload });
    });
}

function serializeNode(node) {
    if (node === null || node === undefined || typeof node === 'boolean') return null;
    if (typeof node === 'string' || typeof node === 'number') {
        return { type: '#text', text: String(node) };
    }
    if (Array.isArray(node)) {
        return {
            type: 'Fragment',
            props: {},
            events: {},
            children: node.map(serializeNode).filter(Boolean)
        };
    }

    const props = {};
    const events = {};
    for (const [key, val] of Object.entries(node.props || {})) {
        if (typeof val === 'function') {
            const cbId = `cb_${++_handlerSeq}`;
            _handlers.set(cbId, val);
            events[key] = cbId;
        } else {
            props[key] = val;
        }
    }

    const children = (node.children || []).flat().map(serializeNode).filter(Boolean);
    return { type: node.type, props, events, children };
}

function h(type, props = {}, children = []) {
    return {
        type,
        props: props || {},
        children: Array.isArray(children) ? children : [children]
    };
}

const logger = {
    info: (message) => self.postMessage({ kind: 'log', level: 'info', message: String(message) }),
    warn: (message) => self.postMessage({ kind: 'log', level: 'warn', message: String(message) }),
    error: (message) => self.postMessage({ kind: 'log', level: 'error', message: String(message) }),
    debug: (message) => self.postMessage({ kind: 'log', level: 'debug', message: String(message) })
};

const actions = {
    addAlert: (alert) => self.postMessage({ kind: 'action', action: 'addAlert', payload: alert }),
    refreshObjectProperties: () => rpc('refreshObjectProperties', {}),
    fetchCrmObjectProperties: (properties) => rpc('fetchCrmObjectProperties', { properties }),
    onCrmPropertiesUpdate: (properties, callback) => {
        if (typeof callback !== 'function') return;
        const target = _isRendering ? _renderPropUpdateListeners : _persistentPropUpdateListeners;
        const entry = { properties: Array.isArray(properties) ? properties : [], callback };
        target.push(entry);
        return () => {
            const idx = target.indexOf(entry);
            if (idx !== -1) target.splice(idx, 1);
        };
    },
    openIframeModal: (config, onClose) => {
        const cbId = typeof onClose === 'function' ? `modal_${++_handlerSeq}` : null;
        if (cbId) _modalHandlers.set(cbId, onClose);
        const safeConfig = config && typeof config === 'object' ? config : {};
        self.postMessage({ kind: 'action', action: 'openIframeModal', payload: { ...safeConfig, onCloseCallbackId: cbId } });
    },
    copyTextToClipboard: (text) => self.postMessage({ kind: 'action', action: 'copyTextToClipboard', payload: { text: String(text) } }),
    navigateTo: (url) => self.postMessage({ kind: 'action', action: 'navigateTo', payload: { url: String(url) } })
};

const hubspot = {
    extend: (factory) => {
        _renderFn = factory;
        renderTree();
    },
    fetch: async (url, init = {}) => {
        const result = await rpc('hubspotFetch', {
            url: String(url),
            method: (init.method || 'GET').toUpperCase(),
            headers: init.headers || {},
            body: init.body !== undefined ? (typeof init.body === 'string' ? init.body : JSON.stringify(init.body)) : null,
            timeoutMs: init.timeout
        });
        return {
            status: result.status,
            ok: result.ok,
            text: async () => result.body ?? '',
            json: async () => JSON.parse(result.body ?? 'null')
        };
    }
};

function renderTree() {
    if (typeof _renderFn !== 'function') return;
    _handlers.clear();
    _renderPropUpdateListeners = [];
    _isRendering = true;
    try {
        const tree = _renderFn({ context: _context, actions, logger, hubspot, h });
        const serialized = serializeNode(tree);
        self.postMessage({ kind: 'render', tree: serialized });
    } catch (err) {
        self.postMessage({ kind: 'error', message: err?.message || String(err) });
    } finally {
        _isRendering = false;
    }
}

const blockedNetwork = () => {
    throw new Error('Direct network access is blocked inside HubSpot UI Extensions. Use hubspot.fetch() instead.');
};

const blockedCtor = function () { blockedNetwork(); };

function lockDownWorkerGlobals() {
    for (const name of ['fetch', 'importScripts']) {
        try {
            Object.defineProperty(self, name, { value: blockedNetwork, configurable: false, writable: false });
        } catch {
            self[name] = blockedNetwork;
        }
    }
    for (const name of ['XMLHttpRequest', 'WebSocket', 'EventSource', 'Worker', 'SharedWorker']) {
        try {
            Object.defineProperty(self, name, { value: blockedCtor, configurable: false, writable: false });
        } catch {
            self[name] = blockedCtor;
        }
    }
}

self.onmessage = async (event) => {
    const msg = event.data;
    if (!msg) return;

    if (msg.kind === 'init') {
        _context = msg.context || {};
        _handlers.clear();
        _modalHandlers.clear();
        _persistentPropUpdateListeners = [];
        _renderPropUpdateListeners = [];
        _renderFn = null;
        try {
            lockDownWorkerGlobals();
            const source = typeof msg.source === 'string' ? msg.source : '';
            if (/^\s*(import|export)\b/m.test(source)) {
                throw new Error('Unsupported extension bundle format: ES modules (import/export), JSX, and TypeScript must be pre-bundled to classic JavaScript before loading in the simulator worker.');
            }
            const runner = new Function('hubspot', 'h', 'context', 'actions', 'logger', source);
            runner(hubspot, h, _context, actions, logger);
        } catch (err) {
            const message = err instanceof SyntaxError
                ? `Extension bundle failed to parse (${err.message}). Raw JSX, TypeScript, or ES module syntax must be pre-bundled to classic JavaScript.`
                : (err?.message || String(err));
            self.postMessage({ kind: 'error', message });
        }
    } else if (msg.kind === 'updateContext') {
        _context = msg.context || {};
        const listeners = [..._persistentPropUpdateListeners, ..._renderPropUpdateListeners];
        const properties = _context.crm?.properties || {};
        for (const listener of listeners) {
            try { listener.callback(properties); } catch { }
        }
        renderTree();
    } else if (msg.kind === 'modalOpenResult') {
        if (msg.accepted) {
            if (msg.previousCallbackId && msg.previousCallbackId !== msg.callbackId) {
                _modalHandlers.delete(msg.previousCallbackId);
            }
        } else if (msg.callbackId) {
            _modalHandlers.delete(msg.callbackId);
        }
    } else if (msg.kind === 'invoke') {
        const isModal = typeof msg.handlerId === 'string' && msg.handlerId.startsWith('modal_');
        const cb = isModal ? _modalHandlers.get(msg.handlerId) : _handlers.get(msg.handlerId);
        if (isModal) _modalHandlers.delete(msg.handlerId);
        if (typeof cb === 'function') {
            try {
                await cb(msg.payload);
            } catch (err) {
                self.postMessage({ kind: 'error', message: err?.message || String(err) });
            }
        }
    } else if (msg.kind === 'rpcResult') {
        const pending = _pendingRpc.get(msg.id);
        if (pending) {
            _pendingRpc.delete(msg.id);
            if (msg.error) pending.reject(new Error(msg.error));
            else pending.resolve(msg.result);
        }
    }
};
