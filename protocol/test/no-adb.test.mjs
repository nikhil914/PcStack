import assert from "node:assert/strict";
import { readdirSync, readFileSync, statSync } from "node:fs";
import { dirname, join, relative } from "node:path";
import { fileURLToPath } from "node:url";
import { describe, it } from "node:test";

const repoRoot = join(dirname(fileURLToPath(import.meta.url)), "..", "..");
const skipDirs = new Set(["node_modules", "bin", "obj", "dist", ".git", ".gradle", "build"]);
const textExt = new Set([".cs", ".kt", ".kts", ".ts", ".tsx", ".js", ".mjs", ".json", ".ps1", ".sh", ".xml"]);

function walk(dir, files = []) {
  for (const entry of readdirSync(dir)) {
    if (skipDirs.has(entry)) continue;
    const full = join(dir, entry);
    const stat = statSync(full);
    if (stat.isDirectory()) {
      walk(full, files);
    } else {
      files.push(full);
    }
  }
  return files;
}

describe("wireless-only repository guard", () => {
  it("does not invoke the Android debug bridge from source or scripts", () => {
    const offenders = [];
    const invocation = /(?:^|[^\w])adb(?:\.exe)?(?:\s+|$)/i;
    for (const file of walk(repoRoot)) {
      const ext = file.slice(file.lastIndexOf("."));
      if (!textExt.has(ext) && !file.endsWith("gradle.kts")) continue;
      const rel = relative(repoRoot, file).replaceAll("\\", "/");
      if (rel.startsWith("protocol/test/no-adb.test.mjs")) continue;
      const text = readFileSync(file, "utf8");
      if (invocation.test(text)) {
        offenders.push(rel);
      }
    }
    assert.deepEqual(offenders, []);
  });
});
