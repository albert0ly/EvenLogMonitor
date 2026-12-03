param(
    [string]$PublishDirectory = $PSScriptRoot,
    [string]$ServiceName = 'EventLogMonitor',
    [switch]$UninstallOllama,
    [switch]$RemoveOllamaModels
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'scripts\uninstall.ps1') -PublishDirectory $PublishDirectory -ServiceName $ServiceName -UninstallOllama:$UninstallOllama -RemoveOllamaModels:$RemoveOllamaModels
