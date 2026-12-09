"use strict";

const sshDialog = document.getElementById("ssh-dialog");
const sshError = document.getElementById("ssh-error");
let sshDeviceMac = null;
let observedSshHostKey = null;
let latestHardeningPlan = null;
let activeHardeningJobId = null;
let hardeningPollTimer = null;

function credentialStatusRows(credential) {
  if (!credential || credential.revokedAt) {
    return "<p>No active credential is enrolled.</p>";
  }
  const rows = [
    ["Username", credential.username],
    ["Public key", credential.publicKey],
    ["Host-key algorithm", credential.hostKeyAlgorithm],
    ["Pinned SHA-256 fingerprint", credential.hostKeyFingerprintSha256],
    ["Enrolled", credential.createdAt],
    ["Last verified use", credential.lastUsedAt || "not used yet"],
  ];
  return `<dl>${rows.map(([label, value]) =>
    `<dt>${esc(label)}</dt><dd class="wrap-value">${esc(value)}</dd>`).join("")}</dl>`;
}

async function loadSshCredential() {
  const credential = await fetchJson(`/api/devices/${encodeURIComponent(sshDeviceMac)}/ssh/credentials`);
  document.getElementById("ssh-credential-status").innerHTML = credentialStatusRows(credential);
  document.getElementById("ssh-revoke-button").hidden = !credential || !!credential.revokedAt;
  return credential;
}

function jobStateLabel(state) {
  const labels = {
    Queued: "Queued - not started; the device has not been changed by this job.",
    Running: "Running - staged changes and verification are in progress.",
    Succeeded: "Succeeded - the controller reports success; independent hardware validation is still required.",
    Failed: "Failed - inspect the sanitized failure and recovery state before retrying.",
    RolledBack: "Rolled back - the controller reports that the previous access method was restored.",
    Cancelled: "Cancelled - the job was cancelled; verify device access before retrying.",
  };
  return labels[state] || `${state} - state reported by the controller`;
}

function renderHardeningJob(job) {
  const container = document.getElementById("hardening-job");
  const cancelButton = document.getElementById("hardening-cancel-button");
  if (!job) {
    container.textContent = "No hardening job has been created for this device.";
    activeHardeningJobId = null;
    cancelButton.hidden = true;
    return;
  }
  activeHardeningJobId = job.id;
  const rows = [
    ["State", jobStateLabel(job.state)],
    ["Current stage", job.currentStep || "not started"],
    ["Recovery public key", job.recoveryPublicKey],
    ["Controller source CIDR", job.controllerCidr],
    ["Requested", job.createdAt],
    ["Started", job.startedAt || "not started"],
    ["Completed", job.completedAt || "not completed"],
    ["Sanitized failure", job.failure || "none"],
  ];
  container.innerHTML = `<dl>${rows.map(([label, value]) =>
    `<dt>${esc(label)}</dt><dd class="wrap-value">${esc(value)}</dd>`).join("")}</dl>`;
  const active = ["Queued", "Running"].includes(job.state);
  cancelButton.hidden = !active;
  if (!active && hardeningPollTimer) {
    clearTimeout(hardeningPollTimer);
    hardeningPollTimer = null;
  }
}

async function loadHardeningJob(schedulePoll = true) {
  if (!sshDeviceMac || !sshDialog.open) return;
  const job = await fetchJson(`/api/devices/${encodeURIComponent(sshDeviceMac)}/ssh/hardening`);
  renderHardeningJob(job);
  if (schedulePoll && job && ["Queued", "Running"].includes(job.state) && !hardeningPollTimer) {
    hardeningPollTimer = setTimeout(async () => {
      hardeningPollTimer = null;
      try { await loadHardeningJob(); } catch (error) { sshError.textContent = error.message; }
    }, 2000);
  }
}

