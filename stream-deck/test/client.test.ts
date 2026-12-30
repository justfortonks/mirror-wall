import assert from "node:assert/strict";
import { once } from "node:events";
import { mkdtemp, rm, writeFile } from "node:fs/promises";
import { createServer, type AddressInfo, type Socket } from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createInterface } from "node:readline";
import { describe, test, type TestContext } from "node:test";
import { setTimeout as delay } from "node:timers/promises";
import { MirrorWallClient, type MirrorWallState } from "../src/client.ts";

const sceneId = "3cc08cb2-5bc4-48cc-ac4c-33bc15f55b6c";
const unknownId = "99999999-9999-9999-9999-999999999999";
const token = "ab".repeat(32);
const state: MirrorWallState = {
  scenes: [{ id: sceneId, name: "Démo" }],
  current: sceneId,
  stageOpen: true,
};
const slot = { id: 1, name: "Desk phone", showing: true, recording: false, problem: false };

const line = (value: object) => JSON.stringify(value) + "\n";
const stateLine = (next = state) => line({ type: "state", protocol: 1, ...next });

async function until(predicate: () => boolean, timeout = 4000): Promise<void> {
  const deadline = performance.now() + timeout;
  while (!predicate()) {
    assert.ok(performance.now() < deadline, "Condition did not become true");
    await delay(10);
  }
}

async function fixture(t: TestContext) {
  const dir = await mkdtemp(join(tmpdir(), "mirror-wall-deck-"));
  const path = join(dir, "stream-deck.json");
  const client = new MirrorWallClient(path);
  t.after(async () => {
    client.stop();
    await rm(dir, { recursive: true, force: true });
  });

  async function server(options: {
    token?: string;
    hello?: (socket: Socket) => void;
    switch?: (socket: Socket, request: number, scene: string) => void;
    phone?: (socket: Socket, request: number, type: "record" | "screenshot") => void;
    standby?: (socket: Socket, request: number) => void;
  } = {}) {
    const listenToken = options.token ?? token;
    const sockets = new Set<Socket>();
    const received: string[] = [];
    const requests: object[] = [];
    let connections = 0;
    const service = createServer((socket) => {
      connections++;
      sockets.add(socket);
      socket.on("close", () => sockets.delete(socket));
      socket.on("error", () => socket.destroy());
      const input = createInterface({ input: socket });
      input.on("line", (text) => {
        const message = JSON.parse(text);
        if (message.type === "hello") {
          assert.equal(message.protocol, 1);
          if (message.token !== listenToken) {
            socket.end(line({ type: "error", error: "unauthorized" }));
          } else if (options.hello) {
            options.hello(socket);
          } else {
            socket.write(stateLine());
          }
          return;
        }
        requests.push(message);
        if (message.type === "switch") {
          received.push(message.scene);
          if (options.switch) {
            options.switch(socket, message.request, message.scene);
          } else {
            const ok = message.scene.toLowerCase() === sceneId;
            socket.write(line({ type: "result", request: message.request, ok, ...(ok ? {} : { error: "unknown-scene" }) }));
          }
        } else if (message.type === "record" || message.type === "screenshot") {
          options.phone?.(socket, message.request, message.type);
        } else if (message.type === "standby") {
          options.standby?.(socket, message.request);
        }
      });
    });
    service.listen(0, "127.0.0.1");
    await once(service, "listening");
    const port = (service.address() as AddressInfo).port;
    const close = async () => {
      if (!service.listening) return;
      for (const socket of sockets) socket.destroy();
      await new Promise<void>((resolve, reject) => service.close((error) => error ? reject(error) : resolve()));
    };
    t.after(close);
    return {
      port, sockets, received, requests, close,
      get connections() { return connections; },
      publish: (publishedToken = listenToken) =>
        writeFile(path, JSON.stringify({ protocol: 1, port, token: publishedToken })),
    };
  }
  return { client, path, server };
}

