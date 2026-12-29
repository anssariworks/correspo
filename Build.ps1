<#
Publishes Correspo as a self-contained folder for ARM64, x64 or both. Nothing is installed.
There is one folder per processor type under dist, and every build updates it in place (the owner's decision, 22 December 2026).
The program in it is never taken away, so a pin on the taskbar stays (InPlace.ps1).
-Wait lets the new version wait until an open Correspo is closed. Because nothing keeps the source's history, the package of the version before is kept once, as a zip under dist\previous.
-Installer also makes what is published: a setup program, a portable zip and the files that installed copies update themselves from, in dist\release. docs\RELEASING.md says how that goes on.
 It is made only from a source for which a complete run of Verify.ps1 has passed. A single character changed since then means another run.
#>
[CmdletBinding()]
param([ValidateSet('arm64','x64','both')] [string]$Architecture='both', [switch]$Zip, [switch]$Wait, [switch]$Installer, [string]$UpdateFeed='')

$ErrorActionPreference='Stop'
. "$PSScriptRoot\InPlace.ps1"
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$dotnet=Join-Path $PSScriptRoot '.tools\dotnet\dotnet.exe'
if(!(Test-Path -LiteralPath $dotnet)){ $dotnet=(Get-Command dotnet.exe).Source }
$version=([xml](Get-Content -LiteralPath "$PSScriptRoot\Directory.Build.props")).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
# The folder an installed Correspo lives in is named after this, and removing Correspo deletes that folder. Mail is kept in %LOCALAPPDATA%\Correspo, so it must never be "Correspo".
$packId='CorrespoMail'
$vpk=Join-Path $PSScriptRoot '.tools\vpk\vpk.exe'
if($Installer -and !(Test-Path -LiteralPath $vpk)){ throw "The installer is made by Velopack's tool, which is missing. Get it once with: & '$dotnet' tool install vpk --version 1.2.161 --tool-path '$PSScriptRoot\.tools\vpk'" }
if($UpdateFeed -and $UpdateFeed -notmatch '^https://github\.com/[\w.-]+/[\w.-]+/?$'){ throw 'The update feed has to be the address of a project on GitHub, such as https://github.com/name/correspo.' }

if($Installer){
    . "$PSScriptRoot\Source.ps1"
    $complete=if(Test-Path "$PSScriptRoot\evidence\complete.json"){ Get-Content "$PSScriptRoot\evidence\complete.json" -Raw -Encoding UTF8 | ConvertFrom-Json }
    if(!$complete -or $complete.source -ne (Get-SourceMark $PSScriptRoot)){ throw 'There is no complete run of the checks that passed for exactly this source. Run .\Verify.ps1 first, without -Area.' }
}

# Everything a finished package has to have. What fails here never reaches the folder in use.
function Test-Package([string]$Folder,[string]$Target){
    $exe="$Folder\Correspo.exe"; foreach($f in 'Correspo.exe','Correspo.dll','THIRD-PARTY-NOTICES.txt','LICENSE.txt'){ if(!(Test-Path -LiteralPath "$Folder\$f")){ throw "The fresh build for $Target has no $f." } }
    $made=((Get-Item -LiteralPath $exe).VersionInfo.ProductVersion -split '\+')[0]; if($made -ne $version){ throw "The fresh build for $Target says it is version $made instead of $version." }
    $bytes=[IO.File]::ReadAllBytes($exe); $machine=[BitConverter]::ToUInt16($bytes,[BitConverter]::ToInt32($bytes,60)+4)
    if($machine -ne $(if($Target -eq 'arm64'){0xAA64}else{0x8664})){ throw "The fresh build for $Target is for another processor type." }
    if(!('Correspo.User32' -as [type])){ Add-Type -Namespace Correspo -Name User32 -MemberDefinition '[DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern uint PrivateExtractIcons(string file, int index, int width, int height, IntPtr[] icons, uint[] ids, uint count, uint how); [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);' }
    foreach($size in 16,32,256){ $icon=[IntPtr[]]::new(1); if([Correspo.User32]::PrivateExtractIcons($exe,0,$size,$size,$icon,[uint32[]]::new(1),1,0) -ne 1 -or $icon[0] -eq [IntPtr]::Zero){ throw "The fresh build for $Target has no icon of $size pixels." }; [void][Correspo.User32]::DestroyIcon($icon[0]) }
}
# Packs aside, where the versions before stand as well, because the small updates are made from the difference. Only a finished release reaches dist\release.
function New-Release([string]$Folder,[string]$Target){
    $release=Join-Path $PSScriptRoot 'dist\release'; $aside="$release.$Target"; $channel="win-$Target"
    if(Test-Path -LiteralPath $aside){ Remove-Item -LiteralPath $aside -Recurse -Force }
    New-Item -ItemType Directory -Force $release,$aside | Out-Null
    Get-ChildItem -LiteralPath $release -Filter "$packId-*-$channel-*.nupkg" | Where-Object Name -notlike "$packId-$version-$channel-*" | Copy-Item -Destination $aside
    $env:DOTNET_ROOT=Split-Path $dotnet
    & $vpk --yes --skip-updates pack --packId $packId --packVersion $version --packDir $Folder --mainExe Correspo.exe --packTitle Correspo --packAuthors Correspo --icon "$PSScriptRoot\src\Correspo.App\correspo.ico" --runtime $channel --channel $channel --shortcuts StartMenuRoot --outputDir $aside
    if($LASTEXITCODE -ne 0){ throw "The installer for $Target could not be made" }
    Get-ChildItem -LiteralPath $aside -File | Move-Item -Destination $release -Force; Remove-Item -LiteralPath $aside -Recurse -Force
}

$targets=if($Architecture -eq 'both'){'arm64','x64'}else{$Architecture}
foreach($target in $targets){
    $name="Correspo-win-$target"
    $folder=Join-Path $PSScriptRoot "dist\$name"
    $fresh="$folder.new"
    if(Test-Path -LiteralPath $fresh){ Remove-Item -LiteralPath $fresh -Recurse -Force }
    # Checks=false removes every test hook from the program.
    & $dotnet publish "$PSScriptRoot\src\Correspo.App\Correspo.App.csproj" --configuration Release --runtime "win-$target" --self-contained true -p:Checks=false -p:PublishReadyToRun=true "-p:UpdateFeed=$UpdateFeed" --artifacts-path "$PSScriptRoot\.artifacts\Release" --output $fresh -v quiet -nologo
    if($LASTEXITCODE -ne 0){ throw "Publish failed for $target" }
    # The WebView2 package adds its loader for every processor type. The right one is already beside the program.
    if((Test-Path -LiteralPath "$fresh\WebView2Loader.dll") -and (Test-Path -LiteralPath "$fresh\runtimes")){ Remove-Item -LiteralPath "$fresh\runtimes" -Recurse -Force }
    Copy-Item -LiteralPath "$PSScriptRoot\THIRD-PARTY-NOTICES.txt" -Destination $fresh
    Copy-Item -LiteralPath "$PSScriptRoot\LICENSE" -Destination "$fresh\LICENSE.txt"
    Test-Package $fresh $target
    if($Installer){ New-Release $fresh $target; "$name $version`: installer and update files are in dist\release" }
    $running={ Get-Process Correspo -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$folder\",[StringComparison]::OrdinalIgnoreCase) } }
    $open=& $running
    # With -Wait the finished folder stands beside the old one until Correspo is closed, and then goes into it.
    if($open -and $Wait){ "$name $version is ready and takes its place once Correspo is closed."; while(& $running){ Start-Sleep -Milliseconds 700 }; Start-Sleep -Seconds 1; $open=$null }
    if($open){ Remove-Item -LiteralPath $fresh -Recurse -Force; throw "Correspo is open from $folder. Close it, then build again." }
    $was=(Get-Item -LiteralPath "$folder\Correspo.exe" -ErrorAction SilentlyContinue).VersionInfo.ProductVersion
    if($was){ $was=($was -split '\+')[0] }
    try { Update-Folder $fresh $folder } finally { Remove-Item -LiteralPath $fresh -Recurse -Force }
    Send-Changed "$folder\Correspo.exe"
    # A different version has just been replaced: keep its package once.
    if($was -and $was -ne $version -and (Test-Path -LiteralPath "$folder.zip")){
        New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot 'dist\previous') | Out-Null
        Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'dist\previous') -Filter "Correspo-*-win-$target.zip" | Remove-Item -Force
        Move-Item -LiteralPath "$folder.zip" -Destination (Join-Path $PSScriptRoot "dist\previous\Correspo-$was-win-$target.zip") -Force
    }
    $files=Get-ChildItem -LiteralPath $folder -Recurse -File
    "{0} {3}: {1} files, {2:N0} MB" -f $name,$files.Count,(($files | Measure-Object Length -Sum).Sum/1MB),$version
    if($Zip){
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $archive="$folder.zip"; $partial="$archive.partial"
        if(Test-Path -LiteralPath $partial){ Remove-Item -LiteralPath $partial }
        [IO.Compression.ZipFile]::CreateFromDirectory($folder,$partial,[IO.Compression.CompressionLevel]::Optimal,$true)
        Move-Item -LiteralPath $partial -Destination $archive -Force
        Get-FileHash -Algorithm SHA256 -LiteralPath $archive | Select-Object Hash,@{n='File';e={Split-Path $_.Path -Leaf}}
    }
}
