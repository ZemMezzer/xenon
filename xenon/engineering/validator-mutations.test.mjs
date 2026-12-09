import test from "node:test";
import assert from "node:assert/strict";
import { experiments, runExperiment } from "./validator-mutations.mjs";

const required = ["A", "B", "C", "D", "F", "G", "H", "I", "K", "L"];
assert.deepEqual(Object.keys(experiments), required);
for (const id of required) {
  test("adversarial validator experiment " + id, () => runExperiment(id));
}
