"use strict";

const intentFields = [
  { key: "nativeVlanId", label: "Native VLAN", type: "number" },
  { key: "taggedVlanIds", label: "Tagged VLAN IDs (comma separated)", type: "vlans" },
  { key: "excludedVlanIds", label: "Excluded VLAN IDs (comma separated)", type: "vlans" },
  { key: "poeMode", label: "PoE mode", type: "poe" },
  { key: "enabled", label: "Port enabled", type: "boolean" },
  { key: "autoneg", label: "Autonegotiation", type: "boolean" },
  { key: "speedMbps", label: "Speed (Mbps)", type: "number" },
  { key: "duplex", label: "Full duplex", type: "boolean" },
  { key: "isolation", label: "Port isolation", type: "boolean" },
  { key: "keepalive", label: "Keepalive", type: "boolean" },
  { key: "stpPortMode", label: "STP port mode", type: "boolean" },
  { key: "lldpMedEnabled", label: "LLDP-MED", type: "boolean" },
  { key: "lldpMedTopologyNotify", label: "LLDP-MED topology notification", type: "boolean" },
  { key: "portSecurity", label: "Port security", type: "boolean" },
  { key: "opMode", label: "Operation mode", type: "opmode" },
  { key: "mirrorPort", label: "Mirror destination port", type: "number" },
  { key: "omitVlanMembership", label: "Omit VLAN membership", type: "boolean" },
];

const siteSelect = document.getElementById("site-select");
const profileSelect = document.getElementById("profile-select");
const profileName = document.getElementById("profile-name");
const deviceSelect = document.getElementById("device-select");
const overrideProfile = document.getElementById("override-profile");
const portIndex = document.getElementById("port-index");
const overridesView = document.getElementById("overrides-view");
const etherlightMode = document.getElementById("etherlight-mode");
let profiles = [];
let overrides = [];
let etherlightColors = null;

function status(message, error = false) {
  const node = document.getElementById("status");
  node.textContent = message;
  node.style.color = error ? "#d92d20" : "";
}

async function api(url, options = {}) {
  const response = await fetch(url, { ...options, credentials: "same-origin" });
  if (response.status === 401) throw new Error("Sign in on the OpenInform home page first.");
  if (!response.ok) {
    const body = await response.json().catch(() => null);
    throw new Error(body?.error || body?.message || `HTTP ${response.status}`);
  }
  if (response.status === 204) return null;
  return response.json();
}

function jsonOptions(body, method) {
  return { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) };
}

function createEditor(containerId, prefix) {
  const container = document.getElementById(containerId);
  for (const field of intentFields) {
    const label = document.createElement("label");
    label.htmlFor = `${prefix}-${field.key}`;
    label.textContent = field.label;
    let input;
    if (field.type === "number" || field.type === "vlans") {
      input = document.createElement("input");
      if (field.type === "number") {
        input.type = "number";
        input.min = "1";
        input.max = field.key === "nativeVlanId" ? "4094" : "100000";
      } else {
        input.type = "text";
        input.inputMode = "numeric";
      }
    } else {
      input = document.createElement("select");
      for (const [value, text] of [
        ["", "Inherit / model default"],
        ...(field.type === "poe"
          ? [["auto", "Auto"], ["off", "Off"]]
          : field.type === "opmode"
            ? [["switch", "Switch"], ["mirror", "Mirror source"]]
            : [["true", "Enabled"], ["false", "Disabled"]]),
      ]) {
        const option = document.createElement("option");
        option.value = value;
        option.textContent = text;
        input.append(option);
      }
    }
    input.id = `${prefix}-${field.key}`;
    input.dataset.intentField = field.key;
    label.append(input);
    container.append(label);
  }
}

const etherlightDefaults = ["5eff14", "ffffff", "ff007c", "0544ff", "ff6305"];

function createEtherlightEditor() {
  const container = document.getElementById("etherlight-editor");
  for (let slot = 1; slot <= 5; slot++) {
    const idLabel = document.createElement("label");
    idLabel.htmlFor = `etherlight-slot-${slot}-id`;
    idLabel.textContent = `Slot ${slot} network ID`;
    const idInput = document.createElement("select");
    idInput.id = idLabel.htmlFor;
    for (let id = 0; id <= 4; id++) idInput.append(new Option(`Network ${id}`, String(id)));
    idLabel.append(idInput);
    container.append(idLabel);

    const codeLabel = document.createElement("label");
    codeLabel.htmlFor = `etherlight-slot-${slot}-code`;
    codeLabel.textContent = `Slot ${slot} RGB color`;
    const codeInput = document.createElement("input");
    codeInput.id = codeLabel.htmlFor;
    codeInput.type = "text";
    codeInput.maxLength = 6;
    codeInput.pattern = "[0-9A-Fa-f]{6}";
    codeLabel.append(codeInput);
    container.append(codeLabel);
  }
}

