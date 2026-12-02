$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $root 'scripts\deployment-common.ps1')

foreach ($file in @('publish.ps1', 'deployment-common.ps1', 'setup.ps1', 'package-setup.ps1')) {
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile(
        (Join-Path $root "scripts\$file"), [ref]$tokens, [ref]$errors)
    if ($errors.Count -ne 0) { throw "PowerShell syntax error in $file : $($errors[0])" }
}

$base = '{"Rules":[{"Name":"preserved"}],"Nested":{"Keep":"value","Change":"old"},"Numbers":["old"]}' | ConvertFrom-Json
$override = '{"Nested":{"Change":"new","Added":"yes"},"Numbers":["one","two"]}' | ConvertFrom-Json
Merge-Settings $base $override
if ($base.Rules[0].Name -ne 'preserved' -or $base.Nested.Keep -ne 'value' -or
    $base.Nested.Change -ne 'new' -or $base.Nested.Added -ne 'yes' -or
    @($base.Numbers).Count -ne 2 -or $base.Numbers[0] -ne 'one') {
    throw 'Settings merge did not preserve unrelated values or replace arrays.'
}
$sample = Read-JsonFile (Join-Path $root 'setup_config.sample.json')
if (-not $sample.Monitor.Notifications.SmsWebhook.BodyTemplate.Contains('{{phoneNumbersJson}}') -or
    $sample.Ai.Model -ne 'qwen2.5:7b' -or
    $sample.Receiver.Graph.ClientSecret -notmatch '^<.*>$') {
    throw 'Deployment sample is missing expected configuration or placeholders.'
}
$http = Get-ReceiverBindingEndpoint ([pscustomobject]@{ protocol = 'http'; bindingInformation = '*:80:' })
if ($http.Url -ne 'http://127.0.0.1/EventLogMonitorReceiver') { throw 'Incorrect HTTP binding URL.' }
$https = Get-ReceiverBindingEndpoint ([pscustomobject]@{ protocol = 'https'; bindingInformation = '*:443:example.test' })
if ($https.Url -ne 'https://example.test/EventLogMonitorReceiver') { throw 'Incorrect HTTPS host binding URL.' }
$specific = Get-ReceiverBindingEndpoint ([pscustomobject]@{ protocol = 'https'; bindingInformation = '192.0.2.1:8443:' }) 'example.test'
if ($specific.Url -ne 'https://example.test:8443/EventLogMonitorReceiver') { throw 'Incorrect HTTPS certificate host URL.' }
Assert-ReceiverBindingLocal $specific @('127.0.0.1', '192.0.2.1') @([System.Net.IPAddress]::Parse('192.0.2.1'))
$rejected = $false
try { Assert-ReceiverBindingLocal $specific @('127.0.0.1', '192.0.2.1') @([System.Net.IPAddress]::Parse('192.0.2.2')) }
catch { $rejected = $true }
if (-not $rejected) { throw 'Non-local binding host was accepted.' }
$rejected = $false
try { Get-ReceiverBindingEndpoint ([pscustomobject]@{ protocol = 'https'; bindingInformation = '*:443:' }) | Out-Null }
catch { $rejected = $true }
if (-not $rejected) { throw 'HTTPS without a certificate host was accepted.' }
$webConfig = [System.IO.Path]::GetTempFileName()
try {
    [System.IO.File]::WriteAllText($webConfig, '<configuration><location path="."><system.webServer><handlers /></system.webServer></location></configuration>')
    Set-ReceiverLoopbackRestriction $webConfig
    Set-ReceiverLoopbackRestriction $webConfig
    [xml]$result = Get-Content -LiteralPath $webConfig -Raw
    $ip = $result.SelectSingleNode('/configuration/location/system.webServer/security/ipSecurity')
    if ($null -eq $ip -or $ip.GetAttribute('allowUnlisted') -ne 'false' -or
        $ip.GetAttribute('enableProxyMode') -ne 'false' -or
        $null -eq $ip.SelectSingleNode("add[@ipAddress='127.0.0.1' and @allowed='true']") -or
        $null -eq $ip.SelectSingleNode('clear') -or
        $null -eq $result.SelectSingleNode('/configuration/location/system.webServer/handlers')) {
        throw 'Receiver IP restriction is incorrect or removed existing IIS configuration.'
    }
} finally {
    Remove-Item -LiteralPath $webConfig -Force
}
Write-Host 'Deployment script syntax, binding URLs, local address checks, settings, and IIS restrictions passed.'
