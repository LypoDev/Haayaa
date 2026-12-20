<#
.SYNOPSIS
    Test d'endurance en lecture seule : mesure régulièrement la mémoire et les ressources de Haayaa.

.DESCRIPTION
    Ne lance, n'arrête et ne modifie rien. Toutes les -Every secondes pendant -Hours heures, relève pour Haayaa.exe
    (instance principale, pas son gardien) : mémoire vive privée, mémoire validée, handles, threads, objets GDI et
    USER, puis la mémoire de ses moteurs WebView2 (arbre des processus msedgewebview2.exe lancés par Haayaa ; les applications
    ouvertes depuis le dock ou le lanceur, elles aussi enfants de Haayaa, sont exclues). Les mesures vont dans un fichier
    CSV (séparateur « ; ») ; à la fin, un résumé par exécution (PID) donne début, fin, maximum et évolution par heure.
    Une fuite se voit à une évolution régulière et positive, notamment des handles ou des objets GDI/USER.
    Si Haayaa n'est pas lancé, le script l'attend jusqu'à -WaitHours heures.

.EXAMPLE
    ./tools/endurance.ps1 -Hours 3 -Out endurance.csv

.EXAMPLE
    ./tools/endurance.ps1 -ExePath "$env:LOCALAPPDATA\HaayaaApp\current\Haayaa.exe" -Hours 8 -Every 300 -Out nuit.csv
#>
[CmdletBinding()]
param(
    [double] $Hours = 3,
    [int] $Every = 180,
    [double] $WaitHours = 2,
    [string] $ExePath,
    [Parameter(Mandatory)] [string] $Out
)

$ErrorActionPreference = 'Stop'
$inv = [cultureinfo]::InvariantCulture
Add-Type -Name Gui -Namespace HaayaaEndurance -MemberDefinition '[DllImport("user32.dll")] public static extern uint GetGuiResources(System.IntPtr h, uint f);'

function Find-Haayaa {
    $candidates = Get-CimInstance Win32_Process -Filter "Name = 'Haayaa.exe'" -Property ProcessId, ExecutablePath, CommandLine |
        Where-Object { $_.CommandLine -notmatch '--taskbar-guard' -and (-not $ExePath -or $_.ExecutablePath -eq $ExePath) }
    foreach ($c in $candidates) {
        $p = Get-Process -Id $c.ProcessId -ErrorAction SilentlyContinue
        if ($p) { return $p }
    }
    return $null
}

$Out = [IO.Path]::GetFullPath($Out)
[IO.File]::WriteAllText($Out, "heure;pid;haayaa_ws;haayaa_validee;handles;threads;gdi;user;arbre_ws;arbre_validee;rendus`n")
$waitUntil = (Get-Date).AddHours($WaitHours)
$end = $null
while ($true) {
    $now = Get-Date
    if ($end -and $now -ge $end) { break }
    if (-not $end -and $now -ge $waitUntil) { break }

    $p = Find-Haayaa
    if ($p) {
        if (-not $end) { $end = $now.AddHours($Hours) }
        $all = Get-CimInstance Win32_Process -Property Name, ProcessId, ParentProcessId, CommandLine
        # Arbre limité aux moteurs WebView2 : les applications ouvertes depuis le dock ou le lanceur sont aussi des
        # processus enfants de Haayaa, mais ne lui appartiennent pas.
        $tree = @{ [int]$p.Id = $true }
        do {
            $added = $false
            foreach ($x in $all) {
                if ($x.Name -eq 'msedgewebview2.exe' -and -not $tree.ContainsKey([int]$x.ProcessId) -and
                    $tree.ContainsKey([int]$x.ParentProcessId)) {
                    $tree[[int]$x.ProcessId] = $true
                    $added = $true
                }
            }
        } while ($added)

        $perf = @{}
        Get-CimInstance Win32_PerfRawData_PerfProc_Process -Property IDProcess, WorkingSetPrivate, PrivateBytes |
            ForEach-Object { $perf[[int]$_.IDProcess] = $_ }
        $ws = 0; $committed = 0; $renderers = 0
        foreach ($x in $all) {
            $id = [int]$x.ProcessId
            if ($tree.ContainsKey($id) -and $perf.ContainsKey($id)) {
                $ws += $perf[$id].WorkingSetPrivate
                $committed += $perf[$id].PrivateBytes
                if ($x.CommandLine -match '--type=renderer') { $renderers++ }
            }
        }
        $me = $perf[[int]$p.Id]
        $line = [string]::Format($inv, '{0:HH:mm};{1};{2:F1};{3:F1};{4};{5};{6};{7};{8:F1};{9:F1};{10}',
            $now, $p.Id, $me.WorkingSetPrivate / 1MB, $me.PrivateBytes / 1MB, $p.HandleCount, $p.Threads.Count,
            [HaayaaEndurance.Gui]::GetGuiResources($p.Handle, 0), [HaayaaEndurance.Gui]::GetGuiResources($p.Handle, 1),
            $ws / 1MB, $committed / 1MB, $renderers)
    }
    else {
        $line = '{0:HH:mm};absent' -f $now
    }
    [IO.File]::AppendAllText($Out, $line + "`n")
    Start-Sleep -Seconds $Every
}

# Résumé par exécution de Haayaa (PID).
$rows = Import-Csv $Out -Delimiter ';' | Where-Object { $_.pid -ne 'absent' -and $_.haayaa_ws }
if (-not $rows) {
    "Haayaa n'a pas été lancé pendant la fenêtre d'observation."
    return
}
foreach ($g in $rows | Group-Object pid) {
    $r = @($g.Group)
    $span = ([datetime]::ParseExact($r[-1].heure, 'HH:mm', $inv) - [datetime]::ParseExact($r[0].heure, 'HH:mm', $inv)).TotalHours
    if ($span -lt 0) { $span += 24 }
    "PID $($g.Name) : $($r.Count) mesures de $($r[0].heure) à $($r[-1].heure) ($([math]::Round($span, 1)) h)"
    foreach ($k in 'haayaa_ws', 'haayaa_validee', 'arbre_ws', 'arbre_validee', 'handles', 'threads', 'gdi', 'user', 'rendus') {
        $v = @($r | ForEach-Object { [double]::Parse($_.$k, $inv) })
        $rate = if ($span -gt 0.2) { ($v[-1] - $v[0]) / $span } else { 0 }
        '  {0,-15} début {1,8:N1}  fin {2,8:N1}  max {3,8:N1}  évolution {4,7:N1} / h' -f $k, $v[0], $v[-1], ($v | Measure-Object -Maximum).Maximum, $rate
    }
}
"Mesures complètes : $Out"
