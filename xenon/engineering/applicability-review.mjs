import { execFileSync } from "node:child_process";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";

// GitHub lists submitted reviews chronologically. A comment does not withdraw
// a decision, while a dismissal or request for changes does.
export function approvalForHead(pull, reviews, permissionFor) {
  if (!/^[a-f0-9]{40}$/.test(pull.head?.sha) || !Number.isSafeInteger(pull.user?.id))
    throw new Error("Missing pull request identity");
  const decisions = new Map();
  for (const review of reviews) {
    if (review.user?.type === "User" && Number.isSafeInteger(review.user.id) &&
        review.user.id !== pull.user.id && ["APPROVED", "CHANGES_REQUESTED", "DISMISSED"].includes(review.state))
      decisions.set(review.user.id, review);
  }
  let approval;
  for (const review of decisions.values()) {
    if (review.state === "DISMISSED" || !["write", "maintain", "admin"].includes(permissionFor(review.user.login))) continue;
    if (review.state === "CHANGES_REQUESTED")
      throw new Error("Coverage exceptions require independent resolution of changes requested by " + review.user.login);
    if (review.commit_id === pull.head.sha) approval = review.user.login;
  }
  if (approval) return approval;
  throw new Error("Coverage exceptions require independent maintainer approval on the current PR head");
}

export function checkPull(repository, number, expectedHead, api) {
  if (!/^[\w.-]+\/[\w.-]+$/.test(repository) || !/^[1-9]\d*$/.test(number))
    throw new Error("Invalid repository or pull request number");
  const path = "repos/" + repository;
  const pullPath = path + "/pulls/" + number;
  const pull = api(pullPath);
  if (pull.head.sha !== expectedHead) throw new Error("Pull request head changed");
  const reviews = api(pullPath + "/reviews?per_page=100", true).flat();
  return approvalForHead(pull, reviews, login => api(path + "/collaborators/" + encodeURIComponent(login) + "/permission").permission);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const api = (path, paged) => JSON.parse(execFileSync("gh", ["api", ...(paged ? ["--paginate", "--slurp"] : []), path],
    { encoding: "utf8", windowsHide: true, maxBuffer: 32 * 1024 * 1024 }));
  try {
    console.log("Current-head exception review approved by", checkPull(...process.argv.slice(2), api));
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  }
}
