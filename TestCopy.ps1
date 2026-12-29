<#
Makes a separate copy of the present version to try out: dist\Correspo <version> to test. The program, its data and a shortcut are all in that one folder, so deleting it leaves nothing behind.
The app folder dist\Correspo-win-arm64 and the data in %LOCALAPPDATA%\Correspo are never touched. The copy begins with the practice mailbox.
-Look takes the colours, sizes and other plain choices from a settings.json. Accounts, addresses, signatures and places are left out.
#>
[CmdletBinding()]
param([string]$Look, [string]$Before='1.2.0')
$ErrorActionPreference='Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$version=([xml](Get-Content -LiteralPath "$PSScriptRoot\Directory.Build.props")).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$folder="$PSScriptRoot\dist\Correspo $version to test"; $app="$folder\Program"; $data="$folder\Data"
if(Get-Process Correspo -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith("$app\",[StringComparison]::OrdinalIgnoreCase) }){ throw 'The test copy is open. Close it first.' }
$fresh="$app.new"; if(Test-Path -LiteralPath $fresh){ Remove-Item -LiteralPath $fresh -Recurse -Force }
# Without an update feed it never looks for another version.
& "$PSScriptRoot\.tools\dotnet\dotnet.exe" publish "$PSScriptRoot\src\Correspo.App\Correspo.App.csproj" --configuration Release --runtime win-arm64 --self-contained true -p:Checks=false -p:PublishReadyToRun=true --artifacts-path "$PSScriptRoot\.artifacts\Release" --output $fresh -v quiet -nologo
if($LASTEXITCODE -ne 0){ throw 'The build failed.' }
if((Test-Path -LiteralPath "$fresh\WebView2Loader.dll") -and (Test-Path -LiteralPath "$fresh\runtimes")){ Remove-Item -LiteralPath "$fresh\runtimes" -Recurse -Force }
Copy-Item -LiteralPath "$PSScriptRoot\THIRD-PARTY-NOTICES.txt" -Destination $fresh; Copy-Item -LiteralPath "$PSScriptRoot\LICENSE" -Destination "$fresh\LICENSE.txt"
if(Test-Path -LiteralPath $app){ Remove-Item -LiteralPath $app -Recurse -Force }
Rename-Item -LiteralPath $fresh -NewName Program
# What was tried in it before stays.
if(!(Test-Path -LiteralPath "$data\settings.json")){
    New-Item -ItemType Directory -Force $data | Out-Null; $choices=[ordered]@{}
    if($Look){
        $private='Places','OpenDrafts','Signatures','NewSignature','ReplySignature','KnownSenders','TrustedImages','AccountNames','Favourites','QuietAccounts','Mailbox','FileId','PausedUntil','AutoUpdates','PracticeSigned','AccountsHidden'
        $have=[IO.File]::ReadAllText($Look) | ConvertFrom-Json
        foreach($p in $have.PSObject.Properties){ if($p.Name -notin $private -and ($p.Value -is [ValueType] -or $p.Value -is [string])){ $choices[$p.Name]=$p.Value } }
    }
    $choices['Mailbox']='practice'; $choices['Welcomed']=$true; $choices['Told']=$Before
    [IO.File]::WriteAllText("$data\settings.json",($choices | ConvertTo-Json),[Text.UTF8Encoding]::new($false))
}
$link=(New-Object -ComObject WScript.Shell).CreateShortcut("$folder\Open Correspo $version.lnk")
$link.TargetPath="$app\Correspo.exe"; $link.Arguments="--profile `"$data`""; $link.WorkingDirectory=$app; $link.Description="Correspo $version, a copy to try out"; $link.Save()
"The copy to test is in $folder"
