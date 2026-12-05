#!/usr/bin/env node
// Deploy Micro services changed between two commits to OpenShip, one service at a time,
// at the exact commit CI tested.
//
//   node scripts/openship/deploy-changed-services.mjs --base <sha> --head <sha> [--project micro] [--dry-run]
//   node scripts/openship/deploy-changed-services.mjs --head <sha> --services identityservice,admin-app
//
// Env: OPENSHIP_API_URL (e.g. https://dashboard.example.com/api/proxy), OPENSHIP_TOKEN
// (an API token with deployment:write and deployment:read on the project).
//
// A service is "changed" when a file under one of its source roots changed:
// - .NET services: the directory of every project in the API project's ProjectReference
//   closure, plus its Dockerfile.
// - Other services: every COPY source in its Dockerfile (relative to the build context).
// Each changed service is deployed on its own (a failed multi-service K3s rollout reverts
// all of them); identityservice goes first, since its migrations seed the permissions
// other services' new endpoints check. The first failure stops the run.
//
// Before the first deploy, every selected service is sent to OpenShip's prebuild
// (POST /api/v1/projects/:id/prebuilds): the images are built and signed at the same
// commit while earlier services roll out, and each deployment then reuses its signed
// digest (OpenShip verifies the signature and attestations again) instead of building.
// A prebuild that fails or is unavailable changes nothing: that deployment builds as
// before.
//
// The diff base is the last fully successful deploy job, shared by every service. When a
// run fails half way (identityservice ready, manufacturingservice failed), the next run
// would redeploy identityservice too. So each selected service is checked against its
// own last ready OpenShip deployment: if nothing in its source roots (or its preDeploy
// entry) changed between that commit and --head, it is skipped. When that commit cannot
// be read or is not an ancestor of --head, the service is deployed as before. --no-prebuild, or OPENSHIP_PREBUILD=false (the repo variable in CI), skips the
// step: deploys are then fully sequential again.
import { execFileSync } from "node:child_process";
import { existsSync, readFileSync, readdirSync, statSync } from "node:fs";
import { dirname, join, posix, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";

const REPO_ROOT = resolve(dirname(fileURLToPath(import.meta.url)), "../..");
const TERMINAL_OK = new Set(["ready"]);
const TERMINAL_FAILED = new Set(["failed", "cancelled", "canceled", "rejected", "rolled_back"]);
// identityservice first (it seeds permissions); then manufacturingservice, which consumes Commerce's events:
// a queue binding for a new event type exists only once the consumer runs, and events published before are lost.
const DEPLOY_FIRST = ["identityservice", "manufacturingservice"];
/** Integration test project that must pass before each service deploys (CI job "integration"). */
export const INTEGRATION_TESTS = {
  // identityservice joins once IdentityService.IntegrationTests (864 tests) has run green in CI.
  commerceservice: "tests/Services/CommerceService/CommerceService.Integration.Tests/CommerceService.Integration.Tests.csproj",
  contentservice: "tests/Services/ContentService/ContentService.Integration.Tests/ContentService.Integration.Tests.csproj",
  manufacturingservice: "tests/Services/ManufacturingService/ManufacturingService.Integration.Tests/ManufacturingService.Integration.Tests.csproj",
};
const IGNORED_FILE = /(^|\/)(README|CHANGELOG)[^/]*$|\.md$/iu;

const toPosix = (path) => path.split(sep).join("/");
const repoRelative = (absolute) => toPosix(relative(REPO_ROOT, absolute));

export function parseArgs(argv) {
  const opts = {
    project: "micro", branch: "developer", environment: "production", dryRun: false,
    prebuild: !/^(?:false|0|off|no)$/iu.test(process.env.OPENSHIP_PREBUILD?.trim() ?? ""),
  };
  for (let i = 0; i < argv.length; i++) {
    const arg = argv[i];
    const next = () => {
      const value = argv[++i];
      if (value === undefined) throw new Error(`${arg} needs a value.`);
      return value;
    };
    if (arg === "--base") opts.base = next();
    else if (arg === "--head") opts.head = next();
    else if (arg === "--project") opts.project = next();
    else if (arg === "--branch") opts.branch = next();
    else if (arg === "--services") opts.services = next().split(",").map((s) => s.trim()).filter(Boolean);
    else if (arg === "--compose-json") opts.composeJson = next();
    else if (arg === "--dry-run") opts.dryRun = true;
    else if (arg === "--no-prebuild") opts.prebuild = false;
    else if (arg === "--integration-tests") opts.integrationTests = true;
    else throw new Error(`Unknown argument ${arg}.`);
  }
  for (const key of ["base", "head"]) {
    if (opts[key] !== undefined && !/^[0-9a-f]{40}$/u.test(opts[key])) throw new Error(`--${key} must be a full 40-character commit SHA.`);
  }
  if (!opts.head) throw new Error("--head is required.");
  if (!opts.base && !opts.services) throw new Error("Give --base (diff mode) or --services (explicit mode).");
  return opts;
}

function composePath() {
  const line = readFileSync(join(REPO_ROOT, "openship.yaml"), "utf8").split(/\r?\n/u).find((l) => /^composePath:\s*/u.test(l));
  const value = line?.replace(/^composePath:\s*/u, "").replace(/\s+#.*$/u, "").replace(/^["']|["']$/gu, "").trim();
  if (!value) throw new Error("openship.yaml has no composePath.");
  return resolve(REPO_ROOT, value);
}

export function loadBuildServices(composeJsonPath) {
  const json = composeJsonPath
    ? readFileSync(composeJsonPath, "utf8")
    : execFileSync("docker", ["compose", "-f", composePath(), "config", "--no-interpolate", "--format", "json"], {
      encoding: "utf8", maxBuffer: 64 * 1024 * 1024,
    });
  const services = JSON.parse(json).services ?? {};
  const out = [];
  for (const [name, service] of Object.entries(services)) {
    const build = service?.build;
    if (!build) continue;
    const context = resolve(dirname(composePath()), typeof build === "string" ? build : build.context ?? ".");
    const dockerfile = resolve(context, (typeof build === "object" && build.dockerfile) || "Dockerfile");
    out.push({ name, context, dockerfile });
  }
  return out;
}

function projectReferenceClosure(startCsproj) {
  const seen = new Set();
  const stack = [startCsproj];
  while (stack.length) {
    const csproj = stack.pop();
    if (seen.has(csproj) || !existsSync(csproj)) continue;
    seen.add(csproj);
    const text = readFileSync(csproj, "utf8");
    for (const match of text.matchAll(/ProjectReference\s+Include="([^"]+)"/gu)) {
      stack.push(resolve(dirname(csproj), match[1].replaceAll("\\", "/")));
    }
  }
  return [...seen];
}

function dockerfileCopySources(dockerfile, context) {
  const roots = [];
  for (const raw of readFileSync(dockerfile, "utf8").split(/\r?\n/u)) {
    const line = raw.trim();
    if (!/^COPY\s/iu.test(line) || /--from=/iu.test(line)) continue;
    let args = line.replace(/^COPY\s+/iu, "").replace(/--[a-z-]+=\S+\s+/giu, "");
    let parts;
    if (args.startsWith("[")) {
      try { parts = JSON.parse(args); } catch { continue; }
    } else {
      parts = args.split(/\s+/u);
    }
    for (const source of parts.slice(0, -1)) {
      // Globs (*.csproj) map to their directory; "." means the whole context.
      const literal = source.split("*")[0];
      roots.push(resolve(context, literal || "."));
    }
  }
  return roots;
}

/** Repo-relative source roots for one build service. */
export function serviceRoots(service) {
  const roots = new Set([repoRelative(service.dockerfile)]);
  const dockerDir = dirname(service.dockerfile);
  const apiCsproj = existsSync(dockerDir) && statSync(dockerDir).isDirectory()
    ? readdirSync(dockerDir).find((file) => file.endsWith(".csproj"))
    : undefined;
  if (apiCsproj) {
    for (const csproj of projectReferenceClosure(join(dockerDir, apiCsproj))) {
      roots.add(repoRelative(dirname(csproj)));
      // Items pulled in from outside the project directory (shared protos, content files).
      for (const match of readFileSync(csproj, "utf8").matchAll(/(?:Include|Update)="([^"]*\.\.[^"]*)"/gu)) {
        if (/ProjectReference/u.test(match.input.slice(Math.max(0, match.index - 40), match.index))) continue;
        const literal = match[1].replaceAll("\\", "/").split("*")[0];
        roots.add(repoRelative(resolve(dirname(csproj), literal || ".")));
      }
    }
    // Extra files the Dockerfile copies in (config, protos); a whole-context `COPY . .`
    // adds nothing the publish step compiles beyond the closure above.
    for (const root of dockerfileCopySources(service.dockerfile, service.context)) {
      if (root !== service.context && !root.endsWith(".csproj")) roots.add(repoRelative(root));
    }
  } else {
    for (const root of dockerfileCopySources(service.dockerfile, service.context)) roots.add(repoRelative(root));
  }
  return [...roots].map((root) => root.replace(/\/+$/u, "")).filter((root) => root && !root.startsWith(".."));
}

export function isUnder(file, root) {
  return root === "" || root === "." || file === root || file.startsWith(`${root}/`);
}

/** Changed services in deploy order (DEPLOY_FIRST at the start). */
/** preDeploy entries of openship.yaml, keyed by service: the text of each `- kind:` item. */
export function preDeployEntries(yamlText) {
  const entries = new Map();
  const section = /^preDeploy:\s*$([\s\S]*?)(?=^\S|(?![\s\S]))/mu.exec(yamlText ?? "")?.[1] ?? "";
  for (const item of section.split(/^\s*-\s+(?=kind:)/mu).slice(1)) {
    const service = /^\s*service:\s*(\S+)\s*$/mu.exec(item)?.[1];
    if (service) entries.set(service, [...(entries.get(service) ?? []), item.trim().replace(/\s+/gu, " ")]);
  }
  return entries;
}

/** Services whose preDeploy jobs were added or changed: their next deploy must run them. */
export function preDeployChangedServices(beforeYaml, afterYaml) {
  const before = preDeployEntries(beforeYaml);
  return [...preDeployEntries(afterYaml)].filter(([name, items]) => JSON.stringify(items) !== JSON.stringify(before.get(name))).map(([name]) => name);
}

function gitShow(rev, path) {
  try { return execFileSync("git", ["show", `${rev}:${path}`], { cwd: REPO_ROOT, encoding: "utf8", stdio: ["ignore", "pipe", "ignore"] }); } catch { return ""; }
}

export function changedServices(changedFiles, services) {
  const files = changedFiles.map(toPosix).filter((file) => !IGNORED_FILE.test(posix.basename(file)));
  const changed = services
    .filter((service) => serviceRoots(service).some((root) => files.some((file) => isUnder(file, root))))
    .map((service) => service.name);
  return orderForDeploy(changed);
}

export function orderForDeploy(names) {
  const unique = [...new Set(names)];
  return [...DEPLOY_FIRST.filter((n) => unique.includes(n)), ...unique.filter((n) => !DEPLOY_FIRST.includes(n))];
}

function gitChangedFiles(base, head) {
  return execFileSync("git", ["diff", "--name-only", `${base}...${head}`], { cwd: REPO_ROOT, encoding: "utf8" })
    .split(/\r?\n/u).filter(Boolean);
}

function apiBase() {
  const raw = process.env.OPENSHIP_API_URL?.trim();
  if (!raw) throw new Error("OPENSHIP_API_URL is required.");
  const url = new URL(raw);
  if (!["https:", "http:"].includes(url.protocol) || url.username || url.password) throw new Error("OPENSHIP_API_URL must be a credential-free HTTP(S) URL.");
  return raw.replace(/\/+$/u, "");
}

async function api(method, path, body, timeoutMs = 30_000) {
  const token = process.env.OPENSHIP_TOKEN?.trim();
  if (!token) throw new Error("OPENSHIP_TOKEN is required.");
  const response = await fetch(`${apiBase()}/api/v1${path}`, {
    method,
    // An explicit User-Agent: Cloudflare in front of the dashboard rejects some default
    // client signatures (error 1010) before the request reaches OpenShip.
    headers: {
      Authorization: `Bearer ${token}`,
      Accept: "application/json",
      "User-Agent": "micro-openship-deploy/1",
      ...(body ? { "Content-Type": "application/json" } : {}),
    },
    body: body ? JSON.stringify(body) : undefined,
    signal: AbortSignal.timeout(timeoutMs),
  });
  const text = await response.text();
  let json = null;
  try { json = JSON.parse(text); } catch { /* not JSON, e.g. an edge error page */ }
  return { status: response.status, json, detail: describeFailure(response, json, text) };
}

/** A short, secret-free description of a failed response: who answered and why. */
export function describeFailure(response, json, text) {
  const edge = response.headers.get("cf-ray") && !json ? " from Cloudflare" : "";
  const reason = json?.error?.message ?? json?.error ?? json?.message ?? text.replace(/\s+/gu, " ").trim();
  return `${edge}${reason ? `: ${String(reason).slice(0, 200)}` : ""}`;
}

async function resolveProject(ref) {
  for (let page = 1; page < 50; page++) {
    const { status, json, detail } = await api("GET", `/projects?page=${page}&perPage=100`);
    if (status !== 200 || !Array.isArray(json?.data)) throw new Error(`OpenShip project list failed (HTTP ${status})${detail}.`);
    const match = json.data.filter((p) => p?.id === ref || p?.slug === ref || p?.name === ref);
    if (match.length === 1) return match[0];
    if (match.length > 1) throw new Error(`OpenShip project ${ref} is ambiguous.`);
    if (json.data.length < 100) break;
  }
  throw new Error(`OpenShip project ${ref} was not found.`);
}

async function resolveServiceIds(project) {
  const { status, json, detail } = await api("GET", `/projects/${encodeURIComponent(project.id)}/services`);
  if (status !== 200 || !Array.isArray(json?.services)) throw new Error(`OpenShip service list failed (HTTP ${status})${detail}.`);
  return Object.fromEntries(json.services.filter((s) => typeof s?.name === "string" && typeof s?.id === "string").map((s) => [s.name, s.id]));
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

/** OpenShip allows one deployment per project; a held lock answers 403 "already in progress". */
export function isProjectBusy(status, message) {
  return status === 409 || status === 423 || status === 429 || (status === 403 && /already in progress/iu.test(message));
}

/** The deployment a busy answer names ("already in progress (dep_x)"), if any. */
export function busyDeploymentId(message) {
  return /\((dep_[A-Za-z0-9_-]+)\)/u.exec(message)?.[1] ?? null;
}

/** True for an in-flight deploy of exactly this one service at exactly this commit. */
export function isSameDeploy(dep, serviceId, head) {
  const targets = dep?.meta?.targetServiceIds;
  return (dep?.commitSha ?? dep?.commit_sha) === head && Array.isArray(targets) && targets.length === 1 && targets[0] === serviceId &&
    !TERMINAL_OK.has(dep?.status) && !TERMINAL_FAILED.has(dep?.status);
}

async function adoptInFlight(id, serviceId, head) {
  if (!id) return null;
  try {
    const { status, json } = await api("GET", `/deployments/${encodeURIComponent(id)}`);
    return status === 200 && isSameDeploy(json?.data ?? json, serviceId, head) ? id : null;
  } catch {
    return null;
  }
}

/**
 * Ask OpenShip to build and sign every service ahead of its turn, in deploy order (its
 * build queue is first come, first built). One request per service, so one service that
 * cannot be prebuilt does not stop the others. Never throws: a failed or refused
 * prebuild only means that service's deployment builds its own image, as before.
 */
export async function requestPrebuilds(project, targets, ids, opts, call = api) {
  const results = [];
  for (const name of targets) {
    let outcome;
    try {
      const { status, json, detail } = await call("POST", `/projects/${encodeURIComponent(project.id)}/prebuilds`, {
        commitSha: opts.head, serviceIds: [ids[name]], environment: opts.environment,
      }, 60_000);
      const prebuild = json?.data?.prebuilds?.[0];
      outcome = (status === 202 || status === 200) && prebuild
        ? { name, ok: true, id: prebuild.id, status: prebuild.status, joined: prebuild.queued === false }
        : { name, ok: false, reason: `HTTP ${status}${detail}` };
    } catch (error) {
      outcome = { name, ok: false, reason: String(error?.message ?? error) };
    }
    results.push(outcome);
    console.log(outcome.ok
      ? `prebuild ${name}: ${outcome.id} ${outcome.status}${outcome.joined ? " (already requested)" : ""}`
      : `prebuild ${name}: unavailable (${outcome.reason.slice(0, 200)}); its deployment builds the image itself`);
  }
  return results;
}

/**
 * Per service, the commit of its newest ready deployment in this environment, read from
 * OpenShip (serviceName → commit sha). A deployment without a target list covered every
 * service. Bounded: two history pages and at most 60 detail reads.
 */
export async function lastReadyCommits(project, targets, ids, opts, call = api) {
  const wanted = new Map(targets.filter((name) => ids[name]).map((name) => [ids[name], name]));
  const found = {};
  let detailReads = 0;
  for (let page = 1; page <= 2 && Object.keys(found).length < wanted.size; page++) {
    const { status, json } = await call("GET", `/projects/${encodeURIComponent(project.id)}/deployments?page=${page}&perPage=100&environment=${encodeURIComponent(opts.environment)}`);
    if (status !== 200 || !Array.isArray(json?.data)) break;
    for (const row of json.data) {
      if (Object.keys(found).length >= wanted.size || detailReads >= 60) break;
      if (row?.status !== "ready" || !/^[0-9a-f]{40}$/u.test(row?.commitSha ?? "")) continue;
      detailReads++;
      const detail = await call("GET", `/deployments/${encodeURIComponent(row.id)}`);
      const dep = detail.json?.data ?? detail.json;
      if (detail.status !== 200 || dep?.status !== "ready") continue;
      const targetIds = Array.isArray(dep?.meta?.targetServiceIds) && dep.meta.targetServiceIds.length
        ? dep.meta.targetServiceIds : [...wanted.keys()];
      for (const id of targetIds) {
        const name = wanted.get(id);
        if (name && !found[name]) found[name] = row.commitSha;
      }
    }
    if (json.data.length < 100) break;
  }
  return found;
}

/**
 * Drop the services already running everything --head would ship: their last ready
 * commit is an ancestor of --head and no file in their source roots, and no preDeploy
 * entry of theirs, changed since. `git` supplies isAncestor(sha, head), changedFiles(base,
 * head) and showFile(rev, path).
 */
export function servicesStillToDeploy(targets, services, lastReady, head, git) {
  const keep = [];
  const skipped = [];
  for (const name of targets) {
    const since = lastReady[name];
    const service = services.find((s) => s.name === name);
    let unchanged = false;
    if (since && service) {
      try {
        if (since === head || git.isAncestor(since, head)) {
          const files = since === head ? [] : git.changedFiles(since, head);
          const preDeploy = files.includes("openship.yaml")
            ? preDeployChangedServices(git.showFile(since, "openship.yaml"), git.showFile(head, "openship.yaml"))
            : [];
          unchanged = changedServices(files, [service]).length === 0 && !preDeploy.includes(name);
        }
      } catch {
        unchanged = false;
      }
    }
    if (unchanged) skipped.push({ name, since });
    else keep.push(name);
  }
  return { keep, skipped };
}

const localGit = {
  isAncestor: (sha, head) => {
    try {
      execFileSync("git", ["merge-base", "--is-ancestor", sha, head], { cwd: REPO_ROOT, stdio: "ignore" });
      return true;
    } catch {
      return false;
    }
  },
  changedFiles: (base, head) => gitChangedFiles(base, head),
  showFile: (rev, path) => gitShow(rev, path),
};

async function deployOne(project, serviceName, serviceId, opts) {
  // Another deployment holding the project lock answers 409: wait for it (up to 60 min).
  let accepted;
  for (let attempt = 0; attempt < 120; attempt++) {
    let response;
    try {
      response = await api("POST", "/deployments", {
        projectId: project.id, branch: opts.branch, commitSha: opts.head, environment: opts.environment, serviceIds: [serviceId],
      }, 120_000);
    } catch (error) {
      // The request may still have created the deploy (run 47122770855 timed out
      // while OpenShip started api-gateway). Ask again: a created deploy holds the
      // project lock, and the busy answer names it, so it is adopted below.
      console.log(`deploy ${serviceName}: start request failed in transit (${error?.message ?? error}); checking`);
      await sleep(15_000);
      continue;
    }
    const { status, json } = response;
    if (status === 202 || status === 200) { accepted = json?.data; break; }
    const message = String(json?.error?.message ?? json?.error ?? json?.message ?? "");
    if (isProjectBusy(status, message)) {
      const adopted = await adoptInFlight(busyDeploymentId(message), serviceId, opts.head);
      if (adopted) { console.log(`deploy ${serviceName}: ${adopted} already running at this commit; following it`); accepted = { deployment_id: adopted }; break; }
      await sleep(30_000);
      continue;
    }
    throw new Error(`Deploy of ${serviceName} was rejected (HTTP ${status}): ${String(json?.error?.message ?? json?.error ?? "").slice(0, 300)}`);
  }
  const id = accepted?.deployment_id ?? accepted?.deployment?.id;
  if (!id) throw new Error(`Deploy of ${serviceName} was not accepted within 60 minutes (project busy).`);
  console.log(`deploy ${serviceName}: ${id} accepted at ${opts.head.slice(0, 12)}`);
  const started = Date.now();
  let last;
  let pollErrors = 0;
  while (Date.now() - started < 90 * 60_000) {
    await sleep(20_000);
    // A status read that times out or fails in transit says nothing about the deploy,
    // which keeps running in OpenShip: retry, and give up only after ~10 minutes of it.
    let response;
    try {
      response = await api("GET", `/deployments/${encodeURIComponent(id)}`);
      pollErrors = 0;
    } catch (error) {
      if (++pollErrors >= 30) throw new Error(`Deploy ${id} of ${serviceName}: status unreadable (${error?.message ?? error}).`);
      continue;
    }
    const { status, json } = response;
    if (status !== 200) continue;
    const dep = json?.data ?? json;
    if (dep?.status !== last) { console.log(`deploy ${serviceName}: ${dep?.status}`); last = dep?.status; }
    if (TERMINAL_OK.has(dep?.status)) {
      const built = dep?.commitSha ?? dep?.commit_sha;
      if (built && built !== opts.head) throw new Error(`Deploy ${id} built ${built}, not the tested ${opts.head}.`);
      console.log(`deploy ${serviceName}: ready in ${Math.round((Date.now() - started) / 60_000)} min`);
      return;
    }
    if (TERMINAL_FAILED.has(dep?.status)) {
      throw new Error(`Deploy ${id} of ${serviceName} ended ${dep.status}: ${String(dep?.errorMessage ?? "").slice(0, 300)}`);
    }
  }
  throw new Error(`Deploy ${id} of ${serviceName} did not finish within 90 minutes.`);
}

async function main() {
  const opts = parseArgs(process.argv.slice(2));
  const services = loadBuildServices(opts.composeJson);
  const known = new Set(services.map((s) => s.name));
  let targets;
  if (opts.services) {
    const unknown = opts.services.filter((s) => !known.has(s));
    if (unknown.length) throw new Error(`Unknown service(s): ${unknown.join(", ")}.`);
    targets = orderForDeploy(opts.services);
  } else {
    const changedFiles = gitChangedFiles(opts.base, opts.head);
    const preDeploy = changedFiles.includes("openship.yaml")
      ? preDeployChangedServices(gitShow(opts.base, "openship.yaml"), gitShow(opts.head, "openship.yaml"))
      : [];
    targets = orderForDeploy([...changedServices(changedFiles, services), ...preDeploy.filter((name) => services.some((s) => s.name === name))]);
  }
  if (opts.integrationTests) {
    // One project path per line on stdout, for the CI integration job.
    for (const name of targets) if (INTEGRATION_TESTS[name]) console.log(INTEGRATION_TESTS[name]);
    return;
  }
  console.log(`services to deploy (${targets.length}): ${targets.join(", ") || "none"}`);
  if (opts.dryRun || targets.length === 0) return;
  const project = await resolveProject(opts.project);
  const ids = await resolveServiceIds(project);
  const missing = targets.filter((name) => !ids[name]);
  if (missing.length) throw new Error(`OpenShip project ${opts.project} has no service named ${missing.join(", ")}.`);
  if (!opts.services) {
    // Explicit --services always deploys; diff mode skips what an earlier, partly failed
    // run already put live at an equivalent commit.
    let lastReady = {};
    try {
      lastReady = await lastReadyCommits(project, targets, ids, opts);
    } catch (error) {
      console.log(`last ready commits unavailable (${String(error?.message ?? error).slice(0, 200)}); deploying every selected service`);
    }
    const { keep, skipped } = servicesStillToDeploy(targets, services, lastReady, opts.head, localGit);
    for (const { name, since } of skipped) console.log(`skip ${name}: already ready at ${since.slice(0, 12)}, no change to it since`);
    targets = keep;
    console.log(`services still to deploy (${targets.length}): ${targets.join(", ") || "none"}`);
    if (targets.length === 0) return;
  }
  if (opts.prebuild) await requestPrebuilds(project, targets, ids, opts);
  for (const name of targets) await deployOne(project, name, ids[name], opts);
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main().catch((error) => {
    console.error(error instanceof Error ? error.message : String(error));
    process.exit(1);
  });
}