function updateEtherlightEditorState() {
  const disabled = etherlightMode.value !== "custom";
  for (let slot = 1; slot <= 5; slot++) {
    document.getElementById(`etherlight-slot-${slot}-id`).disabled = disabled;
    document.getElementById(`etherlight-slot-${slot}-code`).disabled = disabled;
  }
}

function fillEtherlight(colors) {
  etherlightMode.value = colors === null ? "" : colors.length === 0 ? "empty" : "custom";
  for (let slot = 1; slot <= 5; slot++) {
    const color = colors?.find(item => item.slot === slot);
    document.getElementById(`etherlight-slot-${slot}-id`).value = String(color?.id ?? 0);
    document.getElementById(`etherlight-slot-${slot}-code`).value = color?.code ?? etherlightDefaults[slot - 1];
  }
  updateEtherlightEditorState();
}

function readEtherlight() {
  if (etherlightMode.value === "") return null;
  if (etherlightMode.value === "empty") return [];
  return Array.from({ length: 5 }, (_, index) => ({
    slot: index + 1,
    id: Number(document.getElementById(`etherlight-slot-${index + 1}-id`).value),
    code: document.getElementById(`etherlight-slot-${index + 1}-code`).value.trim(),
  }));
}

async function loadEtherlight() {
  const result = deviceSelect.value
    ? await api(`/api/devices/${encodeURIComponent(deviceSelect.value)}/etherlight-colors`)
    : { colors: null };
  etherlightColors = result.colors;
  fillEtherlight(etherlightColors);
}

async function loadDeviceIntent() {
  await Promise.all([loadOverrides(), loadEtherlight()]);
}

function readEditor(prefix, profileDefault) {
  const intent = {};
  for (const field of intentFields) {
    const value = document.getElementById(`${prefix}-${field.key}`).value.trim();
    if (field.type === "vlans") {
      intent[field.key] = value
        ? value.split(",").map(part => Number(part.trim())).filter(Number.isInteger)
        : null;
    } else if (field.type === "number") {
      intent[field.key] = value ? Number(value) : null;
    } else if (field.type === "poe" || field.type === "opmode") {
      intent[field.key] = value || null;
    } else {
      intent[field.key] = value === "" ? null : value === "true";
    }
  }
  if (profileDefault && intent.nativeVlanId === null) intent.nativeVlanId = 1;
  return intent;
}

function fillEditor(prefix, intent = {}) {
  for (const field of intentFields) {
    const value = intent[field.key];
    document.getElementById(`${prefix}-${field.key}`).value = Array.isArray(value)
      ? value.join(",")
      : value ?? "";
  }
}

function selectedProfile() {
  return profiles.find(profile => String(profile.id) === profileSelect.value);
}

function fillProfile() {
  const profile = selectedProfile();
  profileName.value = profile?.name || "";
  fillEditor("profile", profile?.intent || { nativeVlanId: 1 });
  document.getElementById("delete-profile").disabled = !profile;
}

function fillProfileOptions() {
  profileSelect.replaceChildren(new Option("New profile", ""));
  overrideProfile.replaceChildren(new Option("No named profile", ""));
  for (const profile of profiles) {
    profileSelect.append(new Option(profile.name, String(profile.id)));
    overrideProfile.append(new Option(profile.name, profile.name));
  }
  fillProfile();
}

async function loadOverrides() {
  overrides = deviceSelect.value
    ? await api(`/api/devices/${encodeURIComponent(deviceSelect.value)}/port-overrides`)
    : [];
  overridesView.textContent = JSON.stringify(overrides, null, 2);
  fillOverride();
}

function fillOverride() {
  const port = overrides.find(item => item.portIdx === Number(portIndex.value));
  overrideProfile.value = port?.profile || "";
  fillEditor("override", port || {});
}

