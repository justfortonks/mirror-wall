import assert from "node:assert/strict";
import { test } from "node:test";
import type { MirrorWallState } from "../src/client.ts";
import { keyAppearance, sceneChoices, wrapTitle } from "../src/scene.ts";

const settings = { sceneId: "one", sceneName: "Old name" };
const state: MirrorWallState = {
  current: "one",
  scenes: [{ id: "one", name: "Renamed" }, { id: "two", name: "Second" }],
  stageOpen: true,
};

test("uses the live name and lights only the current scene while Stage is open", () => {
  assert.deepEqual(keyAppearance(settings, state), { title: "Renamed", state: 1, warning: false });
  assert.deepEqual(keyAppearance(settings, { ...state, stageOpen: false }),
    { title: "Renamed", state: 0, warning: false });
  assert.deepEqual(keyAppearance(settings, { ...state, current: "two" }),
    { title: "Renamed", state: 0, warning: false });
  assert.deepEqual(keyAppearance({ sceneName: "Stale" }, state),
    { title: "Scene", state: 0, warning: false });
});

test("keeps the stored name and warns when offline or deleted", () => {
  const warning = { title: "Old name", state: 0, warning: true };
  assert.deepEqual(keyAppearance(settings), warning);
  assert.deepEqual(keyAppearance(settings, { ...state, scenes: state.scenes.slice(1) }), warning);
});

test("lists scenes in order, marking the selected scene as deleted only while connected", () => {
  assert.deepEqual(sceneChoices(settings, "connected", state).items, [
    { value: "one", label: "Renamed" },
    { value: "two", label: "Second" },
  ]);
  assert.deepEqual(sceneChoices(settings, "connected", { ...state, scenes: state.scenes.slice(1) }).items, [
    { value: "one", label: "Old name (deleted)", disabled: true },
    { value: "two", label: "Second" },
  ]);
  const offline = sceneChoices(settings, "disconnected");
  assert.equal(offline.items[0].label, "Old name");
  assert.match(offline.notice, /^Open Mirror Wall/);
  assert.match(sceneChoices(settings, "update").notice, /^Update Mirror Wall/);
  assert.match(sceneChoices({}, "connected", { ...state, scenes: [] }).notice, /^Make a scene/);
});

test("wraps titles to three lines and adds an ellipsis when they overflow", () => {
  assert.equal(wrapTitle("  One    two\nthree  "), "One two\nthree");
  assert.equal(wrapTitle("One two three four five six seven eight"), "One two\nthree four\nfive six…");
  assert.equal(wrapTitle("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"), "ABCDEFGHIJK\nLMNOPQRSTUV\nWXYZ012345…");
  assert.equal(wrapTitle("👩‍💻".repeat(16)), "👩‍💻".repeat(5) + "\n" + "👩‍💻".repeat(5) + "\n" + "👩‍💻".repeat(5) + "…");
});
