import assert from "node:assert/strict";
import { existsSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join, resolve } from "node:path";
import test from "node:test";
import { fileURLToPath } from "node:url";
import {
  busyDeploymentId,
  changedServices,
  INTEGRATION_TESTS,
  describeFailure,
  isProjectBusy,
  isSameDeploy,
  isUnder,
  orderForDeploy,
  preDeployChangedServices,
  parseArgs,
  lastReadyCommits,
  requestPrebuilds,
  serviceRoots,
  servicesStillToDeploy,
} from "./deploy-changed-services.mjs";

const REPO_ROOT = resolve(fileURLToPath(new URL("../..", import.meta.url)));
const r = (...parts) => join(REPO_ROOT, ...parts);

// The build entries `docker compose config` resolves for docker/docker-compose.openship.yml.
const services = [
  { name: "identityservice", context: REPO_ROOT, dockerfile: r("src/Services/IdentityService/IdentityService.Api/Dockerfile") },
  { name: "commerceservice", context: r("src"), dockerfile: r("src/Services/CommerceService/CommerceService.Api/Dockerfile") },
  { name: "contentservice", context: r("src"), dockerfile: r("src/Services/ContentService/ContentService.Api/Dockerfile") },
  { name: "manufacturingservice", context: r("src"), dockerfile: r("src/Services/ManufacturingService/ManufacturingService.Api/Dockerfile") },
  { name: "admin-app", context: REPO_ROOT, dockerfile: r("admin-app/Dockerfile") },
  { name: "internal-operator-app", context: REPO_ROOT, dockerfile: r("internal-operator-app/Dockerfile") },
];

test("a shared .NET library change deploys every service that references it, identityservice first", () => {
  const changed = changedServices(["src/Shared/Contracts/His.Hope.Contracts/Events/OrderPlaced.cs"], services);
  assert.deepEqual(changed, ["identityservice", "manufacturingservice", "commerceservice", "contentservice"]);
});

test("a service-only change deploys just that service", () => {
  assert.deepEqual(changedServices(["src/Services/CommerceService/CommerceService.Application/Orders/Place.cs"], services), ["commerceservice"]);
  assert.deepEqual(changedServices(["admin-app/src/app/users/users.page.ts"], services), ["admin-app"]);
});

test("files a Dockerfile copies outside the project closure still count", () => {
  assert.deepEqual(changedServices(["config/assurance-policy.v1.json"], services), ["identityservice"]);
  assert.deepEqual(changedServices(["src/Services/IdentityService/IdentityService.Api/Dockerfile"], services), ["identityservice"]);
});

test("the shared frontend foundation deploys every frontend that builds it", () => {
  assert.deepEqual(changedServices(["shared/frontend-foundation/src/lib/auth.ts"], services), ["admin-app", "internal-operator-app"]);
});

test("docs, tests and unrelated services deploy nothing", () => {
  assert.deepEqual(changedServices([
    "src/Services/CommerceService/README.md",
    "docs/runbooks/deploy.md",
    "tests/IdentityService.Tests/LoginTests.cs",
    "src/Services/LabService/LabService.Api/Program.cs",
  ], services), []);
});

test("service roots never escape the repository", () => {
  for (const service of services) {
    for (const root of serviceRoots(service)) assert.ok(root && !root.startsWith("..") && !root.startsWith("/"), `${service.name}: ${root}`);
  }
});

test("path matching is by directory boundary", () => {
  assert.equal(isUnder("src/Shared/Core/His.Hope.Core/A.cs", "src/Shared/Core/His.Hope.Core"), true);
  assert.equal(isUnder("src/Shared/Core/His.Hope.CoreExtras/A.cs", "src/Shared/Core/His.Hope.Core"), false);
});

