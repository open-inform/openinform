"use strict";

const devicesBody = document.getElementById("devices-body");
const imagesBody = document.getElementById("images-body");
const serverStatus = document.getElementById("server-status");

function esc(s) {
  return String(s ?? "").replace(/[&<>"']/g, c =>
    ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
}

function colonMac(hex) {
  return hex.match(/.{2}/g).join(":");
}

function relTime(iso) {
  if (!iso) return "";
  const secs = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
  if (secs < 90) return `${Math.round(secs)} s ago`;
  if (secs < 5400) return `${Math.round(secs / 60)} min ago`;
  return `${Math.round(secs / 3600)} h ago`;
}

const authDialog = document.getElementById("auth-dialog");
const authKeyInput = document.getElementById("admin-key");
const authError = document.getElementById("auth-error");
const sessionKeyName = "openinform.adminKey";
let adminKey = sessionStorage.getItem(sessionKeyName) || "";

function showAuth(message) {
  authError.textContent = message || "";
  if (!authDialog.open) authDialog.showModal();
  authKeyInput.focus();
}

async function apiFetch(url, options = {}) {
  const headers = new Headers(options.headers || {});
  if (url.startsWith("/api/")) headers.set("Authorization", `Bearer ${adminKey}`);
  const response = await fetch(url, { ...options, headers });
  if (response.status === 401) {
    adminKey = "";
    sessionStorage.removeItem(sessionKeyName);
    showAuth("The key was not accepted. Enter the admin API key.");
  } else if (response.status === 503
    && response.headers.get("X-OpenInform-Admin-Auth") === "not-configured") {
    showAuth("The server has no admin API key. Set Admin:ApiKey and restart it.");
  }
  return response;
}

async function fetchJson(url, options) {
  const r = await apiFetch(url, options);
  if (r.status === 404) return null;
  if (!r.ok) {
    const body = await r.json().catch(() => null);
    throw new Error((body && body.error) || `${url}: HTTP ${r.status}`);
  }
  return r.json();
}

async function post(url, body) {
  const r = await apiFetch(url, {
    method: "POST",
    headers: body ? { "Content-Type": "application/json" } : {},
    body: body ? JSON.stringify(body) : null,
  });
  if (!r.ok) {
    let msg = `HTTP ${r.status}`;
    try { msg = (await r.json()).error || msg; } catch { /* keep status */ }
    throw new Error(msg);
  }
}

async function put(url, body) {
  const r = await apiFetch(url, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body ?? {}),
  });
  if (!r.ok) {
    let msg = `HTTP ${r.status}`;
    try { msg = (await r.json()).error || msg; } catch { /* keep status */ }
    throw new Error(msg);
  }
}

function versionsFor(device, images) {
  const names = [device.model, device.modelDisplay].filter(Boolean).map(s => s.toLowerCase());
  const out = [];
  for (const p of images) {
    if (!p.models.some(m => names.includes(m.toLowerCase()))) continue;
    for (const v of p.versions) {
      if (v.filePresent) out.push({ version: v.version, platform: p.rawModel });
    }
  }
  return out;
}

function upgradeCell(up) {
  if (!up) return '<span class="muted">-</span>';
  const cls = up.state === "Failed" ? "failed" : up.state === "Done" ? "done" : "";
  const extra = up.failureReason ? `<br><span class="error">${esc(up.failureReason)}</span>` : "";
  return `<span class="badge ${cls}">${esc(up.state)}</span> ${esc(up.targetVersion)}${extra}`;
}

function actionCell(d, images) {
  const mac = colonMac(d.mac);
  const parts = [];
  if (d.state === "Pending") {
    parts.push(`<button onclick="onAdopt('${mac}')">Adopt</button>`);
  }
  if (d.adoptedAt) {
    parts.push(`<button onclick="onConfig('${mac}', true)">Config</button>`);
    parts.push(`<button onclick="onProvision('${mac}')">Re-provision</button>`);
    const versions = versionsFor(d, images);
    if (versions.length) {
      const opts = versions
        .map(v => `<option value="${esc(v.version)}">${esc(v.version)} (${esc(v.platform)})</option>`)
        .join("");
      parts.push(
        `<select id="fw-${d.mac}">${opts}</select>` +
        `<button onclick="onUpgrade('${mac}','${d.mac}')">Upgrade</button>`);
    }
  }
  // Release restores the factory authkey (needs the device online); remove
  // just deletes our record, for devices already gone.
  const online = d.lastInformAt && (Date.now() - new Date(d.lastInformAt).getTime()) < 90000;
  if (d.adoptedAt && online) {
    parts.push(`<button class="danger" onclick="onRelease('${mac}')">Release</button>`);
    if (neighborInformUrl) {
      parts.push(`<button class="danger" onclick="onMoveToUnifi('${mac}')">Move to UniFi</button>`);
    }
  } else {
    parts.push(`<button class="danger" onclick="onRemove('${mac}')">Remove</button>`);
  }
  return parts.join(" ") || '<span class="muted">-</span>';
}

