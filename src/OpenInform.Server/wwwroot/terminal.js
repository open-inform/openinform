"use strict";

const terminalDialog = document.getElementById("terminal-dialog");
const terminalContainer = document.getElementById("terminal-container");
const terminalStatus = document.getElementById("terminal-status");
let terminalSession = null;

function sendTerminalResize(session) {
  if (terminalSession !== session || session.socket.readyState !== WebSocket.OPEN) return;
  const { terminal, socket } = session;
  socket.send(JSON.stringify({
    type: "resize",
    cols: terminal.cols,
    rows: terminal.rows,
    columns: terminal.cols,
    pixelWidth: Math.max(1, Math.round(terminalContainer.clientWidth)),
    pixelHeight: Math.max(1, Math.round(terminalContainer.clientHeight)),
  }));
}

function closeSshTerminal(message = "Terminal closed.") {
  const session = terminalSession;
  terminalSession = null;
  if (session) {
    if (session.resizeFrame) cancelAnimationFrame(session.resizeFrame);
    session.resizeObserver.disconnect();
    if (session.socket.readyState === WebSocket.OPEN) {
      session.socket.send(JSON.stringify({ type: "close" }));
    }
    if (session.socket.readyState < WebSocket.CLOSING) session.socket.close(1000, "Operator closed");
    session.terminal.dispose();
  }
  terminalContainer.replaceChildren();
  terminalStatus.textContent = message;
  if (terminalDialog.open) terminalDialog.close();
}

async function openSshTerminal(mac, ticket) {
  if (window.location.protocol !== "https:") {
    throw new Error("The device terminal requires HTTPS before a secure WebSocket can be opened.");
  }
  closeSshTerminal("Opening a new terminal...");
  document.getElementById("terminal-title").textContent = `Root terminal - ${mac}`;
  terminalStatus.textContent = "Connecting through OpenInform...";
  terminalDialog.showModal();

  const terminal = new Terminal({
    cursorBlink: true,
    scrollback: 5000,
    fontFamily: "ui-monospace, SFMono-Regular, Consolas, Liberation Mono, monospace",
    theme: {
      background: "#111827",
      foreground: "#f3f4f6",
      cursor: "#f3f4f6",
      selectionBackground: "#374151",
    },
  });
  const fitAddon = new FitAddon.FitAddon();
  const protocol = "wss:";
  const socket = new WebSocket(
    `${protocol}//${window.location.host}/api/ssh/terminal?ticket=${encodeURIComponent(ticket)}`);
  socket.binaryType = "arraybuffer";
  const attachAddon = new AttachAddon.AttachAddon(socket, { bidirectional: true });
  const session = {
    terminal,
    socket,
    fitAddon,
    attachAddon,
    resizeObserver: null,
    resizeFrame: null,
  };
  terminalSession = session;
  terminal.loadAddon(fitAddon);
  terminal.loadAddon(attachAddon);
  terminal.open(terminalContainer);
  fitAddon.fit();

  session.resizeObserver = new ResizeObserver(() => {
    if (terminalSession !== session) return;
    if (session.resizeFrame) cancelAnimationFrame(session.resizeFrame);
    session.resizeFrame = requestAnimationFrame(() => {
      session.resizeFrame = null;
      if (terminalSession !== session) return;
      fitAddon.fit();
      sendTerminalResize(session);
    });
  });
  session.resizeObserver.observe(terminalContainer);

  socket.addEventListener("open", () => {
    if (terminalSession !== session) return;
    terminalStatus.textContent = "Connected. Session metadata is audited; terminal contents are not recorded by this UI.";
    fitAddon.fit();
    sendTerminalResize(session);
  });
  socket.addEventListener("message", event => {
    if (terminalSession !== session || typeof event.data !== "string") return;
    try {
      const message = JSON.parse(event.data);
      if (message.type === "error") {
        terminalStatus.textContent = message.message || "The controller reported a terminal error.";
      }
    } catch {
      terminalStatus.textContent = "The controller sent a terminal status message.";
    }
  });
  socket.addEventListener("error", () => {
    if (terminalSession === session) {
      terminalStatus.textContent = "The secure WebSocket connection failed.";
    }
  });
  socket.addEventListener("close", event => {
    if (terminalSession !== session) return;
    session.resizeObserver.disconnect();
    terminalStatus.textContent = event.wasClean
      ? "Terminal disconnected."
      : "Terminal disconnected unexpectedly. Verify controller and device connectivity before reconnecting.";
  });
}

document.getElementById("terminal-close-button").addEventListener("click", () => closeSshTerminal());
terminalDialog.addEventListener("cancel", event => {
  event.preventDefault();
  closeSshTerminal();
});
window.addEventListener("pagehide", () => closeSshTerminal("Page closed."));
