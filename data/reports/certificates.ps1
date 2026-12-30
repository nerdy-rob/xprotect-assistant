# When the certificates of the XProtect servers expire. XProtect does not warn about that itself. The date is read the
# way a client sees it, by starting an encrypted connection, so nothing is needed on the servers.
$soon = 60
function Read-Certificate([string]$h, [int]$port) {
    $seen = @{ Open = $false; Expires = $null; Subject = ''; Issuer = ''; Problem = '' }
    # Without an answer to TLS 1.2, let Windows choose (0): a server can allow TLS 1.3 only
    foreach ($protocol in 3072, 0) {
        $c = New-Object System.Net.Sockets.TcpClient; $ssl = $null
        try {
            if (-not $c.BeginConnect($h, $port, $null, $null).AsyncWaitHandle.WaitOne(2000) -or -not $c.Connected) { return $seen }
            $seen.Open = $true
            $c.ReceiveTimeout = 5000; $c.SendTimeout = 5000
            # Every certificate is accepted here, because it is only looked at and nothing is sent
            $check = [System.Net.Security.RemoteCertificateValidationCallback] {
                param($s, $cert, $chain, $errors)
                if ($cert) {
                    $x = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $cert
                    $seen.Expires = $x.NotAfter; $seen.Subject = $x.GetNameInfo('SimpleName', $false); $seen.Issuer = $x.GetNameInfo('SimpleName', $true); $seen.Problem = "$errors"
                }
                return $true
            }
            $ssl = New-Object System.Net.Security.SslStream($c.GetStream(), $false, $check)
            $ssl.AuthenticateAsClient($h, $null, [System.Security.Authentication.SslProtocols]$protocol, $false)
        } catch { } finally { if ($ssl) { $ssl.Dispose() }; $c.Close() }
        if ($seen.Expires) { return $seen }
    }
    return $seen
}

# What to look at. Optional ones are only listed when they answer with a certificate.
$ask = [ordered]@{}
function Add-Place([string]$h, [int]$port, [string]$use, [bool]$optional) {
    $key = "${h}:$port".ToLower()
    if ($h -and $port -and -not $ask.Contains($key)) { $ask[$key] = [pscustomobject]@{ Host = $h; Port = $port; Use = $use; Optional = $optional } }
}
foreach ($s in @(Get-RegisteredService | Where-Object { $_ })) {
    foreach ($u in @($s.UriArray)) {
        $uri = "$u" -as [uri]
        if ($uri -and $uri.IsAbsoluteUri -and $uri.Scheme -eq 'https') { Add-Place $uri.Host $uri.Port $(if (Pick $s @('Name', 'DisplayName')) { Pick $s @('Name', 'DisplayName') } else { 'Registered service' }) $false }
    }
}
foreach ($r in @(Get-VmsRecordingServer | Where-Object { $_ })) {
    $uri = "$(Pick $r @('ActiveWebServerUri', 'WebServerUri'))" -as [uri]
    $port = if ($uri -and $uri.IsAbsoluteUri -and $uri.Port -gt 0) { $uri.Port } else { 7563 }
    Add-Place $r.HostName $port "Recording server $($r.Name)" $false
}
foreach ($h in @(Get-XProtectHosts)) {
    Add-Place $h.Host 443 'Web server (IIS)' $true
    Add-Place $h.Host 9000 'Between the servers' $true
    Add-Place $h.Host 9001 'Between the servers' $true
    Add-Place $h.Host 22331 'Event Server' $true
    Add-Place $h.Host 8082 'Mobile Server' $true
}

$now = Get-Date
$rows = foreach ($a in $ask.Values) {
    $c = Read-Certificate $a.Host $a.Port
    if ($a.Optional -and -not $c.Expires) { continue }
    $days = if ($c.Expires) { [int][math]::Floor(($c.Expires - $now).TotalDays) }
    [pscustomobject][ordered]@{
        Server = $a.Host; Port = $a.Port; 'Used for' = $a.Use
        State = $(if (-not $c.Open) { 'No answer' } elseif (-not $c.Expires) { 'No certificate' } elseif ($days -lt 0) { 'Expired' } elseif ($days -lt $soon) { 'Expires soon' } else { 'OK' })
        Expires = $(if ($c.Expires) { $c.Expires.ToString('yyyy-MM-dd') } else { '' }); 'Days left' = $days
        Certificate = $c.Subject; 'Issued by' = $c.Issuer
        'On this computer' = $(if (-not $c.Expires) { '' } elseif ($c.Problem -match 'ChainErrors') { 'Not trusted' } elseif ($c.Problem -match 'NameMismatch') { 'Made for another name' } else { 'Trusted' })
    }
}
$order = 'Expired', 'Expires soon', 'No answer', 'No certificate', 'OK'
$rows = @($rows | Sort-Object -Property @{ Expression = { [array]::IndexOf($order, $_.State) } }, 'Days left', Server, Port)
if (-not $rows) { 'No XProtect server was found to look at.'; return }
$n = { param($s) @($rows | Where-Object { $_.State -eq $s }).Count }
$withDate = @($rows | Where-Object { $_.Expires })
"Certificates found: $($withDate.Count). Expired: $(& $n 'Expired'). Expiring within $soon days: $(& $n 'Expires soon')."
if ((& $n 'Expired') -or (& $n 'Expires soon')) { 'XProtect does not warn about this. When a certificate expires, clients and servers that use it can no longer connect. Renew it on that computer, then choose the new one in the Milestone Server Configurator (or in IIS for the web server).' }
if (& $n 'No certificate') { 'No certificate: the server answers, but not with an encrypted connection.' }
if (& $n 'No answer') { "No answer: this computer cannot reach that address, so its certificate is not known." }
if (@($rows | Where-Object { $_.'On this computer' -eq 'Not trusted' })) { 'Not trusted: this computer does not know who issued the certificate. Other computers can differ.' }
''
Show-Table $rows -Csv 'certificates'
if ($withDate) { Save-Chart ([ordered]@{ kind = 'bar'; title = 'Days until the certificates expire'; unit = 'days'
    items = @($withDate | Select-Object -First 25 | ForEach-Object { [ordered]@{ label = "$($_.Server):$($_.Port)"; value = [math]::Max(0, [int]$_.'Days left'); detail = "$($_.Expires) $($_.'Used for')" } }); notes = @() }) '1-days' }
