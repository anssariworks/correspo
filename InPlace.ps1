<#
Brings a program's folder up to date without ever taking it away: the program stays where it is, under its name, as the same file.
Windows ties a pin on the taskbar, a shortcut and the picture it remembers for a program to exactly that. A folder that is removed and made again loses them.
Files that didn't change are not touched. If a step fails, every file is put back as it was.
  . .\InPlace.ps1;  Update-Folder -Fresh C:\x\new -Folder C:\x\app
#>
function Get-Tree([string]$Folder){ $cut=$Folder.TrimEnd('\').Length+1; foreach($f in Get-ChildItem -LiteralPath $Folder -Recurse -File -Force){ $f.FullName.Substring($cut) } }
function Test-Same([string]$One,[string]$Other){ (Get-Item -LiteralPath $One -Force).Length -eq (Get-Item -LiteralPath $Other -Force).Length -and (Get-FileHash -LiteralPath $One).Hash -eq (Get-FileHash -LiteralPath $Other).Hash }
# Written over the file that is there, as Foldera's build does it. Replacing it by another file would be a new file to Windows, with a moment without any.
function Copy-Over([string]$From,[string]$To){
    [void][IO.Directory]::CreateDirectory((Split-Path $To))
    # A virus scanner or the search index may hold a file for a moment.
    for($try=1;;$try++){ try { [IO.File]::Copy($From,$To,$true); return } catch [IO.IOException]{ if($try -ge 8){ throw }; Start-Sleep -Milliseconds 250 } }
}
function Restore-Folder([string]$Old,[string]$Folder){ foreach($f in Get-Tree $Old){ if(!(Test-Path -LiteralPath "$Folder\$f") -or !(Test-Same "$Old\$f" "$Folder\$f")){ Copy-Over "$Old\$f" "$Folder\$f" } } }

function Update-Folder([string]$Fresh,[string]$Folder){
    $Fresh=$Fresh.TrimEnd('\'); $Folder=$Folder.TrimEnd('\'); $old="$Folder.old"; $partial="$old.partial"
    [void][IO.Directory]::CreateDirectory($Folder)
    if(Test-Path -LiteralPath $partial){ Remove-Item -LiteralPath $partial -Recurse -Force }
    # An update that was cut off, for example because the PC lost power, left its old files beside the folder.
    if(Test-Path -LiteralPath $old){ Restore-Folder $old $Folder; Remove-Item -LiteralPath $old -Recurse -Force }
    $new=@(Get-Tree $Fresh); $have=@(Get-Tree $Folder)
    $known=[Collections.Generic.HashSet[string]]::new([string[]]$new,[StringComparer]::OrdinalIgnoreCase); $there=[Collections.Generic.HashSet[string]]::new([string[]]$have,[StringComparer]::OrdinalIgnoreCase)
    $gone=@($have | Where-Object { !$known.Contains($_) }); $added=@($new | Where-Object { !$there.Contains($_) })
    $changed=@($new | Where-Object { $there.Contains($_) -and !(Test-Same "$Fresh\$_" "$Folder\$_") })
    if(!($gone.Count+$added.Count+$changed.Count)){ return }
    # All that will change is kept first, in full. A disk that is full or a file that can't be read ends the update here, before anything has happened.
    [void][IO.Directory]::CreateDirectory($partial)
    foreach($f in $changed+$gone){ Copy-Over "$Folder\$f" "$partial\$f" }
    Move-Item -LiteralPath $partial -Destination $old
    try {
        foreach($f in $added+$changed){ Copy-Over "$Fresh\$f" "$Folder\$f" }
        foreach($f in $gone){ Remove-Item -LiteralPath "$Folder\$f" -Force }
        foreach($f in $new){ if(!(Test-Same "$Fresh\$f" "$Folder\$f")){ throw "$f did not arrive whole." } }
    }
    catch {
        $why=$_.Exception.Message
        try { Restore-Folder $old $Folder; foreach($f in $added){ if(Test-Path -LiteralPath "$Folder\$f"){ Remove-Item -LiteralPath "$Folder\$f" -Force } } }
        catch { throw "The update failed ($why), and not every old file could be put back ($($_.Exception.Message)). They are in $old, and the next build puts them back first." }
        Remove-Item -LiteralPath $old -Recurse -Force; Remove-EmptyFolder $Folder
        throw "The update failed, and the version you had is back in place. $why"
    }
    Remove-Item -LiteralPath $old -Recurse -Force; Remove-EmptyFolder $Folder
}
function Remove-EmptyFolder([string]$Folder){ Get-ChildItem -LiteralPath $Folder -Recurse -Directory -Force | Sort-Object { $_.FullName.Length } -Descending | Where-Object { !(Get-ChildItem -LiteralPath $_.FullName -Force | Select-Object -First 1) } | Remove-Item -Force }

# Tells Windows that a program changed, so an open Explorer window draws its picture anew. Nothing else is asked of it, and no memory of pictures is deleted.
function Send-Changed([string]$Program){
    if(!('Correspo.Shell32' -as [type])){ Add-Type -Namespace Correspo -Name Shell32 -MemberDefinition '[DllImport("shell32.dll", CharSet=CharSet.Unicode)] public static extern void SHChangeNotify(int what, uint how, string path, IntPtr none);' }
    # The file (0x2000) and its folder (0x1000), named by path (5) and passed on without waiting (0x3000).
    [Correspo.Shell32]::SHChangeNotify(0x2000,0x3005,$Program,[IntPtr]::Zero); [Correspo.Shell32]::SHChangeNotify(0x1000,0x3005,(Split-Path $Program),[IntPtr]::Zero)
}
