<#
Packs the finished program for the Microsoft Store (MSIX), for ARM64 and x64 in one file: dist\store\Correspo-<version>.msixbundle.
It takes what Build.ps1 put in dist, so run that first. Nothing is installed, signed or sent. The Store signs the package itself.
  .\BuildStore.ps1
The three values below stand in Partner Center under Product management, Product identity. They aren't secret, and the Store refuses a package with others.
#>
[CmdletBinding()]
param([string]$Name='Anssari.Correspo', [string]$Publisher='CN=ED6B322F-046F-4FE1-9B00-28AF5D88C06B', [string]$PublisherName='Anssari', [string]$Title='Correspo')

$ErrorActionPreference='Stop'
. "$PSScriptRoot\BuildIcon.ps1" -Draw
$version=([xml](Get-Content -LiteralPath "$PSScriptRoot\Directory.Build.props")).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if(([version]$version).Major -lt 1){ throw "The Store takes no version number that begins with 0, and the project is at $version." }
$own=if([Environment]::GetEnvironmentVariable('PROCESSOR_ARCHITECTURE','Machine') -eq 'ARM64'){'arm64'}else{'x64'}
$kit=Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Directory -ErrorAction SilentlyContinue | Where-Object { Test-Path "$($_.FullName)\$own\makeappx.exe" } | Sort-Object { [version]$_.Name } | Select-Object -Last 1
if(!$kit){ throw 'The packaging tool is missing. It comes with the Windows SDK.' }
$make="$($kit.FullName)\$own\makeappx.exe"; $pri="$($kit.FullName)\$own\makepri.exe"
$work="$PSScriptRoot\.artifacts\Store"; if(Test-Path -LiteralPath $work){ Remove-Item -LiteralPath $work -Recurse -Force }
$packages="$work\packages"; New-Item -ItemType Directory -Force $packages,"$PSScriptRoot\dist\store" | Out-Null
function Invoke-Tool([string]$Tool,[string[]]$With){ $said=& $Tool @With; if($LASTEXITCODE -ne 0){ $said | Select-Object -Last 12 | Out-Host; throw "$(Split-Path $Tool -Leaf) refused the package." } }
$safe=@{}; foreach($k in 'Name','Publisher','PublisherName','Title'){ $safe[$k]=[Security.SecurityElement]::Escape((Get-Variable $k -ValueOnly)) }

foreach($target in 'arm64','x64'){
    $from="$PSScriptRoot\dist\Correspo-win-$target"; if(Test-Path -LiteralPath "$from.new\Correspo.exe"){ $from="$from.new" } # it waits there while Correspo is open
    $made=((Get-Item -LiteralPath "$from\Correspo.exe").VersionInfo.ProductVersion -split '\+')[0]
    if($made -ne $version){ throw "dist has version $made for $target, and the project is at $version. Run Build.ps1 first." }
    $to="$work\$target"; Copy-Item -LiteralPath $from -Destination $to -Recurse; New-Item -ItemType Directory "$to\Pictures" | Out-Null
    # The mark fills its square on the taskbar and has air around it on a tile.
    foreach($size in 16,20,24,30,32,36,40,44,48,60,64,72,80,96,256){ [IO.File]::WriteAllBytes("$to\Pictures\Small.targetsize-$size.png",(New-Frame $size)); [IO.File]::WriteAllBytes("$to\Pictures\Small.targetsize-${size}_altform-unplated.png",(New-Frame $size)) }
    foreach($scale in 100,125,150,200,400){
        [IO.File]::WriteAllBytes("$to\Pictures\Small.scale-$scale.png",(New-Frame ([int](44*$scale/100))))
        [IO.File]::WriteAllBytes("$to\Pictures\Tile.scale-$scale.png",(New-Frame ([int](150*$scale/100)) .5)); [IO.File]::WriteAllBytes("$to\Pictures\Store.scale-$scale.png",(New-Frame ([int](50*$scale/100))))
    }
    @"
<?xml version="1.0" encoding="utf-8"?>
<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10" xmlns:uap3="http://schemas.microsoft.com/appx/manifest/uap/windows10/3" xmlns:uap10="http://schemas.microsoft.com/appx/manifest/uap/windows10/10" xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities" IgnorableNamespaces="uap uap3 uap10 rescap">
 <Identity Name="$($safe.Name)" Publisher="$($safe.Publisher)" Version="$version.0" ProcessorArchitecture="$target"/>
 <Properties><DisplayName>$($safe.Title)</DisplayName><PublisherDisplayName>$($safe.PublisherName)</PublisherDisplayName><Logo>Pictures\Store.png</Logo></Properties>
 <Resources><Resource Language="en-US"/></Resources>
 <Dependencies><TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0"/></Dependencies>
 <Capabilities><rescap:Capability Name="runFullTrust"/></Capabilities>
 <Applications>
  <Application Id="Correspo" Executable="Correspo.exe" uap10:RuntimeBehavior="packagedClassicApp" uap10:TrustLevel="mediumIL">
   <uap:VisualElements DisplayName="$($safe.Title)" Description="Mail with a folder for every subject" BackgroundColor="transparent" Square150x150Logo="Pictures\Tile.png" Square44x44Logo="Pictures\Small.png"/>
   <Extensions>
    <uap3:Extension Category="windows.protocol"><uap3:Protocol Name="mailto" Parameters="&quot;%1&quot;"><uap:DisplayName>Email link</uap:DisplayName></uap3:Protocol></uap3:Extension>
    <uap:Extension Category="windows.fileTypeAssociation"><uap:FileTypeAssociation Name="savedemail"><uap:DisplayName>Saved email</uap:DisplayName><uap:SupportedFileTypes><uap:FileType>.eml</uap:FileType></uap:SupportedFileTypes></uap:FileTypeAssociation></uap:Extension>
   </Extensions>
  </Application>
 </Applications>
</Package>
"@ | Out-File -LiteralPath "$to\AppxManifest.xml" -Encoding utf8
    # The list of pictures, by size. Windows picks from it.
    Invoke-Tool $pri @('createconfig','/cf',"$work\$target.xml",'/dq','en-US','/pv','10.0.0','/o')
    # Without this the sizes for larger scaling would go into lists of their own, which Windows only reads from separate packages.
    $how=[xml](Get-Content -LiteralPath "$work\$target.xml" -Raw); foreach($n in @($how.SelectNodes('/resources/packaging'))){ [void]$n.ParentNode.RemoveChild($n) }; $how.Save("$work\$target.xml")
    $list="$work\$target-pictures"; New-Item -ItemType Directory $list | Out-Null; Copy-Item -LiteralPath "$to\Pictures" -Destination $list -Recurse; Copy-Item -LiteralPath "$to\AppxManifest.xml" -Destination $list
    Invoke-Tool $pri @('new','/pr',$list,'/cf',"$work\$target.xml",'/mn',"$to\AppxManifest.xml",'/of',"$to\resources.pri",'/o')
    Invoke-Tool $make @('pack','/o','/d',$to,'/p',"$packages\Correspo-$version-$target.msix")
}
$bundle="$PSScriptRoot\dist\store\Correspo-$version.msixbundle"
Invoke-Tool $make @('bundle','/o','/bv',"$version.0",'/d',$packages,'/p',$bundle)
Remove-Item -LiteralPath $work -Recurse -Force
"{0}: {1:N0} MB" -f $bundle,((Get-Item -LiteralPath $bundle).Length/1MB)
