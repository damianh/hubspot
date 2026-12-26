window.hubSpotExtHost = {
    _workers: new Map(),
    _mountGenerations: new Map(),
    _iframeListenerRegistered: false,
    _activeIframeCallback: null,
    _modalActionQueue: Promise.resolve(),

    _nextGeneration: function (instanceId) {
        const next = (this._mountGenerations.get(instanceId) || 0) + 1;
        this._mountGenerations.set(instanceId, next);
        return next;
    },

    _postToWorker: function (instanceId, generation, message) {
        if (this._mountGenerations.get(instanceId) !== generation) return;
        const entry = this._workers.get(instanceId);
        if (!entry || entry.generation !== generation) return;
        entry.worker.postMessage(message);
    },

    _invokeActiveIframeCallback: function (payload) {
        const active = this._activeIframeCallback;
        if (!active) return;
        this._activeIframeCallback = null;
        if (this._mountGenerations.get(active.instanceId) !== active.generation) return;
        this.invokeHandler(active.instanceId, active.handlerId, JSON.stringify(payload));
    },

    _handleOpenIframeModalAction: function (instanceId, generation, worker, dotNetRef, payload) {
        const callbackId = typeof payload?.onCloseCallbackId === 'string' ? payload.onCloseCallbackId : null;
        const run = async () => {
            if (this._mountGenerations.get(instanceId) !== generation || this._workers.get(instanceId)?.worker !== worker) {
                return;
            }

            let accepted = false;
            try {
                accepted = Boolean(await dotNetRef.invokeMethodAsync('OnExtensionAction', 'openIframeModal', JSON.stringify(payload || {})));
            } catch {
                accepted = false;
            }

            const isCurrent = this._mountGenerations.get(instanceId) === generation && this._workers.get(instanceId)?.worker === worker;
            if (accepted) {
                const previous = this._activeIframeCallback;
                this._activeIframeCallback = isCurrent && callbackId
                    ? { instanceId, generation, handlerId: callbackId }
                    : null;

                if (previous?.handlerId && (previous.instanceId !== instanceId || previous.generation !== generation)) {
                    this._postToWorker(previous.instanceId, previous.generation, {
                        kind: 'modalOpenResult',
                        accepted: true,
                        callbackId: null,
                        previousCallbackId: previous.handlerId
                    });
                }

                if (isCurrent) {
                    const previousCallbackId =
                        previous && previous.instanceId === instanceId && previous.generation === generation && previous.handlerId !== callbackId
                            ? previous.handlerId
                            : null;
                    this._postToWorker(instanceId, generation, {
                        kind: 'modalOpenResult',
                        accepted: true,
                        callbackId,
                        previousCallbackId
                    });
                }
            } else if (isCurrent && callbackId) {
                this._postToWorker(instanceId, generation, {
                    kind: 'modalOpenResult',
                    accepted: false,
                    callbackId
                });
            }
        };

        const queued = (this._modalActionQueue || Promise.resolve()).then(run, run);
        this._modalActionQueue = queued.catch(() => {});
        return queued;
    },

    mountExtension: async function (instanceId, bundleUrl, contextJson, dotNetRef) {
        this.unmountExtension(instanceId);
        const generation = this._nextGeneration(instanceId);
        this._ensureIframeListener();

        try {
            const resp = await fetch(bundleUrl, { cache: 'no-store' });
            if (this._mountGenerations.get(instanceId) !== generation) return;

            if (!resp.ok) {
                await dotNetRef.invokeMethodAsync('OnExtensionError', `Failed to load bundle (${resp.status})`);
                return;
            }
            const source = await resp.text();
            if (this._mountGenerations.get(instanceId) !== generation) return;

            const context = JSON.parse(contextJson);
            const worker = new Worker('/js/ui-extension-worker.js');

            worker.onmessage = async (ev) => {
                if (this._mountGenerations.get(instanceId) !== generation) return;
                const msg = ev.data;
                if (!msg) return;

                if (msg.kind === 'render') {
                    await dotNetRef.invokeMethodAsync('OnTreeUpdated', JSON.stringify(msg.tree));
                } else if (msg.kind === 'error') {
                    await dotNetRef.invokeMethodAsync('OnExtensionError', msg.message || 'Unknown worker error');
                } else if (msg.kind === 'log') {
                    fetch('/_sim/extensions/logs', {
                        method: 'POST',
                        headers: { 'Content-Type': 'application/json' },
                        body: JSON.stringify({
                            appId: context.extension?.appId || 'unknown',
                            extensionUid: context.extension?.uid || instanceId,
                            level: msg.level || 'info',
                            message: msg.message || ''
                        })
                    }).catch(() => {});
                } else if (msg.kind === 'action') {
                    if (msg.action === 'openIframeModal') {
                        await this._handleOpenIframeModalAction(instanceId, generation, worker, dotNetRef, msg.payload);
                    } else {
                        await dotNetRef.invokeMethodAsync('OnExtensionAction', msg.action, JSON.stringify(msg.payload || {}));
                    }
                } else if (msg.kind === 'rpc') {
                    try {
                        let result;
                        if (msg.type === 'hubspotFetch') {
                            const proxyResp = await fetch('/_sim/extensions/proxy', {
                                method: 'POST',
                                headers: { 'Content-Type': 'application/json' },
                                body: JSON.stringify({
                                    appId: context.extension?.appId || 'unknown',
                                    extensionUid: context.extension?.uid,
                                    url: msg.payload.url,
                                    method: msg.payload.method || 'GET',
                                    headers: msg.payload.headers || {},
                                    body: msg.payload.body,
                                    timeoutMs: msg.payload.timeoutMs,
                                    userId: String(context.user?.id || '1'),
                                    userEmail: context.user?.email || 'sim@local.hubspot.test'
                                })
                            });
                            if (this._mountGenerations.get(instanceId) !== generation) return;
                            result = await proxyResp.json();
                        } else {
                            const jsonResult = await dotNetRef.invokeMethodAsync('OnExtensionRpc', msg.type, JSON.stringify(msg.payload || {}));
                            result = JSON.parse(jsonResult || '{}');
                        }
                        if (this._mountGenerations.get(instanceId) !== generation) return;
                        worker.postMessage({ kind: 'rpcResult', id: msg.id, result });
                    } catch (err) {
                        if (this._mountGenerations.get(instanceId) !== generation) return;
                        worker.postMessage({ kind: 'rpcResult', id: msg.id, error: err?.message || String(err) });
                    }
                }
            };

            worker.onerror = (err) => {
                if (this._mountGenerations.get(instanceId) !== generation) return;
                dotNetRef.invokeMethodAsync('OnExtensionError', err.message || 'Worker runtime error').catch(() => {});
            };

            this._workers.set(instanceId, { worker, dotNetRef, generation });
            worker.postMessage({ kind: 'init', source, context });
        } catch (err) {
            if (this._mountGenerations.get(instanceId) !== generation) return;
            await dotNetRef.invokeMethodAsync('OnExtensionError', err?.message || String(err));
        }
    },

    invokeHandler: function (instanceId, handlerId, payloadJson) {
        const entry = this._workers.get(instanceId);
        if (!entry) return;
        const payload = payloadJson ? JSON.parse(payloadJson) : undefined;
        entry.worker.postMessage({ kind: 'invoke', handlerId, payload });
    },

    updateContext: function (instanceId, contextJson) {
        const entry = this._workers.get(instanceId);
        if (!entry) return;
        entry.worker.postMessage({ kind: 'updateContext', context: JSON.parse(contextJson) });
    },

    unmountExtension: function (instanceId) {
        this._nextGeneration(instanceId);
        if (this._activeIframeCallback?.instanceId === instanceId) {
            this._activeIframeCallback = null;
        }
        const entry = this._workers.get(instanceId);
        if (entry) {
            entry.worker.terminate();
            this._workers.delete(instanceId);
        }
    },

    _ensureIframeListener: function () {
        if (this._iframeListenerRegistered) return;
        this._iframeListenerRegistered = true;
        window.addEventListener('message', (ev) => {
            const activeIframe = document.getElementById('hs-sim-iframe-modal');
            if (!activeIframe || ev.source !== activeIframe.contentWindow) return;

            const sandbox = activeIframe.getAttribute('sandbox') || '';
            const hasOpaqueOrigin = activeIframe.hasAttribute('srcdoc') || !sandbox.split(/\s+/).includes('allow-same-origin');
            if (hasOpaqueOrigin) {
                if (ev.origin !== 'null') return;
            } else {
                const srcAttr = activeIframe.getAttribute('src');
                if (!srcAttr) return;
                let expectedOrigin;
                try {
                    expectedOrigin = new URL(srcAttr, window.location.href).origin;
                } catch {
                    return;
                }
                if (!expectedOrigin || expectedOrigin === 'null' || ev.origin !== expectedOrigin) return;
            }

            const data = ev.data;
            if (!data || typeof data !== 'object') return;
            if (data.action === 'DONE' || data.action === 'CANCEL') {
                this._invokeActiveIframeCallback(data);
                window.dispatchEvent(new CustomEvent('hs-iframe-modal-close', { detail: data }));
            }
        });
    },

    notifyIframeManualClose: function () {
        this._invokeActiveIframeCallback({ action: 'CANCEL' });
    },

    registerIframeCloseBridge: function (dotNetRef) {
        window.addEventListener('hs-iframe-modal-close', (ev) => {
            dotNetRef.invokeMethodAsync('OnIframePostMessageClose', JSON.stringify(ev.detail || {})).catch(() => {});
        });
    }
};
