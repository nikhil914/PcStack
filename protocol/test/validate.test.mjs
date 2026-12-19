import assert from "node:assert/strict";
import { describe, it } from "node:test";
import { compile, createAjv, readJson } from "./load-ajv.mjs";

const ajv = createAjv();

const cases = [
  ["https://deskpanel.local/schemas/layout.schema.json", "examples/layout.default.json"],
  ["https://deskpanel.local/schemas/pairing.schema.json#/$defs/qrPayload", "examples/pairing.qr.json"],
  ["https://deskpanel.local/schemas/pairing.schema.json#/$defs/pairStartRequest", "examples/pairing.start-request.json"],
  ["https://deskpanel.local/schemas/pairing.schema.json#/$defs/pairStartResponse", "examples/pairing.start-response.json"],
  ["https://deskpanel.local/schemas/subscription.schema.json", "examples/subscription.home.json"],
  ["https://deskpanel.local/schemas/telemetry.schema.json#/$defs/telemetryFrame", "examples/telemetry.frame.json"],
  ["https://deskpanel.local/schemas/telemetry.schema.json#/$defs/processFrame", "examples/processes.cpu.json"],
  ["https://deskpanel.local/schemas/action.schema.json", "examples/action.media.json"],
  ["https://deskpanel.local/schemas/webhook.schema.json", "examples/webhook.tile.json"],
  ["https://deskpanel.local/schemas/hook.schema.json#/$defs/approvalPrompt", "examples/hook.prompt.json"],
  ["https://deskpanel.local/schemas/websocket.schema.json#/$defs/clientHello", "examples/websocket.hello.json"]
];

describe("protocol examples", () => {
  for (const [schemaId, example] of cases) {
    it(`accepts ${example}`, () => {
      const validate = compile(ajv, schemaId);
      const data = readJson(example);
      const ok = validate(data);
      assert.equal(ok, true, JSON.stringify(validate.errors, null, 2));
    });
  }
});

describe("protocol rejections", () => {
  it("rejects an action that tries to inject a command", () => {
    const validate = compile(ajv, "https://deskpanel.local/schemas/action.schema.json");
    assert.equal(validate(readJson("fixtures/invalid/action.with-command.json")), false);
  });

  it("rejects a pairing QR that smuggles a bearer token", () => {
    const validate = compile(ajv, "https://deskpanel.local/schemas/pairing.schema.json#/$defs/qrPayload");
    assert.equal(validate(readJson("fixtures/invalid/pairing.qr-with-token.json")), false);
  });

  it("rejects a subscription with unknown fields", () => {
    const validate = compile(ajv, "https://deskpanel.local/schemas/subscription.schema.json");
    assert.equal(validate(readJson("fixtures/invalid/subscription.unknown-field.json")), false);
  });
});

describe("openapi document", () => {
  it("declares loopback and LAN servers plus fail-open hooks", () => {
    const doc = readJson("openapi/agent.openapi.json");
    assert.equal(doc.openapi, "3.1.0");
    assert.equal(doc.servers[0].url, "http://127.0.0.1:8765");
    assert.match(doc.servers[1].url, /8766/);
    assert.ok(doc.paths["/api/v1/hooks/{source}"]);
    assert.ok(doc.paths["/api/v1/ws"]);
    assert.ok(doc.paths["/api/v1/app/apk"]);
  });
});