async function loadSite() {
  const siteId = siteSelect.value;
  profiles = [];
  overrides = [];
  etherlightColors = null;
  if (!siteId) {
    fillProfileOptions();
    deviceSelect.replaceChildren();
    overridesView.textContent = "[]";
    fillEtherlight(null);
    return;
  }
  const [profileResult, devices] = await Promise.all([
    api(`/api/port-profiles?siteId=${encodeURIComponent(siteId)}`),
    api("/api/devices"),
  ]);
  profiles = profileResult;
  fillProfileOptions();
  deviceSelect.replaceChildren(new Option("Select a device", ""));
  for (const device of devices.filter(item => item.siteId === Number(siteId))) {
    deviceSelect.append(new Option(`${device.name || device.mac} (${device.model})`, String(device.id)));
  }
  await loadDeviceIntent();
}

async function run(action) {
  try {
    status("Saving...");
    await action();
  } catch (error) {
    status(error.message, true);
  }
}

createEditor("profile-editor", "profile");
createEditor("override-editor", "override");
createEtherlightEditor();
fillEditor("profile", { nativeVlanId: 1 });
fillEditor("override");
fillEtherlight(null);
siteSelect.addEventListener("change", () => run(async () => { await loadSite(); status("Site loaded."); }));
profileSelect.addEventListener("change", fillProfile);
deviceSelect.addEventListener("change", () => run(loadDeviceIntent));
portIndex.addEventListener("change", fillOverride);
etherlightMode.addEventListener("change", updateEtherlightEditorState);

document.getElementById("save-profile").addEventListener("click", () => run(async () => {
  const siteId = Number(siteSelect.value);
  if (!siteId) throw new Error("Select a site first.");
  const profile = selectedProfile();
  const body = { name: profileName.value, intent: readEditor("profile", true) };
  const saved = await api(
    profile ? `/api/port-profiles/${profile.id}` : `/api/sites/${siteId}/port-profiles`,
    jsonOptions(body, profile ? "PUT" : "POST"));
  await loadSite();
  profileSelect.value = String(saved.id);
  fillProfile();
  status("Profile saved. Queue provisioning separately.");
}));

document.getElementById("delete-profile").addEventListener("click", () => run(async () => {
  const profile = selectedProfile();
  if (!profile || !window.confirm(`Delete profile ${profile.name}?`)) return;
  await api(`/api/port-profiles/${profile.id}`, { method: "DELETE" });
  await loadSite();
  status("Profile deleted.");
}));

document.getElementById("save-override").addEventListener("click", () => run(async () => {
  if (!deviceSelect.value) throw new Error("Select a device first.");
  const port = Number(portIndex.value);
  const next = {
    portIdx: port,
    profile: overrideProfile.value || null,
    ...readEditor("override", false),
  };
  const updated = [...overrides.filter(item => item.portIdx !== port), next]
    .sort((a, b) => a.portIdx - b.portIdx);
  overrides = await api(
    `/api/devices/${encodeURIComponent(deviceSelect.value)}/port-overrides`,
    jsonOptions(updated, "PUT"));
  overridesView.textContent = JSON.stringify(overrides, null, 2);
  status("Port override saved. Queue provisioning separately.");
}));

document.getElementById("delete-override").addEventListener("click", () => run(async () => {
  if (!deviceSelect.value) throw new Error("Select a device first.");
  const port = Number(portIndex.value);
  const updated = overrides.filter(item => item.portIdx !== port);
  overrides = await api(
    `/api/devices/${encodeURIComponent(deviceSelect.value)}/port-overrides`,
    jsonOptions(updated, "PUT"));
  overridesView.textContent = JSON.stringify(overrides, null, 2);
  fillOverride();
  status("Port override removed. Queue provisioning separately.");
}));

document.getElementById("save-etherlight").addEventListener("click", () => run(async () => {
  if (!deviceSelect.value) throw new Error("Select a device first.");
  const result = await api(
    `/api/devices/${encodeURIComponent(deviceSelect.value)}/etherlight-colors`,
    jsonOptions({ colors: readEtherlight() }, "PUT"));
  etherlightColors = result.colors;
  fillEtherlight(etherlightColors);
  status("Etherlight colors saved. Queue provisioning separately.");
}));

run(async () => {
  const sites = await api("/api/port-sites");
  siteSelect.replaceChildren(new Option("Select a site", ""));
  for (const site of sites) siteSelect.append(new Option(site.name, String(site.id)));
  status("Select a site.");
});
