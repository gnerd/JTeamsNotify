const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const { test } = require("node:test");

const html = fs.readFileSync(path.join(__dirname, "..", "widget", "index.html"), "utf8");
const script = [...html.matchAll(/<script(?:\s[^>]*)?>([\s\S]*?)<\/script>/g)].at(-1)[1];

const pairingKey = "A".repeat(64);

function createWidget(filter, options = {}) {
  const elements = new Map();
  function element() {
    return {
      children: [], style: {}, hidden: false, clientHeight: 340, offsetHeight: 36,
      textContent: "", listeners: {},
      get firstChild() { return this.children[0]; },
      setAttribute(name, value) { this[name] = value; },
      addEventListener(name, handler) { this.listeners[name] = handler; },
      replaceChildren() { this.children = []; },
      append(...children) { this.children.push(...children); },
    };
  }
  const getElement = (name) => {
    if (!elements.has(name)) elements.set(name, element());
    return elements.get(name);
  };
  const requests = [];
  const streams = [];
  const timers = new Map();
  let nextTimer = 0;
  const schedule = (callback) => {
    timers.set(++nextTimer, callback);
    return nextTimer;
  };
  const context = vm.createContext({
    console: { error() {}, warn() {} },
    location: { origin: options.origin || "null" },
    document: {
      documentElement: getElement(":root"),
      getElementById: getElement,
      querySelector: getElement,
      createElement: element,
    },
    getComputedStyle: () => ({ paddingTop: "16", paddingBottom: "16", marginBottom: "10" }),
    ResizeObserver: class { observe() {} },
    ReadableStream: options.polling ? undefined : ReadableStream,
    TextDecoder,
    AbortController,
    setTimeout: schedule,
    clearTimeout: (id) => timers.delete(id),
    setInterval: schedule,
    clearInterval: (id) => timers.delete(id),
    fetch: async (url, init) => {
      requests.push({ url, ...init });
      const responseStatus = options.responseStatus || 200;
      if (url.endsWith("/events") && responseStatus === 200) {
        let controller;
        const body = new ReadableStream({ start(value) { controller = value; } });
        const stream = { controller, signal: init.signal };
        streams.push(stream);
        init.signal.addEventListener("abort", () => controller.error(new Error("Aborted")));
        return { ok: true, body };
      }
      return {
        ok: responseStatus === 200, status: responseStatus,
        json: async () => ({ notifications: items }),
      };
    },
    hiddenNotificationText: filter,
    widgetPairingKey: Object.hasOwn(options, "key") ? options.key : pairingKey,
    widgetFontFamily: options.fontFamily,
    widgetFontSize: options.fontSize,
    iCUE_initialized: options.initialized,
  });
  vm.runInContext(script, context);
  return {
    context, elements, requests, streams, timers,
    async send(notifications) {
      streams.at(-1).controller.enqueue(new TextEncoder().encode(
        `data: ${JSON.stringify({ notifications })}\n\n`,
      ));
      await new Promise(setImmediate);
    },
    async configure(value) {
      context.hiddenNotificationText = value;
      await context.icueEvents.onDataUpdated();
      await new Promise(setImmediate);
    },
    labels() { return getElement("list").children.map((row) => row.children[1]?.textContent); },
  };
}

const items = [
  { id: "1", label: "Alice in ALL THE VIBES COMMUNITY: hello" },
  { id: "2", label: "Bob: important message" },
  { id: "3", label: "Another noisy chat: hello" },
  { id: "4", label: "Carol: a direct message" },
  { id: "5", label: "Dave: a direct message" },
];

test("iCUE settings hide any matching phrase, ignoring case and blank entries", async () => {
  const widget = createWidget(" all the vibes community ; ; Another Noisy Chat; ");
  await widget.send(items);
  assert.equal(widget.elements.get("count").textContent, "3");
  assert.deepEqual(widget.labels(), items.filter((item) => ["2", "4", "5"].includes(item.id)).map((item) => item.label));
  assert.equal(widget.elements.get("pager").hidden, true);
  await widget.send([...items, { id: "6", label: "All the vibes community: new noise" }]);
  assert.equal(widget.elements.get("count").textContent, "3");
});