describe("MirrorWallClient", { concurrency: true }, () => {
  test("connects, keeps the latest state, and emits changes", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server();
    await service.publish();
    client.start();
    await once(client, "change");
    assert.equal(client.status, "connected");
    assert.deepEqual(client.state, state);

    const updated = { ...state, scenes: [{ id: sceneId, name: "Renamed" }], stageOpen: false };
    const changed = once(client, "change");
    for (const socket of service.sockets) socket.write(stateLine(updated));
    await changed;
    assert.deepEqual(client.state, updated);
  });

  test("rereads discovery after a restart with a new port and token", async (t) => {
    const { client, server } = await fixture(t);
    const first = await server();
    await first.publish();
    client.start();
    await once(client, "change");

    const next = await server({ token: "ef".repeat(32) });
    assert.notEqual(first.port, next.port);
    await first.close();
    await until(() => client.status === "disconnected");
    assert.equal(client.state, undefined);
    await next.publish();
    await until(() => client.status === "connected");
    assert.equal(next.connections, 1);
    assert.deepEqual(client.state, state);
  });

  test("reconnects on a press immediately after stop and start", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server();
    await service.publish();
    client.start();
    await once(client, "change");

    client.stop();
    client.start();
    assert.equal(await client.switchScene(sceneId), true);
    assert.equal(service.connections, 2);
  });

  test("handles missing, malformed, stale, and unauthorized discovery", async (t) => {
    const { client, path, server } = await fixture(t);
    client.start();
    assert.equal(await client.switchScene(sceneId), false);

    const service = await server();
    for (const raw of ["{", "null", '{"protocol":1,"port":"12"}']) {
      await writeFile(path, raw);
      assert.equal(await client.switchScene(sceneId), false);
    }
    assert.equal(service.connections, 0);

    await service.publish("cd".repeat(32));
    assert.equal(await client.switchScene(sceneId), false);
    assert.equal(service.connections, 1);
    assert.equal(client.status, "disconnected");

    await service.publish();
    await service.close();
    assert.equal(await client.switchScene(sceneId), false);
    assert.equal(client.state, undefined);
  });

  test("reports a protocol refusal as an update and recovers on retry", async (t) => {
    const { client, server } = await fixture(t);
    const old = await server({
      hello: (socket) => socket.end(line({ type: "error", error: "unsupported-protocol", protocol: 2 })),
    });
    await old.publish();
    client.start();
    await once(client, "change");
    assert.equal(client.status, "update");
    assert.equal(client.state, undefined);

    const next = await server();
    await next.publish();
    await until(() => client.status === "connected");
    assert.deepEqual(client.state, state);
  });

  test("ignores garbage, validates state, and reads split UTF-8 and combined lines", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server({
      hello: (socket) => {
        socket.write("not json\n[]\n" +
          line({ type: "state", protocol: 2, ...state }) +
          line({ type: "state", protocol: 1, ...state, stageOpen: "true" }) +
          line({ type: "state", protocol: 1, ...state, current: sceneId + "\n" }) +
          line({ type: "state", protocol: 1, ...state, scenes: [{ id: sceneId, name: 42 }] }) +
          line({ type: "state", protocol: 1, ...state, scenes: [...state.scenes, ...state.scenes] }));
        const utf8 = Buffer.from(stateLine());
        const split = utf8.indexOf(0xc3) + 1;
        socket.write(utf8.subarray(0, split));
        void delay(15).then(() => socket.write(Buffer.concat([
          utf8.subarray(split),
          Buffer.from(line({ type: "future" })),
          Buffer.from(stateLine({ ...state, current: null })),
        ])));
      },
    });
    await service.publish();
    const changes: (MirrorWallState | undefined)[] = [];
    client.on("change", () => changes.push(client.state));
    client.start();
    await until(() => changes.length >= 2);
    assert.deepEqual(changes, [state, { ...state, current: null }]);
  });

  test("disconnects when a line grows beyond 1 MB", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server();
    await service.publish();
    client.start();
    await once(client, "change");

    const frame = Buffer.from(line({ type: "future", padding: "" }));
    const max = Buffer.concat([
      frame.subarray(0, -3),
      Buffer.alloc(1024 * 1024 - frame.length + 1, "a"),
      frame.subarray(-3),
    ]);
    assert.equal(max.length, 1024 * 1024 + 1);
    const [socket] = service.sockets;
    const changed = once(client, "change");
    socket.write(Buffer.concat([max, Buffer.from(stateLine({ ...state, current: null }))]));
    await changed;
    assert.equal(client.status, "connected");
    assert.equal(client.state?.current, null);

    const disconnected = once(client, "change");
    socket.write(Buffer.alloc(600 * 1024, "a"));
    socket.write(Buffer.alloc(425 * 1024, "a"));
    await disconnected;
    assert.equal(client.status, "disconnected");
  });

  test("accepts complete slot lists and ignores a state with malformed slots", async (t) => {
    const { client, server } = await fixture(t);
    const next = { ...state, slots: [slot, { ...slot, id: 2, showing: false, recording: true, problem: true }] };
    const empty = { ...state, slots: [] };
    const service = await server({
      hello: (socket) => socket.write(stateLine(next) + [
        null, {}, [null], [[1]], [{ ...slot, id: "1" }], [{ ...slot, id: 1.5 }],
        [{ ...slot, id: Number.MAX_SAFE_INTEGER + 1 }], [slot, { ...slot, name: "Duplicate" }],
        [{ ...slot, name: 1 }], [{ ...slot, showing: "true" }], [{ ...slot, recording: 0 }],
        [{ ...slot, problem: undefined }],
      ].map((slots) => line({ type: "state", protocol: 1, ...state, slots })).join("") + stateLine(empty)),
    });
    await service.publish();
    const changes: (MirrorWallState | undefined)[] = [];
    client.on("change", () => changes.push(client.state));
    client.start();
    await until(() => client.state?.slots?.length === 0);
    assert.deepEqual(changes, [next, empty]);
  });

  test("accepts boolean standby updates and rejects state with malformed standby", async (t) => {
    const { client, server } = await fixture(t);
    const off = { ...state, standby: false };
    const on = { ...state, standby: true, slots: [slot] };
    const service = await server({
      hello: (socket) => socket.write(stateLine(off) +
        [null, 0, "false", {}].map((standby) => line({ type: "state", protocol: 1, ...state, standby })).join("") +
        stateLine(on)),
    });
    await service.publish();
    const changes: (MirrorWallState | undefined)[] = [];
    client.on("change", () => changes.push(client.state));
    client.start();
    await until(() => client.state?.standby === true);
    assert.deepEqual(changes, [off, on]);
  });

  test("sends explicit standby commands without slots and handles failed results", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server({
      hello: (socket) => socket.write(stateLine({ ...state, standby: false })),
      standby: (socket, request) => socket.write(line(request === 1
        ? { type: "result", request, ok: true }
        : { type: "result", request, ok: false, error: "failed" })),
    });
    await service.publish();
    client.start();
    assert.equal(await client.standby(true), true);
    assert.equal(await client.standby(false), false);
    assert.deepEqual(service.requests, [
      { type: "standby", request: 1, on: true },
      { type: "standby", request: 2, on: false },
    ]);
  });

  test("does not send standby to an older app that supports phone commands", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server({
      hello: (socket) => socket.write(stateLine({ ...state, slots: [slot] })),
      phone: (socket, request) => socket.write(line({ type: "result", request, ok: true })),
    });
    await service.publish();
    client.start();
    assert.equal(await client.standby(true), false);
    assert.equal(await client.record(1, true), true);
    assert.deepEqual(service.requests, [{ type: "record", request: 1, slot: 1, on: true }]);
  });

  test("sends explicit phone commands and matches results with known or new errors", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server({
      hello: (socket) => socket.write(stateLine({ ...state, slots: [slot] })),
      phone: (socket, request) => {
        const error = [undefined, undefined, "unknown-slot", "no-picture", "failed", "future-error", "failed"][request - 1];
        const result = line({ type: "result", request, ok: error === undefined || request === 7, error });
        if (request === 1) void delay(25).then(() => socket.write(result));
        else socket.write(result);
      },
    });
    await service.publish();
    client.start();
    assert.deepEqual(await Promise.all([
      client.record(null, true), client.screenshot(1), client.record(9, false),
      client.screenshot(null), client.screenshot(1), client.screenshot(1), client.screenshot(1),
    ]), [true, true, false, false, false, false, false]);
    assert.deepEqual(service.requests, [
      { type: "record", request: 1, slot: null, on: true },
      { type: "screenshot", request: 2, slot: 1 },
      { type: "record", request: 3, slot: 9, on: false },
      { type: "screenshot", request: 4, slot: null },
      { type: "screenshot", request: 5, slot: 1 },
      { type: "screenshot", request: 6, slot: 1 },
      { type: "screenshot", request: 7, slot: 1 },
    ]);
    assert.equal(await client.record(1.5, true), false);
    assert.equal(await client.screenshot(NaN), false);
    assert.equal(service.requests.length, 7);
  });

  test("only sends switches to an older app without slots", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server();
    await service.publish();
    client.start();
    assert.deepEqual(await Promise.all([
      client.record(1, true), client.screenshot(null), client.switchScene(sceneId),
    ]), [false, false, true]);
    assert.equal(await client.record(null, false), false);
    assert.equal(await client.screenshot(1), false);
    assert.deepEqual(service.requests, [{ type: "switch", request: 1, scene: sceneId }]);
    assert.equal(client.status, "connected");
  });

  test("gives screenshots longer than records on the same connection", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server({
      hello: (socket) => socket.write(stateLine({ ...state, slots: [slot] })),
      phone: (socket, request, type) => {
        if (type === "screenshot" && request === 2) {
          void delay(3200).then(() => socket.write(line({ type: "result", request, ok: true })));
        }
      },
    });
    await service.publish();
    client.start();
    await once(client, "change");
    const started = performance.now();
    const record = client.record(1, true);
    const saved = client.screenshot(1);
    const stalled = client.screenshot(null);
    assert.equal(await record, false);
    const recordTime = performance.now() - started;
    assert.ok(recordTime >= 2900 && recordTime < 5000);
    assert.equal(await saved, true);
    assert.equal(await stalled, false);
    const screenshotTime = performance.now() - started;
    assert.ok(screenshotTime >= 14900 && screenshotTime < 17000);
    assert.equal(client.status, "connected");
  });

  test("matches concurrent switch results and rejects unknown scenes", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server({
      switch: (socket, request, scene) => {
        if (scene.toLowerCase() !== sceneId) {
          socket.write(line({ type: "result", request, ok: false, error: "unknown-scene" }));
        } else {
          void delay(25).then(() => socket.write(line({ type: "result", request, ok: true })));
        }
      },
    });
    await service.publish();
    client.start();
    assert.deepEqual(await Promise.all([
      client.switchScene(sceneId.toUpperCase()), client.switchScene(unknownId),
    ]), [true, false]);
    assert.equal(service.connections, 1);
    assert.equal(await client.switchScene(sceneId + "\n"), false);
    assert.equal(service.received.length, 2);
  });

  test("times out a switch without mistaking a malformed or late reply for success", async (t) => {
    const { client, server } = await fixture(t);
    const service = await server({
      switch: (socket, request) => {
        if (request === 1) {
          socket.write(line({ type: "result", request, ok: "true" }));
        } else {
          socket.write(line({ type: "result", request: 1, ok: true }) +
            line({ type: "result", request, ok: false, error: "unknown-scene" }));
        }
      },
    });
    await service.publish();
    client.start();
    await once(client, "change");
    const started = performance.now();
    assert.equal(await client.switchScene(sceneId), false);
    assert.ok(performance.now() - started >= 2900);
    assert.equal(client.status, "connected");
    assert.equal(await client.switchScene(unknownId), false);
  });

  test("wraps request IDs to zero at the protocol limit", async (t) => {
    const { client, server } = await fixture(t);
    const requests: number[] = [];
    const service = await server({
      switch: (socket, request) => {
        requests.push(request);
        socket.write(line({ type: "result", request, ok: true }));
      },
    });
    await service.publish();
    client.start();
    client["request"] = 2147483646;
    assert.equal(await client.switchScene(sceneId), true);
    assert.equal(await client.switchScene(sceneId), true);
    assert.deepEqual(requests, [2147483647, 0]);
  });

  test("tries immediately while disconnected and only sends the current press", async (t) => {
    const { client, server } = await fixture(t);
    client.start();
    assert.equal(await client.switchScene(unknownId), false);
    const service = await server();
    await service.publish();
    assert.equal(await client.switchScene(sceneId), true);
    assert.deepEqual(service.received, [sceneId]);
  });

  test("resolves false on disconnect and never replays a sent switch", async (t) => {
    const { client, server } = await fixture(t);
    const first = await server({ switch: (socket) => socket.destroy() });
    await first.publish();
    client.start();
    await once(client, "change");

    const next = await server();
    await next.publish();
    assert.equal(await client.switchScene(sceneId), false);
    assert.deepEqual(first.received, [sceneId]);
    await until(() => client.status === "connected");
    assert.equal(next.received.length, 0);
    assert.equal(await client.switchScene(sceneId), true);
    assert.deepEqual(next.received, [sceneId]);
  });

  test("shares a single hello deadline and drops presses when hello stalls", async (t) => {
    const { client, server } = await fixture(t);
    const silent = await server({ hello: () => {} });
    await silent.publish();
    client.start();
    const started = performance.now();
    assert.deepEqual(await Promise.all([
      client.switchScene(sceneId), client.switchScene(sceneId),
    ]), [false, false]);
    assert.ok(performance.now() - started >= 2900);
    assert.equal(silent.connections, 1);
    assert.deepEqual(silent.received, []);

    const next = await server();
    await next.publish();
    await until(() => client.status === "connected");
    assert.deepEqual(next.received, []);
  });
});
