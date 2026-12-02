<#
.SYNOPSIS
    ADR 019 tenant row-level security report (report-only by default).

.DESCRIPTION
    Reads every EF Core model snapshot (*ModelSnapshot.cs) under src/Services and the migrations
    next to it, and reports per service and DbContext:

      * tenant_key_without_rls  - a table with a TenantKey property that no migration gives the
                                  tenant_isolation policy (EnableTenantRls(...) or a raw
                                  CREATE POLICY tenant_isolation);
      * undeclared_global       - a table without TenantKey that is neither annotated with
                                  HisHope:TenantGlobal (IsTenantGlobal(reason)) nor listed in
                                  scripts/ci/tenant-rls-global-tables.json.

    Migration scan heuristic: in a migration whose Up() calls EnableTenantRls, every string literal
    outside Down() that names a snapshot table counts as covered (this handles table arrays used
    in a loop). DisableTenantRls with a literal inside Up() removes coverage. Migrations are
    processed in id order.

    The script never fails unless -Strict is given (ADR 019 P0/P1: report-only; P2: blocking).

.PARAMETER Strict
    Exit with code 1 when any gap is found.

.PARAMETER Service
    Restrict the report to one service folder name, e.g. ManufacturingService.

.PARAMETER Json
    Write the report as JSON instead of text.
