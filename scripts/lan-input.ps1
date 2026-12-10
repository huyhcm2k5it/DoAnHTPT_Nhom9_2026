function Assert-LanInputs {
    param([int] $NodeId, [string[]] $Addresses, $Profile)
    if ($Addresses.Count -ne 3) { throw 'Enter all three current IPv4 addresses.' }
    foreach ($value in $Addresses) {
        $parsed=$null
        if ($value -notmatch '^\d{1,3}(\.\d{1,3}){3}$' -or ![Net.IPAddress]::TryParse($value,[ref]$parsed) -or
            $parsed.AddressFamily -ne [Net.Sockets.AddressFamily]::InterNetwork -or $parsed.ToString() -ne $value -or
            $parsed.Equals([Net.IPAddress]::Any) -or $parsed.Equals([Net.IPAddress]::Broadcast) -or $parsed.GetAddressBytes()[0] -ge 224) {
            throw "Invalid laptop IPv4: $value. Use the four numbers shown by ipconfig."
        }
    }
    if (@($Addresses | Select-Object -Unique).Count -ne 3) { throw 'S1/S2/S3 must have three different IPs.' }
    $localIps=@([Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
        Where-Object { $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up } |
        ForEach-Object { $_.GetIPProperties().UnicastAddresses } | ForEach-Object { $_.Address.IPAddressToString })
    $ownIp=$Addresses[$NodeId-1]
    if ($ownIp -notin $localIps) { throw "S$NodeId IP $ownIp is not assigned to this laptop. Check ipconfig before continuing." }
    $node=$Profile.nodes | Where-Object { $_.id -eq $NodeId }
    if (!$node) { throw "S$NodeId is missing from this profile." }
    $ports=@([int]$node.agentPort,[int]$node.clientPort,[int]$node.peerPort)
    $listeners=[Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()
    if ($listeners | Where-Object { $_.Port -in $ports -and $_.Address.ToString() -in @($ownIp,[string]$node.host,'0.0.0.0','::') }) {
        throw "A previous Agent/Host is still using S$NodeId ports. Stop the case in Dashboard and close the old Agent, then run again."
    }
}
