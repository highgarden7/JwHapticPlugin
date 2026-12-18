// DOM and computed-style checks. This suite never captures screenshots.
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { createServer } from "vite";
import { chromium } from "playwright-core";

const appRoot = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  "..",
);
const config = JSON.parse(fs.readFileSync(process.argv[2], "utf8"));
const server = await createServer({
  root: appRoot,
  server: { host: "127.0.0.1", port: 0, strictPort: false },
});
await server.listen();
const port = server.httpServer.address().port;
const launch =
  process.platform === "win32"
    ? { channel: "msedge" }
    : {
        executablePath:
          "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
      };
const browser = await chromium.launch({
  ...(process.env.JWHAPTIC_TEST_BROWSER
    ? { executablePath: process.env.JWHAPTIC_TEST_BROWSER }
    : launch),
  headless: true,
});
const results = [];
const contexts = [];
const names = [
  "subtle_collision",
  "damp_collision",
  "sharp_collision",
  "damp_state_change",
  "sharp_state_change",
  "completed",
  "knock",
  "ringing",
  "new_waveform",
];
const row = (id, overrides = {}) => ({
  id,
  atMs: id * 2000,
  time: "12:00:00.123",
  result: "sent",
  source: "codex",
  event: "AgentApproval",
  waveform: "ringing",
  latencyMs: 12,
  profile: "Default",
  project: "stayg",
  sessionId: "12345678-rest",
  hookEventName: "PermissionRequest",
  toolName: "",
  appliedMapping: "공통",
  classification: "AgentApproval",
  reason: "",
  repeat: "",
  receiptId: id,
  ...overrides,
});

async function boot(
  section = 0,
  patch = () => {},
  events = [],
  locale = "ko-KR",
) {
  const fixture = structuredClone(config);
  patch(fixture);
  const context = await browser.newContext({
    viewport: { width: 1100, height: 900 },
    locale,
  });
  contexts.push(context);
  const page = await context.newPage();
  page.setDefaultTimeout(4000);
  await page.clock.install();
  await page.addInitScript(
    ({ fixture, names, events }) => {
      window.isTauri = true;
      let next = 0;
      const callbacks = new Map();
      const listeners = new Map();
      const originalInterval = window.setInterval;
      window.setInterval = (callback, delay, ...args) => {
        if (delay === 250) window.__diagnosticIntervalStarted = Date.now();
        return originalInterval(callback, delay, ...args);
      };
      const state = {
        enabled: true,
        version: "test",
        plugin: {
          connected: true,
          baseUrl: "http://127.0.0.1:47800/",
          waveforms: names,
          unavailableWaveforms: [],
          successfulPlays: 0,
        },
        runtime: {
          revision: 1,
          activeProfile: "Default",
          foreground: {
            processName: "Code.exe",
            window: 42,
            fullscreen: false,
          },
          inheritDefault: true,
          inputState: "test input",
          serverState: "test receiver",
          ducked: false,
          pendingCount: 0,
          averageMs: 12,
          maximumMs: 20,
          samples: 3,
          dropped: 0,
          latencies: [0, 8, 20],
          recent: events,
          sources: {},
          codexToolObserved: false,
        },
      };
      window.__fixture = {
        config: fixture,
        state,
        calls: [],
        emit(events) {
          state.runtime.recent = events;
          const cb = callbacks.get(listeners.get("app-state-changed"));
          cb?.({
            event: "app-state-changed",
            id: 1,
            payload: structuredClone(state),
          });
        },
      };
      window.__TAURI_EVENT_PLUGIN_INTERNALS__ = { unregisterListener() {} };
      window.__TAURI_INTERNALS__ = {
        transformCallback(callback) {
          callbacks.set(++next, callback);
          return next;
        },
        async invoke(command, args) {
          if (command === "plugin:event|listen") {
            listeners.set(args.event, args.handler);
            return ++next;
          }
          if (command === "plugin:event|unlisten") return null;
          if (command === "get_snapshot") return structuredClone(state);
          if (command === "get_config")
            return structuredClone(window.__fixture.config);
          if (command === "save_config") {
            window.__fixture.saved = args.config;
            window.__fixture.config = args.config;
            return structuredClone(args.config);
          }
          if (command === "integration_info") return {};
          if (command === "get_event_detail")
            return JSON.stringify({ receipt: args.receiptId });
          window.__fixture.calls.push({ command, args });
          return null;
        },
      };
    },
    { fixture, names, events },
  );
  await page.goto(`http://127.0.0.1:${port}`);
  await page.locator(".dot.connected").waitFor();
  await page.locator(".nav-item").nth(section).click();
  return page;
}
async function run(id, check) {
  const before = contexts.length;
  try {
    const details = await check();
    results.push({ id, passed: true, ...(details ? { details } : {}) });
  } catch (error) {
    results.push({ id, passed: false, error: String(error) });
  } finally {
    for (const context of contexts.splice(before)) await context.close();
  }
}
const saveButton = (p) => p.getByRole("button", { name: "저장", exact: true });
const revert = (p) =>
  p.getByRole("button", { name: "되돌리기", exact: true }).click();