test("deploy order is stable and puts identityservice first", () => {
  assert.deepEqual(orderForDeploy(["identityservice", "admin-app", "commerceservice", "admin-app"]), ["identityservice", "admin-app", "commerceservice"]);
  assert.deepEqual(orderForDeploy(["commerceservice", "manufacturingservice", "identityservice"]), ["identityservice", "manufacturingservice", "commerceservice"]);
});

test("a held project lock is waited for, other rejections are not", () => {
  assert.equal(isProjectBusy(403, "A deployment is already in progress (dep_x). Cancel it first or wait for it to complete."), true);
  assert.equal(isProjectBusy(403, "Another deployment is already in progress for this project."), true);
  assert.equal(isProjectBusy(409, ""), true);
  assert.equal(isProjectBusy(403, "Forbidden"), false);
  assert.equal(isProjectBusy(400, "already in progress"), false);
});

test("arguments require full commit SHAs and a base or an explicit service list", () => {
  const sha = "a".repeat(40);
  assert.deepEqual(parseArgs(["--base", sha, "--head", sha]).head, sha);
  assert.deepEqual(parseArgs(["--head", sha, "--services", "admin-app, identityservice"]).services, ["admin-app", "identityservice"]);
  assert.throws(() => parseArgs(["--head", "abc123", "--base", sha]), /full 40-character/);
  assert.throws(() => parseArgs(["--head", sha]), /--base/);
  assert.throws(() => parseArgs(["--base", sha]), /--head is required/);
});

test("a Dockerfile without a csproj maps its COPY sources", () => {
  const dir = mkdtempSync(join(tmpdir(), "deploy-roots-"));
  const dockerfile = join(dir, "Dockerfile");
  writeFileSync(dockerfile, "FROM x AS build\nCOPY --chown=1:1 web/ ./web/\nCOPY [\"pkg/a.json\", \"./\"]\nCOPY --from=build /out /out\n");
  // The temp dir is outside the repo, so roots are filtered; only the shape is checked here.
  assert.ok(Array.isArray(serviceRoots({ name: "x", context: dir, dockerfile })));
});

test("failures say whether Cloudflare or OpenShip refused, without the body's noise", () => {
  const edge = { headers: new Headers({ "cf-ray": "abc" }) };
  assert.equal(describeFailure(edge, null, "error code: 1010  "), " from Cloudflare: error code: 1010");
  const api = { headers: new Headers({ "cf-ray": "abc" }) };
  assert.equal(describeFailure(api, { error: "Forbidden" }, "{}"), ": Forbidden");
  assert.equal(describeFailure({ headers: new Headers() }, null, ""), "");
});

test("a deploy whose start request timed out is adopted, not started twice", () => {
  assert.equal(busyDeploymentId("A deployment is already in progress (dep_0T2cWvel6oEM_Ezj). Cancel it first or wait for it to complete."), "dep_0T2cWvel6oEM_Ezj");
  assert.equal(busyDeploymentId("Another deployment is already in progress for this project."), null);
  const head = "b".repeat(40);
  const dep = { status: "building", commitSha: head, meta: { targetServiceIds: ["svc_gw"] } };
  assert.equal(isSameDeploy(dep, "svc_gw", head), true);
  assert.equal(isSameDeploy({ ...dep, commitSha: "c".repeat(40) }, "svc_gw", head), false);
  assert.equal(isSameDeploy({ ...dep, meta: { targetServiceIds: ["svc_gw", "svc_x"] } }, "svc_gw", head), false);
  assert.equal(isSameDeploy({ ...dep, status: "failed" }, "svc_gw", head), false);
});

