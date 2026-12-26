#requires -Version 5.1
# NOMAD 2.1 portable/client launcher (Windows PowerShell).
# Uses only app\nomad.exe inside the NOMAD root; never relies on PATH or SDK.
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = if ($env:OS -eq 'Windows_NT') { Join-Path $root 'app\nomad.exe' } else { Join-Path $root 'app/nomad' }

if (-not (Test-Path -LiteralPath $exe)) {
    Write-Host "[NOMAD] Не знайдено portable-компонент: $exe"
    Write-Host "[NOMAD] Зберіть portable-пакет (tools\build-portable.ps1) або запустіть Start-Dev.bat для режиму розробки."
    exit 1
}

& $exe @args
exit $LASTEXITCODE
