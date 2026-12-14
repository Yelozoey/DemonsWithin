// Run the shipped WebGL client with real inputs. Keep QA telemetry local to this batch.
const { chromium } = require("playwright");
const fs = require("node:fs/promises");
const path = require("node:path");
const { setTimeout: delay } = require("node:timers/promises");

const modes = ["LLM", "Adaptive", "Baseline"];
const retreat = [["s", 1600], ["", 400], ["w", 700]];
// WebGL maps Guard to F. The desktop build uses the right mouse button.
const counter = [["s", 450], ["f", 800], ["attack", 300], ["w", 600]];

async function play(page, style, duration, finished) {
    const start = performance.now();
    let cycle = 0;
    let switchMs = null;
    while (!finished() && performance.now() - start < duration) {
        if (style === "switch" && switchMs === null && performance.now() - start >= duration / 2)
            switchMs = Math.round(performance.now() - start);
        const sequence = switchMs === null ? retreat : counter;
        for (const [action, milliseconds] of sequence) {
            const remaining = duration - (performance.now() - start);
            if (finished() || remaining <= 0) break;
            if (action === "attack") await page.mouse.click(520, 320, { delay: 65 });
            else if (action) await page.keyboard.down(action);
            await delay(Math.min(milliseconds, remaining));
            if (action && action !== "attack") await page.keyboard.up(action);
        }
        cycle++;
    }
    return { cycles: cycle, switchMs, elapsedMs: Math.round(performance.now() - start) };
}

async function verifyReset(page, output, current, final, reset, waitFor) {
    let held;
    let transportCanceled = false;
    let requests = 0;
    await page.route("**/api/duel/chat/completions", async route => {
        requests++;
        if (requests === 1) {
            held = route;
            return;
        }
        // Exceed the client's real-time deadline on the first request of the rematch.
        if (requests === 2) {
            await delay(3550);
            await route.abort("timedout").catch(() => {});
            return;
        }
        await route.continue();
    });
    await reset();
    const oldId = current().matchId;
    await waitFor(() => held, "first model request");
    const reply = await held.fetch();
    if (!reply.ok()) throw new Error("Could not obtain a real reply for the delayed request");
    await reset();
    const newId = current().matchId;
    if (requests !== 1) throw new Error("A second request started before reset");
    await held.fulfill({ response: reply }).catch(error => {
        if (!/closed|cancel|disposed|interception/i.test(error.message)) throw error;
        transportCanceled = true;
    });
    await play(page, "retreat", 13500, () => final.has(newId));
    await reset();
    await waitFor(() => final.has(newId) && final.has(oldId), "both reset records");
    const prior = final.get(oldId);
    const fresh = final.get(newId);
    const first = fresh.llm.find(event => event.kind === "request");
    const timeout = fresh.llm.find(event => event.kind === "rejected" && event.reason === "Timeout");
    const fallback = timeout && fresh.opponentBehaviors.find(a => a.source === "Local" && a.step > timeout.step);
    const leaked = fresh.llm.some(e => ["selected", "accepted", "strategy_applied"].includes(e.kind) &&
        (e.requestId === 1 || e.step < first?.step)) ||
        fresh.opponentBehaviors.some(a => a.planId === 1 || a.parentPlanId === 1);
    const recovered = fresh.llm.some(e => e.kind === "selected" && e.requestId > 1);
    const result = { oldId, newId, transportCanceled, leaked, recovered,
        firstRequest: first?.step, timeout: timeout?.step, fallback: fallback?.step };
    await fs.writeFile(path.join(output, "reset.json"), JSON.stringify({ result, prior, fresh }, null, 2));
    console.log(result);
    if (prior.llm.filter(e => e.kind === "request").length !== 1 || first?.requestId !== 1 ||
        !timeout || timeout.requestId !== 1 || !fallback || leaked || !recovered)
        throw new Error("Reset/timeout regression, see reset.json");
}

async function recordDemo(page, canvas, output, current, final, reset, waitFor) {
    const segments = [];
    await page.exposeFunction("saveVideo", data =>
        fs.appendFile(path.join(output, "duel.webm"), Buffer.from(data, "base64")));
    await canvas.evaluate(element => {
        const stream = element.captureStream(30);
        const recorder = new MediaRecorder(stream, { mimeType: "video/webm;codecs=vp8", videoBitsPerSecond: 5000000 });
        let writing = Promise.resolve();
        recorder.ondataavailable = event => {
            writing = writing.then(async () => {
                const data = await new Promise((resolve, reject) => {
                    const reader = new FileReader();
                    reader.onload = () => resolve(reader.result);
                    reader.onerror = reject;
                    reader.readAsDataURL(event.data);
                });
                await window.saveVideo(data.split(",")[1]);
            });
        };
        window.finishDemo = () => new Promise((resolve, reject) => {
            recorder.onstop = () => writing.then(resolve, reject);
            recorder.stop();
            stream.getTracks().forEach(track => track.stop());
        });
        recorder.start(1000);
    });
    const start = performance.now();
    for (const mode of modes) {
        if (current().modeAtExport !== mode) await page.keyboard.press("F2", { delay: 90 });
        await reset();
        const { matchId, modeAtExport } = current();
        if (modeAtExport !== mode) throw new Error("Unexpected recording mode " + modeAtExport);
        const startMs = Math.round(performance.now() - start);
        await page.mouse.click(520, 320, { button: "middle", delay: 65 });
        await play(page, "switch", 22000, () => final.has(matchId));
        await reset();
        await waitFor(() => final.has(matchId), "recording segment");
        const record = final.get(matchId);
        segments.push({ startMs, endMs: Math.round(performance.now() - start), record });
        console.log(mode, startMs, matchId, record.step);
    }
    await page.evaluate(() => window.finishDemo());
    await fs.writeFile(path.join(output, "segments.json"), JSON.stringify(segments));
}

