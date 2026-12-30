import type { MirrorWallState } from "./client.ts";

export function standbyAppearance(state?: MirrorWallState) {
  return {
    title: "Standby",
    state: state?.standby && state.stageOpen ? 1 as const : 0 as const,
    warning: state?.standby === undefined,
  };
}

export function standbyOn(
  { isInMultiAction, userDesiredState }: { isInMultiAction: boolean; userDesiredState?: number },
  state?: MirrorWallState,
): boolean | undefined {
  if (state?.standby === undefined) return;
  if (isInMultiAction && (userDesiredState === 0 || userDesiredState === 1)) return userDesiredState === 1;
  // What the key shows decides: with the Stage closed it's off, so a press opens the Stage on standby.
  return standbyAppearance(state).state !== 1;
}