const setting = (p, title) =>
  p
    .locator(".setting-row")
    .filter({ has: p.getByRole("heading", { name: title, exact: true }) });
async function log(page) {
  await page.locator(".nav-item").nth(4).click();
  await setting(page, "이벤트 로그 열기").getByRole("button").click();
  await page.clock.runFor(300);
}
async function emit(p, events) {
  await p.evaluate((events) => window.__fixture.emit(events), events);
  await p.clock.runFor(1);
  await p.evaluate(() => Promise.resolve());
}
async function saved(p) {
  await saveButton(p).click();
  return p.evaluate(() => window.__fixture.saved);
}
const approval = (p) =>
  p.locator(".row-opener").filter({ hasText: "승인 대기" }).first();

try {
  await run("U43", async () => {
    const sample = row(1, { reason: "알림 재생 중" });
    const p = await boot(0, () => {}, [sample], "en-US");
    const korean = () =>
      p.locator("body").evaluate((body) => {
        const labels = [...body.querySelectorAll("*")].flatMap((e) =>
          ["aria-label", "title", "placeholder"].map((n) => e.getAttribute(n)),
        );
        return [body.innerText, ...labels].filter((s) => /[가-힣]/.test(s));
      });
    for (let i = 0; i < 5; i++) {
      await p.locator(".nav-item").nth(i).click();
      for (const item of await p.locator("summary").all()) await item.click();
      const opener = p.locator(".row-opener:not([disabled])").first();
      if (await opener.count()) await opener.click();
      assert.deepEqual(await korean(), [], `page ${i}`);
    }
    await setting(p, "Open event log").getByRole("button").click();
    await p.clock.runFor(300);
    await p.locator(".diagnostic-row").first().click();
    assert.deepEqual(await korean(), [], "diagnostics");
    await p.locator(".nav-item").nth(4).click();
    await setting(p, "Long press time").locator("input").fill("700");
    const toggle = (name) => p.getByRole("button", { name, exact: true });
    await toggle("Kor").click();
    assert.equal(
      await setting(p, "길게 누르기 시간").locator("input").inputValue(),
      "700",
    );
    assert(!(await saveButton(p).isDisabled()));
    await p.reload();
    await p.locator(".dot.connected").waitFor();
    assert.equal(await toggle("Kor").getAttribute("aria-pressed"), "true");
    await toggle("Eng").click();
    assert.equal(await p.locator("h1").textContent(), "Home");
    const calls = await p.evaluate(() => window.__fixture.calls);
    assert.equal(calls.at(-1).command, "set_tray_language");
    assert.equal(calls.at(-1).args.language, "en");
  });
  await run("U01", async () => {
    const p = await boot(1, (c) => {
      c.profiles[0].rules[0].minIntervalMs = 5000;
    });
    assert(await saveButton(p).isDisabled());
    await p.locator(".row-opener").first().click();
    assert(
      Number(await p.locator("input[type=range]").getAttribute("max")) >= 5000,
    );
  });
  await run("U02", async () => {
    const p = await boot(1);
    const select = p.locator(".wave-select").first();
    const old = await select.inputValue();
    await select.selectOption("knock");
    assert(!(await saveButton(p).isDisabled()));
    assert.equal(
      await p.evaluate(
        () => window.__fixture.config.profiles[0].rules[0].action.waveform,
      ),
      old,
    );
    await select.selectOption(old);
    assert(await saveButton(p).isDisabled());
    await p.locator(".row-opener").first().click();
    await p.getByRole("button", { name: "Ctrl", exact: true }).click();
    assert(
      (await p.locator(".row-opener").first().textContent()).includes("Ctrl +"),
    );
  });
  await run("U03", async () => {
    const p = await boot(1);
    await p.locator(".row-opener").nth(0).click();
    await p.locator(".row-opener").nth(1).click();
    assert.equal(await p.locator(".expanded-body").count(), 1);
    assert.equal(await p.locator(".row-opener[aria-expanded=true]").count(), 1);
  });
  await run("U04", async () => {
    const p = await boot(1, (c) => {
      c.profiles[0].rules[0].action = {
        sequence: [
          { waveform: "subtle_collision" },
          { delayMs: 80 },
          { waveform: "knock" },
        ],
      };
    });
    await p.locator(".row-opener").first().click();
    assert.equal(await p.locator(".sequence-timeline span").count(), 3);
    for (let i = 0; i < 3; i++)
      await p
        .getByRole("button", { name: "지연 추가 · 80ms", exact: true })
        .click();
    assert.equal(
      await p.locator(".mini-pattern").first().locator(".pattern-chip").count(),
      5,
    );
    assert(
      (await p.locator(".mini-pattern").first().textContent()).includes("+2"),
    );
    assert.equal(
      (await saved(p)).profiles[0].rules[0].action.sequence.length,
      6,
    );
  });
  await run("U05", async () => {
    const p = await boot();
    const icons = await p.evaluate(async () => {
      const m = await import("/src/model.ts");
      return [
        "LeftDown",
        "X1Down",
        "WheelUp",
        "WheelDown",
        "DoubleClick",
        "LongPress",
        "DragStart",
        "DragEnd",
        "Preview",
      ].map(m.inputIcon);
    });
    assert.equal(icons[0], icons[1]);
    assert.equal(new Set(icons.slice(2, 8)).size, 6);
    assert.notEqual(icons[8], "play");
  });
  await run("U06", async () => {
    const p = await boot(2);
    assert(
      (
        await p
          .locator(".waveform-card")
          .filter({ hasText: "subtle_collision" })
          .textContent()
      ).includes("가벼운 접촉"),
    );
    assert.equal(
      (
        await p
          .locator(".waveform-card")
          .filter({ hasText: "new_waveform" })
          .locator(".wave-description")
          .textContent()
      ).trim(),
      "",
    );
  });
  await run("U07", async () => {
    const p = await boot(4);
    await setting(p, "길게 누르기 시간").locator("input").fill("700");
    assert(!(await saveButton(p).isDisabled()));
    await revert(p);
    assert.equal(
      await setting(p, "길게 누르기 시간").locator("input").inputValue(),
      "500",
    );
    assert(await saveButton(p).isDisabled());
  });
  await run("U08", async () => {
    const p = await boot(3);
    await approval(p).click();
    await p
      .getByRole("switch", { name: "확인할 때까지 반복", exact: true })
      .click();
    await setting(p, "반복 간격").locator("input").fill("25");
    assert.equal(
      (await saved(p)).agentMappings.options.repeat.approval.intervalSec,
      25,
    );
    await p
      .locator(".row-opener")
      .filter({ hasText: "응답 종료" })
      .first()
      .click();
    assert.equal(
      await p
        .getByRole("switch", { name: "확인할 때까지 반복", exact: true })
        .count(),
      0,
    );
  });
  await run("U09", async () => {
    const p = await boot(3);
    await p.locator("summary").filter({ hasText: "알림 중 마우스" }).click();
    await setting(p, "앞 공백").locator("input").fill("200");
    assert(!(await saveButton(p).isDisabled()));
    await revert(p);
    assert.equal(
      await setting(p, "앞 공백").locator("input").inputValue(),
      "150",
    );
    assert(await saveButton(p).isDisabled());
  });
  await run("U10", async () => {
    const p = await boot(3);
    await p
      .locator("summary")
      .filter({ hasText: "마우스를 다시 움직이면" })
      .click();
    assert.equal(
      await setting(p, "유휴 판정").locator("input").inputValue(),
      "20",
    );
    assert.equal(
      await setting(p, "활성화 이동 거리").locator("input").inputValue(),
      "15",
    );
    await setting(p, "유휴 판정").locator("input").fill("35");
    assert.equal((await saved(p)).agentMappings.options.reminder.idleSec, 35);
  });
  await run("U11", async () => {
    const p = await boot(1);
    assert(
      !(await p.locator(".rule-section").allTextContents()).some(
        (s) => s.includes("에이전트") || s.includes("CancelSignal"),
      ),
    );
    const model = await p.evaluate(async () =>
      Object.keys((await import("/src/model.ts")).agentEvents),
    );
    assert(!model.includes("CancelSignal"));
  });
  await run("U12", async () => {
    const p = await boot(3, (c) => {
      c.agentMappings.codex["raw.PermissionDenied"] = {
        mode: "custom",
        action: { waveform: "knock" },
        conditions: [],
      };
      c.agentMappings.claude.question = {
        mode: "custom",
        action: { waveform: "ringing" },
        conditions: [{ cwdContains: "stayg", action: { waveform: "knock" } }],
      };
    });
    await p.locator(".advanced-section > summary").click();
    const unsupported = p
      .locator(".group-row")
      .filter({
        has: p
          .locator(".row-opener strong")
          .filter({ hasText: /^PermissionDenied$/ }),
      })
      .last();
    assert(await unsupported.locator(".row-opener").isDisabled());
    await p.locator(".row-opener").filter({ hasText: "질문" }).nth(1).click();
    assert.equal(await p.locator(".condition input").inputValue(), "stayg");
  });
  await run("U13", async () => {
    const p = await boot(3, (c) => {
      c.agentMappings.claude.question = {
        mode: "custom",
        action: { waveform: "ringing" },
        conditions: ["one", "two"].map((cwdContains) => ({
          cwdContains,
          action: { waveform: "knock" },
        })),
      };
    });
    await p.locator(".row-opener").filter({ hasText: "질문" }).nth(1).click();
    await p
      .locator(".condition")
      .last()
      .getByRole("button", { name: "↑", exact: true })
      .click();
    assert.equal(
      await p.locator(".condition input").first().inputValue(),
      "two",
    );
    await p
      .locator(".condition")
      .last()
      .getByRole("button", { name: "조건 삭제", exact: true })
      .click();
    assert.equal(
      (await saved(p)).agentMappings.claude.question.conditions.length,
      1,
    );
  });
  await run("U14", async () => {
    const p = await boot(3);
    const idle = p
      .locator(".row-opener")
      .filter({ hasText: "입력 대기" })
      .last();
    assert(await idle.isDisabled());
    await setting(p, "질문 감지").locator("select").selectOption("off");
    assert.equal((await saved(p)).agents.codexQuestionDetection, "off");
    assert(
      (await setting(p, "질문 감지").textContent()).includes("꺼짐"),
      "C# displays detection off when the configured mode is off",
    );
    assert(
      (
        await p
          .locator(".row-opener")
          .filter({ hasText: "응답 종료" })
          .first()
          .textContent()
      ).includes("응답 종료"),
    );
  });
  await run("U15", async () => {
    const p = await boot(3);
    const tools = p.locator(".source-tools").first();
    await tools.locator("select").selectOption("question");
    await tools.locator("input").fill("C:/stayg");
    await p
      .getByRole("button", { name: "테스트", exact: true })
      .first()
      .click();
    const calls = await p.evaluate(() => window.__fixture.calls);
    assert(
      calls.some(
        (c) =>
          c.command === "send_agent_test" &&
          c.args.eventKey === "question" &&
          c.args.cwd === "C:/stayg",
      ),
    );
    await approval(p).click();
    await p
      .getByRole("switch", { name: "승인 대기 공통 활성", exact: true })
      .click();
    assert(
      await p
        .getByRole("button", { name: "테스트", exact: true })
        .first()
        .isDisabled(),
    );
  });
  await run("U16", async () => {
    const p = await boot(2);
    await p.getByRole("searchbox").fill("NEW_");
    assert.equal(await p.locator(".waveform-card").count(), 1);
    assert((await p.locator(".wave-group").textContent()).includes("기타"));
    await p.getByRole("searchbox").fill("no-match");
    assert.equal(await p.locator(".waveform-card").count(), 0);
  });
  await run("U17", async () => {
    const p = await boot(4, () => {}, [
      row(2, { source: "mouse" }),
      row(1, { source: "mouse", result: "disabled" }),
    ]);
    await log(p);
    assert.equal(await p.getByRole("table").getAttribute("aria-rowcount"), "0");
    await p.locator(".diagnostics-filters input").uncheck();
    await p.clock.runFor(300);
    await p.waitForFunction(
      () =>
        document
          .querySelector("[role=table]")
          ?.getAttribute("aria-rowcount") === "2",
    );
    assert.equal(await p.getByRole("table").getAttribute("aria-rowcount"), "2");
  });
  await run("U18", async () => {
    const p = await boot();
    const bars = await p
      .locator(".latency-bars > span")
      .evaluateAll((elements) =>
        elements.map((e) => ({
          height: e.getBoundingClientRect().height,
          latest: e.classList.contains("latest"),
        })),
      );
    assert(bars.every((b) => b.height >= 4));
    assert.equal(bars.filter((b) => b.latest).length, 1);
    assert(bars.at(-1).latest);
  });
  await run("U19", async () => {
    const p = await boot(4, () => {}, [row(1)]);
    await log(p);
    await p.getByRole("button", { name: "지우기", exact: true }).click();
    assert.equal(await p.locator(".diagnostic-row").count(), 0);
    await emit(p, [row(3, { result: "error" }), row(2)]);
    await p.clock.runFor(300);
    await p.waitForFunction(
      () =>
        document
          .querySelector("[role=table]")
          ?.getAttribute("aria-rowcount") === "2",
    );
    assert.equal(await p.getByRole("table").getAttribute("aria-rowcount"), "2");
  });
  await run("U20", async () => {
    const p = await boot();
    for (let i = 0; i < 5; i++) {
      await p.locator(".nav-item").nth(i).click();
      assert(await p.locator("main").isVisible());
    }
    await log(p);
    assert(await p.getByRole("table").isVisible());
  });
  await run("U21", async () => {
    const p = await boot(1);
    const style = await saveButton(p).evaluate((e) => ({
      color: getComputedStyle(e).color,
      background: getComputedStyle(e).backgroundColor,
      opacity: getComputedStyle(e).opacity,
      accent: getComputedStyle(document.documentElement)
        .getPropertyValue("--accent")
        .trim(),
    }));
    const luminance = (rgb) =>
      rgb
        .match(/\d+/g)
        .slice(0, 3)
        .map(Number)
        .map((n) => {
          n /= 255;
          return n <= 0.04045 ? n / 12.92 : ((n + 0.055) / 1.055) ** 2.4;
        })
        .reduce((sum, n, i) => sum + n * [0.2126, 0.7152, 0.0722][i], 0);
    assert.equal(style.accent.toLowerCase(), "#5eb8ff");
    assert.equal(style.opacity, "1");
    assert.equal(style.background, "rgb(44, 44, 50)");
    assert.equal(style.color, "rgb(168, 168, 179)");
    assert(
      (luminance(style.color) + 0.05) / (luminance(style.background) + 0.05) >=
        3,
    );
  });
  await run("U22", async () => {
    const p = await boot(1);
    const heights = await p
      .locator("button:visible")
      .evaluateAll((es) => es.map((e) => e.getBoundingClientRect().height));
    assert(heights.every((h) => h >= 36));
  });
  await run("U23", async () => {
    const p = await boot(1);
    const before = await p.evaluate(() =>
      JSON.stringify(window.__fixture.config),
    );
    await p.locator(".wave-select").first().selectOption("knock");
    await p.locator(".nav-item").nth(4).click();
    await setting(p, "길게 누르기 시간").locator("input").fill("700");
    assert.equal(
      await p.evaluate(() => JSON.stringify(window.__fixture.config)),
      before,
    );
  });

  await run("G01", async () => {
    const p = await boot(4);
    await log(p);
    await p.clock.pauseAt(new Date((await p.evaluate(() => Date.now())) + 1));
    const phase = await p.evaluate(
      () => (Date.now() - window.__diagnosticIntervalStarted) % 250,
    );
    await p.clock.runFor(250 - phase);
    await emit(p, [row(1)]);
    await p.clock.runFor(100);
    assert.equal(await p.getByRole("table").getAttribute("aria-rowcount"), "0");
    await p.clock.runFor(200);
    await p.waitForFunction(
      () =>
        document
          .querySelector("[role=table]")
          ?.getAttribute("aria-rowcount") === "1",
    );
  });
  await run("G03", async () => {
    const p = await boot(4, () => {}, [row(1)]);
    await log(p);
    await p.getByRole("button", { name: "일시정지", exact: true }).click();
    await emit(p, [row(2), row(1)]);
    await p.clock.runFor(300);
    await p.waitForFunction(
      () =>
        document
          .querySelector("[role=table]")
          ?.getAttribute("aria-rowcount") === "1",
    );
    assert.equal(await p.getByRole("table").getAttribute("aria-rowcount"), "1");
    await p
      .locator(".diagnostics-toolbar")
      .filter({ hasText: "새 이벤트 1개" })
      .waitFor();
    await p.getByRole("button", { name: "재개", exact: true }).click();
    await p.waitForFunction(
      () =>
        document
          .querySelector("[role=table]")
          ?.getAttribute("aria-rowcount") === "2",
    );
    assert.equal(await p.getByRole("table").getAttribute("aria-rowcount"), "2");
    await p.locator(".nav-item").first().click();
    assert.equal(await p.getByRole("table").count(), 0);
  });
  await run("G04", async () => {
    const p = await boot(4, () => {}, [row(1)]);
    await log(p);
    await p.getByRole("button", { name: "지우기", exact: true }).click();
    await emit(p, [row(2)]);
    await p.clock.runFor(300);
    await p.waitForFunction(
      () =>
        document
          .querySelector("[role=table]")
          ?.getAttribute("aria-rowcount") === "1",
    );
    assert.equal(await p.getByRole("table").getAttribute("aria-rowcount"), "1");
  });
  await run("G05", async () => {
    const p = await boot(4);
    await log(p);
    await p.getByRole("button", { name: "마우스", exact: true }).click();
    await p.getByRole("button", { name: "Codex", exact: true }).click();
    await p.locator(".diagnostics-toolbar input").fill("stayg");
    await p.locator(".diagnostics-filters input").uncheck();
    await p.getByRole("button", { name: "← 뒤로" }).click();
    await log(p);
    assert.equal(
      await p.locator(".diagnostics-toolbar input").inputValue(),
      "stayg",
    );
    assert(!(await p.locator(".diagnostics-filters input").isChecked()));
    assert(
      (
        await p
          .getByRole("button", { name: "Claude", exact: true })
          .getAttribute("class")
      ).includes("selected"),
    );
  });
  await run("G06", async () => {
    const p = await boot(4, () => {}, [
      row(3, { atMs: 3000 }),
      row(2, { atMs: 800 }),
      row(1, { atMs: 0 }),
    ]);
    await log(p);
    assert.equal(await p.getByRole("table").getAttribute("aria-rowcount"), "2");
    assert.equal(await p.locator(".count-badge").textContent(), "×2");
  });
  await run("G07", async () => {
    const p = await boot(4, () => {}, [row(1)]);
    await log(p);
    await p.locator(".diagnostic-row").first().click();
    assert(
      (await p.locator(".diagnostic-detail").textContent()).includes(
        "12345678",
      ),
    );
    await p.getByRole("button", { name: "원본 JSON 펼치기" }).click();
    assert((await p.locator(".raw-json").textContent()).includes("1"));
    // C# guesses the receipt from shared fields and hides it when candidates are
    // ambiguous. Rust correlates by receipt ID, so identical events must each
    // resolve to their own JSON, and only an event without an ID is blocked.
    await emit(p, [row(4, { receiptId: null }), row(3), row(2)]);
    await p.clock.runFor(300);
    const copy = p.getByRole("button", { name: "복사", exact: true });
    for (const [index, receipt] of [
      [1, 3],
      [2, 2],
    ]) {
      await p.locator(".diagnostic-row").nth(index).click();
      assert(await copy.isEnabled());
      await p.getByRole("button", { name: "원본 JSON 펼치기" }).click();
      await p
        .locator(".raw-json")
        .filter({ hasText: JSON.stringify({ receipt }) })
        .waitFor();
    }
    await p.locator(".diagnostic-row").first().click();
    assert(
      await copy.isDisabled(),
      "an event without a receipt ID must not offer raw JSON",
    );
  });
  await run("G08", async () => {
    const p = await boot(
      4,
      () => {},
      Array.from({ length: 500 }, (_, i) => row(500 - i)),
    );
    await log(p);
    assert.equal(
      await p.getByRole("table").getAttribute("aria-rowcount"),
      "500",
    );
    assert((await p.locator(".diagnostic-row").count()) < 100);
    await p.getByRole("table").evaluate((e) => {
      e.scrollTop = 15000;
    });
    assert((await p.locator(".diagnostic-row").count()) < 100);
  });
  await run("G09", async () => {
    const p = await boot(4, () => {}, [row(1)]);
    await p.setViewportSize({ width: 1600, height: 900 });
    await log(p);
    await p.locator(".diagnostic-row").first().click();
    assert.equal(
      Math.round((await p.locator(".diagnostic-detail").boundingBox()).width),
      320,
    );
    await p.setViewportSize({ width: 900, height: 900 });
    await p.locator(".diagnostic-layout.narrow").waitFor();
    assert(
      (await p.locator(".diagnostic-detail").boundingBox()).y >
        (await p.locator(".diagnostic-list").boundingBox()).y,
    );
    await p.getByRole("button", { name: "← 뒤로" }).click();
    await log(p);
    assert.equal(await p.locator(".diagnostic-detail").count(), 0);
  });
  await run("G10", async () => {
    const p = await boot(4, () => {}, [row(1)]);
    await log(p);
    assert.equal(await p.locator(".grid-header > span").count(), 6);
    assert.equal((await p.locator(".diagnostic-row").boundingBox()).height, 40);
    assert.equal(
      await p.getByRole("table").evaluate((e) => getComputedStyle(e).overflowY),
      "auto",
    );
  });
  await run("G11", async () => {
    const p = await boot(4);
    await log(p);
    let events = [];
    const timings = [];
    for (let batch = 0; batch < 120; batch++) {
      const start = performance.now();
      const added = Array.from({ length: 128 }, (_, i) =>
        row(batch * 128 + i + 1, {
          atMs: batch * 250,
          source: "mouse",
          result: "throttled",
          event: "WheelUp",
        }),
      ).reverse();
      events = [...added, ...events].slice(0, 500);
      await emit(p, events);
      await p.clock.runFor(250);
      await p.getByRole("table").evaluate((e) => {
        e.scrollTop = 100;
      });
      timings.push(performance.now() - start);
    }
    assert.equal(await p.getByRole("table").getAttribute("aria-rowcount"), "1");
    assert.equal(await p.locator(".count-badge").textContent(), "×500");
    timings.sort((a, b) => a - b);
    const p95Ms = timings[Math.floor(timings.length * 0.95)];
    assert(
      p95Ms < 250,
      `120 batches of synthetic wheel rendering, p95=${p95Ms}ms`,
    );
    return { p95Ms, events: 15360, batches: 120 };
  });

  await run("L01", async () => {
    const p = await boot();
    for (const weight of [400, 500, 600, 700]) {
      await p.evaluate(async (weight) => {
        await document.fonts.load(`${weight} 14px Pretendard`, "한글");
      }, weight);
      assert(
        await p.evaluate(
          (weight) => document.fonts.check(`${weight} 14px Pretendard`, "한글"),
          weight,
        ),
      );
    }
  });
  await run("L02", async () => {
    const p = await boot();
    for (const width of [1600, 1100, 900]) {
      await p.setViewportSize({ width, height: 900 });
      for (let i = 0; i < 5; i++) {
        await p.locator(".nav-item").nth(i).click();
        assert(
          await p
            .locator("main")
            .evaluate((e) => e.scrollWidth <= e.clientWidth),
        );
        const body = await p.locator(".page-content").boundingBox();
        assert(body.width > 0 && body.width - 64 <= 1200);
      }
    }
  });
  await run("L03", async () => {
    const p = await boot(2);
    for (const [width, count] of [
      [1600, 4],
      [1100, 4],
      [900, 2],
    ]) {
      await p.setViewportSize({ width, height: 900 });
      const columns = await p
        .locator(".wave-grid")
        .first()
        .evaluate((e) =>
          getComputedStyle(e)
            .gridTemplateColumns.split(" ")
            .map(Number.parseFloat),
        );
      assert.equal(columns.length, count);
      assert(columns.every((n) => Math.abs(n - columns[0]) < 1));
    }
  });
  await run("L04", async () => {
    const p = await boot(4, () => {}, [row(1)]);
    await log(p);
    assert.equal(
      await p.locator("main").evaluate((e) => getComputedStyle(e).overflowY),
      "hidden",
    );
    assert.equal(
      await p.getByRole("table").evaluate((e) => getComputedStyle(e).overflowY),
      "auto",
    );
  });
  await run("L05", async () => {
    const p = await boot(3);
    await approval(p).click();
    await p
      .getByRole("switch", { name: "확인할 때까지 반복", exact: true })
      .click();
    assert.equal(
      await p.locator(".expanded-body .number-field:visible").count(),
      2,
    );
  });
  await run("L06", async () => {
    const p = await boot(3);
    await p
      .locator("summary")
      .filter({ hasText: "마우스를 다시 움직이면" })
      .click();
    const details = p.locator("details").filter({
      has: p.locator("summary").filter({ hasText: "마우스를 다시 움직이면" }),
    });
    assert.equal(await details.locator("input[type=number]").count(), 6);
    assert.equal(
      await p
        .getByRole("switch", { name: "마우스 활성화 리마인드", exact: true })
        .getAttribute("aria-checked"),
      "true",
    );
    assert.equal(
      await p
        .getByRole("switch", { name: "개수 틱", exact: true })
        .getAttribute("aria-checked"),
      "true",
    );
  });
  await run("L07", async () => {
    const tauri = JSON.parse(
      fs.readFileSync(path.join(appRoot, "src-tauri/tauri.conf.json"), "utf8"),
    );
    assert.equal(tauri.app.windows[0].minWidth, 900);
    assert.equal(tauri.app.windows[0].minHeight, 640);
  });
  await run("L08", async () => {
    const p = await boot(4);
    assert(
      !(await p.locator(".sidebar").textContent()).includes("이벤트 로그"),
    );
    await log(p);
    await p.getByRole("button", { name: "← 뒤로" }).click();
    assert.equal(await p.locator("h1").textContent(), "설정");
    await p.locator(".nav-item").nth(3).click();
    await setting(p, "최근 수신").last().getByRole("button").click();
    assert(
      (
        await p
          .getByRole("button", { name: "Codex", exact: true })
          .getAttribute("class")
      ).includes("selected"),
    );
    assert(
      !(
        await p
          .getByRole("button", { name: "Claude", exact: true })
          .getAttribute("class")
      ).includes("selected"),
    );
  });
  await run("L09", async () => {
    const p = await boot();
    assert.equal(
      await p.locator(".shell").evaluate((e) => getComputedStyle(e).overflowY),
      "hidden",
    );
    assert.equal(
      await p
        .locator(".page-scroll")
        .evaluate((e) => getComputedStyle(e).overflowY),
      "auto",
    );
  });
} finally {
  await browser.close();
  await server.close();
}
console.log(JSON.stringify(results));
if (process.argv[3])
  fs.writeFileSync(process.argv[3], JSON.stringify(results, null, 2));
if (results.some((r) => !r.passed)) process.exitCode = 1;
