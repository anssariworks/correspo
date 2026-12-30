<#
The whole regression suite in one command. Builds once, runs independent areas side by side on disposable profiles,
runs speed measurements alone at the end, and fails if a check fails, an area hangs, or an area doesn't run.
It also fails if an area runs fewer checks than it did in the last complete run that passed (tests\counts.txt). Whoever takes a check away on purpose lowers the number there.
  .\Verify.ps1                      everything
  .\Verify.ps1 -Area "Core loop"    selected areas (-Build Name uses a build folder of its own, for runs side by side)
The person at this PC goes first: the run stays below the priority of ordinary programs, on half of the processor, and a second area starts beside the first only while enough memory is free.
Windows of the checks open on a desktop of their own (Quiet.ps1), so nothing appears on screen and the keyboard stays with the person.
The few checks that read real screen pixels or the clipboard report "untested" there. Run those on screen, briefly:
  .\Verify.ps1 -Visible -Area "Reader on screen","Editor surface"
While nobody works on this PC, -Full uses all of the processor and up to four areas at a time. The memory rule stays, and so does measuring speed alone.
#>
[CmdletBinding()]
param([string[]]$Area, [int]$Lanes=2, [int]$LimitMinutes=12, [string]$Build='Verify', [switch]$Quiet, [switch]$Visible, [switch]$Keep, [switch]$Full)