// Set once from /api/unifi-neighbor/status: enabled gates the section, the
// inform URL gates the "Move to UniFi" buttons.
let neighborEnabled = false;
let neighborInformUrl = null;

async function loadNeighbor() {
  const section = document.getElementById("neighbor-section");
  const body = document.getElementById("neighbor-body");
  if (!neighborEnabled) {
    section.hidden = true;
    return;
  }
  section.hidden = false;
  const devices = await fetchJson("/api/unifi-neighbor/devices");
  if (!devices || !devices.length) {
    body.innerHTML = '<tr><td colspan="8" class="muted">no devices on the UniFi controller</td></tr>';
    return;
  }
  body.innerHTML = devices.map(d => `
    <tr>
      <td>${esc(d.mac)}</td>
      <td>${esc(d.name) || '<span class="muted">-</span>'}</td>
      <td>${esc(d.modelDisplay || d.model)}</td>
      <td>${esc(d.firmwareVersion)}</td>
      <td>${esc(d.ip)}</td>
      <td>${d.adopted ? "yes" : '<span class="muted">no</span>'}</td>
      <td>${relTime(d.lastSeen)}</td>
      <td>${d.adopted ? `<button onclick="onMoveHere('${esc(d.mac)}')">Move here</button>` : '<span class="muted">-</span>'}</td>
    </tr>`).join("");
}

async function loadDevices(images) {
  const devices = await fetchJson("/api/devices");
  if (!devices.length) {
    devicesBody.innerHTML = '<tr><td colspan="9" class="muted">no devices yet</td></tr>';
    return;
  }
  const upgrades = await Promise.all(
    devices.map(d => fetchJson(`/api/devices/${colonMac(d.mac)}/upgrade`).catch(() => null)));
  devicesBody.innerHTML = devices.map((d, i) => `
    <tr>
      <td>${esc(colonMac(d.mac))}</td>
      <td class="editable" title="click to rename" onclick="onRename('${colonMac(d.mac)}', this)">${esc(d.name) || '<span class="muted">-</span>'}</td>
      <td>${esc(d.modelDisplay || d.model)}</td>
      <td>${esc(d.firmwareVersion)}</td>
      <td>${esc(d.ipAddress)}</td>
      <td><span class="badge ${d.state.toLowerCase()}">${esc(d.state)}</span></td>
      <td>${relTime(d.lastInformAt)}</td>
      <td>${upgradeCell(upgrades[i])}</td>
      <td>${actionCell(d, images)}</td>
    </tr>`).join("");
}

async function loadImages() {
  const images = await fetchJson("/api/firmware/images");
  if (!images.length) {
    imagesBody.innerHTML = '<tr><td colspan="5" class="muted">catalog empty or missing</td></tr>';
    return images;
  }
  imagesBody.innerHTML = images.flatMap(p => p.versions.map(v => `
    <tr>
      <td>${esc(p.rawModel)}</td>
      <td>${esc(p.models.join(", "))}</td>
      <td>${esc(v.version)}</td>
      <td>${esc(v.fileName)}</td>
      <td>${v.filePresent ? "yes" : '<span class="error">missing</span>'}</td>
    </tr>`)).join("");
  return images;
}

async function refresh() {
  if (authDialog.open) return;
  try {
    const status = await fetchJson("/status");
    serverStatus.textContent = `server ${status.server_version}, devices see ${status.uuid.slice(0, 8)}...`;
    await loadAutoadopt();
    const images = await loadImages();
    await loadDevices(images);
    await loadNeighbor();
  } catch (e) {
    serverStatus.textContent = `error: ${e.message}`;
  }
}

async function run(action) {
  try { await action(); await refresh(); } catch (e) { alert(e.message); }
}

window.onAdopt = mac => run(() => post(`/api/devices/${mac}/adopt`));

// Config viewer: shows the freshly generated intent; "Push once" sends the
// (possibly edited) text verbatim, exactly once.
let configMac = null;

window.onConfig = (mac, adopted) => run(async () => {
  const cfg = await fetchJson(`/api/devices/${mac}/config`);
  if (!cfg) throw new Error("no config available");
  configMac = adopted ? mac : null; // push is adopted-only; null hides the button
  document.getElementById("config-title").textContent = `Config - ${mac}`;
  document.getElementById("cfg-system").value = cfg.systemCfg;
  const swWrap = document.getElementById("cfg-switchport-wrap");
  swWrap.hidden = !cfg.switchportCfg;
  document.getElementById("cfg-switchport").value = cfg.switchportCfg || "";
  document.getElementById("cfg-push").hidden = !adopted;
  document.getElementById("config-dialog").showModal();
});

document.getElementById("cfg-push").addEventListener("click", () => {
  const mac = configMac;
  if (!mac) return;
  if (!confirm(`Push the text in this box to ${mac}, exactly once, verbatim?\n\nIt is applied on the device's next inform. Nothing is stored - the next re-provision regenerates the config from site intent. A bad line can take the device offline.`)) return;
  run(async () => {
    const body = { systemCfg: document.getElementById("cfg-system").value };
    if (!document.getElementById("cfg-switchport-wrap").hidden) {
      body.switchportCfg = document.getElementById("cfg-switchport").value;
    }
    await post(`/api/devices/${mac}/config/push`, body);
    document.getElementById("config-dialog").close();
  });
});

