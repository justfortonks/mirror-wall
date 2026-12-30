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
import type { InspectorChoices } from "./key.ts";
import { findSlot, phoneAppearance, phoneChoices, phoneTarget, recordOn, type PhoneSettings } from "./phone.ts";
import { findScene, keyAppearance, sceneChoices, type SceneSettings } from "./scene.ts";
import { standbyAppearance, standbyOn } from "./standby.ts";

type Appearance = { title: string; state?: 0 | 1; warning: boolean };

type Settings = { [setting: string]: string | undefined };

type WallKey<T extends Settings> = {
  action: KeyAction<T>;
  settings: T;
  appearance?: Appearance;
};

const client = new MirrorWallClient();

abstract class WallAction<T extends Settings> extends SingletonAction<T> {
  protected readonly keys = new Map<string, WallKey<T>>();
  private inspectorPayload?: string;

  constructor(private readonly inspectorEvent?: string, private readonly warningState?: 0) {
    super();
    client.on("change", () => {
      for (const key of this.keys.values()) this.render(key);
      this.refreshInspector();
    });
  }

  override onWillAppear(ev: WillAppearEvent<T>): void {
    if (!ev.action.isKey()) return;
    const key = { action: ev.action, settings: ev.payload.settings };
    this.keys.set(ev.action.id, key);
    this.render(key);
  }

  override onWillDisappear(ev: WillDisappearEvent<T>): void {
    this.keys.delete(ev.action.id);
  }

  override onDidReceiveSettings(ev: DidReceiveSettingsEvent<T>): void {
    const key = this.keys.get(ev.action.id);
    if (!key) return;
    key.settings = ev.payload.settings;
    this.render(key);
    this.refreshInspector();
  }

  override onPropertyInspectorDidAppear(ev: PropertyInspectorDidAppearEvent<T>): void {
    this.refreshInspector(ev.action.id);
  }

  override onSendToPlugin(ev: SendToPluginEvent<{ event?: string }, T>): void {
    const payload = ev.payload;
    if (payload && typeof payload === "object" && "event" in payload && payload.event === this.inspectorEvent) {
      this.refreshInspector(ev.action.id);
    }
  }

  protected renamedSettings?(settings: T): T | undefined;
  protected abstract appearance(settings: T): Appearance;
  protected choices?(settings: T): InspectorChoices;

  protected render(key: WallKey<T>): void {
    const renamed = this.renamedSettings?.(key.settings);
    if (renamed) {
      key.settings = renamed;
      void key.action.setSettings(key.settings);
    }

    const next = this.appearance(key.settings);
    const previous = key.appearance;
    key.appearance = next;
    if (next.state !== undefined && next.state !== previous?.state) void key.action.setState(next.state);
    if (next.title !== previous?.title) void key.action.setTitle(next.title);
    if (next.warning !== previous?.warning) {
      void key.action.setImage(next.warning ? "imgs/warning.svg" : undefined, { state: this.warningState });
    }
  }

  private refreshInspector(requestedBy?: string): void {
    if (!this.choices) return;
    const id = streamDeck.ui.action?.id;
    if (!id || (requestedBy !== undefined && requestedBy !== id)) return;
    const key = this.keys.get(id);
    if (!key) return;

    const payload = this.choices(key.settings);
    const encoded = JSON.stringify(payload);
    if (requestedBy !== undefined || encoded !== this.inspectorPayload) {
      this.inspectorPayload = encoded;
      void streamDeck.ui.sendToPropertyInspector(payload);
    }
  }
}

@action({ UUID: "com.justfortonks.mirrorwall.scene" })
class SceneAction extends WallAction<SceneSettings> {
  constructor() {
    super("scenes", 0);
  }

  override async onKeyDown(ev: KeyDownEvent<SceneSettings>): Promise<void> {
    const { sceneId } = ev.payload.settings;
    const ok = typeof sceneId === "string" && await client.switchScene(sceneId);
    if (!ok) void ev.action.showAlert();

    const key = this.keys.get(ev.action.id);
    if (key) this.render(key);
  }

  protected override renamedSettings(settings: SceneSettings): SceneSettings | undefined {
    const scene = findScene(settings, client.state);
    if (scene && scene.name !== settings.sceneName) return { sceneId: scene.id, sceneName: scene.name };
  }

  protected override appearance(settings: SceneSettings): Appearance {
    return keyAppearance(settings, client.state);
  }

  protected override choices(settings: SceneSettings) {
    return sceneChoices(settings, client.status, client.state);
  }
}

class PhoneAction extends WallAction<PhoneSettings> {
  private readonly pending = new Set<string>();

  constructor(private readonly record: boolean) {
    super("slots");
  }

  override async onKeyDown(ev: KeyDownEvent<PhoneSettings>): Promise<void> {
    const { action, payload } = ev;
    if (this.pending.has(action.id)) return;

    const slot = phoneTarget(payload.settings);
    if (slot === undefined) {
      void action.showAlert();
      return;
    }

    this.pending.add(action.id);
    try {
      const ok = this.record ? await client.record(slot, recordOn(payload, client.state)) : await client.screenshot(slot);
      if (!ok) void action.showAlert();
      else if (!this.record) void action.showOk();
    } finally {
      this.pending.delete(action.id);
    }
  }

  protected override renamedSettings(settings: PhoneSettings): PhoneSettings | undefined {
    const slot = findSlot(settings, client.state);
    if (slot && slot.name !== settings.slotName) return { slot: String(slot.id), slotName: slot.name };
  }

  protected override appearance(settings: PhoneSettings): Appearance {
    return phoneAppearance(settings, this.record, client.state);
  }

  protected override choices(settings: PhoneSettings) {
    return phoneChoices(settings, client.status, client.state);
  }
}

@action({ UUID: "com.justfortonks.mirrorwall.record" })
class RecordAction extends PhoneAction {
  constructor() {
    super(true);
  }
}

@action({ UUID: "com.justfortonks.mirrorwall.screenshot" })
class ScreenshotAction extends PhoneAction {
  constructor() {
    super(false);
  }
}

@action({ UUID: "com.justfortonks.mirrorwall.standby" })
class StandbyAction extends WallAction<Settings> {
  private pending = false;

  constructor() {
    super(undefined, 0);
  }

  override async onKeyDown(ev: KeyDownEvent<Settings>): Promise<void> {
    if (this.pending) return;

    const on = standbyOn(ev.payload, client.state);
    if (on === undefined) {
      void ev.action.showAlert();
      return;
    }

    this.pending = true;
    try {
      if (!await client.standby(on)) void ev.action.showAlert();
    } finally {
      this.pending = false;
    }
  }

  protected override appearance(): Appearance {
    return standbyAppearance(client.state);
  }
}

streamDeck.actions.registerAction(new SceneAction());
streamDeck.actions.registerAction(new RecordAction());
streamDeck.actions.registerAction(new ScreenshotAction());
streamDeck.actions.registerAction(new StandbyAction());
await streamDeck.connect();
client.start();