test("removing and clearing setup filters restores recent entries and pagination", async () => {
  const widget = createWidget("all the vibes community;another noisy chat");
  await widget.send(items);
  await widget.configure("all the vibes community");
  assert.equal(widget.elements.get("count").textContent, "4");
  await widget.configure("");
  assert.equal(widget.elements.get("count").textContent, "5");
  assert.equal(widget.elements.get("pager").hidden, false);
  widget.elements.get("next-page").listeners.click();
  assert.deepEqual(widget.labels(), items.slice(3).map((item) => item.label));
});

test("all-hidden and expired snapshots leave an accurate empty state", async () => {
  const widget = createWidget("hello;important;direct message");
  await widget.send(items);
  assert.equal(widget.elements.get("count").textContent, "0");
  assert.equal(widget.elements.get("clear-all").hidden, true);
  assert.equal(widget.elements.get("list").children[0].textContent, "All recent activity is hidden by text filters");
  await widget.send([]);
  assert.equal(widget.elements.get("list").children[0].textContent, "No recent Teams activity");
});

test("no injected iCUE filter preserves unfiltered behavior; a new instance reads settings", async () => {
  const widget = createWidget(undefined);
  await widget.send(items);
  assert.equal(widget.elements.get("count").textContent, "5");
  const configured = createWidget("all the vibes community");
  await configured.send(items);
  assert.equal(configured.elements.get("count").textContent, "4");
});

test("font settings preserve the default typography and read saved values when iCUE initializes", () => {
  const defaultWidget = createWidget("");
  assert.equal(defaultWidget.elements.get(":root").style.fontFamily, '"Segoe UI", sans-serif');
  assert.equal(defaultWidget.elements.get(":root").style.fontSize, "16px");

  const widget = createWidget("", { initialized: false, fontFamily: "Consolas", fontSize: 20 });
  const style = widget.elements.get(":root").style;
  assert.equal(style.fontSize, undefined);
  widget.context.icueEvents.onICUEInitialized();
  assert.equal(style.fontFamily, "Consolas, monospace");
  assert.equal(style.fontSize, "20px");
});

test("live font changes keep the current page and connection", async () => {
  const widget = createWidget("");
  await widget.send(items);
  widget.elements.get("next-page").listeners.click();
  const page = widget.labels();

  widget.context.widgetFontFamily = "Tahoma";
  widget.context.widgetFontSize = 12;
  widget.context.icueEvents.onDataUpdated();

  const style = widget.elements.get(":root").style;
  assert.equal(style.fontFamily, "Tahoma, sans-serif");
  assert.equal(style.fontSize, "12px");
  assert.deepEqual(widget.labels(), page);
  assert.equal(widget.requests.length, 1);
  assert.equal(widget.streams[0].signal.aborted, false);
});

test("an invalid font setting resets only that setting to its default", () => {
  const widget = createWidget("", { fontFamily: "Arial", fontSize: 18 });
  const style = widget.elements.get(":root").style;
  widget.context.widgetFontFamily = "Unknown font";
  widget.context.icueEvents.onDataUpdated();
  assert.equal(style.fontFamily, '"Segoe UI", sans-serif');
  assert.equal(style.fontSize, "18px");

  widget.context.widgetFontFamily = "Arial";
  widget.context.widgetFontSize = 21;
  widget.context.icueEvents.onDataUpdated();
  assert.equal(style.fontFamily, "Arial, sans-serif");
  assert.equal(style.fontSize, "16px");
});

test("missing or malformed pairing key never sends a request", () => {
  for (const key of [undefined, "", "not-a-key"]) {
    const widget = createWidget("", { key });
    assert.equal(widget.requests.length, 0);
    assert.equal(widget.elements.get("status").textContent, "Pairing required");
  }
});

