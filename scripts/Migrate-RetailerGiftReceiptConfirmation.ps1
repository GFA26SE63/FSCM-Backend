[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [string]$ExpectedDatabase = 'fscm_test',
    [string]$Environment = 'Development',
    [string]$ConfigPath
)

$ErrorActionPreference = 'Stop'
$backendRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$targetMigration = '20261130120000_MapRetailerGiftReceiptConfirmation'
$savedAspnetEnvironment = $env:ASPNETCORE_ENVIRONMENT
$savedDotnetEnvironment = $env:DOTNET_ENVIRONMENT

function Invoke-CheckedDotnet([string[]]$Arguments) {
    $outputLines = @(& dotnet @Arguments)
    if ($LASTEXITCODE -ne 0) { throw 'Lệnh dotnet thất bại. Dừng cập nhật quyền.' }
    return $outputLines
}

function Read-EfJson([string[]]$Arguments) {
    $outputText = (Invoke-CheckedDotnet -Arguments $Arguments) -join "`n"
    # --prefix-output distinguishes JSON data from EF build/log messages.
    $jsonLines = @($outputText -split "`r?`n" | Where-Object { $_ -match '^data:' } |
        ForEach-Object { $_ -replace '^data:\s?', '' })
    if ($jsonLines.Count -eq 0) { throw 'Không đọc được kết quả kiểm tra EF. Chưa cập nhật DB.' }
    return (($jsonLines -join "`n") | ConvertFrom-Json)
}

Push-Location $backendRoot
try {
    if ([string]::IsNullOrWhiteSpace($ConfigPath)) {
        $ConfigPath = Join-Path $backendRoot 'src/FSCM.API/appsettings.json'
        if (!(Test-Path -LiteralPath $ConfigPath)) {
            $ConfigPath = Join-Path $backendRoot 'src/FSCM.API/appsettings.Local.json'
        }
    }
    $ConfigPath = [IO.Path]::GetFullPath($ConfigPath)
    if (!(Test-Path -LiteralPath $ConfigPath)) { throw 'Không tìm thấy file cấu hình DB. Truyền -ConfigPath để chọn file.' }
    $env:ASPNETCORE_ENVIRONMENT = $Environment
    $env:DOTNET_ENVIRONMENT = $Environment
    Invoke-CheckedDotnet -Arguments @('tool', 'restore') | Out-Host
    # Release avoids overwriting Debug DLLs while the local API is running.
    Invoke-CheckedDotnet -Arguments @('build', 'src/FSCM.API/FSCM.API.csproj', '-c', 'Release') | Out-Host
    $ef = @('tool', 'run', 'dotnet-ef', '--')
    $common = @('--context', 'AppDbContext', '--project', 'src/FSCM.Persistence',
        '--startup-project', 'src/FSCM.API', '--configuration', 'Release', '--no-build')
    $configArgs = @('--', '--config', $ConfigPath)
    $database = Read-EfJson -Arguments ($ef + @('dbcontext', 'info') + $common + @('--json', '--prefix-output', '--no-color') + $configArgs)
    if ([string]::IsNullOrWhiteSpace($ExpectedDatabase) -or $database.databaseName -ne $ExpectedDatabase) {
        throw "DB cấu hình không khớp ExpectedDatabase '$ExpectedDatabase'. Chưa cập nhật quyền."
    }
    Write-Host "Database: $($database.databaseName) / $($database.dataSource)"
    $migrations = @(Read-EfJson -Arguments ($ef + @('migrations', 'list') + $common + @('--json', '--prefix-output', '--no-color') + $configArgs))
    $target = @($migrations | Where-Object { $_.id -eq $targetMigration })
    if ($target.Count -ne 1 -or $null -eq $target[0].applied) { throw 'Không xác minh được migration xác nhận nhận quà.' }
    if ($target[0].applied) {
        Write-Host 'Migration xác nhận nhận quà đã được áp dụng; không chạy lại hay hạ phiên bản DB.'
        return
    }
    $otherPending = @($migrations | Where-Object { $_.applied -eq $false -and $_.id -ne $targetMigration })
    if ($otherPending.Count -gt 0) {
        $otherPending | ForEach-Object { Write-Host "Còn thiếu: $($_.id)" }
        throw 'DB còn thiếu migration khác. Script này chỉ cập nhật quyền nhận quà nên đã dừng.'
    }
    if ($PSCmdlet.ShouldProcess($ExpectedDatabase, 'Áp dụng migration quyền xác nhận nhận quà')) {
        Invoke-CheckedDotnet -Arguments ($ef + @('database', 'update', $targetMigration) + $common + $configArgs) | Out-Host
        Write-Host 'Đã cập nhật quyền nhận quà. Chạy lại BE mới và đăng nhập lại Mobile để kiểm tra.'
    }
} finally {
    $env:ASPNETCORE_ENVIRONMENT = $savedAspnetEnvironment
    $env:DOTNET_ENVIRONMENT = $savedDotnetEnvironment
    Pop-Location
}
