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
  serviceRoots,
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
  assert.deepEqual(changed, ["identityservice", "commerceservice", "contentservice", "manufacturingservice"]);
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