function showSshError(error) {
  const messages = {
    step_up_required: "Fresh authenticator verification is required.",
    hardware_not_validated: "Hardening is blocked until hardware and persistence validation pass.",
    unsupported_model: "This model does not have a supported hardening profile.",
    ssh_credential_exists: "An active credential already exists. Revoke it before enrolling another.",
    no_ssh_credential: "Enroll a device SSH credential first.",
    host_key_changed: "The device host key changed. Enrollment is blocked pending independent verification.",
  };
  sshError.textContent = messages[error.code] || error.message;
}

async function refreshSshDialog() {
  sshError.textContent = "";
  try {
    await Promise.all([loadSshCredential(), loadHardeningJob()]);
  } catch (error) {
    showSshError(error);
  }
}

window.onSsh = mac => {
  sshDeviceMac = mac;
  observedSshHostKey = null;
  latestHardeningPlan = null;
  activeHardeningJobId = null;
  document.getElementById("ssh-title").textContent = `Device SSH - ${mac}`;
  document.getElementById("ssh-observation").hidden = true;
  document.getElementById("ssh-enroll-form").reset();
  document.getElementById("ssh-username").value = "admin";
  document.getElementById("hardening-plan").hidden = true;
  document.getElementById("hardening-start-button").disabled = true;
  document.getElementById("hardening-start-form").reset();
  document.getElementById("terminal-grant-form").reset();
  sshError.textContent = "";
  sshDialog.showModal();
  refreshSshDialog();
};

document.getElementById("ssh-close-button").addEventListener("click", () => sshDialog.close());
sshDialog.addEventListener("close", () => {
  if (hardeningPollTimer) clearTimeout(hardeningPollTimer);
  hardeningPollTimer = null;
  sshDeviceMac = null;
  observedSshHostKey = null;
  latestHardeningPlan = null;
  document.getElementById("ssh-bootstrap-password").value = "";
  document.getElementById("hardening-password").value = "";
});

document.getElementById("ssh-observe-button").addEventListener("click", async () => {
  sshError.textContent = "";
  try {
    observedSshHostKey = await post(
      `/api/devices/${encodeURIComponent(sshDeviceMac)}/ssh/credentials/observe-host-key`);
    const observation = document.getElementById("ssh-observation");
    observation.innerHTML = `<dl>
      <dt>Observed algorithm</dt><dd>${esc(observedSshHostKey.algorithm)}</dd>
      <dt>Observed SHA-256 fingerprint</dt><dd class="wrap-value">${esc(observedSshHostKey.fingerprintSha256)}</dd>
    </dl>`;
    observation.hidden = false;
    document.getElementById("ssh-host-key-confirmed").checked = false;
  } catch (error) {
    showSshError(error);
  }
});

document.getElementById("ssh-enroll-form").addEventListener("submit", async event => {
  event.preventDefault();
  sshError.textContent = "";
  if (!observedSshHostKey) {
    sshError.textContent = "Observe the device host key before enrollment.";
    return;
  }
  const username = document.getElementById("ssh-username").value;
  const passwordInput = document.getElementById("ssh-bootstrap-password");
  const password = passwordInput.value;
  passwordInput.value = "";
  try {
    await withSshStepUp(() => post(
      `/api/devices/${encodeURIComponent(sshDeviceMac)}/ssh/credentials`,
      {
        username,
        password,
        hostKeyAlgorithm: observedSshHostKey.algorithm,
        hostKeyFingerprintSha256: observedSshHostKey.fingerprintSha256,
        hostKeyConfirmed: true,
      }));
    document.getElementById("ssh-host-key-confirmed").checked = false;
    observedSshHostKey = null;
    document.getElementById("ssh-observation").hidden = true;
    await loadSshCredential();
    alert("Device key enrolled. Password-based hardening remains a separate staged operation.");
  } catch (error) {
    showSshError(error);
  }
});

