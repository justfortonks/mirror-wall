import { EventEmitter } from "node:events";
import { readFile } from "node:fs/promises";
import { createConnection, type Socket } from "node:net";
import { homedir } from "node:os";
import { join } from "node:path";

const protocol = 1;
const maxRequest = 2147483647;
const lineLimit = 1024 * 1024;
const retryDelay = 2000;
const timeout = 3000;
const screenshotTimeout = 15000;
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const decoder = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true });

export type Scene = { id: string; name: string };
export type Slot = { id: number; name: string; showing: boolean; recording: boolean; problem: boolean };
export type MirrorWallState = { scenes: Scene[]; current: string | null; stageOpen: boolean; slots?: Slot[]; standby?: boolean };
export type ConnectionStatus = "disconnected" | "connected" | "update";

function isObject(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null && !Array.isArray(value);
}

function isId(value: unknown): value is string {
  return typeof value === "string" && value.length === 36 && uuid.test(value);
}

function parseState(message: Record<string, unknown>): MirrorWallState | undefined {
  const { scenes, current, stageOpen, slots, standby } = message;
  if (!Array.isArray(scenes) || !(current === null || isId(current)) ||
      typeof stageOpen !== "boolean" || (standby !== undefined && typeof standby !== "boolean")) return;

  const list: Scene[] = [];
  const ids = new Set<string>();
  for (const scene of scenes as unknown[]) {
    if (!isObject(scene) || !isId(scene.id) || typeof scene.name !== "string" ||
        ids.has(scene.id)) return;
    ids.add(scene.id);
    list.push({ id: scene.id, name: scene.name });
  }
  const state: MirrorWallState = { scenes: list, current, stageOpen };
  if (standby !== undefined) state.standby = standby;
  if (slots === undefined) return state;
  if (!Array.isArray(slots)) return;

  const slotIds = new Set<number>();
  state.slots = [];
  for (const slot of slots as unknown[]) {
    if (!isObject(slot)) return;
    const { id, name, showing, recording, problem } = slot;
    if (typeof id !== "number" || !Number.isSafeInteger(id) || slotIds.has(id) ||
        typeof name !== "string" || typeof showing !== "boolean" ||
        typeof recording !== "boolean" || typeof problem !== "boolean") return;
    slotIds.add(id);
    state.slots.push({ id, name, showing, recording, problem });
  }
  return state;
}

function defaultDiscoveryPath(): string {
  const base = process.platform === "win32"
    ? process.env.APPDATA || join(homedir(), "AppData", "Roaming")
    : join(homedir(), "Library", "Application Support");
  return join(base, "Mirror Wall", "stream-deck.json");
}

type Connection = {
  socket?: Socket;
  ready: Promise<boolean>;
  resolve: (value: boolean) => void;
  deadline: number;
  abort: AbortController;
  refused: boolean;
};

type RequestMessage =
  | { type: "switch"; scene: string }
  | { type: "standby"; on: boolean }
  | { type: "record"; slot: number | null; on: boolean }
  | { type: "screenshot"; slot: number | null };

type PendingRequest = {
  resolve: (value: boolean) => void;
  deadline: number;
};

export class MirrorWallClient extends EventEmitter<{ change: [] }> {
  private readonly discoveryPath: string;
  private running = false;
  private connection?: Connection;
  private timer?: NodeJS.Timeout;
  private retryAt = Infinity;
  private request = 0;
  private pending = new Map<number, PendingRequest>();
  private snapshot?: MirrorWallState;
  private connectionStatus: ConnectionStatus = "disconnected";

  constructor(discoveryPath = defaultDiscoveryPath()) {
    super();
    this.discoveryPath = discoveryPath;
  }

  get status(): ConnectionStatus {
    return this.connectionStatus;
  }

  get state(): MirrorWallState | undefined {
    return this.snapshot;
  }

  start(): void {
    if (this.running) return;
    this.running = true;
    this.connect();
  }

  stop(): void {
    this.running = false;
    this.retryAt = Infinity;
    const connection = this.connection;
    if (connection) {
      this.close(connection);
      connection.socket?.destroy();
    } else {
      this.clearState("disconnected");
      this.schedule();
    }
  }

  async switchScene(id: string): Promise<boolean> {
    return isId(id.toLowerCase()) && this.sendRequest({ type: "switch", scene: id });
  }

  async standby(on: boolean): Promise<boolean> {
    return typeof on === "boolean" && this.sendRequest({ type: "standby", on });
  }

  async record(slot: number | null, on: boolean): Promise<boolean> {
    return (slot === null || Number.isSafeInteger(slot)) && typeof on === "boolean" &&
      this.sendRequest({ type: "record", slot, on });
  }

  async screenshot(slot: number | null): Promise<boolean> {
    return (slot === null || Number.isSafeInteger(slot)) && this.sendRequest({ type: "screenshot", slot });
  }

  private async sendRequest(message: RequestMessage): Promise<boolean> {
    if (!this.running) return false;

    const deadline = performance.now() + (message.type === "screenshot" ? screenshotTimeout : timeout);
    const connection = this.connection ?? this.connect();
    if (!await connection.ready || this.connection !== connection) return false;
    if (message.type === "standby" && this.snapshot?.standby === undefined) return false;
    if ((message.type === "record" || message.type === "screenshot") && !this.snapshot?.slots) return false;

    const socket = connection.socket;
    if (!socket || socket.destroyed || performance.now() >= deadline) return false;

    this.request = this.request === maxRequest ? 0 : this.request + 1;
    const request = this.request;
    const { promise, resolve } = Promise.withResolvers<boolean>();
    this.pending.set(request, { resolve, deadline });
    this.schedule();
    socket.write(JSON.stringify({ ...message, request }) + "\n");
    return promise;
  }

