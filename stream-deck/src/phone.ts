import type { ConnectionStatus, MirrorWallState, Slot } from "./client.ts";
import { disconnectedNotice, wrapTitle, type InspectorChoice, type InspectorChoices } from "./key.ts";

export type PhoneSettings = { slot?: string; slotName?: string };

const allPhones = "All phones";

export function phoneTarget({ slot }: PhoneSettings): number | null | undefined {
  if (slot === undefined || slot === "all") return null;
  if (typeof slot !== "string") return;
  const id = Number(slot);
  if (Number.isSafeInteger(id) && String(id) === slot) return id;
}

export function findSlot(settings: PhoneSettings, state?: MirrorWallState): Slot | undefined {
  return state?.slots?.find((slot) => String(slot.id) === settings.slot);
}

export function phoneAppearance(settings: PhoneSettings, record: boolean, state?: MirrorWallState) {
  const all = phoneTarget(settings) === null;
  const slot = findSlot(settings, state);
  const targeted = all ? state?.slots ?? [] : slot ? [slot] : [];
  const recording = record ? targeted.filter((slot) => slot.recording) : [];
  const lit = recording.length > 0;
  const waiting = lit && !recording.some((slot) => slot.showing);
  const name = all ? allPhones : slot?.name ?? settings.slotName;
  return {
    title: waiting ? wrapTitle("Waiting for phone") : wrapTitle(name || "Phone") || "Phone",
    state: record ? (lit ? 1 as const : 0 as const) : undefined,
    warning: !state?.slots || (!all && !slot) || recording.some((slot) => slot.problem),
  };
}

export function recordOn(
  { settings, isInMultiAction, userDesiredState }: { settings: PhoneSettings; isInMultiAction: boolean; userDesiredState?: number },
  state?: MirrorWallState,
): boolean {
  if (isInMultiAction && (userDesiredState === 0 || userDesiredState === 1)) return userDesiredState === 1;
  return phoneAppearance(settings, true, state).state !== 1;
}

export function phoneChoices(settings: PhoneSettings, status: ConnectionStatus, state?: MirrorWallState): InspectorChoices {
  const items: InspectorChoice[] = [{ label: allPhones, value: "all" }];
  for (const slot of state?.slots ?? []) items.push({ label: slot.name, value: String(slot.id) });
  if (settings.slot && settings.slot !== "all" && !findSlot(settings, state)) {
    const name = settings.slotName || "Phone";
    items.push({ label: state?.slots ? `${name} (removed)` : name, value: settings.slot, disabled: true });
  }

  const notice = status === "update" || (state && !state.slots) ? "Update Mirror Wall to use this key."
    : !state ? disconnectedNotice
    : "";
  return { event: "slots", items, notice };
}