#>
[CmdletBinding()]
param(
    [switch] $Strict,
    [string] $Service,
    [switch] $Json
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$servicesRoot = Join-Path $repoRoot 'src/Services'
$allowListPath = Join-Path $PSScriptRoot 'tenant-rls-global-tables.json'

$allowList = @{}
if (Test-Path -LiteralPath $allowListPath) {
    $parsed = Get-Content -LiteralPath $allowListPath -Raw | ConvertFrom-Json -AsHashtable
    foreach ($key in $parsed.Keys) {
        if ($key -ne '$comment') { $allowList[$key] = $parsed[$key] }
    }
}

function Get-EntityBlocks([string] $text) {
    # Top-level entity blocks: modelBuilder.Entity("Name", b => { ... });
    $pattern = [regex] 'modelBuilder\.Entity\("(?<name>[^"]+)",\s*b\s*=>'
    $blocks = @()
    foreach ($match in $pattern.Matches($text)) {
        $start = $text.IndexOf('{', $match.Index + $match.Length)
        if ($start -lt 0) { continue }
        $depth = 0
        for ($i = $start; $i -lt $text.Length; $i++) {
            $c = $text[$i]
            if ($c -eq '{') { $depth++ }
            elseif ($c -eq '}') {
                $depth--
                if ($depth -eq 0) {
                    $blocks += [pscustomobject]@{ Name = $match.Groups['name'].Value; Body = $text.Substring($start, $i - $start + 1) }
                    break
                }
            }
        }
    }
    return $blocks
}

function Get-SnapshotTables([string] $snapshotPath) {
    $text = [string] (Get-Content -LiteralPath $snapshotPath -Raw)
    $tables = @{}
    foreach ($block in Get-EntityBlocks $text) {
        $table = [regex]::Match($block.Body, '(?m)^\s*b\.ToTable\("(?<t>[^"]+)"')
        if (-not $table.Success) { continue }   # relationship-only or owned blocks
        $name = $table.Groups['t'].Value
        $hasTenant = $block.Body -match 'b\.Property<string>\("TenantKey"\)'
        $global = [regex]::Match($block.Body, 'b\.HasAnnotation\("HisHope:TenantGlobal",\s*"(?<r>(?:[^"\\]|\\.)*)"\)')
        $tables[$name] = [pscustomobject]@{
            Table        = $name
            Entity       = $block.Name
            HasTenantKey = $hasTenant
            GlobalReason = if ($global.Success) { $global.Groups['r'].Value } else { $null }
        }
    }
    return $tables
}

function Get-RlsCoveredTables([string] $migrationsDir, [string[]] $knownTables) {
    $covered = New-Object 'System.Collections.Generic.HashSet[string]'
    $files = Get-ChildItem -LiteralPath $migrationsDir -Filter '*.cs' -File |
        Where-Object { $_.Name -notlike '*.Designer.cs' -and $_.Name -notlike '*ModelSnapshot.cs' } |
        Sort-Object Name
    foreach ($file in $files) {
        $text = [string] (Get-Content -LiteralPath $file.FullName -Raw)
        $downIndex = $text.IndexOf('void Down(')
        $upPart = if ($downIndex -ge 0) { $text.Substring(0, $downIndex) } else { $text }

        foreach ($policy in [regex]::Matches($upPart, '(?i)CREATE\s+POLICY\s+tenant_isolation\s+ON\s+"?(?<t>[a-z0-9_]+)"?')) {
            [void] $covered.Add($policy.Groups['t'].Value)
        }

        if ($upPart -match 'EnableTenantRls\(') {
            foreach ($literal in [regex]::Matches($upPart, '"(?<t>[a-z0-9_]+)"')) {
                $name = $literal.Groups['t'].Value
                if ($knownTables -contains $name) { [void] $covered.Add($name) }
            }
        }

        foreach ($disable in [regex]::Matches($upPart, 'DisableTenantRls\(\s*"(?<t>[a-z0-9_]+)"')) {
            [void] $covered.Remove($disable.Groups['t'].Value)
        }
    }
    # The comma keeps an empty set from being unrolled to $null.
    return ,$covered
}

$report = @()
$snapshots = Get-ChildItem -LiteralPath $servicesRoot -Recurse -Filter '*ModelSnapshot.cs' -File |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
foreach ($snapshot in $snapshots) {
    $relative = $snapshot.FullName.Substring($servicesRoot.Length).TrimStart('\', '/')
    $serviceName = ($relative -split '[\\/]')[0]
    if ($Service -and $serviceName -ne $Service) { continue }

    $tables = Get-SnapshotTables $snapshot.FullName
    if ($tables.Count -eq 0) { continue }
    $covered = Get-RlsCoveredTables $snapshot.DirectoryName @($tables.Keys)
    $serviceAllow = if ($allowList.ContainsKey($serviceName)) { $allowList[$serviceName] } else { @{} }

    foreach ($table in $tables.Values | Sort-Object Table) {
        $allowReason = if ($serviceAllow.ContainsKey($table.Table)) { $serviceAllow[$table.Table] } else { $null }
        $status = if ($table.GlobalReason -or $allowReason) { 'global' }
            elseif ($table.HasTenantKey -and $covered.Contains($table.Table)) { 'rls' }
            elseif ($table.HasTenantKey) { 'tenant_key_without_rls' }
            else { 'undeclared_global' }
        $report += [pscustomobject]@{
            Service  = $serviceName
            Context  = $snapshot.BaseName -replace 'ModelSnapshot$', ''
            Table    = $table.Table
            Status   = $status
            Reason   = if ($table.GlobalReason) { $table.GlobalReason } else { $allowReason }
        }
    }
}

$gaps = @($report | Where-Object { $_.Status -in 'tenant_key_without_rls', 'undeclared_global' })
if ($Json) {
    [pscustomobject]@{ strict = [bool] $Strict; gaps = $gaps.Count; tables = $report } | ConvertTo-Json -Depth 4
}
else {
    Write-Output 'ADR 019 tenant RLS report'
    foreach ($group in $report | Group-Object Service, Context) {
        $rows = $group.Group
        $count = { param($s) @($rows | Where-Object Status -eq $s).Count }
        Write-Output ('{0}: {1} tables, rls={2}, global={3}, tenant_key_without_rls={4}, undeclared_global={5}' -f `
            $group.Name, $rows.Count, (& $count 'rls'), (& $count 'global'), (& $count 'tenant_key_without_rls'), (& $count 'undeclared_global'))
        foreach ($row in $rows | Where-Object { $_.Status -in 'tenant_key_without_rls', 'undeclared_global' }) {
            Write-Output ('    {0,-24} {1}' -f $row.Status, $row.Table)
        }
    }
    Write-Output ('Gaps: {0}{1}' -f $gaps.Count, $(if ($Strict) { ' (strict)' } else { ' (report-only)' }))
}

if ($Strict -and $gaps.Count -gt 0) { exit 1 }
exit 0
