param(
    [Parameter(Mandatory = $true)]
    [string]$Version,

    [string]$Notes = "Bug fixes and improvements.",

    [switch]$SkipUpload
)

$ErrorActionPreference = "Stop"

# Normalize version (strip leading 'v' if passed)
$CleanVersion = $Version.Trim().TrimStart('v', 'V')
if ($CleanVersion -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version must be in format X.Y.Z (e.g. 1.0.1). Got: $Version"
}
$Tag = "v$CleanVersion"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Csproj = Join-Path $Root "src\TickRate.csproj"
$StageDir = Join-Path $Root "release_stage"

Write-Host "==> Updating version in src/TickRate.csproj to $CleanVersion" -ForegroundColor Cyan
$xml = Get-Content $Csproj -Raw
$xml = $xml -replace '<Version>[^<]+</Version>', "<Version>$CleanVersion</Version>"
$xml = $xml -replace '<AssemblyVersion>[^<]+</AssemblyVersion>', "<AssemblyVersion>$CleanVersion.0</AssemblyVersion>"
$xml = $xml -replace '<FileVersion>[^<]+</FileVersion>', "<FileVersion>$CleanVersion.0</FileVersion>"
$xml = $xml -replace '<InformationalVersion>[^<]+</InformationalVersion>', "<InformationalVersion>$CleanVersion</InformationalVersion>"
Set-Content -Path $Csproj -Value $xml -NoNewline -Encoding UTF8

Write-Host "==> Running unit tests..." -ForegroundColor Cyan
dotnet test (Join-Path $Root "tests\TickRate.Tests.csproj")
if ($LASTEXITCODE -ne 0) {
    throw "Tests failed. Aborting release."
}

Write-Host "==> Publishing compressed standalone TickRate.exe..." -ForegroundColor Cyan
if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
dotnet publish $Csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $StageDir
if ($LASTEXITCODE -ne 0) {
    throw "Publish failed."
}

$ExePath = Join-Path $StageDir "TickRate.exe"
$ShaPath = Join-Path $StageDir "TickRate.exe.sha256"
$Hash = (Get-FileHash -Path $ExePath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -Path $ShaPath -Value "$Hash  TickRate.exe" -Encoding ASCII

$SizeMb = [Math]::Round((Get-Item $ExePath).Length / 1MB, 1)
Write-Host "==> Built TickRate.exe ($SizeMb MB)" -ForegroundColor Green
Write-Host "==> SHA-256: $Hash" -ForegroundColor Green

# Update local TickRate.exe safely if unlocked
try {
    taskkill /F /IM TickRate.exe 2>$null | Out-Null
    Start-Sleep -Milliseconds 900
    Copy-Item -Path $ExePath -Destination (Join-Path $Root "TickRate.exe") -Force
    Write-Host "==> Updated root TickRate.exe" -ForegroundColor Green
} catch {
    Write-Host "==> Could not overwrite running root TickRate.exe; built copy is in $ExePath" -ForegroundColor Yellow
}

if (-not $SkipUpload -and (Get-Command gh -ErrorAction SilentlyContinue)) {
    Write-Host "==> Publishing GitHub Release $Tag..." -ForegroundColor Cyan
    gh release create $Tag $ExePath $ShaPath --title "TickRate $Tag" --notes $Notes
    if ($LASTEXITCODE -ne 0) {
        throw "gh release create failed. Make sure you ran 'gh auth login' and a git remote is set."
    }
    Write-Host "==> Released $Tag successfully!" -ForegroundColor Green
} else {
    Write-Host ""
    Write-Host "Release artifacts ready in: $StageDir" -ForegroundColor Yellow
    Write-Host "  - TickRate.exe ($SizeMb MB)"
    Write-Host "  - TickRate.exe.sha256"
    Write-Host ""
    Write-Host "Upload them to GitHub Releases -> New release -> Tag: $Tag" -ForegroundColor Yellow
}
