$ErrorActionPreference = 'Stop'

function Merge-Settings($target, $source) {
    foreach ($property in $source.PSObject.Properties) {
        $existing = $target.PSObject.Properties[$property.Name]
        if ($property.Value -is [pscustomobject] -and $null -ne $existing -and
            $existing.Value -is [pscustomobject]) {
            Merge-Settings $existing.Value $property.Value
        } elseif ($null -ne $existing) {
            $existing.Value = $property.Value
        } else {
            $target | Add-Member -NotePropertyName $property.Name -NotePropertyValue $property.Value
        }
    }
}

function Read-JsonFile([string]$path) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required file not found: $path" }
    try { return Get-Content -LiteralPath $path -Raw -Encoding UTF8 | ConvertFrom-Json }
    catch { throw "Cannot parse JSON in '$path': $($_.Exception.Message)" }
}

function Write-JsonFile([string]$path, $value) {
    $json = ConvertTo-Json -InputObject $value -Depth 100
    [System.IO.File]::WriteAllText($path, $json, [System.Text.UTF8Encoding]::new($false))
}

function Resolve-IdentityReference([string]$identity) {
    if ([string]::IsNullOrWhiteSpace($identity)) { return $null }
    try {
        return ([System.Security.Principal.NTAccount]::new($identity)).Translate([System.Security.Principal.SecurityIdentifier])
    } catch [System.Security.Principal.IdentityNotMappedException] {
        return $null
    }
}

function Protect-ConfigFile([string]$path, [string]$additionalIdentity = '') {
    $acl = [System.Security.AccessControl.FileSecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    $identities = @(
        [System.Security.Principal.WindowsIdentity]::GetCurrent().User,
        [System.Security.Principal.SecurityIdentifier]::new('S-1-5-18'),
        [System.Security.Principal.SecurityIdentifier]::new('S-1-5-32-544')
    )
    foreach ($identity in $identities) {
        $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
            $identity, 'FullControl', 'Allow'))
    }
    if ($additionalIdentity) {
        $resolvedIdentity = Resolve-IdentityReference $additionalIdentity
        if ($null -ne $resolvedIdentity) {
            $acl.AddAccessRule([System.Security.AccessControl.FileSystemAccessRule]::new(
                $resolvedIdentity, 'Read', 'Allow'))
        }
    }
    Set-Acl -LiteralPath $path -AclObject $acl
}

function Grant-DirectoryRead([string]$path, [string]$identity) {
    $resolvedIdentity = Resolve-IdentityReference $identity
    if ($null -eq $resolvedIdentity) { return $false }
    $acl = Get-Acl -LiteralPath $path
    $rule = [System.Security.AccessControl.FileSystemAccessRule]::new(
        $resolvedIdentity, 'ReadAndExecute', 'ContainerInherit, ObjectInherit', 'None', 'Allow')
    $acl.AddAccessRule($rule)
    Set-Acl -LiteralPath $path -AclObject $acl
    return $true
}

function Get-ReceiverBindingEndpoint($binding, [string]$certificateHost = '') {
    $protocol = ([string]$binding.protocol).ToLowerInvariant()
    if ($protocol -notin @('http', 'https')) { throw "Unsupported IIS binding protocol: $protocol" }
    $information = [string]$binding.bindingInformation
    if ($information -notmatch '^(\*|[0-9.]+):([0-9]+):([^:]*)$') {
        throw "Unsupported IIS binding '$information'. Select an IPv4 or wildcard HTTP/HTTPS binding."
    }
    $address = $Matches[1]
    $port = [int]$Matches[2]
    $hostName = $Matches[3]
    if ($port -lt 1 -or $port -gt 65535) { throw "Invalid port in IIS binding '$information'." }
    if ($hostName -match '[*/\\\s?#@]' -or $hostName -like '*:*') {
        throw "Unsupported IIS host name '$hostName'."
    }
    if (-not $hostName) {
        if ($protocol -eq 'https') {
            if ([string]::IsNullOrWhiteSpace($certificateHost)) {
                throw 'An HTTPS binding without a host name requires a certificate host name or IP address.'
            }
            $hostName = $certificateHost.Trim()
        } elseif ($address -eq '*') {
            $hostName = '127.0.0.1'
        } else {
            $hostName = $address
        }
    }
    if ([System.Uri]::CheckHostName($hostName) -notin @(
        [System.UriHostNameType]::Dns, [System.UriHostNameType]::IPv4)) {
        throw "Invalid or unsupported host name '$hostName' for IIS binding '$information'."
    }
    $builder = [UriBuilder]::new($protocol, $hostName, $port, '/EventLogMonitorReceiver')
    return [pscustomobject]@{ Address = $address; HostName = $hostName; Url = $builder.Uri.AbsoluteUri.TrimEnd('/') }
}

