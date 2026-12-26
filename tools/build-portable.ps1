#requires -Version 5.1
<#
.SYNOPSIS
  Збирає portable-пакет NOMAD 2.1 у каталог app/ (self-contained, без залежності від SDK на цільовій машині).
.DESCRIPTION
  dotnet шукається так: змінна NOMAD_DOTNET -> tools\prerequisites\dotnet\dotnet.exe у корені NOMAD -> PATH.
  Приклад: powershell -ExecutionPolicy Bypass -File tools\build-portable.ps1 -Runtime win-x64
#>
param(
    [string]$Runtime = 'win-x64',
    [string]$Output = 'app'
)
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$project = Join-Path $root 'src\Nomad.Cli\Nomad.Cli.csproj'
$outDir = if ([System.IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $root $Output }

$dotnet = $env:NOMAD_DOTNET
if (-not $dotnet) {
    $bundled = Join-Path $root 'tools\prerequisites\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $bundled) { $dotnet = $bundled }
}
if (-not $dotnet) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $dotnet = $cmd.Source }
}
if (-not $dotnet -or -not (Test-Path -LiteralPath $dotnet)) {
    Write-Host '[NOMAD] Не знайдено .NET SDK (dotnet). Встановіть .NET 10 SDK або задайте NOMAD_DOTNET.'
    exit 1
}

Write-Host "[NOMAD] Публікація portable-пакета: runtime=$Runtime -> $outDir"
& $dotnet publish $project -c Release -r $Runtime --self-contained true -o $outDir
exit $LASTEXITCODE
