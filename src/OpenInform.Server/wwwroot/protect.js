"use strict";

const protectBody = document.getElementById("protect-inventory-body");
const protectState = document.getElementById("protect-state");
const protectMessage = document.getElementById("protect-message");
const protectRefreshButton = document.getElementById("protect-refresh");
let protectTimer = null;
let protectRequestInFlight = false;
let protectHasSnapshot = false;

function protectTime(iso) {
  if (!iso) return "never";
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? iso : date.toLocaleString();
}

function protectStatus(text, cssClass = "") {
  protectState.textContent = text;
  protectState.className = `badge ${cssClass}`.trim();
}

function protectNotice(text, isError = false) {
  protectMessage.textContent = text;
  protectMessage.className = isError ? "error" : "muted";
}

function renderProtectInventory(payload) {
  if (!payload.enabled) {
    protectHasSnapshot = false;
    protectStatus("Disabled");
    protectNotice("The Protect companion is disabled. No Protect console or gateway is being contacted.");
    protectBody.innerHTML = '<tr><td colspan="5" class="muted">Protect inventory is disabled.</td></tr>';
    return;
  }

  const snapshot = payload.snapshot;
  if (!snapshot) {
    protectHasSnapshot = false;
    protectStatus("Unavailable", "failed");
    protectNotice("No successful Protect inventory snapshot is available.", true);
    protectBody.innerHTML = '<tr><td colspan="5" class="muted">No inventory available.</td></tr>';
    return;
  }

  protectHasSnapshot = true;
  protectStatus(payload.stale ? "Stale" : "Current", payload.stale ? "failed" : "done");
  const simulated = snapshot.isSimulated ? " Simulated data - not live Protect inventory." : "";
  const refresh = `Last successful refresh: ${protectTime(payload.lastSuccessUtc)}.`;
  protectNotice(payload.stale
    ? `${refresh} The latest refresh failed; this is the previous snapshot.${simulated}`
    : `${refresh} Protect ${snapshot.applicationVersion || "version unavailable"}.${simulated}`,
  payload.stale);

  if (!snapshot.objects.length) {
    protectBody.innerHTML = '<tr><td colspan="5" class="muted">The Protect API returned no bridges or sensors.</td></tr>';
    return;
  }

  protectBody.innerHTML = snapshot.objects.map(object => {
    const kind = object.kind === 0 || object.kind === "Gateway" ? "Gateway" : "Sensor";
    return `<tr>
      <td>${esc(kind)}</td>
      <td>${esc(object.name || "Unnamed")}</td>
      <td>${esc(object.model || "-")}</td>
      <td>${esc(object.status || "Unknown")}</td>
      <td><code>${esc(object.externalId)}</code></td>
    </tr>`;
  }).join("");
}

async function refreshProtectInventory() {
  if (protectRequestInFlight) return;
  protectRequestInFlight = true;
  protectRefreshButton.disabled = true;
  try {
    const response = await apiFetch("/api/protect-companion/inventory");
    const payload = await response.json().catch(() => null);
    if (!payload) throw new Error("The Protect inventory response was not valid JSON.");
    if (response.ok || (response.status === 503 && payload.enabled === false)) {
      renderProtectInventory(payload);
    } else if (response.status === 503 && payload.snapshot) {
      renderProtectInventory({ ...payload, stale: true });
    } else if (!protectHasSnapshot) {
      renderProtectInventory(payload);
    } else {
      protectStatus("Stale", "failed");
      protectNotice("The latest Protect inventory request failed; the previous snapshot is shown.", true);
    }
  } catch (error) {
    if (!protectHasSnapshot) {
      protectStatus("Unavailable", "failed");
      protectBody.innerHTML = '<tr><td colspan="5" class="muted">Inventory request failed.</td></tr>';
    } else {
      protectStatus("Stale", "failed");
    }
    protectNotice(protectHasSnapshot
      ? `Protect inventory refresh failed: ${error.message}; the previous snapshot is shown.`
      : `Protect inventory refresh failed: ${error.message}`,
    true);
  } finally {
    protectRequestInFlight = false;
    protectRefreshButton.disabled = false;
  }
}

function startProtectInventory() {
  if (protectTimer === null) protectTimer = setInterval(refreshProtectInventory, 15000);
  refreshProtectInventory();
}

protectRefreshButton.addEventListener("click", refreshProtectInventory);
