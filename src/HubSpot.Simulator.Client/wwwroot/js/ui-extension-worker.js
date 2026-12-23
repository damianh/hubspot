// Isolated Web Worker sandbox for @hubspot/ui-extensions v1.
// Runs extension scripts with no DOM, no window, and no direct network access.

let _context = {};
let _handlers = new Map();
let _handlerSeq = 0;
let _rpcSeq = 0;
let _pendingRpc = new Map();
let _renderFn = null;
let _propUpdateListeners = [];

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
        _propUpdateListeners.push({ properties, callback });
    },
    openIframeModal: (config, onClose) => {
        const cbId = typeof onClose === 'function' ? `cb_${++_handlerSeq}` : null;
        if (cbId) _handlers.set(cbId, onClose);
        self.postMessage({ kind: 'action', action: 'openIframeModal', payload: { ...config, onCloseCallbackId: cbId } });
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
    try {
        _handlers.clear();
        const tree = _renderFn({ context: _context, actions, logger, hubspot, h });
        const serialized = serializeNode(tree);
        self.postMessage({ kind: 'render', tree: serialized });
    } catch (err) {
        self.postMessage({ kind: 'error', message: err?.message || String(err) });
    }
}

const blockedNetwork = () => {
    throw new Error('Direct network access is blocked inside HubSpot UI Extensions. Use hubspot.fetch() instead.');
};

self.onmessage = async (event) => {
    const msg = event.data;
    if (!msg) return;

    if (msg.kind === 'init') {
        _context = msg.context || {};
        try {
            self.fetch = blockedNetwork;
            self.XMLHttpRequest = function () { blockedNetwork(); };
            const runner = new Function('hubspot', 'h', 'context', 'actions', 'logger', msg.source);
            runner(hubspot, h, _context, actions, logger);
        } catch (err) {
            self.postMessage({ kind: 'error', message: err?.message || String(err) });
        }
    } else if (msg.kind === 'updateContext') {
        _context = msg.context || {};
        for (const listener of _propUpdateListeners) {
            try { listener.callback(_context.crm?.properties || {}); } catch { }
        }
        renderTree();
    } else if (msg.kind === 'invoke') {
        const cb = _handlers.get(msg.handlerId);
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
