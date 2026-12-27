window.hubSpotSim = (() => {
    let eventSource = null;
    const dialogStack = [];
    let dialogListenersAttached = false;

    const FOCUSABLE_SELECTOR = [
        "a[href]",
        "button:not([disabled])",
        "input:not([disabled]):not([type='hidden'])",
        "select:not([disabled])",
        "textarea:not([disabled])",
        "iframe",
        "[tabindex]:not([tabindex='-1'])"
    ].join(", ");

    function getFocusableElements(container) {
        if (!container) return [];
        return Array.from(container.querySelectorAll(FOCUSABLE_SELECTOR)).filter((el) => {
            if (el.hasAttribute("disabled") || el.getAttribute("aria-hidden") === "true") {
                return false;
            }
            const style = window.getComputedStyle(el);
            return style.display !== "none" && style.visibility !== "hidden" && (el.offsetParent !== null || style.position === "fixed");
        });
    }

    function focusInsideDialog(container) {
        if (!container) return;
        const focusable = getFocusableElements(container);
        if (focusable.length > 0) {
            focusable[0].focus();
        } else if (typeof container.focus === "function") {
            container.focus();
        }
    }

    function handleDialogKeyDown(ev) {
        if (dialogStack.length === 0) return;
        const top = dialogStack[dialogStack.length - 1];
        const container = document.getElementById(top.id);
        if (!container) return;

        if (ev.key === "Escape") {
            ev.preventDefault();
            ev.stopPropagation();
            if (top.dotNetRef && top.closeMethod) {
                top.dotNetRef.invokeMethodAsync(top.closeMethod).catch(() => {});
            }
            return;
        }

        if (ev.key === "Tab") {
            const focusable = getFocusableElements(container);
            if (focusable.length === 0) {
                ev.preventDefault();
                container.focus();
                return;
            }

            const first = focusable[0];
            const last = focusable[focusable.length - 1];
            const active = document.activeElement;

            if (ev.shiftKey) {
                if (!container.contains(active) || active === first || active === container) {
                    ev.preventDefault();
                    last.focus();
                }
            } else if (!container.contains(active) || active === last) {
                ev.preventDefault();
                first.focus();
            }
        }
    }

    function handleDialogFocusIn(ev) {
        if (dialogStack.length === 0) return;
        const top = dialogStack[dialogStack.length - 1];
        const container = document.getElementById(top.id);
        if (!container) return;
        if (!container.contains(ev.target)) {
            focusInsideDialog(container);
        }
    }

    function ensureDialogListeners() {
        if (dialogListenersAttached) return;
        document.addEventListener("keydown", handleDialogKeyDown, true);
        document.addEventListener("focusin", handleDialogFocusIn, true);
        dialogListenersAttached = true;
    }

    function teardownDialogListenersIfEmpty() {
        if (dialogStack.length > 0 || !dialogListenersAttached) return;
        document.removeEventListener("keydown", handleDialogKeyDown, true);
        document.removeEventListener("focusin", handleDialogFocusIn, true);
        dialogListenersAttached = false;
    }

    function activateDialog(elementId, dotNetRef, closeMethod) {
        const container = document.getElementById(elementId);
        if (!container) return;

        const existingIndex = dialogStack.findIndex((d) => d.id === elementId);
        if (existingIndex >= 0) {
            dialogStack.splice(existingIndex, 1);
        }

        const previousActive = document.activeElement instanceof HTMLElement ? document.activeElement : null;
        dialogStack.push({ id: elementId, previousActive, dotNetRef, closeMethod });
        ensureDialogListeners();
        focusInsideDialog(container);
    }

    function deactivateDialog(elementId) {
        const index = dialogStack.findIndex((d) => d.id === elementId);
        if (index < 0) return;

        const isTop = index === dialogStack.length - 1;
        const [removed] = dialogStack.splice(index, 1);
        teardownDialogListenersIfEmpty();

        if (!isTop) {
            const container = document.getElementById(elementId);
            for (let i = index; i < dialogStack.length; i++) {
                if (dialogStack[i].previousActive && container && container.contains(dialogStack[i].previousActive)) {
                    dialogStack[i].previousActive = removed.previousActive;
                }
            }
            return;
        }

        if (removed.previousActive && removed.previousActive.isConnected && typeof removed.previousActive.focus === "function") {
            removed.previousActive.focus();
        } else if (dialogStack.length > 0) {
            const nextTop = dialogStack[dialogStack.length - 1];
            focusInsideDialog(document.getElementById(nextTop.id));
        }
    }

    function startEventStream(dotNetRef) {
        stopEventStream();
        try {
            eventSource = new EventSource("/_sim/events/stream");
            eventSource.addEventListener("domain_event", (ev) => {
                if (dotNetRef) {
                    dotNetRef.invokeMethodAsync("OnSseDomainEvent", ev.data).catch(() => {});
                }
            });
            eventSource.onerror = () => {
                // Browser EventSource reconnects automatically
            };
        } catch (err) {
            console.warn("HubSpot Simulator SSE connection error:", err);
        }
    }

    function stopEventStream() {
        if (eventSource) {
            eventSource.close();
            eventSource = null;
        }
    }

    function downloadTextFile(filename, content, mimeType) {
        const blob = new Blob([content], { type: mimeType || "application/json" });
        const url = URL.createObjectURL(blob);
        const a = document.createElement("a");
        a.href = url;
        a.download = filename;
        document.body.appendChild(a);
        a.click();
        a.remove();
        URL.revokeObjectURL(url);
    }

    async function copyToClipboard(text) {
        if (navigator.clipboard && typeof navigator.clipboard.writeText === "function") {
            await navigator.clipboard.writeText(text);
            return;
        }

        if (typeof document.execCommand === "function") {
            const textarea = document.createElement("textarea");
            textarea.value = text;
            textarea.setAttribute("readonly", "");
            textarea.style.position = "fixed";
            textarea.style.top = "-9999px";
            textarea.style.left = "-9999px";
            textarea.style.opacity = "0";
            document.body.appendChild(textarea);
            try {
                textarea.focus();
                textarea.select();
                textarea.setSelectionRange(0, textarea.value.length);
                if (document.execCommand("copy")) {
                    return;
                }
            } finally {
                textarea.remove();
            }
        }

        throw new Error(
            window.isSecureContext === false
                ? "Clipboard access requires a secure context (HTTPS or localhost)."
                : "Clipboard API is unavailable or copy was blocked by the browser."
        );
    }

    return {
        startEventStream,
        stopEventStream,
        downloadTextFile,
        copyToClipboard,
        activateDialog,
        deactivateDialog
    };
})();
