mergeInto(LibraryManager.library, {
    $DuelThinkingStreams: { next: 0, jobs: {} },
    DuelWebStartThinking__deps: ["$DuelThinkingStreams"],
    DuelWebStartThinking__sig: "iiii",
    DuelWebStartThinking: function (url, payload, timeoutMs) {
        var id = ++DuelThinkingStreams.next;
        var job = { chunks: [], offset: 0, received: 0, terminal: 0, controller: new AbortController() };
        DuelThinkingStreams.jobs[id] = job;
        job.timer = setTimeout(function () {
            job.terminal = -3;
            job.controller.abort();
        }, timeoutMs);
        fetch(UTF8ToString(url), {
            method: "POST", headers: { "Content-Type": "application/json" },
            body: UTF8ToString(payload), signal: job.controller.signal
        }).then(async function (response) {
            if (!response.ok) {
                job.terminal = -1000 - response.status;
                return;
            }
            var reader = response.body.getReader();
            try {
                while (!job.terminal) {
                    var chunk = await reader.read();
                    if (chunk.done) {
                        if (!job.terminal) job.terminal = -1;
                        break;
                    }
                    job.received += chunk.value.length;
                    if (job.received > 98304) {
                        job.terminal = -2;
                        await reader.cancel();
                        break;
                    }
                    job.chunks.push(chunk.value);
                }
            } finally {
                reader.releaseLock();
            }
        }).catch(function () {
            if (!job.terminal) job.terminal = -2;
        }).finally(function () {
            clearTimeout(job.timer);
        });
        return id;
    },
    DuelWebReadThinking__deps: ["$DuelThinkingStreams"],
    DuelWebReadThinking__sig: "iiii",
    DuelWebReadThinking: function (handle, pointer, capacity) {
        var job = DuelThinkingStreams.jobs[handle];
        if (!job) return -2;
        if (!job.chunks.length) return job.terminal;
        var bytes = job.chunks[0];
        var count = Math.min(capacity, bytes.length - job.offset);
        HEAPU8.set(bytes.subarray(job.offset, job.offset + count), pointer);
        job.offset += count;
        if (job.offset === bytes.length) {
            job.chunks.shift();
            job.offset = 0;
        }
        return count;
    },
    DuelWebStopThinking__deps: ["$DuelThinkingStreams"],
    DuelWebStopThinking__sig: "vi",
    DuelWebStopThinking: function (handle) {
        var job = DuelThinkingStreams.jobs[handle];
        if (!job) return;
        clearTimeout(job.timer);
        job.terminal = -2;
        job.controller.abort();
        delete DuelThinkingStreams.jobs[handle];
    },
    DuelWebLinkIndexedDb__deps: ["$IDBFS"],
    DuelWebLinkIndexedDb__sig: "v",
    DuelWebLinkIndexedDb: function () {},
    DuelWebRecord__sig: "vii",
    DuelWebRecord: function (payload, final) {
        globalThis.demonsWebTelemetry?.record(UTF8ToString(payload), !!final);
    },
    DuelWebDownloadSpectator__sig: "vii",
    DuelWebDownloadSpectator: function (name, payload) {
        var file = new Blob([UTF8ToString(payload)], { type: "application/json" });
        var url = URL.createObjectURL(file);
        var link = document.createElement("a");
        link.href = url;
        link.download = UTF8ToString(name);
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(function () { URL.revokeObjectURL(url); }, 1000);
    },
    DuelWebFlushSpectator__deps: ["$FS"],
    DuelWebFlushSpectator__sig: "v",
    DuelWebFlushSpectator: function () {
        FS.syncfs(false, function (error) {
            if (error) console.warn("Could not save the AI duel record.", error);
        });
    }
});
