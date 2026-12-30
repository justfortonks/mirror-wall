import assert from "node:assert/strict";
import { test } from "node:test";
import type { MirrorWallState } from "../src/client.ts";
import { standbyAppearance, standbyOn } from "../src/standby.ts";

const older: MirrorWallState = { scenes: [], current: null, stageOpen: true };
const off = { ...older, standby: false };
const on = { ...older, standby: true };
const closed = { ...on, stageOpen: false };
const press = { isInMultiAction: false, userDesiredState: 1, state: 0 };

test("Standby lights only when standby is on and the Stage is open", () => {
  assert.deepEqual(standbyAppearance(on), { title: "Standby", state: 1, warning: false });
  for (const state of [off, closed]) {
    assert.deepEqual(standbyAppearance(state), { title: "Standby", state: 0, warning: false });
  }
});

test("Standby warns and has no command when offline or connected to an older app", () => {
  for (const state of [undefined, older]) {
    assert.deepEqual(standbyAppearance(state), { title: "Standby", state: 0, warning: true });
    assert.equal(standbyOn(press, state), undefined);
    assert.equal(standbyOn({ ...press, isInMultiAction: true }, state), undefined);
  }
});

test("Standby toggles what the key shows, so a press with the Stage closed opens it on standby", () => {
  assert.equal(standbyOn(press, closed), true);
  assert.equal(standbyOn(press, on), false);
  assert.equal(standbyOn(press, off), true);
});

test("Standby uses a multi action's 0 or 1 and toggles otherwise", () => {
  assert.equal(standbyOn({ isInMultiAction: true, userDesiredState: 0 }, off), false);
  assert.equal(standbyOn({ isInMultiAction: true, userDesiredState: 1 }, closed), true);
  assert.equal(standbyOn({ isInMultiAction: true }, closed), true);
  assert.equal(standbyOn({ isInMultiAction: true, userDesiredState: 2 }, off), true);
});
