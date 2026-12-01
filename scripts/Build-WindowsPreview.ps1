param(
    [string]$Version = '0.25.1-csharp-preview.1',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\release')
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out = [IO.Path]::GetFullPath($OutputDirectory)
$stage = Join-Path $out "ClaudeOffice-$Version-win-x64"
$zip = Join-Path $out "ClaudeOffice-$Version-win-x64.zip"
$safePrefix = $out.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not ([IO.Path]::GetFullPath($stage)).StartsWith($safePrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Staging path must stay inside the release directory'
}

New-Item -ItemType Directory -Force -Path $out | Out-Null
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

Push-Location (Join-Path $root 'frontend')
try { npm run build; if ($LASTEXITCODE -ne 0) { throw 'Frontend build failed' } }
finally { Pop-Location }

dotnet publish (Join-Path $root 'backend-dotnet\ClaudeOffice.Server.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $stage
if ($LASTEXITCODE -ne 0) { throw 'Backend publish failed' }

$hookOut = Join-Path $stage 'hook'
dotnet publish (Join-Path $root 'hooks-dotnet\ClaudeOffice.Hook.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $hookOut
if ($LASTEXITCODE -ne 0) { throw 'Hook publish failed' }

Copy-Item -LiteralPath (Join-Path $root 'frontend\out') -Destination (Join-Path $stage 'wwwroot') -Recurse
Copy-Item -LiteralPath (Join-Path $root 'backend-dotnet\README.md') -Destination (Join-Path $stage 'README.md')
Set-Content -LiteralPath (Join-Path $stage 'Start-ClaudeOffice.cmd') -Value '@echo off', 'cd /d "%~dp0"', 'ClaudeOffice.Server.exe --open-browser' -Encoding Ascii

Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -Force
Get-Item -LiteralPath $zip | Select-Object FullName, Length
Get-FileHash -LiteralPath $zip -Algorithm SHA256
