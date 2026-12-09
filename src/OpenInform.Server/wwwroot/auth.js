"use strict";

const authDialog = document.getElementById("auth-dialog");
const authError = document.getElementById("auth-error");
const loginUsername = document.getElementById("login-username");
const loginPassword = document.getElementById("login-password");
const adminKeyInput = document.getElementById("admin-key");
let legacyAdminKey = "";
let controllerIdentity = null;
let stepUpExpiresAt = null;
let authenticatedCallback = null;
let stepUpPromise = null;
let stepUpResolve = null;
let stepUpReject = null;

class ApiError extends Error {
  constructor(message, status, code) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

async function apiError(response) {
  const body = await response.json().catch(() => null);
  const code = body && body.error;
  const message = (body && (body.message || body.error)) || `HTTP ${response.status}`;
  return new ApiError(message, response.status, code);
}

async function apiFetch(url, options = {}) {
  const { suppressAuth = false, ...fetchOptions } = options;
  const headers = new Headers(fetchOptions.headers || {});
  if (legacyAdminKey && url.startsWith("/api/")) {
    headers.set("Authorization", `Bearer ${legacyAdminKey}`);
  }
  const response = await fetch(url, {
    ...fetchOptions,
    headers,
    credentials: "same-origin",
  });
  if (!suppressAuth && response.status === 401) {
    legacyAdminKey = "";
    controllerIdentity = null;
    stepUpExpiresAt = null;
    showAuth("Your session is not signed in or has expired.");
  } else if (response.status === 503
    && response.headers.get("X-OpenInform-Admin-Auth") === "not-configured") {
    showAuth("The server has no admin API key. Set Admin:ApiKey and restart it, or use an existing named account if supported.");
  }
  return response;
}

async function requestJson(url, options = {}) {
  const response = await apiFetch(url, options);
  if (response.status === 404) return null;
  if (!response.ok) throw await apiError(response);
  if (response.status === 204) return null;
  return response.json();
}

async function fetchJson(url, options = {}) {
  return requestJson(url, options);
}

async function sendJson(url, method, body, options = {}) {
  const headers = new Headers(options.headers || {});
  if (body !== undefined) headers.set("Content-Type", "application/json");
  return requestJson(url, {
    ...options,
    method,
    headers,
    body: body === undefined ? null : JSON.stringify(body),
  });
}

async function post(url, body, options = {}) {
  return sendJson(url, "POST", body, options);
}

async function put(url, body, options = {}) {
  return sendJson(url, "PUT", body, options);
}

async function patch(url, body, options = {}) {
  return sendJson(url, "PATCH", body, options);
}

function showAuth(message) {
  authError.textContent = message || "";
  document.getElementById("identity-status").textContent = "not signed in";
  for (const id of ["users-button", "security-button", "logout-button"]) {
    document.getElementById(id).hidden = true;
  }
  if (!authDialog.open) authDialog.showModal();
  loginUsername.focus();
}

function setIdentity(identity) {
  controllerIdentity = identity;
  stepUpExpiresAt = identity.stepUpValid ? identity.stepUpExpiresAt : null;
  const legacy = identity.authentication === "apiKey";
  document.getElementById("identity-status").textContent = legacy
    ? "Legacy API key"
    : `${identity.username} (${identity.role})`;
  document.getElementById("users-button").hidden = legacy || identity.role !== "SecurityAdmin";
  document.getElementById("security-button").hidden = legacy;
  document.getElementById("logout-button").hidden = false;
}

function canViewSsh() {
  return !!controllerIdentity && controllerIdentity.role !== "Viewer";
}

function canAdministerSsh() {
  return controllerIdentity?.authentication === "cookie"
    && controllerIdentity.role === "SecurityAdmin";
}

function finishSignIn(identity) {
  legacyAdminKey = identity.authentication === "apiKey" ? legacyAdminKey : "";
  setIdentity(identity);
  authError.textContent = "";
  authDialog.close();
  if (authenticatedCallback) authenticatedCallback();
}

function openSecurityDialog() {
  if (!controllerIdentity || controllerIdentity.authentication !== "cookie") {
    throw new Error("Sign in with a named controller account to manage authenticator settings.");
  }
  document.getElementById("security-identity").textContent =
    `${controllerIdentity.username} - ${controllerIdentity.role}`;
  document.getElementById("totp-status").textContent = controllerIdentity.totpEnabled
    ? "Authenticator is enabled. SSH administration also requires a fresh code."
    : "Authenticator is not enabled. It is required before SSH administration.";
  document.getElementById("totp-enroll-button").hidden = controllerIdentity.totpEnabled;
  document.getElementById("totp-enrollment").hidden = true;
  document.getElementById("totp-secret").textContent = "";
  document.getElementById("security-error").textContent = "";
  document.getElementById("security-dialog").showModal();
}

function requestStepUp() {
  if (stepUpPromise) return stepUpPromise;
  if (!canAdministerSsh()) {
    return Promise.reject(new Error("SSH administration requires a named SecurityAdmin account. The legacy API key cannot be used for step-up."));
  }
  if (!controllerIdentity.totpEnabled) {
    openSecurityDialog();
    return Promise.reject(new Error("Set up an authenticator before using SSH administration."));
  }
  stepUpPromise = new Promise((resolve, reject) => {
    stepUpResolve = resolve;
    stepUpReject = reject;
  });
  document.getElementById("stepup-code").value = "";
  document.getElementById("stepup-error").textContent = "";
  document.getElementById("stepup-dialog").showModal();
  document.getElementById("stepup-code").focus();
  return stepUpPromise;
}

function settleStepUp(error) {
  document.getElementById("stepup-dialog").close();
  const resolve = stepUpResolve;
  const reject = stepUpReject;
  stepUpPromise = null;
  stepUpResolve = null;
  stepUpReject = null;
  if (error) reject(error);
  else resolve();
}

async function withSshStepUp(action) {
  if (!canAdministerSsh()) {
    throw new Error("Sign in with a named SecurityAdmin account. Legacy API-key authentication cannot authorize SSH administration.");
  }
  if (!controllerIdentity.totpEnabled) {
    openSecurityDialog();
    throw new Error("Set up an authenticator before using SSH administration.");
  }
  if (!stepUpExpiresAt || Date.parse(stepUpExpiresAt) <= Date.now() + 5000) {
    await requestStepUp();
  }
  try {
    return await action();
  } catch (error) {
    if (error.status !== 403 || error.code !== "step_up_required") throw error;
    stepUpExpiresAt = null;
    controllerIdentity.stepUpValid = false;
    await requestStepUp();
    return action();
  }
}

document.getElementById("login-form").addEventListener("submit", async event => {
  event.preventDefault();
  const username = loginUsername.value;
  const password = loginPassword.value;
  loginPassword.value = "";
  authError.textContent = "";
  try {
    const identity = await post("/api/auth/login", { username, password }, { suppressAuth: true });
    finishSignIn(identity);
  } catch (error) {
    showAuth(error.message);
  }
});

document.getElementById("auth-form").addEventListener("submit", async event => {
  event.preventDefault();
  legacyAdminKey = adminKeyInput.value;
  adminKeyInput.value = "";
  if (!legacyAdminKey) return;
  try {
    const identity = await fetchJson("/api/auth/me", { suppressAuth: true });
    finishSignIn(identity);
  } catch (error) {
    legacyAdminKey = "";
    showAuth(error.message);
  }
});

document.getElementById("bootstrap-form").addEventListener("submit", async event => {
  event.preventDefault();
  const username = document.getElementById("bootstrap-username").value;
  const password = document.getElementById("bootstrap-password").value;
  document.getElementById("bootstrap-password").value = "";
  legacyAdminKey = adminKeyInput.value || legacyAdminKey;
  adminKeyInput.value = "";
  if (!legacyAdminKey) {
    showAuth("Enter the legacy admin API key before creating the first administrator.");
    return;
  }
  try {
    await post("/api/auth/users", { username, password, role: "SecurityAdmin" }, { suppressAuth: true });
    document.getElementById("bootstrap-form").reset();
    loginUsername.value = username;
    showAuth("Administrator created. Sign in with the new named account, then set up an authenticator.");
  } catch (error) {
    showAuth(error.message);
  }
});

document.getElementById("logout-button").addEventListener("click", async () => {
  closeSshTerminal("Signed out");
  if (controllerIdentity?.authentication === "cookie") {
    await post("/api/auth/logout", undefined, { suppressAuth: true }).catch(() => null);
  }
  legacyAdminKey = "";
  controllerIdentity = null;
  stepUpExpiresAt = null;
  showAuth("Signed out.");
});

document.getElementById("security-button").addEventListener("click", () => {
  try { openSecurityDialog(); } catch (error) { alert(error.message); }
});

document.getElementById("totp-enroll-button").addEventListener("click", async () => {
  const errorElement = document.getElementById("security-error");
  errorElement.textContent = "";
  try {
    const enrollment = await post("/api/auth/totp/enrollment", undefined, { suppressAuth: true });
    document.getElementById("totp-secret").textContent = enrollment.secret;
    document.getElementById("totp-enrollment").hidden = false;
    document.getElementById("totp-enroll-button").hidden = true;
  } catch (error) {
    errorElement.textContent = error.message;
  }
});

document.getElementById("totp-confirm-form").addEventListener("submit", async event => {
  event.preventDefault();
  const input = document.getElementById("totp-confirm-code");
  const code = input.value;
  input.value = "";
  try {
    await post("/api/auth/totp/confirmation", { code }, { suppressAuth: true });
    controllerIdentity.totpEnabled = true;
    document.getElementById("totp-secret").textContent = "";
    document.getElementById("security-dialog").close();
    alert("Authenticator confirmed. You can now verify a fresh code for SSH administration.");
  } catch (error) {
    document.getElementById("security-error").textContent = error.message;
  }
});

document.getElementById("stepup-form").addEventListener("submit", async event => {
  event.preventDefault();
  const input = document.getElementById("stepup-code");
  const code = input.value;
  input.value = "";
  try {
    const result = await post("/api/auth/step-up", { code }, { suppressAuth: true });
    stepUpExpiresAt = result.stepUpExpiresAt;
    controllerIdentity.stepUpValid = true;
    controllerIdentity.stepUpExpiresAt = result.stepUpExpiresAt;
    settleStepUp();
  } catch (error) {
    document.getElementById("stepup-error").textContent = error.message;
  }
});

document.getElementById("stepup-cancel").addEventListener("click", () => {
  settleStepUp(new Error("Step-up verification was canceled."));
});

document.getElementById("stepup-dialog").addEventListener("cancel", event => {
  event.preventDefault();
  settleStepUp(new Error("Step-up verification was canceled."));
});

async function loadUsers() {
  const users = await fetchJson("/api/auth/users");
  document.getElementById("users-body").innerHTML = (users || []).map(user => `
    <tr>
      <td>${esc(user.username)}</td>
      <td>${esc(user.role)}</td>
      <td>${user.totpEnabled ? "enabled" : "not enabled"}</td>
      <td>${esc(user.lastLoginAt ? new Date(user.lastLoginAt).toLocaleString() : "never")}</td>
      <td>${user.disabledAt ? "disabled" : "active"}</td>
    </tr>`).join("");
}

document.getElementById("users-button").addEventListener("click", async () => {
  document.getElementById("users-error").textContent = "";
  try {
    await loadUsers();
    document.getElementById("users-dialog").showModal();
  } catch (error) {
    alert(error.message);
  }
});

document.getElementById("user-form").addEventListener("submit", async event => {
  event.preventDefault();
  const username = document.getElementById("new-username").value;
  const password = document.getElementById("new-password").value;
  const role = document.getElementById("new-role").value;
  document.getElementById("new-password").value = "";
  try {
    await post("/api/auth/users", { username, password, role });
    document.getElementById("user-form").reset();
    await loadUsers();
  } catch (error) {
    document.getElementById("users-error").textContent = error.message;
  }
});

for (const button of document.querySelectorAll("[data-close-dialog]")) {
  button.addEventListener("click", () => {
    const dialog = document.getElementById(button.dataset.closeDialog);
    dialog.close();
  });
}

document.getElementById("security-dialog").addEventListener("close", () => {
  document.getElementById("totp-secret").textContent = "";
  document.getElementById("totp-confirm-code").value = "";
});

authDialog.addEventListener("cancel", event => event.preventDefault());

async function initializeAuthentication(onAuthenticated) {
  authenticatedCallback = onAuthenticated;
  try {
    const identity = await fetchJson("/api/auth/me", { suppressAuth: true });
    finishSignIn(identity);
  } catch {
    showAuth("");
  }
}
