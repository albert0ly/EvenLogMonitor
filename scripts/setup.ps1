param(
    [string]$ConfigPath = (Join-Path $PSScriptRoot '..\setup_config.json')
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'deployment-common.ps1')

function Confirm-Action([string]$message) {
    return (Read-Host "$message [y/N]") -match '^(y|yes)$'
}

function Require-Value($value, [string]$name) {
    if ([string]::IsNullOrWhiteSpace([string]$value) -or
        [string]$value -match '^<.*>$' -or [string]$value -match '@example\.com$') {
        throw "Configure a real value for $name in setup_config.json."
    }
}

function Install-Prerequisites {
    if (-not (Get-Service W3SVC -ErrorAction SilentlyContinue) -or
        -not (Get-Module -ListAvailable WebAdministration)) {
        if (-not (Confirm-Action 'IIS management tools are missing. Install IIS and its management tools?')) {
            throw 'IIS is required. Install IIS and its management tools, then run setup again.'
        }
        if (Get-Command Install-WindowsFeature -ErrorAction SilentlyContinue) {
            $result = Install-WindowsFeature Web-Server, Web-Mgmt-Tools, Web-Scripting-Tools
            if (-not $result.Success) { throw 'IIS installation failed.' }
            if ($result.RestartNeeded -ne 'No') { throw 'Restart Windows after installing IIS, then run setup again.' }
        } elseif (Get-Command Enable-WindowsOptionalFeature -ErrorAction SilentlyContinue) {
            $result = Enable-WindowsOptionalFeature -Online -All -NoRestart -FeatureName IIS-WebServerRole, IIS-WebServer, IIS-ManagementConsole, IIS-ManagementScriptingTools
            if ($result.RestartNeeded) { throw 'Restart Windows after installing IIS, then run setup again.' }
        } else {
            throw 'Cannot install IIS automatically on this Windows edition.'
        }
    }
    Import-Module WebAdministration -ErrorAction Stop

    $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    $runtimes = if (Test-Path $dotnet) { & $dotnet --list-runtimes } else { @() }
    $hasRuntime = @($runtimes | Where-Object { $_ -match '^Microsoft\.AspNetCore\.App 10\.' }).Count -gt 0
    $module = Join-Path $env:ProgramFiles 'IIS\Asp.Net Core Module\V2\aspnetcorev2.dll'
    $config = & "$env:windir\System32\inetsrv\appcmd.exe" list config -section:system.webServer/globalModules
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect IIS global modules.' }
    $hasModule = (Test-Path $module) -and (($config -join "`n") -match 'AspNetCoreModuleV2')
    if (-not $hasRuntime -or -not $hasModule) {
        if (-not (Confirm-Action '.NET 10 ASP.NET Core runtime or IIS hosting module is missing. Install the .NET 10 Hosting Bundle?')) {
            throw 'The .NET 10 Hosting Bundle is required for IIS. Install it after IIS, then run setup again.'
        }
        if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
            throw 'winget is unavailable. Install the .NET 10 Hosting Bundle from https://dotnet.microsoft.com/download/dotnet/10.0 and run setup again.'
        }
        & winget install --id Microsoft.DotNet.HostingBundle.10 --exact --source winget --accept-package-agreements --accept-source-agreements
        if ($LASTEXITCODE -ne 0) { throw "Hosting Bundle installation failed (exit code $LASTEXITCODE)." }
        throw 'Hosting Bundle installation completed. Restart Windows if requested, then run setup again to verify IIS hosting.'
    }
}

