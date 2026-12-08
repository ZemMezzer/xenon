import assert from "node:assert/strict";
import test from "node:test";
import { approvalForHead, checkPull } from "./applicability-review.mjs";

const head = "a".repeat(40);
const pull = { head: { sha: head }, user: { id: 1 } };
const review = { user: { type: "User", id: 2, login: "reviewer" }, state: "APPROVED", commit_id: head };

test("exceptions require another human with write access approving the current change", () => {
  for (const invalid of [[], [{ ...review, user: { ...review.user, id: 1 } }],
    [{ ...review, user: { ...review.user, type: "Bot" } }], [{ ...review, commit_id: "b".repeat(40) }],
    [review, { ...review, state: "CHANGES_REQUESTED" }], [review, { ...review, state: "DISMISSED" }]])
    assert.throws(() => approvalForHead(pull, invalid, () => "write"), /require independent/);
  assert.throws(() => approvalForHead(pull, [review], () => "read"), /require independent/);
  assert.equal(approvalForHead(pull, [review, { ...review, state: "COMMENTED" }], () => "write"), "reviewer");
});

test("review lookup checks the live pull head and reads all review pages and collaborator permissions", () => {
  const prefix = "repos/example/language";
  const api = (path, paged) => {
    if (path === prefix + "/pulls/7") return pull;
    if (path === prefix + "/pulls/7/reviews?per_page=100" && paged) return [[], [review]];
    if (path === prefix + "/collaborators/reviewer/permission") return { permission: "admin" };
    assert.fail(path);
  };
  assert.equal(checkPull("example/language", "7", head, api), "reviewer");
  assert.throws(() => checkPull("example/language", "7", "b".repeat(40), api), /head changed/);
  assert.throws(() => checkPull("example/language", "7", head, () => { throw new Error("API unavailable"); }), /API unavailable/);
});

test("one maintainer's approval cannot override another maintainer's unresolved review", () => {
  const objection = { ...review, user: { id: 3, login: "other", type: "User" }, state: "CHANGES_REQUESTED" };
  for (const reviews of [[review, objection], [objection, review]])
    assert.throws(() => approvalForHead(pull, reviews, () => "write"), /changes requested by other/);
  for (const state of ["APPROVED", "DISMISSED"])
    assert.ok(approvalForHead(pull, [review, objection, { ...objection, state }], () => "write"));
  assert.equal(approvalForHead(pull, [review, objection], login => login === "other" ? "read" : "write"), "reviewer");
});
