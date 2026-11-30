# No database or SDK commands run: simulate the EF CLI to test deployment guards.
$ErrorActionPreference = 'Stop'
$runner = Join-Path $PSScriptRoot '../../scripts/Migrate-RetailerGiftReceiptConfirmation.ps1'
$global:giftTestDatabaseName = 'fscm_test'
$global:giftTestTargetApplied = $false
$global:giftTestOtherPending = $false
$global:giftTestUpdateCount = 0
function dotnet {
    $global:LASTEXITCODE = 0
    if ($args -contains 'info') {
        'data: ' + (@{ databaseName = $global:giftTestDatabaseName; dataSource = 'test-host' } | ConvertTo-Json -Compress)
    } elseif ($args -contains 'list') {
        $rows = @(@{ id = '20261130120000_MapRetailerGiftReceiptConfirmation'; applied = $global:giftTestTargetApplied })
        if ($global:giftTestOtherPending) { $rows += @{ id = 'other-migration'; applied = $false } }
        'data: ' + (ConvertTo-Json -InputObject $rows -Compress)
    } elseif ($args -contains 'update') {
        $global:giftTestUpdateCount++
    }
}

& $runner -WhatIf
if ($global:giftTestUpdateCount -ne 0) { throw 'WhatIf must not update DB.' }
& $runner -Confirm:$false
if ($global:giftTestUpdateCount -ne 1) { throw 'Expected one migration update.' }
$global:giftTestTargetApplied = $true
& $runner -Confirm:$false
if ($global:giftTestUpdateCount -ne 1) { throw 'Applied migration must not run again.' }
$global:giftTestTargetApplied = $false
$global:giftTestOtherPending = $true
$blocked = $false
try { & $runner -Confirm:$false } catch { $blocked = $true }
if (!$blocked -or $global:giftTestUpdateCount -ne 1) { throw 'Other pending migrations must block update.' }
$global:giftTestDatabaseName = 'postgres'
$blocked = $false
try { & $runner -Confirm:$false } catch { $blocked = $true }
if (!$blocked -or $global:giftTestUpdateCount -ne 1) { throw 'Wrong database must block update.' }
Write-Host 'PASS: WhatIf, one targeted update, replay, pending migrations and wrong database guards.'