function Require-IisIpRestrictions([string]$siteName) {
    $appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
    $modules = & $appcmd list config -section:system.webServer/globalModules
    if ($LASTEXITCODE -ne 0) { throw 'Could not inspect IIS global modules.' }
    if (($modules -join "`n") -notmatch 'IpRestrictionModule') {
        if (-not (Confirm-Action 'IIS IP and Domain Restrictions is required to protect the receiver on the existing site. Install it?')) {
            throw 'IIS IP and Domain Restrictions is required. Install it and run setup again.'
        }
        if (Get-Command Install-WindowsFeature -ErrorAction SilentlyContinue) {
            $result = Install-WindowsFeature Web-IP-Security
            if (-not $result.Success) { throw 'IIS IP and Domain Restrictions installation failed.' }
            if ($result.RestartNeeded -ne 'No') { throw 'Restart Windows, then run setup again.' }
        } elseif (Get-Command Enable-WindowsOptionalFeature -ErrorAction SilentlyContinue) {
            $result = Enable-WindowsOptionalFeature -Online -All -NoRestart -FeatureName IIS-IPSecurity
            if ($result.RestartNeeded) { throw 'Restart Windows, then run setup again.' }
        } else {
            throw 'Cannot install IIS IP and Domain Restrictions automatically on this Windows edition.'
        }
        $modules = & $appcmd list config -section:system.webServer/globalModules
        if ($LASTEXITCODE -ne 0 -or ($modules -join "`n") -notmatch 'IpRestrictionModule') {
            throw 'IIS IP restriction module is not available after installation. Restart Windows and run setup again.'
        }
    }
    $enabledModules = & $appcmd list config $siteName -section:system.webServer/modules
    if ($LASTEXITCODE -ne 0 -or ($enabledModules -join "`n") -notmatch 'IpRestrictionModule') {
        throw "IIS IP restrictions are not enabled for site '$siteName'. Enable them for this site and run setup again."
    }
}

function Ensure-ApplicationPool([string]$poolName) {
    $created = $false
    if (Test-Path "IIS:\AppPools\$poolName") {
        Write-Host "Using existing application pool '$poolName'."
    } else {
        New-WebAppPool -Name $poolName | Out-Null
        $created = $true
    }
    Set-ItemProperty "IIS:\AppPools\$poolName" -Name managedRuntimeVersion -Value ''
    return $created
}

function Ensure-WebApplication([string]$siteName, [string]$appName, [string]$physicalPath, [string]$poolName) {
    $existing = Get-WebApplication -Site $siteName -Name $appName
    if ($existing) {
        Write-Host "Using existing IIS application '$siteName/$appName'."
        Set-ItemProperty "IIS:\Sites\$siteName\$appName" -Name physicalPath -Value $physicalPath
        Set-ItemProperty "IIS:\Sites\$siteName\$appName" -Name applicationPool -Value $poolName
        return $false
    }
    New-WebApplication -Site $siteName -Name $appName -PhysicalPath $physicalPath -ApplicationPool $poolName | Out-Null
    return $true
}

function Ensure-Website([string]$siteName, [string]$physicalPath, [string]$poolName, [int]$port) {
    $existing = Get-Website | Where-Object { $_.Name -eq $siteName }
    if ($existing) {
        Write-Host "Using existing IIS site '$siteName'."
        Set-ItemProperty "IIS:\Sites\$siteName" -Name physicalPath -Value $physicalPath
        Set-ItemProperty "IIS:\Sites\$siteName" -Name applicationPool -Value $poolName
        return $false
    }
    New-Website -Name $siteName -PhysicalPath $physicalPath -ApplicationPool $poolName -IPAddress '127.0.0.1' -Port $port | Out-Null
    return $true
}

