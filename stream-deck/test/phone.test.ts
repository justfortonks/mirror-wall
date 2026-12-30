import assert from "node:assert/strict";
import { test } from "node:test";
import type { MirrorWallState } from "../src/client.ts";
import { phoneAppearance, phoneChoices, phoneTarget, recordOn } from "../src/phone.ts";

const first = { id: 1, name: "Renamed phone", showing: true, recording: false, problem: false };
const second = { id: 2, name: "Second", showing: false, recording: true, problem: false };
const older: MirrorWallState = { scenes: [], current: null, stageOpen: false };
const state = { ...older, slots: [first, second] };
const settings = { slot: "1", slotName: "Old name" };

test("targets all phones by default and reads saved slot IDs", () => {
  assert.equal(phoneTarget({}), null);
  assert.equal(phoneTarget({ slot: "all" }), null);
  assert.equal(phoneTarget(settings), 1);
  for (const slot of ["", " 1", "01", "1.5", "phone"]) {
    assert.equal(phoneTarget({ slot }), undefined);
  }
});

test("Record lights for its recording phone or any recording phone on All phones", () => {
  const active = { ...state, slots: [first, { ...second, showing: true }] };
  assert.deepEqual(phoneAppearance(settings, true, active),
    { title: "Renamed\nphone", state: 0, warning: false });
  assert.deepEqual(phoneAppearance({ slot: "2" }, true, active),
    { title: "Second", state: 1, warning: false });
  for (const settings of [{}, { slot: "all", slotName: "Stale" }]) {
    assert.deepEqual(phoneAppearance(settings, true, active),
      { title: "All phones", state: 1, warning: false });
  }
  assert.deepEqual(phoneAppearance({}, true, { ...state, slots: [] }),
    { title: "All phones", state: 0, warning: false });
});

test("Record waits while none of the targeted recording phones has a picture", () => {
  const waiting = { title: "Waiting for\nphone", state: 1, warning: false };
  assert.deepEqual(phoneAppearance({ slot: "2" }, true, state), waiting);
  assert.deepEqual(phoneAppearance({}, true, state), waiting);

  const mixed = { ...state, slots: [{ ...first, recording: true }, second] };
  assert.deepEqual(phoneAppearance({ slot: "2" }, true, mixed), waiting);
  assert.deepEqual(phoneAppearance({}, true, mixed), { title: "All phones", state: 1, warning: false });
});

test("Record toggles the live state of the event's target despite stale key state", () => {
  const staleOn = { settings, isInMultiAction: false, state: 1 };
  const staleOff = { settings: { slot: "2" }, isInMultiAction: false, state: 0 };
  assert.equal(recordOn(staleOn, state), true);
  assert.equal(recordOn(staleOff, state), false);
});

test("Record uses a multi action's 0 or 1 and toggles otherwise", () => {
  assert.equal(recordOn({ settings, isInMultiAction: true, userDesiredState: 0 }, state), false);
  assert.equal(recordOn({ settings: { slot: "all" }, isInMultiAction: true, userDesiredState: 1 }, state), true);
  assert.equal(recordOn({ settings, isInMultiAction: true }, state), true);
  assert.equal(recordOn({ settings, isInMultiAction: true, userDesiredState: 2 }, state), true);
});

test("Record toggles an off-screen All phones key from live state", () => {
  const all = { settings: { slot: "all" }, isInMultiAction: false };
  assert.equal(recordOn(all, state), false);
  assert.equal(recordOn(all, { ...state, slots: [first] }), true);
  assert.equal(recordOn({ ...all, isInMultiAction: true }, state), false);
});

test("Record warns only for problems in targeted recording slots", () => {
  const problem = { ...state, slots: [{ ...first, problem: true }, { ...second, problem: true }] };
  assert.deepEqual(phoneAppearance(settings, true, problem),
    { title: "Renamed\nphone", state: 0, warning: false });
  assert.deepEqual(phoneAppearance({}, true, problem),
    { title: "Waiting for\nphone", state: 1, warning: true });
  const showing = { ...problem, slots: [{ ...problem.slots[1], showing: true }] };
  assert.deepEqual(phoneAppearance({ slot: "2" }, true, showing),
    { title: "Second", state: 1, warning: true });
});

test("Screenshot keeps the phone title regardless of picture or recording status", () => {
  const problem = { ...state, slots: [first, { ...second, problem: true }] };
  assert.deepEqual(phoneAppearance({ slot: "2" }, false, problem),
    { title: "Second", state: undefined, warning: false });
  assert.deepEqual(phoneAppearance(settings, false, state),
    { title: "Renamed\nphone", state: undefined, warning: false });
  assert.deepEqual(phoneAppearance({}, false, problem),
    { title: "All phones", state: undefined, warning: false });
});

test("both keys warn when offline, on an older app, or targeting a removed phone", () => {
  for (const record of [true, false]) {
    const warning = { title: "Old name", state: record ? 0 : undefined, warning: true };
    assert.deepEqual(phoneAppearance(settings, record), warning);
    assert.deepEqual(phoneAppearance(settings, record, older), warning);
    assert.deepEqual(phoneAppearance(settings, record, { ...state, slots: [second] }), warning);
    assert.deepEqual(phoneAppearance({}, record, older), { ...warning, title: "All phones" });
    assert.deepEqual(phoneAppearance({}, record), { ...warning, title: "All phones" });
  }
});

test("lists All phones first, uses live names in wall order, and disables a removed phone", () => {
  const all = { value: "all", label: "All phones" };
  assert.deepEqual(phoneChoices(settings, "connected", state), {
    event: "slots",
    items: [all, { value: "1", label: "Renamed phone" }, { value: "2", label: "Second" }],
    notice: "",
  });
  assert.deepEqual(phoneChoices(settings, "connected", { ...state, slots: [second] }).items, [
    all, { value: "2", label: "Second" }, { value: "1", label: "Old name (removed)", disabled: true },
  ]);
  assert.deepEqual(phoneChoices({}, "connected", { ...state, slots: [] }), {
    event: "slots", items: [all], notice: "",
  });
  const olderChoices = phoneChoices(settings, "connected", older);
  assert.equal(olderChoices.notice, "Update Mirror Wall to use this key.");
  assert.deepEqual(olderChoices.items, [all, { value: "1", label: "Old name", disabled: true }]);
  assert.equal(phoneChoices({}, "update").notice, "Update Mirror Wall to use this key.");
  assert.match(phoneChoices(settings, "disconnected").notice, /^Open Mirror Wall/);
});
