<# A mark for the source as it is now. A complete run of the checks that passed notes it, and an installer is only made from exactly that source. #>
function Get-SourceMark([string]$Root){
    $files=@(Get-ChildItem -LiteralPath "$Root\src","$Root\tests" -Recurse -File | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' -and $_.Name -ne 'counts.txt' }) + @(Get-Item "$Root\Directory.Build.*")
    $sha=[Security.Cryptography.SHA256]::Create()
    try{
        $lines=foreach($f in $files){ $name=$f.FullName.Substring($Root.Length).TrimStart('\').ToLowerInvariant(); $bytes=[IO.File]::ReadAllBytes($f.FullName); "$name $([BitConverter]::ToString($sha.ComputeHash($bytes)))" }
        $lines=[string[]]@($lines); [Array]::Sort($lines,[StringComparer]::Ordinal)
        ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($lines -join "`n"))) -replace '-','').ToLowerInvariant()
    }finally{ $sha.Dispose() }
}
