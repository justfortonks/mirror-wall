import type { ConnectionStatus, MirrorWallState, Scene } from "./client.ts";

import { disconnectedNotice, wrapTitle, type InspectorChoice, type InspectorChoices } from "./key.ts";

export { wrapTitle } from "./key.ts";

export type SceneSettings = { sceneId?: string; sceneName?: string };

export function findScene(settings: SceneSettings, state?: MirrorWallState): Scene | undefined {
  return state?.scenes.find((scene) => scene.id === settings.sceneId);
}

export function keyAppearance(settings: SceneSettings, state?: MirrorWallState) {
  const scene = findScene(settings, state);
  const name = settings.sceneId ? scene?.name ?? settings.sceneName : undefined;
  const lit = scene !== undefined && state?.stageOpen && state.current === scene.id;
  return {
    title: wrapTitle(name || "Scene") || "Scene",
    state: lit ? 1 as const : 0 as const,
    warning: !state || Boolean(settings.sceneId && !scene),
  };
}

export function sceneChoices(settings: SceneSettings, status: ConnectionStatus, state?: MirrorWallState): InspectorChoices {
  const items: InspectorChoice[] =
    state?.scenes.map((scene) => ({ label: scene.name, value: scene.id })) ?? [];
  if (settings.sceneId && !findScene(settings, state)) {
    const name = settings.sceneName || "Scene";
    items.unshift({
      label: state ? `${name} (deleted)` : name,
      value: settings.sceneId,
      disabled: true,
    });
  }

  const notice = status === "update" ? "Update Mirror Wall and this plugin."
    : !state ? disconnectedNotice
    : !state.scenes.length ? "Make a scene on Mirror Wall's Stage first."
    : "";
  return { event: "scenes", items, notice };
}
