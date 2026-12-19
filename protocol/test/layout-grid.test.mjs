import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { compile, createAjv, readJson } from "./load-ajv.mjs";

export function widgetsFitGrid(layout) {
  const problems = [];
  for (const page of layout.pages) {
    const { cols, rows } = page.grid;
    const occupied = new Set();
    for (const widget of page.widgets) {
      const { x, y, w, h } = widget.frame;
      if (x + w > cols || y + h > rows) {
        problems.push(`${page.id}/${widget.id} overflows ${cols}x${rows}`);
        continue;
      }
      for (let yy = y; yy < y + h; yy += 1) {
        for (let xx = x; xx < x + w; xx += 1) {
          const key = `${xx},${yy}`;
          if (occupied.has(key)) {
            problems.push(`${page.id}/${widget.id} overlaps cell ${key}`);
          }
          occupied.add(key);
        }
      }
    }
  }
  return problems;
}

describe("12x6 grid semantics", () => {
  it("accepts the default layout", () => {
    const layout = readJson("examples/layout.default.json");
    assert.deepEqual(widgetsFitGrid(layout), []);
  });

  it("schema allows overflow coordinates that semantic validation rejects", () => {
    const ajv = createAjv();
    const validate = compile(ajv, "https://deskpanel.local/schemas/layout.schema.json");
    const overflow = readJson("fixtures/invalid/layout.overflow.json");
    assert.equal(validate(overflow), true);
    assert.ok(widgetsFitGrid(overflow).length > 0);
  });
});
