(() => {
  "use strict";
  const endpoint = "/api/duel/matches";
  const prefix = "demons-within.completed-round.";
  const validation = new URL(location.href).searchParams.get("qa") === "1";
  const waiting = new Map();
  const sending = new Set();
  let current = null;
  let checkpointInFlight = false;

  function saved(id, body) {
    waiting.set(id, body);
    try { localStorage.setItem(prefix + id, body); } catch { /* Server checkpoints remain available. */ }
  }

  async function flush() {
    // Bound concurrent retries when several tabs share a browser profile.
    for (const [id, body] of [...waiting].slice(0, 4)) {
      if (sending.has(id)) continue;
      sending.add(id);
      try {
        const response = await fetch(endpoint, {
          method: "POST", body, headers: { "Content-Type": "application/json" }, signal: AbortSignal.timeout(8000),
        });
        if (response.ok && waiting.get(id) === body) {
          waiting.delete(id);
          try {
            if (localStorage.getItem(prefix + id) === body) localStorage.removeItem(prefix + id);
          } catch { /* A later delivery is safe. */ }
        }
      } catch { /* Keep the final payload for reconnect or the next visit. */ }
      finally { sending.delete(id); }
    }
  }

  async function checkpoint() {
    if (!current || checkpointInFlight) return;
    checkpointInFlight = true;
    try {
      await fetch(endpoint + "/checkpoint", {
        method: "POST", body: current.body, headers: { "Content-Type": "application/json" }, signal: AbortSignal.timeout(6000),
      });
    } catch { /* Try again when Unity supplies the next checkpoint. */ }
    finally { checkpointInFlight = false; }
  }

  function beacon(url, body) {
    const data = new Blob([body], { type: "application/json" });
    return data.size <= 56 * 1024 && navigator.sendBeacon?.(url, data) === true;
  }

  globalThis.demonsWebTelemetry = {
    record(body, final) {
      const record = JSON.parse(body);
      const { matchId, clientId } = record;
      if (validation) {
        record.validationRun = true;
        body = JSON.stringify(record);
      }
      if (final) {
        if (current?.matchId === matchId) current = null;
        saved(matchId, body);
        void flush();
      } else {
        current = { matchId, clientId, body };
        void checkpoint();
      }
    },
  };

  try {
    for (let i = 0; i < localStorage.length; i++) {
      const key = localStorage.key(i);
      if (key?.startsWith(prefix)) waiting.set(key.slice(prefix.length), localStorage.getItem(key));
    }
  } catch { /* Storage can be disabled in browser privacy settings. */ }
  void flush();
  window.addEventListener("online", flush);
  window.setInterval(flush, 5000);
  window.setInterval(checkpoint, 10000);
  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "hidden" && current) beacon(endpoint + "/checkpoint", current.body);
  });
  window.addEventListener("pagehide", event => {
    if (event.persisted) return;
    if (current) {
      const { matchId, clientId, body } = current;
      saved(matchId, body);
      // A small closing record still works after a long round exceeds the Beacon size budget.
      if (!beacon(endpoint, body)) beacon(endpoint + "/close", JSON.stringify({ matchId, clientId }));
      current = null;
    }
    for (const body of [...waiting.values()].slice(0, 2)) beacon(endpoint, body);
  });
})();