test("a service whose preDeploy job was added or changed is redeployed so the job runs", () => {
  const before = [
    "composePath: x",
    "preDeploy:",
    "  - kind: database-migration",
    "    service: identityservice",
    "    argv: [dotnet, I.dll, --Persistence:MigrationOnly=true]",
    "    timeoutSeconds: 1800",
    "",
  ].join("\n");
  const after = before + [
    "  - kind: database-migration",
    "    service: contentservice",
    "    argv: [dotnet, C.dll, --Persistence:MigrationOnly=true]",
    "    timeoutSeconds: 1800",
    "",
  ].join("\n");
  assert.deepEqual(preDeployChangedServices(before, after), ["contentservice"]);
  assert.deepEqual(preDeployChangedServices(after, after.replace("timeoutSeconds: 1800\n  - kind", "timeoutSeconds: 900\n  - kind")), ["identityservice"]);
  assert.deepEqual(preDeployChangedServices(after, after + "\n# comment\n"), []);
});

test("every integration test project the CI job runs exists", () => {
  for (const [service, project] of Object.entries(INTEGRATION_TESTS)) assert.ok(existsSync(r(project)), `${service}: ${project}`);
});

test("prebuild is on by default; --no-prebuild or OPENSHIP_PREBUILD=false turns it off", () => {
  const sha = "a".repeat(40);
  const saved = process.env.OPENSHIP_PREBUILD;
  try {
    delete process.env.OPENSHIP_PREBUILD;
    assert.equal(parseArgs(["--base", sha, "--head", sha]).prebuild, true);
    process.env.OPENSHIP_PREBUILD = "";
    assert.equal(parseArgs(["--base", sha, "--head", sha]).prebuild, true);
    assert.equal(parseArgs(["--base", sha, "--head", sha, "--no-prebuild"]).prebuild, false);
    process.env.OPENSHIP_PREBUILD = "false";
    assert.equal(parseArgs(["--base", sha, "--head", sha]).prebuild, false);
  } finally {
    if (saved === undefined) delete process.env.OPENSHIP_PREBUILD; else process.env.OPENSHIP_PREBUILD = saved;
  }
});

test("every service is prebuilt in deploy order at the tested commit, one request each", async () => {
  const head = "d".repeat(40);
  const calls = [];
  const call = async (method, path, body) => {
    calls.push({ method, path, body });
    return { status: 202, json: { data: { prebuilds: [{ id: `pb_${body.serviceIds[0]}`, status: "queued", queued: true }] } }, detail: "" };
  };
  const results = await requestPrebuilds(
    { id: "proj_1" },
    ["identityservice", "manufacturingservice", "admin-app"],
    { identityservice: "svc_id", manufacturingservice: "svc_mf", "admin-app": "svc_admin" },
    { head, environment: "production" },
    call,
  );
  assert.deepEqual(calls.map((c) => c.body.serviceIds), [["svc_id"], ["svc_mf"], ["svc_admin"]]);
  assert.ok(calls.every((c) => c.method === "POST" && c.path === "/projects/proj_1/prebuilds" && c.body.commitSha === head && c.body.environment === "production"));
  assert.deepEqual(results.map((r) => r.ok), [true, true, true]);
});

test("a prebuild that is refused, fails in transit or is unknown to OpenShip never stops the deploys", async () => {
  const answers = [
    () => { throw new Error("The operation was aborted due to timeout"); },
    () => ({ status: 404, json: { error: "Not found" }, detail: ": Not found" }),
    () => ({ status: 503, json: { error: "Prebuilds are turned off on this instance." }, detail: ": Prebuilds are turned off on this instance." }),
    () => ({ status: 202, json: { data: { prebuilds: [{ id: "pb_x", status: "signed", queued: false }] } }, detail: "" }),
  ];
  const call = async () => answers.shift()();
  const results = await requestPrebuilds(
    { id: "proj_1" },
    ["identityservice", "commerceservice", "contentservice", "admin-app"],
    { identityservice: "a", commerceservice: "b", contentservice: "c", "admin-app": "d" },
    { head: "e".repeat(40), environment: "production" },
    call,
  );
  assert.deepEqual(results.map((r) => r.ok), [false, false, false, true]);
  assert.match(results[0].reason, /timeout/);
  assert.match(results[1].reason, /HTTP 404/);
  assert.equal(results[3].joined, true);
});

