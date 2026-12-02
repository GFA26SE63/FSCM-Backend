#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$ResultsDirectory = (Join-Path ([IO.Path]::GetTempPath()) ('FSCM-BackendFactoryChecks-' + [Guid]::NewGuid().ToString('N')))
)

$ErrorActionPreference = 'Stop'
$backendRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$testProject = Join-Path $backendRoot 'tests/FSCM.IntegrationTests/FSCM.IntegrationTests.csproj'
function Run-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed (exit $LASTEXITCODE); checks are NOT verified." }
}
Write-Warning 'Backend-only factory identity/schema/HTTP gateway checks. The real Traceability workflow is temporarily retired; see docs/TraceabilityTestCoverage.md.'
New-Item -ItemType Directory -Path $ResultsDirectory -Force | Out-Null
Push-Location $backendRoot
try {
    Run-Dotnet -Arguments @('restore', $testProject)
    Run-Dotnet -Arguments @('build', $testProject, '--configuration', 'Release', '--no-restore')
    $filter = 'FullyQualifiedName~FactoryTraceabilityTests|FullyQualifiedName~PhysicalSchemaModelTests|FullyQualifiedName~StandaloneTraceabilityTests|FullyQualifiedName~FactoryInboundQueueTests'
    Run-Dotnet -Arguments @('test', $testProject, '--configuration', 'Release', '--no-build', '--filter', $filter,
        '--logger', 'trx;LogFileName=integration.trx', '--results-directory', $ResultsDirectory)
    [xml]$report = Get-Content -LiteralPath (Join-Path $ResultsDirectory 'integration.trx') -Raw
    $counts = $report.SelectSingleNode("//*[local-name()='Counters']")
    if (!$counts -or [int]$counts.executed -ne 48 -or [int]$counts.failed -ne 0 -or [int]$counts.notExecuted -ne 0) {
        throw 'The expected 48 Backend-only cases did not all pass; inspect integration.trx.'
    }
    Write-Host 'PASSED: 48 Backend-only cases. Deployed Traceability communication is NOT verified by this runner.'
    Write-Host "Reports: $ResultsDirectory"
} finally { Pop-Location }
