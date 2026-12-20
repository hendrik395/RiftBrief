param(
    [string]$OutDir = ".\lcu_captures"
)
$ErrorActionPreference = "Stop"
$isPs7 = $PSVersionTable.PSVersion.Major -ge 7
if (-not $isPs7) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    if (-not ("LcuLocalhostTls" -as [type])) {
        Add-Type -TypeDefinition @"
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
public static class LcuLocalhostTls {
    public static void Install() {
        ServicePointManager.ServerCertificateValidationCallback =
            (object sender, X509Certificate cert, X509Chain chain, SslPolicyErrors errors) => true;
    }
}
"@
    }
    [LcuLocalhostTls]::Install()
}
$procs = @(Get-CimInstance Win32_Process -Filter "Name='LeagueClientUx.exe'")
if ($procs.Count -eq 0) {
    Write-Error "LeagueClientUx.exe nicht gefunden. Bitte zuerst den LoL-Client starten."
    exit 1
}
$port  = $null
$token = $null
foreach ($proc in $procs) {
    $cmd = [string]$proc.CommandLine
    if ([string]::IsNullOrWhiteSpace($cmd)) { continue }
    $installMatch = [regex]::Match($cmd, '--install-directory=(?:"([^"]+)"|([^\s]+))', 'IgnoreCase')
    if ($installMatch.Success) {
        $installDir = if ($installMatch.Groups[1].Value) { $installMatch.Groups[1].Value } else { $installMatch.Groups[2].Value }
        $lockfilePath = Join-Path $installDir "lockfile"
        if (Test-Path $lockfilePath) {
            try {
                $fs = [IO.File]::Open($lockfilePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete)
                $sr = [IO.StreamReader]::new($fs)
                $parts = $sr.ReadToEnd().Trim().Split(':')
                $sr.Dispose()
                $fs.Dispose()
                if ($parts.Length -ge 4 -and $parts[2] -match '^\d+$' -and $parts[3]) {
                    $port  = $parts[2]
                    $token = $parts[3]
                    break
                }
            } catch { }
        }
    }
    $pm = [regex]::Match($cmd, '--app-port=(\d+)', 'IgnoreCase')
    $tm = [regex]::Match($cmd, '--remoting-auth-token=([^\s"'']+)', 'IgnoreCase')
    if ($pm.Success -and $tm.Success) {
        $port  = $pm.Groups[1].Value
        $token = $tm.Groups[1].Value
        break
    }
}
if (-not $port -or -not $token) {
    Write-Error "Konnte Port oder Auth-Token nicht aus LeagueClientUx.exe / lockfile lesen. Falls der Client als Admin läuft, PowerShell ebenfalls als Admin starten."
    exit 1
}
$auth = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("riot:$token"))
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$runStamp  = (Get-Date).ToString("yyyyMMdd_HHmmss")
$eventLog  = Join-Path $OutDir "events_$runStamp.jsonl"
$maps = @{
    puuid = @{}
    id    = @{}
    name  = @{}
}
function Get-AnonValue([string]$bucket, [string]$raw, [string]$prefix, [bool]$asNumber = $false) {
    if ([string]::IsNullOrWhiteSpace($raw) -or $raw -eq "0" -or $raw -eq "00000000-0000-0000-0000-000000000000") {
        return $raw
    }
    if (-not $maps[$bucket].ContainsKey($raw)) {
        $idx = $maps[$bucket].Count + 1
        $maps[$bucket][$raw] = if ($asNumber) { 100000 + $idx } else { "{0}{1:D2}" -f $prefix, $idx }
    }
    return $maps[$bucket][$raw]
}
function Anonymize-Node($node) {
    if ($null -eq $node) { return }
    if ($node -is [System.Collections.IEnumerable] -and -not ($node -is [string])) {
        foreach ($item in $node) { Anonymize-Node $item }
        return
    }
    if ($node -isnot [PSCustomObject]) { return }
    foreach ($prop in $node.PSObject.Properties) {
        $k = $prop.Name
        $v = $prop.Value
        if ($null -eq $v) { continue }
        if ($v -is [PSCustomObject] -or ($v -is [System.Collections.IEnumerable] -and -not ($v -is [string]))) {
            Anonymize-Node $v
            continue
        }
        switch ($k) {
            { $_ -in @("puuid", "obfuscatedPuuid") } {
                $prop.Value = Get-AnonValue "puuid" ([string]$v) "anon-puuid-"
            }
            { $_ -in @("summonerId", "accountId", "obfuscatedSummonerId") } {
                if ([string]$v -ne "0") {
                    $prop.Value = Get-AnonValue "id" ([string]$v) "" $true
                }
            }
            "gameId" { $prop.Value = 9999999999 }
            { $_ -in @("summonerName", "summonerInternalName", "displayName", "internalName", "gameName", "riotIdGameName") } {
                $prop.Value = Get-AnonValue "name" ([string]$v) "Player_"
            }
            { $_ -in @("tagLine", "riotIdTagline") } { $prop.Value = "ANON" }
            { $_ -in @("gameServerIp", "serverIp") } { $prop.Value = "0.0.0.0" }
            { $_ -in @("encryptionKey", "spectatorKey", "password") } { $prop.Value = "REDACTED" }
        }
    }
}
function Capture-GameflowSession([string]$phaseLabel) {
    $irm = @{
        Uri     = "https://127.0.0.1:$port/lol-gameflow/v1/session"
        Headers = @{ Authorization = "Basic $auth" }
        Method  = "Get"
    }
    if ($isPs7) { $irm["SkipCertificateCheck"] = $true }
    try {
        $session = Invoke-RestMethod @irm
    } catch {
        Write-Warning "GET /lol-gameflow/v1/session fehlgeschlagen: $($_.Exception.Message)"
        return
    }
    $sels = $session.gameData.playerChampionSelections
    if ($sels) {
        $withSpells = @($sels | Where-Object { $_.spell1Id -gt 0 -or $_.spell2Id -gt 0 }).Count
        $smiteCount = @($sels | Where-Object { $_.spell1Id -eq 11 -or $_.spell2Id -eq 11 }).Count
        $queueId    = $session.gameData.queue.id
        Write-Host ("  -> Check [{0}]: Queue={1} | Selections={2} | Mit Spells={3} | Smite(11)={4}" -f `
            $phaseLabel, $queueId, @($sels).Count, $withSpells, $smiteCount) -ForegroundColor Cyan
    }
    Anonymize-Node $session
    $ts = (Get-Date).ToString("yyyyMMdd_HHmmss")
    $outFile = Join-Path $OutDir ("gameflow_session_{0}_{1}.json" -f $phaseLabel.ToLower(), $ts)
    [IO.File]::WriteAllText($outFile, ($session | ConvertTo-Json -Depth 20), $utf8NoBom)
    Write-Host "  -> Fixture gespeichert: $outFile" -ForegroundColor Green
}
function Send-WampSubscribe($socket, [string]$topic) {
    $bytes = [Text.Encoding]::UTF8.GetBytes("[5, `"$topic`"]")
    $seg   = [ArraySegment[byte]]::new($bytes)
    $socket.SendAsync($seg, [Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).GetAwaiter().GetResult() | Out-Null
}
$ws = [Net.WebSockets.ClientWebSocket]::new()
$ws.Options.SetRequestHeader("Authorization", "Basic $auth")
if ($isPs7) {
    $ws.Options.RemoteCertificateValidationCallback = { param($s, $c, $ch, $e) return $true }
}
$ws.ConnectAsync([Uri]"wss://127.0.0.1:$port/", [Threading.CancellationToken]::None).GetAwaiter().GetResult()
Send-WampSubscribe $ws "OnJsonApiEvent_lol-gameflow_v1_gameflow-phase"
Send-WampSubscribe $ws "OnJsonApiEvent_lol-champ-select_v1_session"
Write-Host "LCU verbunden (Port $port). Log: $eventLog" -ForegroundColor Yellow
Write-Host "Warte auf Events (Dodge, GameStart, InProgress)... Beenden mit Ctrl+C.`n"
$buffer = New-Object byte[] 16384
$capturedGameStart = $false
try {
    while ($ws.State -eq [Net.WebSockets.WebSocketState]::Open) {
        $ms = [IO.MemoryStream]::new()
        $closed = $false
        do {
            $seg  = [ArraySegment[byte]]::new($buffer)
            $task = $ws.ReceiveAsync($seg, [Threading.CancellationToken]::None)
            while (-not $task.AsyncWaitHandle.WaitOne(250)) { }
            $res = $task.GetAwaiter().GetResult()
            if ($res.MessageType -eq [Net.WebSockets.WebSocketMessageType]::Close) { $closed = $true; break }
            $ms.Write($buffer, 0, $res.Count)
        } while (-not $res.EndOfMessage)
        $raw = [Text.Encoding]::UTF8.GetString($ms.ToArray())
        $ms.Dispose()
        if ($closed) { break }
        if ([string]::IsNullOrWhiteSpace($raw)) { continue }
        try { $frame = $raw | ConvertFrom-Json } catch { continue }
        if ($frame.Count -lt 3 -or $frame[0] -ne 8) { continue }
        $topic   = [string]$frame[1]
        $payload = $frame[2]
        $nowUtc  = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
        if ($topic -eq "OnJsonApiEvent_lol-gameflow_v1_gameflow-phase") {
            $phase = [string]$payload.data
            $entry = [ordered]@{ ts_utc = $nowUtc; topic = "gameflow-phase"; eventType = $payload.eventType; phase = $phase }
            [IO.File]::AppendAllText($eventLog, (($entry | ConvertTo-Json -Compress) + "`n"), $utf8NoBom)
            Write-Host "[$nowUtc] gameflow-phase -> $phase"
            if ($phase -in @("Lobby", "Matchmaking", "ChampSelect", "None")) {
                $capturedGameStart = $false
            }
            elseif ($phase -eq "GameStart") {
                $capturedGameStart = $true
                Capture-GameflowSession "GameStart"
            }
            elseif ($phase -eq "InProgress" -and -not $capturedGameStart) {
                Capture-GameflowSession "InProgress"
            }
        }
        elseif ($topic -eq "OnJsonApiEvent_lol-champ-select_v1_session") {
            $csPhase = if ($payload.data -and $payload.data.timer) { [string]$payload.data.timer.phase } else { $null }
            if ($payload.eventType -in @("Create", "Delete") -or $csPhase -eq "FINALIZATION") {
                $entry = [ordered]@{ ts_utc = $nowUtc; topic = "champ-select"; eventType = $payload.eventType; timerPhase = $csPhase }
                [IO.File]::AppendAllText($eventLog, (($entry | ConvertTo-Json -Compress) + "`n"), $utf8NoBom)
                Write-Host "[$nowUtc] champ-select   -> $($payload.eventType) (timer: $csPhase)" -ForegroundColor DarkGray
            }
        }
    }
}
finally {
    if ($ws.State -eq [Net.WebSockets.WebSocketState]::Open) {
        $ws.CloseAsync([Net.WebSockets.WebSocketCloseStatus]::NormalClosure, "done", [Threading.CancellationToken]::None).GetAwaiter().GetResult()
    }
    $ws.Dispose()
}
