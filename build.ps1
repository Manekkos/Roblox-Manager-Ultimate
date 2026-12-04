<#
.SYNOPSIS
    Builds, tests, publishes and packages Roblox Manager Ultimate.
.DESCRIPTION
    1. Restores and builds the solution (Release, x64).
    2. Runs the automated tests (skip with -SkipTests).
    3. Publishes a self-contained win-x64 build (no .NET install needed) to artifacts\publish.
    4. Creates a portable ZIP and, if Inno Setup 6 is installed, the Windows installer.
.EXAMPLE
    .\build.ps1
    .\build.ps1 -SkipTests -Configuration Release
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$SkipInstaller
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$publishDir = Join-Path $artifacts 'publish'
$solution = Join-Path $root 'RobloxManagerUltimate.sln'
$appProject = Join-Path $root 'src\RobloxManager.App\RobloxManager.App.csproj'
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version

function Invoke-Step([string]$Name, [scriptblock]$Action) {
    Write-Host "`n==> $Name" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) { throw "Paso fallido: $Name (código $LASTEXITCODE)" }
}

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'No se encontró el SDK de .NET. Instala .NET 10 SDK: winget install Microsoft.DotNet.SDK.10'
}

Write-Host "Roblox Manager Ultimate $version ($Configuration)" -ForegroundColor Green
New-Item -ItemType Directory -Force $artifacts | Out-Null

Invoke-Step 'Restaurar paquetes' { dotnet restore $solution --nologo }
Invoke-Step 'Compilar solución' { dotnet build $solution -c $Configuration --no-restore --nologo }

if (-not $SkipTests) {
    Invoke-Step 'Pruebas automatizadas' {
        $testProject = Join-Path $root 'tests\RobloxManager.Tests\RobloxManager.Tests.csproj'
        dotnet test $testProject -c $Configuration --no-build --nologo --logger "trx;LogFileName=test-results.trx" --results-directory (Join-Path $artifacts 'test-results')
    }
}

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
Invoke-Step 'Publicar (autocontenido win-x64)' {
    dotnet publish $appProject -c $Configuration -r win-x64 --self-contained true -o $publishDir --nologo -p:PublishReadyToRun=true -p:DebugType=none
}

$zip = Join-Path $artifacts "RobloxManagerUltimate-$version-win-x64-portable.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Write-Host "`n==> Crear ZIP portable" -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $publishDir '*') -DestinationPath $zip -CompressionLevel Optimal

if (-not $SkipInstaller) {
    $iscc = @(
        (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source,
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

    if ($iscc) {
        Invoke-Step 'Crear instalador (Inno Setup)' {
            & $iscc "/DAppVersion=$version" "/DPublishDir=$publishDir" "/O$artifacts" (Join-Path $root 'installer\RobloxManagerUltimate.iss')
        }
    }
    else {
        Write-Warning 'Inno Setup 6 no encontrado: se omite el instalador (winget install JRSoftware.InnoSetup).'
    }
}

Write-Host "`nListo. Artefactos en: $artifacts" -ForegroundColor Green
Get-ChildItem $artifacts -File | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } } | Format-Table -AutoSize
