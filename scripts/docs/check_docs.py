#!/usr/bin/env python3
"""Documentation control check (openship docs/standards/documentation-standard.md section 6).

Copied from the openship repo (scripts/docs/check_docs.py) and made scope-configurable for micro,
where docs/ also holds third-party and generated trees that the standard does not govern.

Checks Markdown files (except archived evidence trees):
  errors   - front-matter present but invalid (missing field, bad enum, bad date, superseded without
             superseded_by, superseded_by missing); broken relative links in governed docs;
  warnings - governed doc without front-matter; review overdue (last_reviewed + review_cycle);
             current doc (approved / in-progress) not linked from the portal (--index).
Exit 1 on errors; with --strict also on warnings.

Usage:
  python3 scripts/docs/check_docs.py [--strict] [--root DIR]
      whole docs/ tree against the portal docs/README.md (micro portal; openship behaviour)
  python3 scripts/docs/check_docs.py --index docs/identity/README.md --paths docs/identity --linked
      the Identity portal, everything under docs/identity, and every doc the portal links to
"""
from __future__ import annotations

import argparse
import datetime as dt
import os
import re
import sys

TYPES = {"policy", "standard", "architecture", "runbook", "alert-runbook", "plan", "record", "research"}
AREAS = {"security", "host", "k3s", "platform", "identity", "data", "governance"}
STATUSES = {"draft", "approved", "in-progress", "superseded", "archived"}
CLASSES = {"public", "internal", "sensitive", "secret"}
CYCLES = {"3m": 92, "6m": 183, "12m": 366, "none": None}
REQUIRED = ("title", "type", "area", "owner", "status", "classification", "last_reviewed", "review_cycle")

# Not governed (historical evidence trees, generated, machine-read or third-party material), with the reason.
NON_GOVERNED = {
    "docs/implementation/": "openship: wave plans and evidence kept as written (record trees)",
    "docs/i18n/": "openship: translations generated from governed sources",
    "docs/screenshots/": "openship: images and captures, no prose",
    "docs/diagrams/": "openship: diagram sources rendered into governed docs",
    "docs/superpowers/": "micro: specs/plans written per batch by the agent workflow; tool output, not controlled docs",
    "docs/design-references/": "micro: cloned third-party design repositories (nested git clones), not ours to edit",
    "docs/ecc-imported-skills/": "micro: agent skills imported verbatim from ECC; format owned upstream",
    "docs/design-systems/": "micro: Open Design package (manifest.json entry DESIGN.md) read by design tooling",
    "docs/knowledge/": "micro: agent knowledge base; its own front-matter (id/type/domain/tags) is parsed by "
                       "docs/knowledge/scripts/generate-index.ps1 and opencode.json points agents at it",
}
SKIP_DIRS = tuple(NON_GOVERNED)
# Governed docs that may legitimately have no front-matter: records and alert runbooks.
RECORD_RE = re.compile(r"(change-log|drill|review-\d|evidence|report|incident-contacts\.json)", re.I)
ALERT_RE = re.compile(r"^docs/runbooks/[A-Z][A-Za-z0-9]+\.md$")
LINK_RE = re.compile(r"\]\(([^)\s#]+)(#[^)\s]*)?\)")


def parse_front_matter(text: str) -> dict[str, str] | None:
    if not text.startswith("---"):
        return None
    lines = text.splitlines()
    out: dict[str, str] = {}
    for line in lines[1:]:
        if line.strip() == "---":
            return out
        m = re.match(r"^([a-z_]+):\s*(.*?)\s*(#.*)?$", line)
        if m:
            out[m.group(1)] = m.group(2).strip().strip('"')
    return None  # unterminated block


def check_meta(rel: str, meta: dict[str, str], root: str, today: dt.date) -> tuple[list[str], list[str]]:
    errors, warnings = [], []
    for key in REQUIRED:
        if not meta.get(key):
            errors.append(f"{rel}: front-matter missing '{key}'")
    for key, allowed in (("type", TYPES), ("area", AREAS), ("status", STATUSES), ("classification", CLASSES)):
        if meta.get(key) and meta[key] not in allowed:
            errors.append(f"{rel}: {key} '{meta[key]}' not in {sorted(allowed)}")
    if meta.get("classification") == "secret":
        errors.append(f"{rel}: classification 'secret' documents must not be stored in git")
    cycle = meta.get("review_cycle")
    if cycle and cycle not in CYCLES:
        errors.append(f"{rel}: review_cycle '{cycle}' not in {sorted(CYCLES)}")
    reviewed = None
    if meta.get("last_reviewed"):
        try:
            reviewed = dt.date.fromisoformat(meta["last_reviewed"])
        except ValueError:
            errors.append(f"{rel}: last_reviewed '{meta['last_reviewed']}' is not YYYY-MM-DD")
    if meta.get("status") == "superseded":
        target = meta.get("superseded_by")
        if not target:
            errors.append(f"{rel}: status superseded needs superseded_by")
        elif not os.path.exists(os.path.normpath(os.path.join(root, os.path.dirname(rel), target))):
            errors.append(f"{rel}: superseded_by '{target}' does not exist")
    days = CYCLES.get(cycle or "none")
    if reviewed and days and meta.get("status") in ("approved", "in-progress"):
        due = reviewed + dt.timedelta(days=days)
        if due < today:
            warnings.append(f"{rel}: review overdue since {due.isoformat()} (owner: {meta.get('owner', '?')})")
    return errors, warnings


