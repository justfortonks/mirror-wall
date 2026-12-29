import { spawnSync } from "node:child_process";
import { cpSync, mkdtempSync, renameSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

const source = "com.justfortonks.mirrorwall.sdPlugin";
const temporary = mkdtempSync(join(tmpdir(), "mirrorwall-streamdeck-"));
const plugin = join(temporary, source);
cpSync(source, plugin, { recursive: true });

const args = [
  "pack",
  plugin,
  "--output",
  "dist",
  "--force",
];
if (process.env.STREAMDECK_VERSION) {
  args.push("--version", process.env.STREAMDECK_VERSION);
}

const cli = join(
  process.cwd(),
  "node_modules",
  "@elgato",
  "cli",
  "bin",
  "streamdeck.mjs",
);
let result;
try {
  result = spawnSync(process.execPath, [cli, ...args], {
    stdio: "inherit",
  });
} finally {
  rmSync(temporary, { recursive: true, force: true });
}
if (result.error) throw result.error;
if (result.status !== 0) process.exit(result.status ?? 1);

renameSync(
  "dist/com.justfortonks.mirrorwall.streamDeckPlugin",
  "dist/MirrorWall.streamDeckPlugin",
);
