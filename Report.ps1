<# Writes evidence\RESULTS.md from the last full suite and the last package checks. Verify.ps1 and Smoke.ps1 call it. #>
$ErrorActionPreference='Stop'
$evidence="$PSScriptRoot\evidence"; $s=Get-Content "$evidence\suite.json" -Raw -Encoding UTF8 | ConvertFrom-Json
function Read-Metric($name){ $v=$s.metrics.$name; if($null -eq $v){ 'not measured' } else { "$v" } }
function Format-Number($name,$unit){ $v=Read-Metric $name; if($v -match '^[\d.,]+$'){ "$([Math]::Round([double]$v,1).ToString('#,0.#',[Globalization.CultureInfo]::InvariantCulture)) $unit" } else { $v } }
$o=[Collections.Generic.List[string]]::new()
$o.Add("# Test results`n")
$o.Add("Correspo $($s.version), $($s.architecture), $($s.os), $($s.runtime). Written by the scripts, not by hand.`n")
$o.Add("## Complete suite`n")
$o.Add("**$($s.passed.ToString('N0',[Globalization.CultureInfo]::InvariantCulture)) checks passed, $($s.failed) failed, $($s.untested) could not be tested**, in $([Math]::Round($s.seconds)) seconds, finished $(([DateTimeOffset]$s.finished).ToString('d MMMM yyyy, HH:mm',[Globalization.CultureInfo]::InvariantCulture)).`n")
if($s.failures){ $o.Add("Failed:`n"); $s.failures | ForEach-Object { $o.Add("- $_") }; $o.Add('') }
if($s.untestedChecks){ $o.Add("Not tested:`n"); $s.untestedChecks | ForEach-Object { $o.Add("- $_") }; $o.Add('') }
$o.Add("| Area | Passed | Failed | Untested | Seconds |`n|---|---:|---:|---:|---:|")
$s.areas | ForEach-Object { $o.Add("| $($_.area) | $($_.passed) | $($_.failed) | $($_.untested) | $($_.seconds) |") }
$o.Add("`n## Speed`n`nMeasured on this PC in a check build, with a large practice mailbox. Middle value, then the slowest.`n`n| What | Result |`n|---|---|")
foreach($m in @(
    @('Open a subject folder','load.subjectMs','load.subjectWorstMs'),@('Open an email until it is painted','load.messageMs','load.messageWorstMs'),
    @('Back to Latest mail','load.latestMs','load.latestWorstMs'),@('Search subjects while typing','load.subjectSearchMs','load.subjectSearchWorstMs'),
    @('Search all mail while typing','load.searchMs','load.searchWorstMs'))){ $o.Add("| $($m[0]) | $(Format-Number "App performance · $($m[1])" 'ms'), $(Format-Number "App performance · $($m[2])" 'ms') |") }
$o.Add("| Longest pause while scrolling | $(Format-Number 'App performance · load.longestFrameMs' 'ms') |")
$o.Add("| Memory after heavy use: the test program with the fictional service inside it, and the mail display | $(Format-Number 'App performance · load.appMB' 'MB'), $(Format-Number 'App performance · load.browserMB' 'MB') |")
$o.Add("| First index of 12,000 messages with their text | $(Read-Metric 'Store performance · first sync and 12,000 bodies') |")
$o.Add("| Save a 90 KB draft safely to disk | $(Read-Metric 'Drafts · durable save of a 90 KB draft') |")
$packages=@(Get-ChildItem $evidence -Filter "smoke-Correspo-$($s.version)-*.json" | ForEach-Object { Get-Content $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json })
if($packages){
    $o.Add("`n## Finished packages`n`nStarted on clean profiles, without the development tools.`n`n| Package | Passed | Failed | SHA-256 of Correspo.dll |`n|---|---:|---:|---|")
    $packages | ForEach-Object { $o.Add("| $($_.package) | $($_.passed) | $($_.failed) | ``$($_.sha256)`` |") }
}
$o.Add("`nEvery single check is listed in ``suite.txt``, and the screenshots are in ``screens``.")
[IO.File]::WriteAllText("$evidence\RESULTS.md",($o -join "`n"),(New-Object Text.UTF8Encoding($false)))
