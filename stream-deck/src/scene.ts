import type { ConnectionStatus, MirrorWallState, Scene } from "./client.ts";

export type SceneSettings = { sceneId?: string; sceneName?: string };

const maxLines = 3;
const lineWidth = 11;
const graphemes = new Intl.Segmenter(undefined, { granularity: "grapheme" });
const wide = /[\p{Extended_Pictographic}\p{Regional_Indicator}\p{Script=Han}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Hangul}]/u;

function width(character: string): number {
  return wide.test(character) ? 2 : 1;
}

export function wrapTitle(title: string): string {
  const lines: string[][] = [[]];
  let line = lines[0];
  let used = 0;

  for (const word of title.trim().split(/\s+/u)) {
    const letters = [...graphemes.segment(word)].map(({ segment }) => segment);
    const wordWidth = letters.reduce((sum, character) => sum + width(character), 0);
    if (used && used + 1 + wordWidth <= lineWidth) {
      line.push(" ");
      used++;
    } else if (used) {
      line = [];
      lines.push(line);
      used = 0;
    }

    for (const character of letters) {
      if (used + width(character) > lineWidth) {
        line = [];
        lines.push(line);
        used = 0;
      }
      if (lines.length > maxLines) {
        const last = lines[maxLines - 1];
        while (last.reduce((sum, letter) => sum + width(letter), 0) >= lineWidth) last.pop();
        last.push("…");
        return lines.slice(0, maxLines).map((letters) => letters.join("")).join("\n");
      }
      line.push(character);
      used += width(character);
    }
  }
  return lines.map((letters) => letters.join("")).join("\n");
}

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

export function sceneChoices(settings: SceneSettings, status: ConnectionStatus, state?: MirrorWallState) {
  const items: { label: string; value: string; disabled?: boolean }[] =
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
    : !state ? "Open Mirror Wall and turn on Settings › Wall & Stage › Stream Deck."
    : !state.scenes.length ? "Make a scene on Mirror Wall's Stage first."
    : "";
  return { event: "scenes", items, notice };
}
