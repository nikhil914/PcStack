import { readFileSync, readdirSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import Ajv2020 from "ajv/dist/2020.js";
import addFormats from "ajv-formats";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");

export function protocolRoot() {
  return root;
}

export function readJson(relativePath) {
  return JSON.parse(readFileSync(join(root, relativePath), "utf8"));
}

export function createAjv() {
  const ajv = new Ajv2020({
    allErrors: true,
    strict: true,
    validateSchema: true
  });
  addFormats(ajv);

  const schemaDir = join(root, "schemas");
  for (const file of readdirSync(schemaDir).filter((name) => name.endsWith(".json"))) {
    const schema = JSON.parse(readFileSync(join(schemaDir, file), "utf8"));
    ajv.addSchema(schema);
  }

  return ajv;
}

export function compile(ajv, schemaId) {
  const validate = ajv.getSchema(schemaId);
  if (!validate) {
    throw new Error(`Schema not registered: ${schemaId}`);
  }
  return validate;
}