// Supported-devices help popup, rendered from the server's own catalog.
document.getElementById("help-models").addEventListener("click", () => run(async () => {
  const models = await fetchJson("/api/supported-models");
  document.getElementById("models-body").innerHTML = (models || []).map(m => `
    <tr>
      <td>${esc(m.model)}</td>
      <td>${m.reportedAs.map(esc).join(", ")}</td>
      <td>${esc(m.kind)}</td>
      <td>${m.ports || '<span class="muted">-</span>'}</td>
      <td>${m.radios || '<span class="muted">-</span>'}</td>
    </tr>`).join("");
  document.getElementById("models-dialog").showModal();
}));

window.onProvision = mac => {
  if (!confirm(`Re-provision ${mac}?\n\nThe full config push is regenerated and sent on the device's next inform. Any drift between the device and the intended config is overwritten.`)) return;
  run(() => post(`/api/devices/${mac}/provision`));
};
window.onUpgrade = (mac, hex) => {
  const version = document.getElementById(`fw-${hex}`).value;
  if (!confirm(`Upgrade ${mac} to firmware ${version}?\n\nThe device downloads the image from this controller on its next inform, flashes it and reboots. It is offline during the upgrade (a few minutes).`)) return;
  run(() => post(`/api/devices/${mac}/upgrade`, { version }));
};
window.onRelease = mac => {
  if (!confirm(`Release ${mac} back to the wild?\n\nThe device gets its factory authkey and default inform URL back on its next inform, then its record here is deleted. It becomes adoptable by any controller.`)) return;
  run(() => post(`/api/devices/${mac}/release`));
};
window.onMoveToUnifi = mac => {
  if (!confirm(`Move ${mac} to the UniFi controller on this box?\n\nThe device gets its factory authkey and the UniFi inform URL (${neighborInformUrl}) on its next inform, then its record here is deleted. Adopt it in the UniFi UI when it appears there as pending.`)) return;
  run(() => post(`/api/devices/${mac}/release`, { informUrl: neighborInformUrl }));
};
window.onMoveHere = mac => run(async () => {
  const r = await apiFetch(`/api/unifi-neighbor/devices/${mac}/move`, { method: "POST" });
  const body = await r.json().catch(() => ({}));
  if (!r.ok) throw new Error(body.error || `HTTP ${r.status}`);
  let msg = body.instructions || "Move started.";
  if (body.repoint && body.repoint.attempted && !body.repoint.succeeded)
    msg = `Automatic repoint failed (${body.repoint.error || "unknown"}).\n\n${msg}`;
  alert(msg);
});
window.onRemove = mac => {
  if (!confirm(`Remove ${mac} from this controller?\n\nOnly our record is deleted. If the device ever comes back online it will keep informing with a key we no longer know and stay rejected until factory-reset.`)) return;
  run(async () => {
    const r = await apiFetch(`/api/devices/${mac}`, { method: "DELETE" });
    if (!r.ok) {
      let msg = `HTTP ${r.status}`;
      try { msg = (await r.json()).error || msg; } catch { /* keep status */ }
      throw new Error(msg);
    }
  });
};
window.onRename = (mac, cell) => {
  const current = cell.textContent.trim() === "-" ? "" : cell.textContent.trim();
  const name = prompt("Device name (empty to clear):", current);
  if (name === null) return;
  run(() => put(`/api/devices/${mac}/name`, { name }));
};

// The auto-adopt toggle loads once (not on the 5 s refresh, so it never
// clobbers a click in flight) and persists server-side.
const autoadoptBox = document.getElementById("autoadopt");
let autoadoptLoaded = false;
async function loadAutoadopt() {
  if (autoadoptLoaded) return;
  const setting = await fetchJson("/api/settings/autoadopt");
  if (setting) autoadoptBox.checked = !!setting.enabled;
  autoadoptLoaded = true;
}
autoadoptBox.addEventListener("change", () =>
  run(() => put("/api/settings/autoadopt", { enabled: autoadoptBox.checked })));

let refreshTimer = null;
async function initialize() {
  try {
    const setting = await fetchJson("/api/unifi-neighbor/status");
    if (setting && setting.enabled) {
      neighborEnabled = true;
      neighborInformUrl = setting.informUrl;
    }
  } catch { /* neighbor integration off or authentication rejected */ }
  await refresh();
}

function start() {
  if (refreshTimer !== null) {
    refresh();
    return;
  }
  refreshTimer = setInterval(refresh, 5000);
  initialize();
}

document.getElementById("auth-form").addEventListener("submit", event => {
  event.preventDefault();
  const key = authKeyInput.value;
  if (!key) return;
  adminKey = key;
  sessionStorage.setItem(sessionKeyName, key);
  authKeyInput.value = "";
  authError.textContent = "";
  authDialog.close();
  start();
});
authDialog.addEventListener("cancel", event => event.preventDefault());

if (adminKey) start();
else showAuth("");