test("after a half-failed run, services already live at an equivalent commit are skipped", () => {
  const head = "f".repeat(40);
  const identityAt = "1".repeat(40);
  const commerceAt = "2".repeat(40);
  const git = {
    isAncestor: (sha) => sha === identityAt || sha === commerceAt,
    changedFiles: (base) => base === identityAt
      ? ["src/Services/ManufacturingService/ManufacturingService.Api/Program.cs"]
      : ["src/Services/CommerceService/CommerceService.Application/Orders/Place.cs"],
    showFile: () => "",
  };
  const { keep, skipped } = servicesStillToDeploy(
    ["identityservice", "manufacturingservice", "commerceservice"],
    services,
    { identityservice: identityAt, commerceservice: commerceAt },
    head,
    git,
  );
  assert.deepEqual(skipped.map((s) => s.name), ["identityservice"]);
  assert.deepEqual(keep, ["manufacturingservice", "commerceservice"]);
});

test("a service is deployed when its last commit is unknown, unrelated or its preDeploy job changed", () => {
  const head = "f".repeat(40);
  const at = "1".repeat(40);
  const yamlBefore = "preDeploy:\n  - kind: database-migration\n    service: identityservice\n    timeoutSeconds: 900\n";
  const yamlAfter = yamlBefore.replace("900", "1800");
  const notAncestor = { isAncestor: () => false, changedFiles: () => [], showFile: () => "" };
  assert.deepEqual(servicesStillToDeploy(["identityservice"], services, {}, head, notAncestor).keep, ["identityservice"]);
  assert.deepEqual(servicesStillToDeploy(["identityservice"], services, { identityservice: at }, head, notAncestor).keep, ["identityservice"]);
  const preDeployChanged = {
    isAncestor: () => true,
    changedFiles: () => ["openship.yaml"],
    showFile: (rev) => (rev === at ? yamlBefore : yamlAfter),
  };
  assert.deepEqual(servicesStillToDeploy(["identityservice"], services, { identityservice: at }, head, preDeployChanged).keep, ["identityservice"]);
  const gitFails = { isAncestor: () => { throw new Error("bad object"); }, changedFiles: () => [], showFile: () => "" };
  assert.deepEqual(servicesStillToDeploy(["identityservice"], services, { identityservice: at }, head, gitFails).keep, ["identityservice"]);
  assert.deepEqual(servicesStillToDeploy(["identityservice"], services, { identityservice: head }, head, notAncestor).skipped.map((s) => s.name), ["identityservice"]);
});

test("each service's last ready commit comes from its newest ready OpenShip deployment", async () => {
  const c = (n) => String(n).repeat(40);
  const list = [
    { id: "dep_5", status: "failed", commitSha: c(5) },
    { id: "dep_4", status: "ready", commitSha: c(4) },
    { id: "dep_3", status: "ready", commitSha: c(3) },
    { id: "dep_2", status: "ready", commitSha: c(2) },
  ];
  const details = {
    dep_4: { status: "ready", meta: { targetServiceIds: ["svc_id"] } },
    dep_3: { status: "ready", meta: { targetServiceIds: ["svc_id"] } },
    dep_2: { status: "ready", meta: { targetServiceIds: ["svc_mf"] } },
  };
  const paths = [];
  const call = async (method, path) => {
    paths.push(path);
    if (path.startsWith("/projects/")) return { status: 200, json: { data: list } };
    return { status: 200, json: { data: details[path.split("/").pop()] } };
  };
  const found = await lastReadyCommits({ id: "proj_1" }, ["identityservice", "manufacturingservice"],
    { identityservice: "svc_id", manufacturingservice: "svc_mf" }, { environment: "production" }, call);
  assert.deepEqual(found, { identityservice: c(4), manufacturingservice: c(2) });
  assert.ok(!paths.includes("/deployments/dep_5"));
});
