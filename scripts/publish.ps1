$ErrorActionPreference = 'Stop'
$serviceProject = Join-Path $PSScriptRoot '..\src\EventLogMonitor\EventLogMonitor.csproj'
$configuratorProject = Join-Path $PSScriptRoot '..\src\EventLogMonitor.Configurator\EventLogMonitor.Configurator.csproj'
$receiverProject = Join-Path $PSScriptRoot '..\src\EventLogMonitor.WebhookReceiver\EventLogMonitor.WebhookReceiver.csproj'
$output = Join-Path $PSScriptRoot '..\publish'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'deployment-common.ps1')

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw '.NET 10 SDK was not found. Install it from https://dotnet.microsoft.com/download/dotnet/10.0'
}

if (Test-Path -LiteralPath $output) {
    $existingOutput = Get-Item -LiteralPath $output -Force
    if (-not $existingOutput.PSIsContainer -or
        ($existingOutput.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
        throw "Publish output must be a regular directory, not a file or link: $output"
    }
    Write-Host "Removing previous publish output: $($existingOutput.FullName)"
    Remove-Item -LiteralPath $existingOutput.FullName -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $output | Out-Null
$output = (Resolve-Path $output).Path
$setupPath = Join-Path $root 'setup_config.json'
if (-not (Test-Path $setupPath)) {
    $sample = Read-JsonFile (Join-Path $root 'setup_config.sample.json')
    $monitor = Read-JsonFile (Join-Path $root 'src\EventLogMonitor\appsettings.json')
    $receiver = Read-JsonFile (Join-Path $root 'src\EventLogMonitor.WebhookReceiver\appsettings.json')
    foreach ($project in @('EventLogMonitor', 'EventLogMonitor.WebhookReceiver')) {
        $development = Join-Path $root "src\$project\appsettings.Development.json"
        if (Test-Path $development) {
            $overrides = Read-JsonFile $development
            if ($project -eq 'EventLogMonitor') { Merge-Settings $monitor $overrides }
            else { Merge-Settings $receiver $overrides }
        }
    }
    $sample.Monitor.Logging = $monitor.Logging
    $sample.Monitor.Notifications = $monitor.Notifications
    $sample.Receiver.SmsProvider = $receiver.SmsProvider
    $sample.Receiver.Graph = $receiver.Graph
    $sample.Receiver.Logging = $receiver.Logging
    Write-JsonFile $setupPath $sample
    Protect-ConfigFile $setupPath
    Write-Host 'Created ignored setup_config.json from the local settings; review it before deployment.'
}

dotnet publish $serviceProject -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $output
if ($LASTEXITCODE -ne 0) { throw 'Publishing the Windows Service failed.' }

dotnet publish $configuratorProject -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -o $output
if ($LASTEXITCODE -ne 0) { throw 'Publishing the Rule Builder failed.' }

dotnet publish $receiverProject -c Release -r win-x64 --self-contained true `
    -o (Join-Path $output 'receiver')
if ($LASTEXITCODE -ne 0) { throw 'Publishing the webhook receiver failed.' }

$scriptsOutput = Join-Path $output 'scripts'
New-Item -ItemType Directory -Force -Path $scriptsOutput | Out-Null
foreach ($file in @('install.ps1', 'uninstall.ps1', 'open-configurator.ps1', 'deployment-common.ps1', 'setup.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination (Join-Path $scriptsOutput $file)
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'package-setup.ps1') -Destination (Join-Path $output 'setup.ps1')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'package-setup.cmd') -Destination (Join-Path $output 'setup.cmd')
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'package-uninstall.ps1') -Destination (Join-Path $output 'uninstall.ps1')
Copy-Item -LiteralPath (Join-Path $root 'setup_config.sample.json') -Destination $output
Copy-Item -LiteralPath $setupPath -Destination (Join-Path $output 'setup_config.json')
Protect-ConfigFile (Join-Path $output 'setup_config.json')

Write-Host "Published files: $output"
Write-Host 'Copy this directory securely to the target computer, edit setup_config.json,'
Write-Host 'and run setup.cmd, approving the administrator prompt.'