document.getElementById("ssh-revoke-button").addEventListener("click", async () => {
  if (!confirm("Revoke this device's OpenInform SSH credential? Existing terminal authorization is closed. This does not disable password authentication on the device.")) return;
  try {
    await withSshStepUp(() => sendJson(
      `/api/devices/${encodeURIComponent(sshDeviceMac)}/ssh/credentials`, "DELETE"));
    await loadSshCredential();
  } catch (error) {
    showSshError(error);
  }
});

document.getElementById("hardening-plan-form").addEventListener("submit", async event => {
  event.preventDefault();
  sshError.textContent = "";
  latestHardeningPlan = null;
  document.getElementById("hardening-start-button").disabled = true;
  const controllerCidr = document.getElementById("controller-cidr").value;
  try {
    const plan = await fetchJson(
      `/api/devices/${encodeURIComponent(sshDeviceMac)}/ssh/hardening/plan?controllerCidr=${encodeURIComponent(controllerCidr)}`);
    latestHardeningPlan = plan;
    const container = document.getElementById("hardening-plan");
    const stages = plan.stages.map(stage => `<li><strong>${esc(stage.step)}</strong>: ${esc(stage.detail)}</li>`).join("");
    const checks = plan.checks.map(check =>
      `<li class="${check.passed ? "plan-pass" : "plan-fail"}">${check.passed ? "Pass" : "Fail"}: ${esc(check.message)}</li>`).join("");
    container.innerHTML = `
      <p class="${plan.supported ? "plan-pass" : "plan-fail"}">${plan.supported ? "Profile supported" : "Hardening blocked"}</p>
      <p><strong>Hardware validated:</strong> ${plan.hardwareValidated ? "yes" : "no"}</p>
      <p><strong>Can start:</strong> ${plan.canStart ? "yes" : "no"}</p>
      <ol>${stages}</ol><ul>${checks}</ul>`;
    container.hidden = false;
    document.getElementById("hardening-start-button").disabled = !plan.canStart;
  } catch (error) {
    showSshError(error);
  }
});

document.getElementById("hardening-start-form").addEventListener("submit", async event => {
  event.preventDefault();
  if (!latestHardeningPlan?.canStart) {
    sshError.textContent = "Run a passing dry-run plan before starting hardening.";
    return;
  }
  if (!confirm("Start staged SSH hardening? Existing password access is retained until the new and offline recovery keys and firewall restrictions verify. Do not close the controller during the operation.")) return;
  const passwordInput = document.getElementById("hardening-password");
  const password = passwordInput.value;
  passwordInput.value = "";
  const recoveryPublicKey = document.getElementById("recovery-public-key").value;
  const controllerCidr = document.getElementById("controller-cidr").value;
  try {
    const job = await withSshStepUp(() => post(
      `/api/devices/${encodeURIComponent(sshDeviceMac)}/ssh/hardening`,
      { recoveryPublicKey, controllerCidr, password }));
    renderHardeningJob(job);
    await loadHardeningJob();
  } catch (error) {
    showSshError(error);
  }
});

document.getElementById("hardening-cancel-button").addEventListener("click", async () => {
  if (!activeHardeningJobId) return;
  if (!confirm("Cancel the active hardening job? Verify device access before attempting another job.")) return;
  try {
    const job = await sendJson(
      `/api/devices/${encodeURIComponent(sshDeviceMac)}/ssh/hardening/${encodeURIComponent(activeHardeningJobId)}/cancel`,
      "POST");
    renderHardeningJob(job);
  } catch (error) {
    showSshError(error);
  }
});

document.getElementById("terminal-grant-form").addEventListener("submit", async event => {
  event.preventDefault();
  sshError.textContent = "";
  const reason = document.getElementById("terminal-reason").value;
  try {
    const grant = await withSshStepUp(() => post(
      `/api/devices/${encodeURIComponent(sshDeviceMac)}/ssh/grants`, { reason }));
    await openSshTerminal(sshDeviceMac, grant.ticket);
  } catch (error) {
    showSshError(error);
  }
});
