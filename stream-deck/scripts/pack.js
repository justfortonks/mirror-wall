import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { cpSync, mkdtempSync, readFileSync, renameSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { Uint8ArrayReader, Uint8ArrayWriter, ZipReader } from "@zip.js/zip.js";

const source = "com.justfortonks.mirrorwall.sdPlugin";
const temporary = mkdtempSync(join(tmpdir(), "mirrorwall-streamdeck-"));
const plugin = join(temporary, source);
const archive = "com.justfortonks.mirrorwall.streamDeckPlugin";

const cli = join(
  process.cwd(),
  "node_modules",
  "@elgato",
  "cli",
  "bin",
  "streamdeck.mjs",
);

function pack(output, stdio) {
  const args = ["pack", plugin, "--output", output, "--force"];
  if (process.env.STREAMDECK_VERSION) {
    args.push("--version", process.env.STREAMDECK_VERSION);
  }
  const result = spawnSync(process.execPath, [cli, ...args], { stdio });
  if (result.error) throw result.error;
  if (result.status !== 0) {
    if (result.stdout) process.stderr.write(result.stdout);
    if (result.stderr) process.stderr.write(result.stderr);
    throw new Error(`Stream Deck pack failed (status ${result.status})`);
  }
}

async function contentId(path) {
  const zip = new ZipReader(new Uint8ArrayReader(readFileSync(path)));
  try {
    const files = new Map();
    for (const entry of await zip.getEntries()) {
      if (entry.directory) continue;
      const name = entry.filename.slice(source.length + 1);
      if (name !== "content.txt") files.set(name, entry);
    }
    const hash = createHash("sha256");
    for (const name of [...files.keys()].sort()) {
      let bytes = await files.get(name).getData(new Uint8ArrayWriter());
      if (name === "manifest.json") {
        const manifest = JSON.parse(Buffer.from(bytes).toString("utf8"));
        delete manifest.Version;
        bytes = Buffer.from(JSON.stringify(manifest));
      }
      hash.update(`${name}\0${bytes.length}\0`);
      hash.update(bytes);
    }
    return hash.digest("hex");
  } finally {
    await zip.close();
  }
}

try {
  cpSync(source, plugin, { recursive: true });
  // Hash the files the CLI actually packs, including its changes to the manifest.
  pack(temporary, "pipe");
  const id = await contentId(join(temporary, archive));
  writeFileSync(join(plugin, "content.txt"), id + "\n");
  pack("dist", "inherit");
  renameSync(join("dist", archive), "dist/MirrorWall.streamDeckPlugin");
} finally {
  rmSync(temporary, { recursive: true, force: true });
}
