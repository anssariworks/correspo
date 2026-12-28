<#
Tests the finished package exactly as it would be handed over: the published program on clean profiles, driven from outside
through Windows' accessibility interface. It has no access to test hooks, and it checks that the package contains none.
  .\Smoke.ps1                      the current version for this PC
  .\Smoke.ps1 -Next <folder>       also opens the same profile with another build, then goes back to this one
  .\Smoke.ps1 -Visible             on screen; without it nothing appears on screen
  .\Smoke.ps1 -Installed <name>    the package that Windows has installed under this family name, started as the Start menu does. Always on screen. SmokeStore.ps1 uses it
#>
[CmdletBinding()]
param([string]$Package, [string]$Next, [string]$Installed, [switch]$Visible)

$ErrorActionPreference='Stop'
# The owner works on this PC while packages are tested, so the whole test, and the programs it opens, runs on a desktop of its own
# (Quiet.ps1): this script starts itself again there and passes on what that run prints. -Visible runs it on screen.
if(!$Visible -and !$Installed -and $env:CORRESPO_OFFSCREEN -ne '1'){
    . "$PSScriptRoot\Quiet.ps1"
    $log=Join-Path ([IO.Path]::GetTempPath()) "correspo-smoke-$PID.log"; $code=1
    $line="`"$((Get-Process -Id $PID).Path)`" -NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    if($Package){ $line+=" -Package `"$Package`"" }; if($Next){ $line+=" -Next `"$Next`"" }
    $env:CORRESPO_OFFSCREEN='1'
    try {
        $child=Start-Quiet -CommandLine $line -Output $log -ErrorFile "$log.err" -Directory $PSScriptRoot
        $shown=0
        do { $ended=$child.WaitForExit(500); $text=@(Get-Content -LiteralPath $log -ErrorAction SilentlyContinue); if($text.Count -gt $shown){ $text | Select-Object -Skip $shown; $shown=$text.Count } } until($ended)
        Get-Content -LiteralPath "$log.err" -ErrorAction SilentlyContinue
        $code=$child.ExitCode
    } finally { $env:CORRESPO_OFFSCREEN=$null; Remove-Item -LiteralPath $log,"$log.err" -ErrorAction SilentlyContinue }
    exit $code
}
. "$PSScriptRoot\SmokeKit.ps1"
Add-Type -Namespace Native -Name Machine -MemberDefinition '[DllImport("kernel32.dll")] public static extern bool IsWow64Process2(IntPtr process, out ushort emulated, out ushort native); [DllImport("kernel32.dll", SetLastError=true)] public static extern bool GetProcessInformation(IntPtr process, int kind, out ulong info, int size);'
$native=0; $emulated=0; [void][Native.Machine]::IsWow64Process2((Get-Process -Id $PID).Handle,[ref]$emulated,[ref]$native)
$cpu=if($native -eq 0xAA64){'arm64'}else{'x64'}
$version=([xml](Get-Content -LiteralPath "$PSScriptRoot\Directory.Build.props")).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if($Installed){ $Package=(Get-AppxPackage | Where-Object PackageFamilyName -eq $Installed).InstallLocation; if(!$Package){ throw "Windows has no package $Installed." } }
if(!$Package){ $Package="$PSScriptRoot\dist\Correspo-win-$cpu" }
$Package=(Resolve-Path -LiteralPath $Package).Path
$work="$PSScriptRoot\TestData\smoke-$(Get-Date -Format 'yyyyMMdd-HHmmss')-$PID"; New-Item -ItemType Directory $work | Out-Null
function Read-Pe([string]$File){ $b=New-Object byte[] 4096; $s=[IO.File]::Open($File,'Open','Read','ReadWrite'); [void]$s.Read($b,0,4096); $s.Dispose(); $at=[BitConverter]::ToInt32($b,60); [BitConverter]::ToUInt16($b,$at+4) }

