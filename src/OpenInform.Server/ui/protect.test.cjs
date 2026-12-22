"use strict";

const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const test = require("node:test");
const vm = require("node:vm");

const script = fs.readFileSync(path.join(__dirname, "../wwwroot/protect.js"), "utf8");

function response(payload, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => payload,
  };
}

function snapshot(overrides = {}) {
  return {
    applicationVersion: "7.4.119",
    isSimulated: false,
    objects: [
      { externalId: "bridge-1", kind: 0, name: "Gateway", model: "UFP-UAP-B", status: "Connected" },
      { externalId: "sensor-1", kind: 1, name: "Sensor", model: "USL-Sensor", status: "Online" },
    ],
    ...overrides,
  };
}

function payload(overrides = {}) {
  return {
    enabled: true,
    stale: false,
    lastAttemptUtc: "2026-12-20T02:00:00Z",
    lastSuccessUtc: "2026-12-20T02:00:00Z",
    snapshot: snapshot(),
    ...overrides,
  };
}

function harness() {
  const elements = new Map();
  for (const id of [
    "protect-inventory-body",
    "protect-state",
    "protect-message",
    "protect-refresh",
  ]) {
    elements.set(id, {
      textContent: "",
      innerHTML: "",
      className: "",
      disabled: false,
      addEventListener() {},
    });
  }
  const context = vm.createContext({
    document: { getElementById: id => elements.get(id) },
    esc: value => String(value ?? "").replace(/[&<>"']/g, character => ({
      "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;",
    })[character]),
    setInterval: () => 1,
    Date,
    Error,
    console,
  });
  vm.runInContext(script, context);
  return { context, elements };
}

test("disabled inventory makes no rendering or contact claims", async () => {
  const { context, elements } = harness();
  context.apiFetch = async () => response({ enabled: false }, 503);

  await context.refreshProtectInventory();

  assert.equal(elements.get("protect-state").textContent, "Disabled");
  assert.match(elements.get("protect-message").textContent, /No Protect console or gateway is being contacted/);
  assert.match(elements.get("protect-inventory-body").innerHTML, /Protect inventory is disabled/);
});

test("current inventory renders gateways, sensors, version, and escaped names", async () => {
  const { context, elements } = harness();
  const current = payload({ snapshot: snapshot({
    objects: [{ externalId: "bridge-1", kind: 0, name: "<Gateway>", model: "UFP-UAP-B", status: "Connected" }],
  }) });
  context.apiFetch = async () => response(current);

  await context.refreshProtectInventory();

  assert.equal(elements.get("protect-state").textContent, "Current");
  assert.match(elements.get("protect-message").textContent, /Protect 7\.4\.119/);
  assert.match(elements.get("protect-inventory-body").innerHTML, /&lt;Gateway&gt;/);
  assert.doesNotMatch(elements.get("protect-inventory-body").innerHTML, /<Gateway>/);
});

test("failed refresh preserves the previous successful snapshot and marks it stale", async () => {
  const { context, elements } = harness();
  context.apiFetch = async () => response(payload());
  await context.refreshProtectInventory();
  const previousRows = elements.get("protect-inventory-body").innerHTML;
  context.apiFetch = async () => { throw new Error("offline"); };

  await context.refreshProtectInventory();

  assert.equal(elements.get("protect-state").textContent, "Stale");
  assert.equal(elements.get("protect-inventory-body").innerHTML, previousRows);
  assert.match(elements.get("protect-message").textContent, /previous snapshot/);
});

test("unavailable response without a snapshot leaves an explicit empty state", async () => {
  const { context, elements } = harness();
  context.apiFetch = async () => response(payload({ snapshot: null }), 503);

  await context.refreshProtectInventory();

  assert.equal(elements.get("protect-state").textContent, "Unavailable");
  assert.match(elements.get("protect-inventory-body").innerHTML, /No inventory available/);
});

test("simulated inventory is identified as simulated", async () => {
  const { context, elements } = harness();
  context.apiFetch = async () => response(payload({ snapshot: snapshot({ isSimulated: true }) }));

  await context.refreshProtectInventory();

  assert.match(elements.get("protect-message").textContent, /Simulated data - not live Protect inventory/);
});
