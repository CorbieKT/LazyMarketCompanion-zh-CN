param(
    [string]$Configuration = "Release",
    [string]$Dotnet = $(if ($env:DOTNET_EXE) { $env:DOTNET_EXE } else { "dotnet" }),
    [string]$OutputDirectory = (Join-Path $PSScriptRoot "dist")
)

$ErrorActionPreference = "Stop"
$projectDir = Join-Path $PSScriptRoot "src\LazyMarketCompanion"
$project = Join-Path $projectDir "LazyMarketCompanion.csproj"

if (-not $env:DALAMUD_HOME) {
    $candidate = Join-Path $env:APPDATA "XIVLauncherCN\addon\Hooks\dev"
    if (Test-Path -LiteralPath (Join-Path $candidate "Dalamud.dll")) {
        $env:DALAMUD_HOME = $candidate + "\"
    }
    else {
        throw "Set DALAMUD_HOME to the folder containing Dalamud.dll, Dalamud.Bindings.ImGui.dll and cimgui.dll (for example %APPDATA%\XIVLauncherCN\addon\Hooks\dev\)."
    }
}

$dotnetCommand = Get-Command $Dotnet -ErrorAction SilentlyContinue
if (-not $dotnetCommand) {
    throw "dotnet was not found. Install the .NET 10 SDK, or pass -Dotnet with the full path to dotnet.exe."
}

Write-Host "Building localized LazyMarketCompanion ($Configuration)..." -ForegroundColor Cyan
& $dotnetCommand.Source build $project -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$dll = Get-ChildItem (Join-Path $projectDir "bin\$Configuration") -Recurse -Filter "LazyMarketCompanion.dll" |
    Where-Object { $_.FullName -notmatch "\\obj\\" } |
    Sort-Object LastWriteTimeUtc -Descending |
    Select-Object -First 1
if (-not $dll) {
    throw "The build succeeded but LazyMarketCompanion.dll was not found."
}

$binDir = $dll.Directory.FullName
$manifestPath = Join-Path $binDir "LazyMarketCompanion.json"
$ecommonsPath = Join-Path $binDir "ECommons.dll"
foreach ($required in @($manifestPath, $ecommonsPath)) {
    if (-not (Test-Path -LiteralPath $required)) {
        throw "The build output is incomplete; missing: $required"
    }
}

New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$staging = Join-Path ([System.IO.Path]::GetTempPath()) ("lmc-package-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $staging | Out-Null

try {
    Copy-Item -LiteralPath $dll.FullName -Destination (Join-Path $staging "LazyMarketCompanion.dll")
    Copy-Item -LiteralPath $ecommonsPath -Destination (Join-Path $staging "ECommons.dll")
    Copy-Item -LiteralPath $manifestPath -Destination (Join-Path $staging "LazyMarketCompanion.json")

    $zip = Join-Path $OutputDirectory "LazyMarketCompanion.zip"
    if (Test-Path -LiteralPath $zip) {
        Remove-Item -LiteralPath $zip -Force
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $staging,
        $zip,
        [System.IO.Compression.CompressionLevel]::Optimal,
        $false)
}
finally {
    if (Test-Path -LiteralPath $staging) {
        Remove-Item -LiteralPath $staging -Recurse -Force
    }
}

$manifest = [System.IO.File]::ReadAllText($manifestPath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zip).Hash
Write-Host ""
Write-Host "Package : $zip"
Write-Host "Name    : $($manifest.Name)"
Write-Host "Version : $($manifest.AssemblyVersion)"
Write-Host "SHA-256 : $hash"
