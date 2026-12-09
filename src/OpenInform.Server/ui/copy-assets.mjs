import { copyFile, mkdir, readFile, writeFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const uiDirectory = path.dirname(fileURLToPath(import.meta.url));
const vendorDirectory = path.resolve(uiDirectory, "../wwwroot/vendor");
const manifest = JSON.parse(await readFile(path.join(uiDirectory, "package.json"), "utf8"));
const packages = [
  {
    name: "@xterm/xterm",
    files: [["lib/xterm.js", "xterm.js"], ["css/xterm.css", "xterm.css"]],
  },
  {
    name: "@xterm/addon-attach",
    files: [["lib/addon-attach.js", "addon-attach.js"]],
  },
  {
    name: "@xterm/addon-fit",
    files: [["lib/addon-fit.js", "addon-fit.js"]],
  },
];

await mkdir(vendorDirectory, { recursive: true });
const notices = ["OpenInform browser third-party notices", ""];
for (const entry of packages) {
  const packageDirectory = path.join(uiDirectory, "node_modules", ...entry.name.split("/"));
  const packageJson = JSON.parse(await readFile(path.join(packageDirectory, "package.json"), "utf8"));
  if (manifest.dependencies[entry.name] !== packageJson.version) {
    throw new Error(`${entry.name} version does not match package.json; run npm ci first`);
  }
  for (const [source, destination] of entry.files) {
    await copyFile(path.join(packageDirectory, source), path.join(vendorDirectory, destination));
  }
  const licenseName = `${entry.name.split("/").at(-1)}-LICENSE.txt`;
  await copyFile(path.join(packageDirectory, "LICENSE"), path.join(vendorDirectory, licenseName));
  notices.push(
    `${entry.name} ${packageJson.version}`,
    `Source: ${packageJson.repository.url ?? packageJson.repository}`,
    `License: ${packageJson.license}`,
    "",
    await readFile(path.join(packageDirectory, "LICENSE"), "utf8"),
    "",
  );
}
await writeFile(
  path.resolve(uiDirectory, "../wwwroot/THIRD-PARTY-NOTICES.txt"),
  `${notices.join("\n").trimEnd()}\n`,
  "utf8",
);
