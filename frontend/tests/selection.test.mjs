import assert from "node:assert/strict";
import { test } from "node:test";
import { clampTimelineHeight, parseRoute, selectObject } from "../src/app/selection.ts";

test("normal selection replaces the group and updates the inspector target", () => {
  assert.deepEqual(selectObject({ ids: ["etch-01", "foup-a"], current: "etch-01" }, "oht-01"), {
    ids: ["oht-01"], current: "oht-01",
  });
});

test("multiple selection removes an object and keeps an eligible current target", () => {
  const both = selectObject({ ids: ["etch-01"], current: "etch-01" }, "lot-a001", true);
  assert.deepEqual(both, { ids: ["etch-01", "lot-a001"], current: "lot-a001" });
  assert.deepEqual(selectObject(both, "lot-a001", true), { ids: ["etch-01"], current: "etch-01" });
});

test("hash navigation validates route names and timeline resizing respects the viewport", () => {
  assert.equal(parseRoute("#/amhs", ["workspace", "amhs"], "workspace"), "amhs");
  assert.equal(parseRoute("#/broken", ["workspace", "amhs"], "workspace"), "workspace");
  assert.equal(clampTimelineHeight(310, 900), 310);
  assert.equal(clampTimelineHeight(600, 700), 280);
  assert.equal(clampTimelineHeight(20, 900), 160);
});
