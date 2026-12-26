window.hubSpotSim = (() => {
    let eventSource = null;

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
        if (navigator.clipboard && navigator.clipboard.writeText) {
            await navigator.clipboard.writeText(text);
        }
    }

    return {
        startEventStream,
        stopEventStream,
        downloadTextFile,
        copyToClipboard
    };
})();