async function run(page, origin, output, repeats, seconds, test) {
    let recorded = 0;
    const final = new Map();
    let current;
    await page.route("**/api/duel/matches**", async route => {
        const request = route.request();
        const record = request.postDataJSON();
        if (record.validationRun && Array.isArray(record.input)) {
            if (new URL(request.url()).pathname.endsWith("/checkpoint")) current = record;
            else final.set(record.matchId, record);
        }
        await route.fulfill({ status: 200, json: { ok: true } });
    });
    page.on("pageerror", error => console.error(error.message));
    page.on("console", message => {
        if (message.text().includes("[DuelWeb] arena=")) console.log(message.text());
    });
    const ready = page.waitForResponse(r => r.url().endsWith("/api/duel/status") && r.ok(), { timeout: 90000 });
    await Promise.all([page.goto(origin + "/?qa=1"), ready]);
    const canvas = page.locator("#unity-canvas");
    await delay(1200);
    const bounds = await canvas.boundingBox();
    const x = bounds.x + bounds.width / 2;
    const y = bounds.y + bounds.height * 0.578;
    await page.mouse.click(x, y, { delay: 80 });
    async function waitFor(test, label, timeout = 10000) {
        const deadline = Date.now() + timeout;
        while (!test()) {
            if (Date.now() >= deadline) throw new Error("Timed out waiting for " + label);
            await delay(80);
        }
    }
    await waitFor(() => current, "Blood Moon checkpoint", 45000);
    async function reset() {
        const previous = current.matchId;
        await page.keyboard.press("r", { delay: 90 });
        await waitFor(() => current.matchId !== previous, "new match");
    }
    if (test === "reset")
        return verifyReset(page, output, () => current, final, reset, waitFor);
    if (test === "demo")
        return recordDemo(page, canvas, output, () => current, final, reset, waitFor);
    const build = await page.locator("script[src*='.loader.js']").getAttribute("src");
    for (let repeat = 1; repeat <= repeats; repeat++) {
        for (const mode of modes) {
            if (current.modeAtExport !== mode) {
                await page.keyboard.press("F2", { delay: 90 });
                await delay(150);
            }
            await reset();
            for (const style of ["retreat", "switch"]) {
                const { matchId, modeAtExport, arena } = current;
                if (modeAtExport !== mode || arena !== "OlympianSkyArenaDuskPolished")
                    throw new Error("Expected Blood Moon " + mode + ", got " + arena + " " + modeAtExport);
                await page.mouse.click(x, y, { button: "middle", delay: 65 });
                const timing = await play(page, style, seconds * 1000, () => final.has(matchId));
                await reset();
                await waitFor(() => final.has(matchId), "final record " + matchId);
                const record = final.get(matchId);
                const inputs = record.input.filter(input => input.phase === "Performed");
                const backedAway = inputs.some(input => input.action === "Move" && input.movement.y < 0);
                const guard = inputs.find(input => input.action === "Guard");
                const countered = guard && inputs.some(input => input.action === "Quick" && input.step > guard.step);
                if (record.modeAtExport !== mode || !backedAway ||
                    (style === "switch" && record.exitReason === "reset" && !countered))
                    throw new Error("Check mode and retreat/guard/attack inputs in " + matchId);
                const row = { repeat, style, mode, build, seconds, ...timing, record };
                await fs.appendFile(path.join(output, "batch.jsonl"), JSON.stringify(row) + "\n");
                console.log(repeat, mode, style, record.step, record.outcome, record.exitReason, matchId);
                recorded++;
                final.clear();
            }
        }
    }
    console.log("Recorded", recorded, "trials");
}

async function main() {
    const [url, output, test = "1", seconds = "18"] = process.argv.slice(2);
    const repeats = ["reset", "demo"].includes(test) ? 1 : Number(test);
    if (!output || !/^http:\/\/127\.0\.0\.1:\d+\/?$/.test(url) ||
        !Number.isSafeInteger(+repeats) || +repeats < 1 || !Number.isFinite(+seconds) || +seconds < 8)
        throw new Error("Usage: node duel_batch.cjs http://127.0.0.1:PORT NEW_DIRECTORY [repeats|reset|demo] [seconds>=8]");
    await fs.mkdir(output);
    const browser = await chromium.launch({ channel: "msedge", headless: true,
        args: ["--ignore-gpu-blocklist", "--enable-unsafe-swiftshader"] });
    try {
        const page = await browser.newPage({ viewport: { width: 1140, height: 720 } });
        try {
            await run(page, new URL(url).origin, output, repeats, +seconds, test);
        } catch (error) {
            await page.screenshot({ path: path.join(output, "failure.png"), timeout: 5000 }).catch(() => {});
            throw error;
        }
    } finally {
        await browser.close();
    }
}

main().catch(error => {
    console.error(error);
    process.exitCode = 1;
});
