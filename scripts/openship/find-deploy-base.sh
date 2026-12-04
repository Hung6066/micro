#!/usr/bin/env bash
# Prints the commit the last successful "Deploy changed services to OpenShip" job
# deployed, i.e. the base the deploy and integration jobs diff against.
# Needs: GH_TOKEN, GITHUB_REPOSITORY, GITHUB_RUN_ID, GITHUB_SHA and a full clone.
# Optional: PUSH_BEFORE (the push's `before` sha), SEED_BASE (used until a deploy succeeded).
set -euo pipefail

JOB_NAME="${JOB_NAME:-Deploy changed services to OpenShip}"
export JOB_NAME

# GitHub API reads are retried: a transient 5xx must not fail the job.
gh_retry() { for i in 1 2 3 4 5; do gh "$@" && return 0; sleep $((i * 10)); done; return 1; }

base=""
runs=$(gh_retry api "repos/${GITHUB_REPOSITORY}/actions/workflows/source-ci.yml/runs?branch=developer&event=push&status=completed&per_page=50" \
  --jq '.workflow_runs[] | select(.id != '"${GITHUB_RUN_ID}"') | "\(.id):\(.head_sha)"')
for run in $runs; do
  id="${run%%:*}"; sha="${run#*:}"
  ok=$(gh_retry api "repos/${GITHUB_REPOSITORY}/actions/runs/${id}/jobs" --jq '[.jobs[] | select(.name == env.JOB_NAME and .conclusion == "success")] | length')
  if [ "$ok" != "0" ] && git merge-base --is-ancestor "$sha" "$GITHUB_SHA"; then base="$sha"; break; fi
done
if [ -z "$base" ] && [ -n "${SEED_BASE:-}" ] && git cat-file -e "${SEED_BASE}^{commit}" && git merge-base --is-ancestor "$SEED_BASE" "$GITHUB_SHA"; then
  base="$SEED_BASE"
fi
if [ -z "$base" ]; then
  # No deploy has succeeded yet: only this push's own changes.
  if [ -n "${PUSH_BEFORE:-}" ] && [ "$PUSH_BEFORE" != "0000000000000000000000000000000000000000" ] && git cat-file -e "${PUSH_BEFORE}^{commit}"; then
    base="$PUSH_BEFORE"
  else
    base="$(git rev-parse "${GITHUB_SHA}^")"
  fi
fi
echo "Changes ${base:0:12}..${GITHUB_SHA:0:12}" >&2
echo "$base"