def relative_links(rel: str, text: str) -> list[str]:
    """Relative link targets outside code fences (URLs and absolute paths excluded)."""
    out = []
    in_code = False
    for line in text.splitlines():
        if line.lstrip().startswith("```"):
            in_code = not in_code
            continue
        if in_code:
            continue
        for target, _anchor in LINK_RE.findall(line):
            if re.match(r"^[a-z][a-z0-9+.-]*:", target) or target.startswith("/"):
                continue  # URL or absolute (outside repo)
            out.append(target)
    return out


def broken_links(rel: str, text: str, root: str) -> list[str]:
    return [f"{rel}: broken link '{target}'" for target in relative_links(rel, text)
            if not os.path.exists(os.path.normpath(os.path.join(root, os.path.dirname(rel), target)))]


def resolve(rel: str, target: str) -> str:
    return os.path.normpath(os.path.join(os.path.dirname(rel), target)).replace(os.sep, "/")


def collect(root: str, paths: list[str]) -> list[str]:
    found: list[str] = []
    for item in paths:
        full = os.path.join(root, item)
        if os.path.isfile(full):
            found.append(os.path.relpath(full, root).replace(os.sep, "/"))
            continue
        for dirpath, _dirs, files in os.walk(full):
            for name in sorted(files):
                if name.endswith(".md"):
                    found.append(os.path.relpath(os.path.join(dirpath, name), root).replace(os.sep, "/"))
    return found


def run(root: str, strict: bool, today: dt.date, index_rel: str, paths: list[str], linked: bool) -> int:
    errors: list[str] = []
    warnings: list[str] = []
    index_path = os.path.join(root, index_rel)
    if os.path.exists(index_path):
        index = open(index_path, encoding="utf-8").read()
    else:
        index = ""
        errors.append(f"{index_rel} (documentation portal) is missing")

    files = collect(root, paths)
    if linked and index:
        for target in relative_links(index_rel, index):
            dest = resolve(index_rel, target)
            if dest.endswith(".md") and os.path.isfile(os.path.join(root, dest)):
                files.append(dest)
    if index_rel not in files and os.path.exists(index_path):
        files.append(index_rel)
    # The portal lists a document by a link relative to the portal's own directory.
    listed = {resolve(index_rel, target) for target in relative_links(index_rel, index)}

    counted = 0
    for rel in sorted(set(files)):
        if rel.startswith(SKIP_DIRS):
            continue
        counted += 1
        name = os.path.basename(rel)
        text = open(os.path.join(root, rel), encoding="utf-8").read()
        meta = parse_front_matter(text)
        links = broken_links(rel, text, root)
        # Historical documents are kept as written: their dead links are informational.
        (warnings if (meta or {}).get("status") in ("archived", "superseded") else errors).extend(links)
        if meta is None:
            if text.startswith("---"):
                errors.append(f"{rel}: unterminated front-matter")
            elif rel != index_rel and not ALERT_RE.match(rel) and not RECORD_RE.search(name):
                warnings.append(f"{rel}: no front-matter (see documentation-standard.md)")
            continue
        e, w = check_meta(rel, meta, root, today)
        errors.extend(e)
        warnings.extend(w)
        if meta.get("status") in ("approved", "in-progress") and rel != index_rel and rel not in listed:
            warnings.append(f"{rel}: current document not listed in {index_rel}")
    for line in errors:
        print(f"ERROR {line}")
    for line in warnings:
        print(f"WARN  {line}")
    print(f"docs_check files={counted} errors={len(errors)} warnings={len(warnings)}")
    return 1 if errors or (strict and warnings) else 0


def main(argv: list[str]) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--strict", action="store_true")
    ap.add_argument("--root", default=os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..")))
    ap.add_argument("--index", default="docs/README.md", help="portal, relative to --root")
    ap.add_argument("--paths", nargs="+", default=["docs"], help="files or directories to check, relative to --root")
    ap.add_argument("--linked", action="store_true", help="also check every Markdown file the portal links to")
    ap.add_argument("--today", default=None, help="YYYY-MM-DD (tests)")
    a = ap.parse_args(argv)
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8")  # owners and titles are Vietnamese; Windows consoles default to cp1252
    today = dt.date.fromisoformat(a.today) if a.today else dt.date.today()
    return run(a.root, a.strict, today, a.index.replace("\\", "/"), a.paths, a.linked)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