test("stream, dismiss and clear carry credentials only in an Authorization header", async () => {
  const widget = createWidget("");
  await widget.send(items);
  await widget.elements.get("list").children[0].listeners.click();
  await new Promise(setImmediate);
  await widget.elements.get("clear-all").listeners.click();
  assert.equal(widget.requests.length, 3);
  for (const request of widget.requests) {
    assert.equal(request.headers.Authorization, `Bearer ${pairingKey}`);
    assert.equal(request.url.includes(pairingKey), false);
    assert.equal(request.credentials, "omit");
    assert.equal(request.redirect, "error");
  }
  assert.equal(widget.requests[1].method, "POST");
  assert.equal(widget.requests[2].method, "POST");
});

test("pairing changes abort the old stream and discard old notification text", async () => {
  const widget = createWidget("");
  await widget.send(items);
  widget.context.widgetPairingKey = "B".repeat(64);
  await widget.configure("");
  assert.equal(widget.streams[0].signal.aborted, true);
  assert.equal(widget.elements.get("count").textContent, "0");
  assert.equal(widget.requests.at(-1).headers.Authorization, `Bearer ${"B".repeat(64)}`);
  await widget.send([items[1]]);
  assert.deepEqual(widget.labels(), [items[1].label]);
  widget.context.widgetPairingKey = "";
  await widget.configure("");
  assert.equal(widget.streams.at(-1).signal.aborted, true);
  assert.equal(widget.elements.get("count").textContent, "0");
  assert.equal(widget.elements.get("status").textContent, "Pairing required");
});

test("fetch stream parses split UTF-8 and multiple events in a chunk", async () => {
  const widget = createWidget("");
  const first = [{ id: "1", label: "Message \u00e9" }];
  const second = [{ id: "2", label: "Final \u00e9" }];
  const bytes = new TextEncoder().encode(
    `data: ${JSON.stringify({ notifications: first })}\n\n`
    + `data: ${JSON.stringify({ notifications: second })}\n\n`,
  );
  const split = bytes.indexOf(0xc3) + 1;
  const controller = widget.streams[0].controller;
  controller.enqueue(bytes.slice(0, split));
  await new Promise(setImmediate);
  controller.enqueue(bytes.slice(split));
  await new Promise(setImmediate);
  assert.deepEqual(widget.labels(), ["Final \u00e9"]);
});

test("unauthorized stream shows pairing instructions without retrying", async () => {
  const widget = createWidget("", { responseStatus: 401 });
  await new Promise(setImmediate);
  assert.equal(widget.elements.get("status").textContent, "Pairing required");
  assert.equal(widget.elements.get("count").textContent, "0");
  assert.equal(widget.timers.size, 0);
});

test("connection errors show safe diagnostics instead of claiming the companion is stopped", async () => {
  const widget = createWidget("", { responseStatus: 403, origin: "https://widget.example" });
  await new Promise(setImmediate);
  assert.equal(widget.elements.get("status").textContent, "Connection failed");
  const message = widget.elements.get("list").firstChild.textContent;
  assert.match(message, /HTTP 403/);
  assert.match(message, /Origin: https:\/\/widget\.example/);
  assert.equal(message.includes(pairingKey), false);
  assert.equal(message.includes("Start JTeamsNotify Companion"), false);
});

test("fallback polling authenticates requests and rejects stale responses after unpairing", async () => {
  const widget = createWidget("", { polling: true });
  await new Promise(setImmediate);
  assert.equal(widget.elements.get("count").textContent, "5");
  assert.equal(widget.requests[0].headers.Authorization, `Bearer ${pairingKey}`);
  let resolveResponse;
  widget.context.fetch = () => new Promise((resolve) => { resolveResponse = resolve; });
  const pending = widget.context.refresh();
  widget.context.widgetPairingKey = "";
  await widget.configure("");
  resolveResponse({ ok: true, json: async () => ({ notifications: items }) });
  await pending;
  assert.equal(widget.elements.get("count").textContent, "0");
  assert.equal(widget.elements.get("status").textContent, "Pairing required");
  assert.equal(widget.timers.size, 0);
});
