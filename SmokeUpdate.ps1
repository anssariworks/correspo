<#
Tests the installer and the updates for real: a setup program installs a test version into a folder under TestData, Correspo finds newer versions in a folder,
fetches them, takes them at once or at the next start, survives a damaged one, and is removed again. Everything runs under the name CorrespoTest,
on a desktop of its own and with a data folder of its own. The start menu, the taskbar and an installed Correspo are never touched.
  .\SmokeUpdate.ps1            for this PC's processor type, about four minutes
  .\SmokeUpdate.ps1 -Reuse     with the packages of the last run
#>
[CmdletBinding()]
param([switch]$Reuse, [switch]$Visible)

$ErrorActionPreference='Stop'
if(!$Visible -and $env:CORRESPO_OFFSCREEN -ne '1'){
    . "$PSScriptRoot\Quiet.ps1"
    $log=Join-Path ([IO.Path]::GetTempPath()) "correspo-smokeupdate-$PID.log"; $code=1; $line="`"$((Get-Process -Id $PID).Path)`" -NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""; if($Reuse){ $line+=' -Reuse' }
    $env:CORRESPO_OFFSCREEN='1'
    try {
        $child=Start-Quiet -CommandLine $line -Output $log -ErrorFile "$log.err" -Directory $PSScriptRoot; $shown=0
        do { $ended=$child.WaitForExit(500); $text=@(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue); if($text.Count -gt $shown){ $text | Select-Object -Skip $shown; $shown=$text.Count } } until($ended)
        Get-Content -LiteralPath "$log.err" -ErrorAction SilentlyContinue; $code=$child.ExitCode
    } finally { $env:CORRESPO_OFFSCREEN=$null; Remove-Item -LiteralPath $log,"$log.err" -ErrorAction SilentlyContinue }
    exit $code
}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$A=[Windows.Automation.AutomationElement]; $Under=[Windows.Automation.TreeScope]::Descendants
$dotnet=Join-Path $PSScriptRoot '.tools\dotnet\dotnet.exe'; if(!(Test-Path -LiteralPath $dotnet)){ $dotnet=(Get-Command dotnet.exe).Source }
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'; $env:DOTNET_ROOT=Split-Path $dotnet; $vpk="$PSScriptRoot\.tools\vpk\vpk.exe"
$cpu=if((Get-CimInstance Win32_Processor | Select-Object -First 1).Architecture -eq 12){'arm64'}else{'x64'}; $channel="win-$cpu"; $id='CorrespoTest'
$packs="$PSScriptRoot\TestData\update-packages"; $feed="$PSScriptRoot\TestData\update-feed"; $work="$PSScriptRoot\TestData\update-$(Get-Date -Format 'yyyyMMdd-HHmmss')"; $place="$work\$id"; $mail="$work\mail"
$key="HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$id"
# Whatever starts Correspo without naming a data folder gets this one, never the real one.
$env:CORRESPO_PROFILE="$work\unnamed"
$results=[Collections.Generic.List[object]]::new()
function Test-Fact([string]$Id,[bool]$Ok,[string]$Detail=''){ $results.Add([pscustomobject]@{check=$Id;ok=$Ok;detail=$Detail}); "{0}  {1}{2}" -f $(if($Ok){'PASS'}else{'FAIL'}),$Id,$(if($Detail){"  ($Detail)"}) | Out-Host }
function Wait-For([scriptblock]$What,[string]$Name,[double]$Seconds=20){ $end=[DateTime]::UtcNow.AddSeconds($Seconds); while([DateTime]::UtcNow -lt $end){ try { $v=& $What } catch { $v=$null }; if($v){ return $v }; Start-Sleep -Milliseconds 80 }; throw "Timed out waiting for $Name" }
function Get-ById($Root,[string]$Id){ $Root.FindFirst($Under,(New-Object Windows.Automation.PropertyCondition($A::AutomationIdProperty,$Id))) }
function Invoke-Element($Element){ $Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
# On a busy PC a button may not be drawn yet, or be drawn anew in the very moment it is pressed. A button that never comes or never answers still fails.
function Push-Button($Root,[string]$Id,[scriptblock]$Where){ if(!$Where){ $Where={ Get-ById $Root $Id } }; $end=[DateTime]::UtcNow.AddSeconds(20); while($true){ $b=Wait-For $Where "the button $Id"; try { Invoke-Element $b; return } catch { if([DateTime]::UtcNow -gt $end){ throw }; Start-Sleep -Milliseconds 250 } } }
function Get-Installed{ @(Get-Process Correspo -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$place\",[StringComparison]::OrdinalIgnoreCase) }) }
function Get-Release{ ([xml](Get-Content -LiteralPath "$place\current\sq.version" -Raw)).package.metadata.version }
function Get-Windows([int]$Process){ $A::RootElement.FindAll([Windows.Automation.TreeScope]::Children,(New-Object Windows.Automation.PropertyCondition($A::ProcessIdProperty,$Process))) }
# With a mail link the draft stands where the open email would be.
function Get-Main([int]$Process){ foreach($w in Get-Windows $Process){ if((Get-ById $w 'Reader.ReplyAll') -or (Get-ById $w 'Compose.Send') -or (Get-ById $w 'News.Delete') -or (Get-ById $w 'Welcome.Skip')){ return $w } } }
# The program that runs from the installed folder, with its mailbox open. Started here, or by the updater.
function Open-Correspo([switch]$Already,[string[]]$With=@()){
    if(!$Already){ Start-Process -FilePath "$place\current\Correspo.exe" -ArgumentList (@('--profile',"`"$mail`"")+$With) | Out-Null }
    $w=Wait-For { $p=Get-Installed; if($p.Count -eq 1){ Get-Main $p[0].Id } } 'Correspo to open' 60
    if(Get-ById $w 'Welcome.Skip'){ Push-Button $w 'Welcome.Skip'; Push-Button $w 'SignIn.Practice' }
    # After an update the news lies over the mailbox. It is read and deleted.
    if(Get-ById $w 'News.Delete'){ Push-Button $w 'News.Delete' }
    [void](Wait-For { $s=Get-ById $w 'Reader.ReplyAll'; if(!$s){ $s=Get-ById $w 'Compose.Send' }; $s -and !$s.Current.IsOffscreen } 'the mailbox' 40); $w
}
function Close-Correspo($Window){ $p=Get-Installed; $Window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close(); foreach($one in $p){ [void]$one.WaitForExit(20000) } }
function Open-About($Window){
    Push-Button $Window 'Command.Settings'; $process=(Get-Installed)[0].Id
    Push-Button $Window 'Page.About' { foreach($w in Get-Windows $process){ if($l=Get-ById $w 'Page.About'){ return $l } }; Get-ById $Window 'Page.About' }
    $script:sheet=Wait-For { foreach($w in @(Get-Windows $process)+$Window){ if(Get-ById $w 'About.Updates'){ return $w } } } 'the page About'
}
function Get-Said{ (Get-ById $script:sheet 'About.Updates').Current.Name }
function Find-Update([string]$Expected,[double]$Seconds=60){ Push-Button $script:sheet 'About.Check'; try { [void](Wait-For { (Get-Said) -like $Expected } $Expected $Seconds) } catch { }; Get-Said }
function Add-Release([string]$Version){ Copy-Item -Path "$packs\$Version\*" -Destination $feed -Force }
# What Windows keeps about programs, by name only, to compare before and after.
function Get-Traces{
    $menu=[Environment]::GetFolderPath('StartMenu'); $local=[Environment]::GetFolderPath('LocalApplicationData'); $temp=[IO.Path]::GetTempPath()
    Get-ChildItem 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' | ForEach-Object { "programs: $($_.PSChildName)" }
    Get-ChildItem -LiteralPath $menu -Recurse -Filter *.lnk -ErrorAction SilentlyContinue | ForEach-Object { "start menu: $($_.Name)" }
    Get-ChildItem -LiteralPath ([Environment]::GetFolderPath('Desktop')) -Filter *.lnk -ErrorAction SilentlyContinue | ForEach-Object { "desktop: $($_.Name)" }
    Get-ChildItem -LiteralPath "$([Environment]::GetFolderPath('ApplicationData'))\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar" -ErrorAction SilentlyContinue | ForEach-Object { "taskbar: $($_.Name) $($_.LastWriteTimeUtc.Ticks)" }
    Get-ChildItem -LiteralPath $local,$temp -ErrorAction SilentlyContinue | Where-Object Name -match 'velopack|correspotest' | ForEach-Object { "folder: $($_.FullName)" }
    Get-ChildItem -LiteralPath "$local\velopack" -ErrorAction SilentlyContinue | ForEach-Object { "folder: $($_.FullName)" }
}

