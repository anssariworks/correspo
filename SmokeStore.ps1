<#
Installs the Store package made by BuildStore.ps1 on this PC, tries it with the practice mailbox, and removes it again.
Windows has to be in Developer Mode, because the package has no signature before the Store gives it one. Windows of Correspo appear on screen.
Real mail is never opened: every start names a data folder of its own, and links and files are led to one as well.
#>
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'; Add-Type -AssemblyName System.IO.Compression.FileSystem
. "$PSScriptRoot\SmokeKit.ps1"
$version=([xml](Get-Content -LiteralPath "$PSScriptRoot\Directory.Build.props")).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$cpu=if([Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE','Machine') -eq 'ARM64'){'arm64'}else{'x64'}
$bundle="$PSScriptRoot\dist\store\Correspo-$version.msixbundle"; $loose="$PSScriptRoot\dist\Correspo-win-$cpu"; if(Test-Path "$loose.new\Correspo.exe"){ $loose="$loose.new" }
if((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' -ErrorAction SilentlyContinue).AllowDevelopmentWithoutDevLicense -ne 1){ throw 'Developer Mode is off. It is in Windows'' settings, under System, For developers (Advanced).' }
$make=Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\$cpu\makeappx.exe" | Select-Object -Last 1 -ExpandProperty FullName
$trial="$PSScriptRoot\.artifacts\StoreTrial"; $Package="$trial\Correspo-store-$cpu"; $data="$PSScriptRoot\TestData\store-$PID"; $links="$data\links"
# Two folders where Correspo's own would be. One is made by the folder copy, the other by the package.
$shared="$env:LOCALAPPDATA\CorrespoTrial-$PID"; $fresh="$env:LOCALAPPDATA\CorrespoTrial-$PID-new"
foreach($old in $trial,$data){ if(Test-Path -LiteralPath $old){ Remove-Item -LiteralPath $old -Recurse -Force } }; New-Item -ItemType Directory -Force $trial,$data | Out-Null

$zip=[IO.Compression.ZipFile]::OpenRead($bundle); [IO.Compression.ZipFileExtensions]::ExtractToFile(($zip.Entries | Where-Object Name -like "*$cpu.msix"),"$trial\one.msix"); $zip.Dispose()
& $make unpack /p "$trial\one.msix" /d $Package /o | Out-Null; if($LASTEXITCODE -ne 0){ throw 'The package could not be unpacked.' }
Remove-Item -LiteralPath "$trial\one.msix","$Package\AppxBlockMap.xml","$Package\[Content_Types].xml" -ErrorAction SilentlyContinue
$manifest="$Package\AppxManifest.xml"; $was=[IO.File]::ReadAllText($manifest); $name=([xml]$was).Package.Identity.Name; $to="Parameters=`"--profile &quot;$links&quot; &quot;%1&quot;`""
$now=$was.Replace('Parameters="&quot;%1&quot;"',$to).Replace('<uap:Extension Category="windows.fileTypeAssociation"><uap:FileTypeAssociation Name="savedemail">',"<uap3:Extension Category=`"windows.fileTypeAssociation`"><uap3:FileTypeAssociation Name=`"savedemail`" $to>").Replace('</uap:FileTypeAssociation></uap:Extension>','</uap3:FileTypeAssociation></uap3:Extension>')
if(($now -split [regex]::Escape($to)).Count -ne 3){ throw 'Links and files could not be led to the trial folder, so nothing was installed.' }
if(Get-AppxPackage $name){ throw 'Correspo from the Store is installed here. The trial would take its place, so nothing was done.' }
[IO.File]::WriteAllText($manifest,$now,(New-Object Text.UTF8Encoding($false)))

function New-Draft($App,[string]$Mark){ $w=$App.Window; Invoke-Element (Wait-For { Get-ById $w 'Command.New' } 'New mail'); $box=Wait-For { $s=Get-ById $w 'Compose.Subject'; if($s -and !$s.Current.IsOffscreen -and !(Get-Text $s)){ $s } } 'a new message'; Set-Text $box $Mark; [void](Wait-For { (Get-Text (Get-ById $w 'Compose.Saved')) -match '^Saved' } 'the save') }
function Test-Drafts($App,[string[]]$Marks){ $w=$App.Window; Invoke-Element (Wait-For { Get-ByName $w 'Drafts' } 'Drafts'); [bool](Wait-For { $rows=(Get-Rows $w) -join '|'; !($Marks | Where-Object { $rows -notmatch [regex]::Escape($_) }) } 'the drafts' 12) }
Add-Type -Namespace Native -Name Windows -MemberDefinition 'delegate bool Each(IntPtr w, IntPtr l); [DllImport("user32.dll")] static extern bool EnumWindows(Each e, IntPtr l); [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr w, out uint p); [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr w); public static IntPtr[] Of(int id){ var l=new System.Collections.Generic.List<IntPtr>(); EnumWindows((w,x)=>{ uint p; GetWindowThreadProcessId(w,out p); if(p==id && IsWindowVisible(w)) l.Add(w); return true; },IntPtr.Zero); return l.ToArray(); }'
# A window that belongs to another isn't among the desktop's children, so it is asked for by its number.
function Get-Window($App,[scriptblock]$Which){ Wait-For { foreach($h in [Native.Windows]::Of($App.Process.Id)){ $v=$A::FromHandle($h); if(& $Which $v){ return $v } } } 'a window' 12 }
$Installed=''
try {
    Add-AppxPackage -Register $manifest; $Installed=(Get-AppxPackage $name).PackageFamilyName; Test-Fact 'Windows installs the package' ([bool]$Installed) $Installed
    $private="$env:LOCALAPPDATA\Packages\$Installed\LocalCache\Local"

    $app=Start-Correspo $Package $fresh; New-Draft $app 'Only here'
    Invoke-Element (Get-ById $app.Window 'Command.Settings'); $page=Get-Window $app { Get-ById $args[0] 'Page.About' }
    Invoke-Element (Get-ById $page 'Page.About'); $text=Wait-For { Get-Text (Get-ById $page 'About.Updates') } 'About'; Test-Fact 'it knows that the Store brings newer versions' ($text -match 'Microsoft Store') $text
    Invoke-Element (Get-ById $page 'Page.Storage'); Test-Fact 'and says what uninstalling deletes' ([bool](Wait-For { Get-ByName $page 'If you uninstall Correspo' } 'the warning'))
    $page.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close(); Test-Fact 'it closes' ([bool](Stop-Correspo $app))
    Test-Fact 'what it writes on a PC without Correspo lies in its private place' ((Test-Path "$private\$(Split-Path $fresh -Leaf)\settings.json") -and !(Get-ChildItem $fresh -Recurse -File -ErrorAction SilentlyContinue))

    $app=Start-Correspo $loose $shared; New-Draft $app 'By the folder copy'; [void](Stop-Correspo $app)
    $app=Start-Correspo $Package $shared; $sees=Test-Drafts $app 'By the folder copy'; New-Draft $app 'By the package'; $app.Process.Kill(); [void]$app.Process.WaitForExit(9000); Start-Sleep 1
    Test-Fact 'it goes on with the data of a copy that was there before' $sees
    $app=Start-Correspo $loose $shared; Test-Fact 'and that copy finds everything again, even after the package was killed' ((Test-Drafts $app 'By the folder copy','By the package') -and !(Test-Path "$private\$(Split-Path $shared -Leaf)"))
    $second=Start-Program $Package $shared; Test-Fact 'only one of the two is open at a time' ($second.WaitForExit(15000) -and !$app.Process.HasExited); [void](Stop-Correspo $app)

    $kinds=@{}; $known=Get-ChildItem 'HKCU:\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages' | Where-Object PSChildName -like "$name*" | ForEach-Object { Get-ChildItem $_.PSPath -Recurse } | Where-Object PSChildName -in 'URLAssociations','FileAssociations'
    foreach($k in $known){ foreach($n in $k.GetValueNames()){ $kinds[$n]=$k.GetValue($n) } }
    $app=Start-Correspo $Package $links; $w=$app.Window; [Packaged.Launcher]::Open($kinds['mailto'],'mailto:nina@quayside.example?subject=A%20trial%20link')
    Test-Fact 'an email address opens a new message in it' ([bool](Wait-For { (Get-Text (Get-ById $w 'Compose.Subject')) -eq 'A trial link' } 'the link'))
    $eml="$data\Saved trial.eml"; [IO.File]::WriteAllText($eml,"From: Nina Abara <nina@quayside.example>`r`nTo: Sam Haddad <sam.haddad@northline.example>`r`nSubject: A saved trial`r`nDate: Sat, 26 Dec 2026 10:00:00 +0400`r`n`r`nHello from a file.`r`n")
    [Packaged.Launcher]::Open($kinds['.eml'],$eml); Test-Fact 'and a saved email opens in it' ([bool](Get-Window $app { $args[0].Current.Name -match 'Saved trial' })); $app.Process.Kill()
}
catch { Test-Fact 'the trial finished' $false "$($_.Exception.Message) Line $($_.InvocationInfo.ScriptLineNumber)" }
finally {
    foreach($p in $script:started){ if(!$p.HasExited){ $p.Kill() } }; Start-Sleep 2
    if($Installed){ & "$PSScriptRoot\Smoke.ps1" -Installed $Installed; Test-Fact 'the installed package passes Smoke.ps1' ($LASTEXITCODE -eq 0); Start-Sleep 1; Get-AppxPackage $name | Remove-AppxPackage; Start-Sleep 2
        Test-Fact 'uninstalling takes the program and its private data away' (!(Get-AppxPackage $name) -and !(Test-Path "$env:LOCALAPPDATA\Packages\$Installed") -and !(Test-Path $fresh))
        Test-Fact 'and leaves the data of the other copy' (Test-Path "$shared\practice\drafts\drafts.db") }
    foreach($mine in $shared,$fresh,$data,$trial){ if(Test-Path -LiteralPath $mine){ Remove-Item -LiteralPath $mine -Recurse -Force -ErrorAction SilentlyContinue } }
}
$bad=@($results | Where-Object { !$_.ok }).Count; "$($results.Count-$bad) passed, $bad failed"; exit $(if($bad){1}else{0})