$ErrorActionPreference='Stop'
if($Full -and !$PSBoundParameters.ContainsKey('Lanes')){ $Lanes=4 }
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$dotnet=Join-Path $PSScriptRoot '.tools\dotnet\dotnet.exe'
if(!(Test-Path -LiteralPath $dotnet)){ $dotnet=(Get-Command dotnet.exe).Source }
$env:DOTNET_ROOT=Split-Path $dotnet
(Get-Process -Id $PID).PriorityClass='BelowNormal' # the build inherits it
$artifacts="$PSScriptRoot\.artifacts\$Build"
& $dotnet build "$PSScriptRoot\tests\Correspo.Verify\Correspo.Verify.csproj" --artifacts-path $artifacts -v quiet -nologo -m:3 -clp:"ErrorsOnly;NoSummary"
if($LASTEXITCODE -ne 0){ throw 'The build failed, so nothing was checked.' }
$exe=(Get-ChildItem "$artifacts\bin\Correspo.Verify" -Recurse -Filter Correspo.Verify.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
# Some names have a character that an ordinary PowerShell window would read wrongly.
try { [Console]::OutputEncoding=[Text.Encoding]::UTF8 } catch [IO.IOException] { }
$known=& $exe --list | ForEach-Object { $p=$_ -split '\|'; [pscustomobject]@{Area=$p[0];Minimum=[int]$p[1];Alone=$p[2] -eq 'True'} }
if($Area){ $missing=$Area | Where-Object { $_ -notin $known.Area }; if($missing){ throw "No such area: $($missing -join ', ')" }; $known=$known | Where-Object { $_.Area -in $Area } }

# Off-screen is the rule: the owner works on this PC while checks run. -Quiet is accepted and means the same.
$offScreen=!$Visible
. "$PSScriptRoot\Quiet.ps1"
. "$PSScriptRoot\Source.ps1"
$source=if(!$Area){ Get-SourceMark $PSScriptRoot }
$counts=[Collections.Generic.SortedDictionary[string,int]]::new([StringComparer]::Ordinal)
if(Test-Path "$PSScriptRoot\tests\counts.txt"){ Get-Content "$PSScriptRoot\tests\counts.txt" -Encoding UTF8 | Where-Object { $_ -match '\|' } | ForEach-Object { $p=$_ -split '\|'; $counts[$p[0]]=[int]$p[1] } }
# One area needs up to about a gigabyte with its browser part. Without that room Windows moves the person's own programs to the disk, and everything stalls.
$room=2.5; $least=[Correspo.QuietDesktop]::Free()
$stamp=Get-Date -Format 'yyyyMMdd-HHmmss'
$work="$PSScriptRoot\TestData\$($Build.ToLowerInvariant())-$stamp"; $evidence="$PSScriptRoot\evidence"; $parts="$work\results"
New-Item -ItemType Directory -Force $parts,$evidence | Out-Null
# The slowest areas start first, so the lanes finish close together.
$last=@{}; if(Test-Path "$evidence\durations.json"){ (Get-Content "$evidence\durations.json" -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $last[$_.Name]=[double]$_.Value } }
$queue=[Collections.Generic.List[object]]@($known | Where-Object { !$_.Alone } | Sort-Object { if($last.ContainsKey($_.Area)){ -$last[$_.Area] } else { -30 } })
$alone=[Collections.Generic.List[object]]@($known | Where-Object Alone)
$running=[Collections.Generic.List[object]]::new(); $done=@(); $clock=[Diagnostics.Stopwatch]::StartNew()
function Start-Area($item){
    $slug=$item.Area -replace '[^\w]+','-'
    if($offScreen){ $p=Start-Quiet -CommandLine "`"$exe`" --area `"$($item.Area)`" --workspace `"$work\$slug`" --evidence `"$parts\$slug`"" -Output "$parts\$slug.log" -ErrorFile "$parts\$slug.err" -Directory $PSScriptRoot -WholeProcessor:($item.Alone -or $Full) }
    else { $p=Start-Process -FilePath $exe -ArgumentList '--area',"`"$($item.Area)`"",'--workspace',"`"$work\$slug`"",'--evidence',"`"$parts\$slug`"" -PassThru -WindowStyle Hidden -RedirectStandardOutput "$parts\$slug.log" -RedirectStandardError "$parts\$slug.err"; [Correspo.QuietDesktop]::Hold($p.Handle,($item.Alone -or $Full)) }
    $null=$p.Handle
    [pscustomobject]@{Item=$item;Slug=$slug;Process=$p;Since=[DateTime]::UtcNow;Hung=$false}
}
while($queue.Count -or $alone.Count -or $running.Count){
    # A new area takes its memory only after some seconds, so the next one waits until that shows.
    while($queue.Count -and $running.Count -lt $Lanes -and (!$running.Count -or ([Correspo.QuietDesktop]::Free() -gt $room -and ([DateTime]::UtcNow-$running[-1].Since).TotalSeconds -gt 8))){ $running.Add((Start-Area $queue[0])); $queue.RemoveAt(0) }
    if(!$queue.Count -and !$running.Count -and $alone.Count){ $running.Add((Start-Area $alone[0])); $alone.RemoveAt(0) }
    Start-Sleep -Milliseconds 200; $least=[Math]::Min($least,[Correspo.QuietDesktop]::Free())
    foreach($run in @($running)){
        if(!$run.Process.HasExited -and ([DateTime]::UtcNow-$run.Since).TotalMinutes -gt $LimitMinutes){ $run.Hung=$true; & taskkill.exe /PID $run.Process.Id /T /F | Out-Null; $run.Process.WaitForExit(5000) | Out-Null }
        if($run.Process.HasExited){ [void]$running.Remove($run); $done+=$run; $file="$parts\$($run.Slug)\results.json"
            $r=if(Test-Path $file){ Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json }
            $run | Add-Member Result $r; $run | Add-Member Seconds ([DateTime]::UtcNow-$run.Since).TotalSeconds
            if($r){ "{0,-28}{1,4} passed{2,4} failed{3,4} untested{4,7:N1} s" -f $run.Item.Area,$r.passed,$r.failed,$r.untested,$run.Seconds } else { "{0,-28}{1}" -f $run.Item.Area,$(if($run.Hung){'HUNG'}else{'NO RESULT'}) } }
    }
}

$passed=0;$failed=0;$untested=0;$bad=@();$metrics=[ordered]@{};$areas=@();$times=[ordered]@{}
foreach($run in $done | Sort-Object { $_.Item.Area }){
    $times[$run.Item.Area]=[Math]::Round($run.Seconds,1)
    if(!$run.Result){ $failed++; $bad+="$($run.Item.Area): $(if($run.Hung){"stopped after $LimitMinutes minutes"}else{"ended without a result, with code 0x$('{0:X}' -f $run.Process.ExitCode). $(Get-Content "$parts\$($run.Slug).err" -Raw -ErrorAction SilentlyContinue)"})"; continue }
    $passed+=$run.Result.passed; $failed+=$run.Result.failed; $untested+=$run.Result.untested
    $areas+=[pscustomobject]@{area=$run.Item.Area;passed=$run.Result.passed;failed=$run.Result.failed;untested=$run.Result.untested;seconds=[Math]::Round($run.Seconds,1)}
    $run.Result.outcomes | Where-Object State -eq 'FAIL' | ForEach-Object { $bad+="$($_.Area): $($_.Id)  $($_.Detail)" }
    if($run.Process.ExitCode -ne 0 -and !$run.Result.failed){ $failed++; $bad+="$($run.Item.Area): ended with code $($run.Process.ExitCode)" }
    $run.Result.metrics.PSObject.Properties | ForEach-Object { $metrics[$_.Name]=$_.Value }
    $ran=$run.Result.passed+$run.Result.failed+$run.Result.untested; $had=0; [void]$counts.TryGetValue($run.Item.Area,[ref]$had)
    if($ran -lt $had){ $failed++; $bad+="$($run.Item.Area): only $ran checks ran, and there were $had in the last complete run" } else { $counts[$run.Item.Area]=$ran }
}
$first=($done | Where-Object Result | Select-Object -First 1).Result
$summary=[ordered]@{finished=(Get-Date).ToString('o');version=$first.version;architecture=$first.architecture;os=$first.os;runtime=$first.runtime;seconds=[Math]::Round($clock.Elapsed.TotalSeconds,1);passed=$passed;failed=$failed;untested=$untested;areas=$areas;metrics=$metrics;failures=$bad
    untestedChecks=@($done | Where-Object Result | ForEach-Object { $_.Result.outcomes } | Where-Object State -eq 'UNTESTED' | ForEach-Object { "$($_.Area): $($_.Id)  $($_.Detail)" })}
if(!$Area){
    if(!$failed -and $passed){
        $here=$known.Area; $lines=$counts.GetEnumerator() | Where-Object { $_.Key -in $here } | ForEach-Object { "$($_.Key)|$($_.Value)" }
        [IO.File]::WriteAllLines("$PSScriptRoot\tests\counts.txt",[string[]]$lines,[Text.UTF8Encoding]::new($false))
        # The numbers themselves are not part of what was checked, so the mark is taken without waiting for them.
        [ordered]@{source=$source;finished=(Get-Date).ToString('o');version=$first.version;passed=$passed;untested=$untested} | ConvertTo-Json | Out-File "$evidence\complete.json" -Encoding utf8
    }
    $summary | ConvertTo-Json -Depth 6 | Out-File "$evidence\suite.json" -Encoding utf8
    $times | ConvertTo-Json | Out-File "$evidence\durations.json" -Encoding utf8
    ($done | Where-Object Result | ForEach-Object { $_.Result.outcomes } | ForEach-Object { "$($_.State)  $($_.Area) - $($_.Id)$(if($_.State -ne 'PASS'){"  $($_.Detail)"})" }) | Out-File "$evidence\suite.txt" -Encoding utf8
    New-Item -ItemType Directory -Force "$evidence\screens" | Out-Null
    Get-ChildItem $parts -Recurse -Filter *.png | Copy-Item -Destination "$evidence\screens" -Force
    & "$PSScriptRoot\Report.ps1"
} else {
    New-Item -ItemType Directory -Force "$evidence\modules" | Out-Null
    Get-ChildItem $parts -Recurse -Filter *.png | Copy-Item -Destination "$evidence\modules" -Force
}
''
$bad | Select-Object -First 40
"$passed passed, $failed failed, $untested untested in $([Math]::Round($clock.Elapsed.TotalSeconds)) s, never less than $([Math]::Round($least,1)) GB of memory free"
# Profiles of a clean run are of no further use. After a failure, and with -Keep, they stay for inspection.
if(!$failed -and !$Keep){ try { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction Stop } catch { "Some test profiles were still in use and stayed in $work" } }
exit $(if($failed -or !$passed){1}else{0})