function Assert-ReceiverBindingLocal($endpoint, [string[]]$localAddresses, [System.Net.IPAddress[]]$resolved) {
    if ($resolved.Count -eq 0 -or @($resolved | Where-Object {
        $_.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork -or
        $_.ToString() -notin $localAddresses -or
        ($endpoint.Address -ne '*' -and $_.ToString() -ne $endpoint.Address)
    }).Count -gt 0) {
        throw "Binding host '$($endpoint.HostName)' must resolve only to local IPv4 addresses covered by the selected IIS binding. Check DNS and the IIS binding; existing settings were not changed."
    }
}

function Set-ReceiverLoopbackRestriction([string]$path, [string[]]$allowedAddresses = @('127.0.0.1')) {
    $allowedAddresses = @($allowedAddresses | Sort-Object -Unique)
    if ($allowedAddresses.Count -eq 0) { throw 'At least one local IPv4 address is required for IIS restrictions.' }
    foreach ($address in $allowedAddresses) {
        $parsed = $null
        if (-not [System.Net.IPAddress]::TryParse($address, [ref]$parsed) -or
            $parsed.AddressFamily -ne [System.Net.Sockets.AddressFamily]::InterNetwork) {
            throw "Invalid IPv4 restriction address: $address"
        }
    }
    $document = [System.Xml.XmlDocument]::new()
    $document.PreserveWhitespace = $true
    $document.Load($path)
    $root = $document.SelectSingleNode('/configuration')
    if ($null -eq $root) { throw "Cannot find configuration root in '$path'." }
    $location = $document.SelectSingleNode('/configuration/location[@path="."]')
    if ($null -eq $location) { throw "Cannot find receiver IIS location in '$path'." }
    $server = $location.SelectSingleNode('system.webServer')
    if ($null -eq $server) { throw "Cannot find receiver IIS configuration in '$path'." }

    $existingLocationSecurity = $server.SelectSingleNode('security')
    if ($null -ne $existingLocationSecurity) {
        [void]$server.RemoveChild($existingLocationSecurity)
    }

    $globalServer = $root.SelectSingleNode('system.webServer')
    if ($null -eq $globalServer) {
        $globalServer = $document.CreateElement('system.webServer')
        [void]$root.AppendChild($globalServer)
    }
    $security = $globalServer.SelectSingleNode('security')
    if ($null -eq $security) {
        $security = $document.CreateElement('security')
        [void]$globalServer.AppendChild($security)
    }
    $existing = $security.SelectSingleNode('ipSecurity')
    if ($null -ne $existing) {
        $entries = @($existing.SelectNodes('*'))
        if ($existing.GetAttribute('allowUnlisted') -eq 'false' -and
            $existing.GetAttribute('enableProxyMode') -eq 'false' -and $entries.Count -eq ($allowedAddresses.Count + 1) -and
            $entries[0].Name -eq 'clear') {
            $existingAddresses = @($entries | Select-Object -Skip 1 | ForEach-Object {
                if ($_.Name -ne 'add' -or $_.GetAttribute('allowed') -ne 'true') { throw 'Unexpected IIS restriction entry.' }
                $_.GetAttribute('ipAddress')
            } | Sort-Object -Unique)
            if ((Compare-Object $allowedAddresses $existingAddresses).Count -eq 0) {
                $document.Save($path)
                return
            }
        }
        [void]$security.RemoveChild($existing)
    }
    $ipSecurity = $document.CreateElement('ipSecurity')
    $ipSecurity.SetAttribute('allowUnlisted', 'false')
    $ipSecurity.SetAttribute('enableProxyMode', 'false')
    [void]$ipSecurity.AppendChild($document.CreateElement('clear'))
    foreach ($address in $allowedAddresses) {
        $allow = $document.CreateElement('add')
        $allow.SetAttribute('ipAddress', $address)
        $allow.SetAttribute('allowed', 'true')
        [void]$ipSecurity.AppendChild($allow)
    }
    [void]$security.AppendChild($ipSecurity)
    $document.Save($path)
}
