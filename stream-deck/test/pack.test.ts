import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { cpSync, mkdirSync, mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import test from "node:test";
import { Uint8ArrayReader, Uint8ArrayWriter, ZipReader } from "@zip.js/zip.js";

test("packed content ID changes with plugin files but not build versions or ignored files", async () => {
  const root = resolve(import.meta.dirname, "..");
  const temporary = mkdtempSync(join(tmpdir(), "mirrorwall-pack-test-"));
  const folder = "com.justfortonks.mirrorwall.sdPlugin";
  const plugin = join(temporary, folder);

  async function pack(version: string) {
    execFileSync(process.execPath, [join(root, "scripts", "pack.js")], {
      cwd: temporary,
      env: { ...process.env, STREAMDECK_VERSION: version },
    });
    const path = join(temporary, "dist", "MirrorWall.streamDeckPlugin");
    const zip = new ZipReader(new Uint8ArrayReader(readFileSync(path)));
    try {
      const entries = await zip.getEntries();
      async function read(name: string) {
        const entry = entries.find(entry => entry.filename === `${folder}/${name}`);
        assert(entry && !entry.directory);
        return Buffer.from(await entry.getData(new Uint8ArrayWriter())).toString("utf8");
      }
      assert.equal(JSON.parse(await read("manifest.json")).Version, version);
      assert(!entries.some(entry => entry.filename.endsWith("/ignored.log")));
      const id = (await read("content.txt")).trim();
      assert.match(id, /^[0-9a-f]{64}$/);
      return id;
    } finally {
      await zip.close();
    }
  }

  try {
    cpSync(join(root, folder), plugin, { recursive: true });
    mkdirSync(join(plugin, "bin"), { recursive: true });
    writeFileSync(join(plugin, "bin", "plugin.mjs"), "export {};\n");
    symlinkSync(join(root, "node_modules"), join(temporary, "node_modules"), "junction");

    const first = await pack("0.123.0.0");
    writeFileSync(join(plugin, "ignored.log"), "ignored\n");
    assert.equal(await pack("0.124.0.0"), first);
    writeFileSync(join(plugin, "bin", "plugin.mjs"), "export const changed = true;\n");
    assert.notEqual(await pack("0.124.0.0"), first);
  } finally {
    rmSync(temporary, { recursive: true, force: true });
  }
});