try {
    # ---- The files ----
    # A copy to try out has no processor type in its name. It is made for this PC.
    $want=if($Package -match 'arm64' -or ($Package -notmatch 'x64' -and $cpu -eq 'arm64')){0xAA64}else{0x8664}
    $files=Get-ChildItem -LiteralPath $Package -Recurse -File
    Test-Fact 'the program is a native build for this processor type' ((Read-Pe "$Package\Correspo.exe") -eq $want) ('0x{0:X4}' -f (Read-Pe "$Package\Correspo.exe"))
    $foreign=$files | Where-Object { $_.Extension -in '.dll','.exe' } | Where-Object { $m=Read-Pe $_.FullName; $m -notin $want,0x14c } | ForEach-Object Name
    Test-Fact 'no library inside is for another processor type' (!$foreign) ($foreign -join ', ')
    $own=[IO.File]::ReadAllBytes("$Package\Correspo.dll"); $text=[Text.Encoding]::ASCII.GetString($own); $hooks='SavePath','Launched','Picked','Answer','Asked','CaptionShown','FolderaPlace','ProgramStart','AboveStand','Stand','HandedOver','set_GooglePage' | Where-Object { $text -cmatch "\x00$_\x00" }
    # The switch by which tests move the data folder is a text, not a name.
    if([Text.Encoding]::GetEncoding(28591).GetString($own).Contains((-join ('CORRESPO_PROFILE'.ToCharArray() | ForEach-Object { "$_`0" })))){ $hooks=@($hooks)+'CORRESPO_PROFILE' }
    Test-Fact 'the package contains no test hooks' (!$hooks -and !($files | Where-Object Name -match 'Verify')) ($hooks -join ', ')
    Test-Fact 'licences travel with it' (Test-Path "$Package\THIRD-PARTY-NOTICES.txt")
    Test-Fact 'no debug symbols or build paths' (!($files | Where-Object Extension -eq '.pdb') -and $text -notmatch '[A-Za-z]:\\Users\\')

    # ---- First start on a clean profile ----
    $profile1="$work\first"; $app=Start-Correspo $Package $profile1 -Welcome; $w=$app.Window
    # Versions before 0.6.0 begin in the practice mailbox. Of those after it, only the introduction may come first.
    if(Get-ById $w 'Welcome.Skip'){
        Test-Fact 'a clean profile opens with the introduction' $true "$($app.Milliseconds) ms"
        Test-Fact 'and has no mail and no account yet' (!(Test-Path "$profile1\practice") -and !(Test-Path "$profile1\accounts\accounts.json"))
        $app.Milliseconds=Open-Practice $w
    } else { Test-Fact 'only a version before 0.6.0 begins without the introduction' ([version](Get-Item "$Package\Correspo.exe").VersionInfo.FileVersion -lt [version]'0.6.0') }
    Test-Fact 'the practice mailbox opens with an email on screen' $true "$($app.Milliseconds) ms, including building the practice mailbox"
    # IsWow64Process2 can't tell x64 emulation on ARM64 from a native program. The machine type of the process itself can.
    $info=[uint64]0; $asked=[Native.Machine]::GetProcessInformation($app.Process.Handle,9,[ref]$info,8); $machine=[int]($info -band 0xFFFF)
    Test-Fact $(if($want -eq $native){'it runs natively, without emulation'}else{'it runs, under emulation on this PC'}) ($asked -and $machine -eq $want) ('process 0x{0:X4}, this PC 0x{1:X4}' -f $machine,$native)
    Test-Fact 'it says that this is the practice mailbox' ([bool](Get-ByName $w 'Practice mailbox'))
    # Find a subject and reply to all.
    Set-Text (Wait-For { Get-Field $w 'Search subjects' } 'subject search') 'route 03'
    $subject=Wait-For { $w.FindAll($Under,(New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))) | Where-Object { $_.Current.Name -match '^Cove Energy \| AR26 \| Design route 03' } | Select-Object -First 1 } 'the subject'
    $subject.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    [void](Wait-For { (Get-Text (Get-ById $w 'List.Title')) -match 'Design route 03' } 'its list')
    Test-Fact 'a subject found by typing opens its own list' $true (Get-Text (Get-ById $w 'List.Summary'))
    Start-Sleep -Milliseconds 500; Invoke-Element (Get-ById $w 'Reader.ReplyAll')
    $box=Wait-For { $s=Get-ById $w 'Compose.Subject'; if($s -and (Get-Text $s) -match '^RE: '){ $s } } 'the reply'
    Test-Fact 'Reply All opens a reply in the same window' ((Get-Text $box) -eq 'RE: Cove Energy | AR26 | Design route 03') (Get-Text $box)
    $mark="Package check $(Get-Random -Maximum 99999)"; Set-Text $box $mark
    [void](Wait-For { (Get-Text (Get-ById $w 'Compose.Saved')) -match '^Saved' } 'the automatic save'); Test-Fact 'the draft saves itself' $true
    # A second start hands over to the first.
    $second=Start-Program $Package $profile1
    Test-Fact 'a second start uses the open window' ($second.WaitForExit(15000) -and !$app.Process.HasExited)
    Test-Fact 'closing the window ends the program' (Stop-Correspo $app)

    # ---- Restart, recover the draft, send it ----
    $app=Start-Correspo $Package $profile1; $w=$app.Window
    $tab=Wait-For { Get-ByName $w $mark } 'the draft tab'; Test-Fact 'the draft is back after a restart' $true "$($app.Milliseconds) ms to open"
    Invoke-Element $tab; $send=Wait-For { $s=Get-ById $w 'Compose.Send'; if($s -and !$s.Current.IsOffscreen){ $s } } 'the composer'; Start-Sleep -Milliseconds 700; Invoke-Element $send
    [void](Wait-For { !(Get-ByName $w $mark) } 'the composer to close'); Start-Sleep -Seconds 6
    Invoke-Element (Wait-For { Get-ByName $w 'Sent' } 'Sent'); [void](Wait-For { (Get-Rows $w) -match [regex]::Escape($mark) } 'the sent message' 25)
    Test-Fact 'the message is delivered and listed under Sent' $true
    if(Test-Path "$PSScriptRoot\TestData"){ $db=Get-ChildItem "$profile1\practice\service" -File -ErrorAction SilentlyContinue; Test-Fact 'the practice mail service stores its mail inside the chosen profile' ([bool]$db) "$($db.Count) files" }

    # ---- A kill, as after a crash ----
    Invoke-Element (Wait-For { Get-ById $w 'Command.New' } 'New mail'); $box=Wait-For { $s=Get-ById $w 'Compose.Subject'; if($s -and !$s.Current.IsOffscreen){ $s } } 'a new message'; $mark2="Interrupted $(Get-Random -Maximum 99999)"; Set-Text $box $mark2
    [void](Wait-For { (Get-Text (Get-ById $w 'Compose.Saved')) -match '^Saved' } 'the save'); $app.Process.Kill(); [void]$app.Process.WaitForExit(10000); Start-Sleep -Seconds 1
    $app=Start-Correspo $Package $profile1; $w=$app.Window; [void](Wait-For { Get-ByName $w $mark2 } 'the interrupted draft'); Test-Fact 'a draft survives the program being killed' $true
    [void](Stop-Correspo $app)

    # ---- Upgrade and rollback on the same profile ----
    if($Next){
        $app=Start-Correspo $Next $profile1; $w=$app.Window; $news=$app.News; $kept=[bool](Wait-For { Get-ByName $w $mark2 } 'the draft in the newer version'); [void](Stop-Correspo $app)
        Test-Fact 'a newer version opens the same profile with its drafts' $kept (Get-Item "$Next\Correspo.exe").VersionInfo.ProductVersion
        if([version]((Get-Item "$Next\Correspo.exe").VersionInfo.ProductVersion -split '\+')[0] -ge [version]'1.2.0'){ $app=Start-Correspo $Next $profile1; [void](Stop-Correspo $app); Test-Fact 'its news comes once, and not at the next start' ($news -and !$app.News) }
        $app=Start-Correspo $Package $profile1; $w=$app.Window; $kept=[bool](Wait-For { Get-ByName $w $mark2 } 'the draft after going back'); Invoke-Element (Get-ByName $w 'Sent'); $sent=[bool](Wait-For { (Get-Rows $w) -match [regex]::Escape($mark) } 'the sent message' 20); [void](Stop-Correspo $app)
        Test-Fact 'going back to this version keeps drafts and mail' ($kept -and $sent)
    }
    # ---- A damaged settings file ----
    $settings=Get-ChildItem $profile1 -Filter *.json -File | Select-Object -First 1; if($settings){ [IO.File]::WriteAllText($settings.FullName,'{ "Theme": '); $app=Start-Correspo $Package $profile1; Test-Fact 'a damaged settings file does not stop it, and counts as no update' (!$app.News) $settings.Name; [void](Stop-Correspo $app) }
}
catch { Test-Fact 'the run finished' $false $_.Exception.Message }
finally { foreach($p in $script:started){ if(!$p.HasExited){ $p.Kill() } } }
$bad=@($results | Where-Object { !$_.ok }).Count
New-Item -ItemType Directory -Force "$PSScriptRoot\evidence" | Out-Null
[ordered]@{finished=(Get-Date).ToString('o');package=(Split-Path $Package -Leaf);sha256=(Get-FileHash -LiteralPath "$Package\Correspo.dll" -Algorithm SHA256).Hash;passed=$results.Count-$bad;failed=$bad;results=$results} | ConvertTo-Json -Depth 4 | Out-File "$PSScriptRoot\evidence\smoke-$(Split-Path $Package -Leaf).json" -Encoding utf8
if(Test-Path "$PSScriptRoot\evidence\suite.json"){ try { & "$PSScriptRoot\Report.ps1" } catch { "The results page was not rewritten: $($_.Exception.Message)" } }
"$($results.Count-$bad) passed, $bad failed"
if(!$bad){ Start-Sleep -Seconds 1; try { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction Stop } catch { "Some files were still in use and stayed in $work" } }
exit $(if($bad){1}else{0})