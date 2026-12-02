---
title: "ADR 007: Distroless Container Images"
type: architecture
area: security
owner: Kiến trúc nền tảng His.Hope
status: approved
classification: internal
last_reviewed: 2026-07-16
review_cycle: 6m
---

# ADR 007: Distroless Container Images

**Status**: Accepted

**Date**: 2026-07-16

**Context**: Alpine-based images have shell (`/bin/sh`) and package manager (`apk`), creating attack surface. CVE scanners flag Alpine packages.

**Decision**: `mcr.microsoft.com/dotnet/aspnet:8.0-noble-chiseled` for all .NET services. Zero shell, zero package manager, FIPS-compliant. curl added via multi-stage copy for healthchecks only.

**Consequences**: Cannot `docker exec` into container for debugging (use ephemeral debug containers). Healthchecks must use HTTP probes or the copied curl binary.

**Update (2026-12-02)**: all .NET services moved to .NET 10 (LTS, supported until November 2028). Runtime images are now `mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra` (or `10.0-noble` where a shell is needed) and builds use `mcr.microsoft.com/dotnet/sdk:10.0-noble`, all pinned by digest in each Dockerfile.