function Invoke-SetupRollback($state) {
    if ($null -eq $state) { return }

    if ($state.ServiceInstalled -and (Get-Service -Name 'EventLogMonitor' -ErrorAction SilentlyContinue)) {
        try {
            Stop-Service -Name 'EventLogMonitor' -ErrorAction SilentlyContinue
        } catch { }
        sc.exe delete EventLogMonitor | Out-Null
        Write-Host 'Rolled back Windows service installation.'
    }

    if ($state.WebApplicationCreated -and $state.SiteName -and $state.AppName) {
        Remove-WebApplication -Site $state.SiteName -Name $state.AppName
        Write-Host "Rolled back IIS application '$($state.SiteName)/$($state.AppName)'."
    }

    if ($state.WebsiteCreated -and $state.SiteName) {
        Remove-Website -Name $state.SiteName
        Write-Host "Rolled back IIS site '$($state.SiteName)'."
    }

    if ($state.AppPoolCreated -and $state.PoolName -and (Test-Path "IIS:\AppPools\$($state.PoolName)")) {
        Remove-WebAppPool -Name $state.PoolName
        Write-Host "Rolled back IIS application pool '$($state.PoolName)'."
    }
}

function Install-Ollama([string]$model, [string]$endpoint) {
    $uri = $null
    if (-not [uri]::TryCreate($endpoint, [UriKind]::Absolute, [ref]$uri) -or
        $uri.Scheme -notin @('http', 'https')) {
        throw 'Ai.Endpoint must be an absolute HTTP or HTTPS URL.'
    }
    if (-not $uri.IsLoopback) {
        Write-Host 'AI uses a remote Ollama endpoint; install and pull the model on that host separately.'
        return
    }
    $ollama = Get-Command ollama.exe -ErrorAction SilentlyContinue
    if (-not $ollama) {
        if (-not (Confirm-Action "Ollama is not installed. Install it and download model '$model' (several GB)?")) { return }
        if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
            throw 'winget is unavailable. Install Ollama from https://ollama.com/download/windows, then pull the configured model manually.'
        }
        & winget install --id Ollama.Ollama --exact --source winget --accept-package-agreements --accept-source-agreements
        if ($LASTEXITCODE -ne 0) { throw "Ollama installation failed (exit code $LASTEXITCODE)." }
        $path = Join-Path $env:LOCALAPPDATA 'Programs\Ollama\ollama.exe'
    } else {
        $path = $ollama.Source
    }
    if (-not (Test-Path $path)) { throw 'Ollama executable not found. Start Ollama and pull the model manually.' }
    $tagsUrl = $endpoint.TrimEnd('/') + '/api/tags'
    try { $tagsResponse = Invoke-WebRequest -UseBasicParsing -Uri $tagsUrl -TimeoutSec 3 }
    catch {
        $app = Join-Path (Split-Path $path) 'ollama app.exe'
        if (-not (Test-Path $app)) { throw 'Ollama is not running and its Windows app was not found. Start it manually and pull the model.' }
        Start-Process -FilePath $app | Out-Null
        $ready = $false
        for ($i = 0; $i -lt 30; $i++) {
            try {
                $tagsResponse = Invoke-WebRequest -UseBasicParsing -Uri $tagsUrl -TimeoutSec 2
                $ready = $true
                break
            } catch { Start-Sleep -Seconds 1 }
        }
        if (-not $ready) { throw "Ollama did not start at $endpoint. Start it manually and pull the model." }
    }
    $tags = $null
    try { $tags = $tagsResponse.Content | ConvertFrom-Json } catch { }
    $existingModel = $false
    if ($tags -and $tags.models) {
        $existingModel = @($tags.models | Where-Object { $_.name -eq $model -or $_.model -eq $model }).Count -gt 0
    }
    if ($existingModel) {
        if (-not (Confirm-Action "Ollama model '$model' already exists. Re-download or upgrade it?")) { return }
    } elseif (-not (Confirm-Action "Download Ollama model '$model' (several GB)?")) {
        return
    }
    $previousHost = $env:OLLAMA_HOST
    try {
        $env:OLLAMA_HOST = $endpoint
        & $path pull $model
        if ($LASTEXITCODE -ne 0) { throw "Ollama model download failed (exit code $LASTEXITCODE)." }
    } finally { $env:OLLAMA_HOST = $previousHost }
}

$principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this script from an elevated PowerShell window.'
}
$package = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$receiverPath = Join-Path $package 'receiver'
$monitorConfigPath = Join-Path $package 'appsettings.json'
$receiverConfigPath = Join-Path $receiverPath 'appsettings.json'
$setupPath = (Resolve-Path $ConfigPath).Path
$setup = Read-JsonFile $setupPath
$monitor = Read-JsonFile $monitorConfigPath
$receiver = Read-JsonFile $receiverConfigPath
$rollbackState = [pscustomobject]@{
    PoolName = ''
    SiteName = ''
    AppName = ''
    AppPoolCreated = $false
    WebsiteCreated = $false
    WebApplicationCreated = $false
    ServiceInstalled = $false
}
if (-not (Test-Path (Join-Path $package 'EventLogMonitor.exe')) -or
    -not (Test-Path (Join-Path $receiverPath 'web.config'))) {
    throw 'The monitor or IIS receiver publish output is missing. Rebuild the deployment package.'
}
if ($null -eq $setup.Monitor.Notifications -or $null -eq $setup.Receiver.SmsProvider -or
    $null -eq $setup.Receiver.Graph -or $null -eq $setup.Ai) {
    throw 'setup_config.json must contain Monitor.Notifications, Receiver.SmsProvider, Receiver.Graph, and Ai.'
}
$notifications = $setup.Monitor.Notifications
foreach ($name in @('Email', 'MailWebhook', 'SmsWebhook')) {
    if ($null -eq $notifications.$name) { throw "Missing Monitor.Notifications.$name in setup_config.json." }
    if ($notifications.$name.Enabled -isnot [bool]) { throw "Monitor.Notifications.$name.Enabled must be true or false." }
}
if ($notifications.SmsWebhook.Enabled) {
    if (@($notifications.SmsWebhook.PhoneNumbers | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and $_ -ne '+10000000000' }).Count -eq 0) {
        throw 'Configure at least one real SMS phone number in setup_config.json.'
    }
    if ($setup.Receiver.SmsProvider.Enabled -ne $true) { throw 'The SMS provider must be enabled when SMS notifications are enabled.' }
    Require-Value $setup.Receiver.SmsProvider.Inforu.User.Username 'Receiver.SmsProvider.Inforu.User.Username'
    Require-Value $setup.Receiver.SmsProvider.Inforu.User.ApiToken 'Receiver.SmsProvider.Inforu.User.ApiToken'
    if (-not ([string]$notifications.SmsWebhook.BodyTemplate).Contains('{{phoneNumbersJson}}')) {
        throw 'The SMS body template must include {{phoneNumbersJson}} for the bundled receiver.'
    }
}
if ($notifications.MailWebhook.Enabled) {
    if (@($notifications.MailWebhook.To | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and $_ -notmatch '@example\.com$' }).Count -eq 0) {
        throw 'Configure at least one real mail webhook recipient in setup_config.json.'
    }
    foreach ($name in @('TenantId', 'ClientId', 'ClientSecret', 'MailboxAddress')) {
        Require-Value $setup.Receiver.Graph.$name "Receiver.Graph.$name"
    }
}
if ($notifications.Email.Enabled) {
    Require-Value $notifications.Email.SmtpHost 'Monitor.Notifications.Email.SmtpHost'
    Require-Value $notifications.Email.From 'Monitor.Notifications.Email.From'
    if (@($notifications.Email.To | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count -eq 0) {
        throw 'Configure at least one SMTP recipient in setup_config.json.'
    }
}
Require-Value $setup.Ai.Model 'Ai.Model'
Require-Value $setup.Ai.Endpoint 'Ai.Endpoint'
$aiUri = $null
if (-not [uri]::TryCreate($setup.Ai.Endpoint, [UriKind]::Absolute, [ref]$aiUri) -or
    $aiUri.Scheme -notin @('http', 'https')) {
    throw 'Ai.Endpoint must be an absolute HTTP or HTTPS URL.'
}
if ($setup.Ai.TimeoutSeconds -isnot [int] -or $setup.Ai.TimeoutSeconds -le 0) {
    throw 'Ai.TimeoutSeconds must be a positive integer.'
}

Write-Host 'The webhook receiver has no authentication. Setup restricts it to addresses on this computer.'
Write-Host '1. Create a dedicated IIS site on 127.0.0.1:5161'
Write-Host '2. Add an application to an existing IIS site'
$choice = Read-Host 'Choose 1 or 2'
if ($choice -notin @('1', '2')) { throw 'Invalid IIS site choice.' }
Install-Prerequisites

$poolName = 'EventLogMonitorReceiver'
if ($choice -eq '1') {
    $siteName = 'EventLogMonitorReceiver'
    $port = 5161
    foreach ($site in Get-Website) {
        foreach ($binding in $site.bindings.Collection) {
            if ($binding.protocol -eq 'http' -and $binding.bindingInformation -match '^(127\.0\.0\.1|\*):5161:') {
                throw "Port 5161 is already used by IIS site '$($site.Name)'."
            }
        }
    }
    $baseUrl = "http://127.0.0.1:$port"
} else {
    $sites = @(Get-Website)
    if ($sites.Count -eq 0) { throw 'No existing IIS sites were found. Choose the dedicated site option instead.' }
    if ($sites.Count -eq 1) {
        $site = $sites[0]
        Write-Host "Using the only existing IIS site: $($site.Name)"
    } else {
        Write-Host 'Existing IIS sites:'
        for ($i = 0; $i -lt $sites.Count; $i++) {
            Write-Host "$($i + 1). $($sites[$i].Name)"
        }
        $selection = Read-Host 'Choose a site number'
        $index = 0
        if (-not [int]::TryParse($selection, [ref]$index) -or $index -lt 1 -or $index -gt $sites.Count) {
            throw 'Invalid IIS site selection.'
        }
        $site = $sites[$index - 1]
    }
    $siteName = $site.Name
    $bindings = @($site.bindings.Collection | Where-Object { $_.protocol -in @('http', 'https') })
    if ($bindings.Count -eq 0) {
        throw "Site '$siteName' has no HTTP or HTTPS binding. Existing bindings were not changed."
    }
    Write-Host "HTTP and HTTPS bindings on '$siteName':"
    for ($i = 0; $i -lt $bindings.Count; $i++) {
        Write-Host "$($i + 1). $($bindings[$i].protocol) $($bindings[$i].bindingInformation)"
    }
    if ($bindings.Count -eq 1) {
        $selectedBinding = $bindings[0]
        Write-Host 'Using the only available HTTP/HTTPS binding.'
    } else {
        $bindingSelection = Read-Host 'Choose a binding number'
        $bindingIndex = 0
        if (-not [int]::TryParse($bindingSelection, [ref]$bindingIndex) -or
            $bindingIndex -lt 1 -or $bindingIndex -gt $bindings.Count) {
            throw 'Invalid IIS binding selection.'
        }
        $selectedBinding = $bindings[$bindingIndex - 1]
    }
    $certificateHost = ''
    if ($selectedBinding.protocol -eq 'https' -and $selectedBinding.bindingInformation -match '^[^:]+:[0-9]+:$') {
        $certificateHost = Read-Host 'HTTPS binding has no host name. Enter a local DNS name or IP matching its certificate'
    }
    $endpoint = Get-ReceiverBindingEndpoint $selectedBinding $certificateHost
    $localAddresses = @([System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
        ForEach-Object { $_.GetIPProperties().UnicastAddresses } |
        Where-Object { $_.Address.AddressFamily -eq [System.Net.Sockets.AddressFamily]::InterNetwork } |
        ForEach-Object { $_.Address.ToString() })
    $localAddresses = @($localAddresses + '127.0.0.1' | Sort-Object -Unique)
    $appName = 'EventLogMonitorReceiver'
    $baseUrl = $endpoint.Url
    if ($endpoint.Address -eq '*') {
        $restrictionAddresses = $localAddresses
        Write-Host 'The selected IIS binding listens on all local IPv4 addresses. The receiver application will be restricted to this computer''s IPv4 addresses only; site bindings and existing applications will not be modified.'
    } else {
        $restrictionAddresses = @($endpoint.Address)
        Write-Host "The receiver application will be restricted to the IIS binding address $($endpoint.Address) only; site bindings and existing applications will not be modified."
    }
    if ($selectedBinding.protocol -eq 'https') {
        Write-Host 'HTTPS requires a valid certificate for this host trusted by the local machine and the monitor service account.'
    }
    Require-IisIpRestrictions $siteName
}

Write-Host "The monitor and receiver will use $baseUrl. Setup will update their published configuration."
if (-not (Confirm-Action 'Proceed with installation?')) { throw 'Installation cancelled; no application configuration was changed.' }

$rollbackState.PoolName = $poolName
$rollbackState.SiteName = $siteName
if ($choice -eq '2') { $rollbackState.AppName = $appName }

try {
    Merge-Settings $monitor $setup.Monitor
    Merge-Settings $receiver $setup.Receiver
    $monitor.Notifications.SmsWebhook.Url = "$baseUrl/api/sms/webhook"
    $monitor.Notifications.MailWebhook.Url = "$baseUrl/api/email/simplesend"
    if ($choice -eq '2') {
        Set-ReceiverLoopbackRestriction (Join-Path $receiverPath 'web.config') $restrictionAddresses
    }

    $rollbackState.AppPoolCreated = Ensure-ApplicationPool $poolName
    Grant-DirectoryRead $receiverPath "IIS AppPool\$poolName"
    Protect-ConfigFile $setupPath
    Protect-ConfigFile $monitorConfigPath
    Protect-ConfigFile $receiverConfigPath "IIS AppPool\$poolName"
    Write-JsonFile $monitorConfigPath $monitor
    Write-JsonFile $receiverConfigPath $receiver
    Write-JsonFile (Join-Path $package 'ai-settings.json') $setup.Ai

    if ($choice -eq '1') {
        $rollbackState.WebsiteCreated = Ensure-Website $siteName $receiverPath $poolName $port
    } else {
        $rollbackState.WebApplicationCreated = Ensure-WebApplication $siteName $appName $receiverPath $poolName
    }
    try {
        $response = Invoke-WebRequest -UseBasicParsing -Uri "$baseUrl/" -TimeoutSec 30
        if ($response.StatusCode -ne 200) { throw "Receiver returned HTTP $($response.StatusCode)." }
    } catch {
        $detail = $_.Exception.Message
        $logPath = 'C:\ProgramData\EventLogMonitor\Logs\webhookreceiver-.log'
        if (Test-Path $logPath) {
            $tail = Get-Content -LiteralPath $logPath -Tail 20 -ErrorAction SilentlyContinue
            if ($tail) { $detail += "`nRecent receiver log entries:`n$($tail -join "`n")" }
        }
        throw "IIS receiver health check failed at $baseUrl. Inspect the IIS application and logs; setup did not install the monitor service. Details: $detail"
    }
    if (Get-Service -Name 'EventLogMonitor' -ErrorAction SilentlyContinue) {
        Write-Host 'Service EventLogMonitor already exists. Reusing existing service installation.'
    } else {
        & (Join-Path $PSScriptRoot 'install.ps1') -PublishDirectory $package
        $rollbackState.ServiceInstalled = $true
    }
    Write-Host 'Monitor service and IIS receiver are installed. Run the configurator manually.'
    Write-Host 'The setup file and both application settings files contain plaintext secrets; protect any copies.'
    Install-Ollama $setup.Ai.Model $setup.Ai.Endpoint
} catch {
    Invoke-SetupRollback $rollbackState
    throw
}