try {
    if(!(Test-Path -LiteralPath $vpk)){ throw 'Velopack''s tool is missing. Build.ps1 -Installer says how to get it.' }
    if(Test-Path -LiteralPath $key){ throw "$id is installed already. Remove it first." }
    $before=@(Get-Traces)
    # ---- Four releases of the same program. A build with check hooks may take a folder as its feed, and nothing else differs from the real one. ----
    if(!$Reuse -or !(Test-Path "$packs\9.3.0")){
        if(Test-Path $packs){ Remove-Item $packs -Recurse -Force }
        $app="$packs\app"; & $dotnet publish "$PSScriptRoot\src\Correspo.App\Correspo.App.csproj" --configuration Release --runtime $channel --self-contained true -p:Checks=true "-p:UpdateFeed=$feed" --artifacts-path "$PSScriptRoot\.artifacts\SmokeUpdate" --output $app -v quiet -nologo
        if($LASTEXITCODE){ throw 'Publish failed' }
        $all="$packs\all"; New-Item -ItemType Directory $all | Out-Null
        foreach($v in '9.0.0','9.1.0','9.2.0','9.3.0'){
            Set-Content -LiteralPath "$app\release.txt" -Value $v
            $said=& $vpk --yes --skip-updates pack --packId $id --packVersion $v --packDir $app --mainExe Correspo.exe --packTitle $id --packAuthors Correspo --icon "$PSScriptRoot\src\Correspo.App\correspo.ico" --runtime $channel --channel $channel --shortcuts None --noPortable --outputDir $all
            if($LASTEXITCODE){ $said; throw "Packing $v failed" }
            New-Item -ItemType Directory "$packs\$v" | Out-Null; Copy-Item "$all\*" "$packs\$v"
        }
    }
    if(Test-Path $feed){ Remove-Item $feed -Recurse -Force }; New-Item -ItemType Directory $feed,$work | Out-Null; Add-Release '9.0.0'

    # ---- Install ----
    $setup=Start-Process -FilePath "$packs\9.0.0\$id-$channel-Setup.exe" -ArgumentList '--silent','--installto',"`"$place`"" -PassThru; $null=$setup.Handle; $clock=[Diagnostics.Stopwatch]::StartNew(); [void]$setup.WaitForExit(120000)
    Test-Fact 'the setup program installs without a question' ($setup.ExitCode -eq 0 -and (Test-Path "$place\current\Correspo.exe") -and (Test-Path "$place\Update.exe")) "$($clock.ElapsedMilliseconds) ms, code $($setup.ExitCode)"
    $entry=Get-ItemProperty $key -ErrorAction SilentlyContinue
    Test-Fact 'Windows lists it among the installed programs, by its name and version' ($entry.DisplayName -eq $id -and $entry.DisplayVersion -eq '9.0.0' -and $entry.Publisher -eq 'Correspo') "$($entry.DisplayName) $($entry.DisplayVersion) $($entry.Publisher)"
    Test-Fact 'installing opens no window and makes no data folder' (!(Get-Installed) -and !(Test-Path $env:CORRESPO_PROFILE))
    foreach($why in 'install','obsolete','updated','uninstall'){
        $hook=Start-Process -FilePath "$place\current\Correspo.exe" -ArgumentList "--veloapp-$why",'9.0.0' -PassThru; $null=$hook.Handle; $clock.Restart(); $ended=$hook.WaitForExit(15000)
        Test-Fact "a start by the updater ($why) ends by itself" ($ended -and $hook.ExitCode -eq 0 -and !(Test-Path $env:CORRESPO_PROFILE)) "$($clock.ElapsedMilliseconds) ms"
    }
    $refused=Start-Process -FilePath "$place\current\Correspo.exe" -ArgumentList '--profile',"`"$place\current\mail`"" -PassThru; $null=$refused.Handle
    $said=Wait-For { foreach($w in Get-Windows $refused.Id){ $w.FindAll($Under,[Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name } | Where-Object { $_ -match 'installed in' } } } 'the refusal'; $refused.Kill(); [void]$refused.WaitForExit(5000)
    Test-Fact 'mail can''t be kept inside the installed folder' (!(Test-Path "$place\current\mail")) $said

    # ---- Look, fetch, restart at once ----
    $w=Open-Correspo; Open-About $w
    Test-Fact 'the installed copy knows that it can update itself' ([bool](Get-ById $sheet 'About.Check')) (Get-Said)
    Test-Fact 'it finds that it is up to date' ((Find-Update 'Correspo is up to date*') -like 'Correspo is up to date*') (Get-Said)
    Push-Button $w 'Command.New'; $box=Wait-For { $s=Get-ById $w 'Compose.Subject'; if($s -and !$s.Current.IsOffscreen){ $s } } 'a new message'; $mark="Before the update $(Get-Random -Maximum 99999)"; $box.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($mark)
    Add-Release '9.1.0'; $clock.Restart(); Test-Fact 'it finds a newer version and fetches it' ((Find-Update '*9.1.0 is ready*') -like '*9.1.0 is ready*') "$(Get-Said) $($clock.ElapsedMilliseconds) ms"
    $first=Get-Installed; $clock.Restart(); Push-Button $sheet 'About.Restart'; $gone=$first[0].WaitForExit(20000)
    $w=Open-Correspo -Already; Test-Fact 'Restart now closes it and opens the newer version' ($gone -and (Get-Release) -eq '9.1.0' -and (Get-Content "$place\current\release.txt") -eq '9.1.0') "$(Get-Release), $($clock.ElapsedMilliseconds) ms"
    Test-Fact 'with the same data and the draft that was being written' ([bool](Wait-For { $w.FindFirst($Under,(New-Object Windows.Automation.PropertyCondition($A::NameProperty,$mark))) } 'the draft'))
    Test-Fact 'the list of programs shows the new version' ((Get-ItemProperty $key).DisplayVersion -eq '9.1.0') (Get-ItemProperty $key).DisplayVersion

    # ---- A copy from a folder beside the installed one ----
    $copy=Start-Process -FilePath "$packs\app\Correspo.exe" -ArgumentList '--profile',"`"$mail`"" -PassThru; $null=$copy.Handle
    Test-Fact 'a copy from another folder hands over to the installed one, because both use the same data' ($copy.WaitForExit(15000) -and (Get-Installed).Count -eq 1)

    # ---- The next start takes it ----
    Open-About $w; Add-Release '9.2.0'; Test-Fact 'the next version is fetched as well' ((Find-Update '*9.2.0 is ready*') -like '*9.2.0 is ready*') (Get-Said)
    $running=(Get-Installed)[0].Id; $link=Start-Process -FilePath "$place\current\Correspo.exe" -ArgumentList '--profile',"`"$mail`"",'mailto:dana.whitfield@cove.example?subject=Kept' -PassThru; $null=$link.Handle; [void]$link.WaitForExit(15000); Start-Sleep -Seconds 2
    Test-Fact 'a mail link does not end the window that is open' ((Get-Installed).Count -eq 1 -and (Get-Installed)[0].Id -eq $running -and (Get-Release) -eq '9.1.0') (Get-Release)
    Close-Correspo $w; Test-Fact 'closing leaves the program as it is' ((Get-Release) -eq '9.1.0' -and !(Get-Installed)) (Get-Release)
    $w=Open-Correspo -With 'mailto:dana.whitfield@cove.example?subject=Kept'; Test-Fact 'a start with a mail link opens at once, with the version that is there' ((Get-Release) -eq '9.1.0') (Get-Release); Close-Correspo $w
    # Somebody who sees nothing for a moment clicks again.
    $clock.Restart(); foreach($wait in 700,900,1200){ Start-Process -FilePath "$place\current\Correspo.exe" -ArgumentList '--profile',"`"$mail`"" -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds $wait }
    $w=Open-Correspo -Already; Start-Sleep -Seconds 3; Test-Fact 'the next plain start is the newer version, also when somebody clicks three times' ((Get-Release) -eq '9.2.0' -and (Get-Installed).Count -eq 1) "$(Get-Release), $($clock.ElapsedMilliseconds) ms"

    # ---- A package that spoils on the disk ----
    Open-About $w; Add-Release '9.3.0'; [void](Find-Update '*9.3.0 is ready*'); Close-Correspo $w
    $package=Get-ChildItem "$place\packages" -Filter '*9.3.0*full.nupkg' | Select-Object -First 1; $bytes=[IO.File]::ReadAllBytes($package.FullName); for($i=20000;$i -lt $bytes.Length;$i+=997){ $bytes[$i]=$bytes[$i] -bxor 0x5A }; [IO.File]::WriteAllBytes($package.FullName,$bytes)
    $clock.Restart(); $w=Open-Correspo; Test-Fact 'a package that spoiled leaves the version that works, and opens it' ((Get-Release) -eq '9.2.0' -and (Test-Path "$place\current\Correspo.dll")) "$(Get-Release), $($clock.ElapsedMilliseconds) ms"
    Open-About $w; Test-Fact 'a good one is fetched in its place' ((Find-Update '*9.3.0 is ready*') -like '*9.3.0 is ready*') (Get-Said); Close-Correspo $w; $w=Open-Correspo; Test-Fact 'and starts' ((Get-Release) -eq '9.3.0') (Get-Release)
    $logs=(Get-ChildItem $place,([IO.Path]::GetTempPath()),"$([Environment]::GetFolderPath('LocalApplicationData'))\velopack" -Filter '*velopack*.log' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }); Test-Fact 'the updater''s log names no address' (!($logs | Where-Object { (Get-Content -LiteralPath $_ -Raw) -match 'cove\.example' })) ($logs -join ', ')
    Close-Correspo $w
}
catch { Test-Fact 'the run finished' $false "$($_.Exception.Message) $($_.InvocationInfo.PositionMessage -split "`n" | Select-Object -First 1)" }
finally {
    foreach($p in Get-Installed){ $p.Kill(); [void]$p.WaitForExit(5000) }
    # ---- Remove, the way Windows does it ----
    if(Test-Path -LiteralPath "$place\Update.exe"){
        $quiet=(Get-ItemProperty $key -ErrorAction SilentlyContinue).QuietUninstallString; "Removing with: $quiet"
        $gone=Start-Process -FilePath "$place\Update.exe" -ArgumentList '--uninstall','--silent' -PassThru; $null=$gone.Handle; [void]$gone.WaitForExit(60000); for($i=0;$i -lt 50 -and (Test-Path $place);$i++){ Start-Sleep -Milliseconds 200 }
        Test-Fact 'removing it takes the program away' (!(Test-Path "$place\current")) "code $($gone.ExitCode), left: $((Get-ChildItem $place -Recurse -Force -ErrorAction SilentlyContinue | ForEach-Object Name) -join ', ')"
        Test-Fact 'and its entry among the installed programs' (!(Test-Path -LiteralPath $key))
        Test-Fact 'but not the mail' (Test-Path "$mail\practice")
    }
    if(Test-Path -LiteralPath $key){ Remove-Item -LiteralPath $key -Recurse }
    # Velopack keeps a log of what its installer and updater did, and leaves it behind.
    $logs="$([Environment]::GetFolderPath('LocalApplicationData'))\velopack"; $kept=@(Get-ChildItem -LiteralPath $logs -ErrorAction SilentlyContinue | ForEach-Object Name | Sort-Object); Test-Fact 'the updater leaves its own log behind, and nothing else' ($kept -join ', ' -in "velopack.log, velopack_$id.log","velopack_$id.log") "$logs`: $($kept -join ', ')"
    Remove-Item -LiteralPath "$logs\velopack_$id.log" -ErrorAction SilentlyContinue; if("folder: $logs" -notin $before){ Remove-Item -LiteralPath $logs -Recurse -ErrorAction SilentlyContinue }
    $after=@(Get-Traces); $left=@($after | Where-Object { $_ -notin $before }); Test-Fact 'without that log nothing of it is left in Windows, and the start menu and the taskbar are as they were' (!$left -and !($before | Where-Object { $_ -notin $after })) ($left -join '; ')
    Test-Fact 'no start missed its data folder' (!(Test-Path $env:CORRESPO_PROFILE))
}
$bad=@($results | Where-Object { !$_.ok }).Count
"$($results.Count-$bad) passed, $bad failed"
if(!$bad){ Start-Sleep -Seconds 1; try { Remove-Item -LiteralPath $work,$feed -Recurse -Force -ErrorAction Stop } catch { "Some files were still in use and stayed in $work" } }
exit $(if($bad){1}else{0})