  private connect(): Connection {
    if (this.connection) return this.connection;
    this.retryAt = Infinity;
    const { promise, resolve } = Promise.withResolvers<boolean>();
    const connection: Connection = {
      ready: promise,
      resolve,
      deadline: performance.now() + timeout,
      abort: new AbortController(),
      refused: false,
    };
    this.connection = connection;
    this.schedule();
    void this.open(connection);
    return connection;
  }

  private async open(connection: Connection): Promise<void> {
    try {
      const raw = await readFile(this.discoveryPath, { signal: connection.abort.signal });
      if (this.connection !== connection) return;
      const file: unknown = JSON.parse(decoder.decode(raw));
      if (!isObject(file) || !Number.isInteger(file.protocol) || Number(file.protocol) < 1 ||
          typeof file.port !== "number" || !Number.isInteger(file.port) ||
          file.port < 1 || file.port > 65535 || typeof file.token !== "string" ||
          file.token.length !== 64 || !/^[0-9a-f]{64}$/.test(file.token) ||
          performance.now() >= connection.deadline) {
        this.close(connection);
        return;
      }

      const hello = JSON.stringify({ type: "hello", protocol, token: file.token }) + "\n";
      const socket = createConnection({ host: "127.0.0.1", port: file.port });
      connection.socket = socket;
      socket.on("connect", () => socket.write(hello));
      socket.on("error", () => socket.destroy());
      socket.on("close", () => this.close(connection));

      let parts: Buffer[] = [];
      let length = 0;
      socket.on("data", (chunk: Buffer) => {
        let start = 0;
        while (start < chunk.length && !socket.destroyed) {
          const newline = chunk.indexOf(10, start);
          const end = newline === -1 ? chunk.length : newline;
          length += end - start;
          if (length > lineLimit) {
            socket.destroy();
            return;
          }
          if (end > start) parts.push(chunk.subarray(start, end));
          if (newline === -1) return;
          this.receive(connection, Buffer.concat(parts, length));
          parts = [];
          length = 0;
          start = end + 1;
        }
      });
    } catch {
      this.close(connection);
    }
  }

  private receive(connection: Connection, line: Buffer): void {
    let message: unknown;
    try {
      message = JSON.parse(decoder.decode(line));
    } catch {
      return;
    }
    if (!isObject(message) || performance.now() >= connection.deadline) return;

    if (message.type === "error") {
      if (message.error === "unsupported-protocol" &&
          Number.isInteger(message.protocol) && Number(message.protocol) > 0) {
        connection.refused = true;
        connection.socket?.destroy();
      } else if (message.error === "unauthorized" || message.error === "bad-message") {
        connection.socket?.destroy();
      }
      return;
    }

    if (message.type === "state") {
      if (message.protocol !== protocol) return;
      const next = parseState(message);
      if (!next) return;
      connection.deadline = Infinity;
      connection.resolve(true);
      this.connectionStatus = "connected";
      this.snapshot = next;
      this.schedule();
      this.emit("change");
    } else if (message.type === "result" && this.snapshot &&
               typeof message.request === "number" && Number.isSafeInteger(message.request) &&
               (message.ok === true || (message.ok === false && typeof message.error === "string"))) {
      const pending = this.pending.get(message.request);
      if (!pending) return;
      this.pending.delete(message.request);
      pending.resolve(message.ok === true && typeof message.error !== "string" && performance.now() < pending.deadline);
      this.schedule();
    }
  }

  private close(connection: Connection): void {
    if (this.connection !== connection) return;
    this.connection = undefined;
    connection.abort.abort();
    connection.resolve(false);
    this.retryAt = this.running ? performance.now() + retryDelay : Infinity;
    this.clearState(this.running && connection.refused ? "update" : "disconnected");
    this.schedule();
  }

  private clearState(status: ConnectionStatus): void {
    const changed = this.connectionStatus !== status || this.snapshot !== undefined;
    this.connectionStatus = status;
    this.snapshot = undefined;
    for (const pending of this.pending.values()) pending.resolve(false);
    this.pending.clear();
    if (changed) this.emit("change");
  }

  // The same timer drives retries, hello and request deadlines.
  private schedule(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
    if (!this.running) return;

    let deadline = Math.min(this.retryAt, this.connection?.deadline ?? Infinity);
    for (const pending of this.pending.values()) deadline = Math.min(deadline, pending.deadline);
    if (deadline !== Infinity) {
      this.timer = setTimeout(() => this.tick(), Math.ceil(deadline - performance.now()));
    }
  }

  private tick(): void {
    const now = performance.now();
    const connection = this.connection;
    if (connection && connection.deadline <= now) {
      this.close(connection);
      connection.socket?.destroy();
    }
    for (const [request, pending] of this.pending) {
      if (pending.deadline <= now) {
        this.pending.delete(request);
        pending.resolve(false);
      }
    }
    if (!this.connection && this.retryAt <= now) this.connect();
    this.schedule();
  }
}
