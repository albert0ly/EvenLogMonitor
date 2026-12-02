param(
    [string]$ConfigPath = (Join-Path $PSScriptRoot 'setup_config.json')
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'scripts\setup.ps1') -ConfigPath $ConfigPath
