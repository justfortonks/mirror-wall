import streamDeck, {
  action,
  SingletonAction,
  type DidReceiveSettingsEvent,
  type KeyAction,
  type KeyDownEvent,
  type PropertyInspectorDidAppearEvent,
  type SendToPluginEvent,
  type WillAppearEvent,
  type WillDisappearEvent,
} from "@elgato/streamdeck";
import { MirrorWallClient } from "./client.ts";
import { findScene, keyAppearance, sceneChoices, type SceneSettings } from "./scene.ts";

type SceneKey = {
  action: KeyAction<SceneSettings>;
  settings: SceneSettings;
  appearance?: ReturnType<typeof keyAppearance>;
};

const client = new MirrorWallClient();

@action({ UUID: "com.justfortonks.mirrorwall.scene" })
class SceneAction extends SingletonAction<SceneSettings> {
  private readonly keys = new Map<string, SceneKey>();
  private inspectorPayload?: string;

  constructor() {
    super();
    client.on("change", () => {
      for (const key of this.keys.values()) this.render(key);
      this.refreshInspector();
    });
  }

  override onWillAppear(ev: WillAppearEvent<SceneSettings>): void {
    if (!ev.action.isKey()) return;
    const key = { action: ev.action, settings: ev.payload.settings };
    this.keys.set(ev.action.id, key);
    this.render(key);
  }

  override onWillDisappear(ev: WillDisappearEvent<SceneSettings>): void {
    this.keys.delete(ev.action.id);
  }

  override onDidReceiveSettings(ev: DidReceiveSettingsEvent<SceneSettings>): void {
    const key = this.keys.get(ev.action.id);
    if (!key) return;
    key.settings = ev.payload.settings;
    this.render(key);
    this.refreshInspector();
  }

  override async onKeyDown(ev: KeyDownEvent<SceneSettings>): Promise<void> {
    const { sceneId } = ev.payload.settings;
    const ok = typeof sceneId === "string" && await client.switchScene(sceneId);
    if (!ok) void ev.action.showAlert();

    const key = this.keys.get(ev.action.id);
    if (key) this.render(key);
  }

  override onPropertyInspectorDidAppear(ev: PropertyInspectorDidAppearEvent<SceneSettings>): void {
    this.refreshInspector(ev.action.id);
  }

  override onSendToPlugin(ev: SendToPluginEvent<{ event?: string }, SceneSettings>): void {
    const payload = ev.payload;
    if (payload && typeof payload === "object" && "event" in payload && payload.event === "scenes") {
      this.refreshInspector(ev.action.id);
    }
  }

  private render(key: SceneKey): void {
    const scene = findScene(key.settings, client.state);
    if (scene && scene.name !== key.settings.sceneName) {
      key.settings = { sceneId: scene.id, sceneName: scene.name };
      void key.action.setSettings(key.settings);
    }

    const next = keyAppearance(key.settings, client.state);
    const previous = key.appearance;
    key.appearance = next;
    if (next.state !== previous?.state) void key.action.setState(next.state);
    if (next.title !== previous?.title) void key.action.setTitle(next.title);
    if (next.warning !== previous?.warning) {
      void key.action.setImage(next.warning ? "imgs/warning.svg" : undefined, { state: 0 });
    }
  }

  private refreshInspector(requestedBy?: string): void {
    const id = streamDeck.ui.action?.id;
    if (!id || (requestedBy !== undefined && requestedBy !== id)) return;
    const key = this.keys.get(id);
    if (!key) return;

    const payload = sceneChoices(key.settings, client.status, client.state);
    const encoded = JSON.stringify(payload);
    if (requestedBy !== undefined || encoded !== this.inspectorPayload) {
      this.inspectorPayload = encoded;
      void streamDeck.ui.sendToPropertyInspector(payload);
    }
  }
}

streamDeck.actions.registerAction(new SceneAction());
await streamDeck.connect();
client.start();
