<#
Which Correspo runs from a folder. Windows is asked for the file of a program directly. Get-Process reads it out of the memory of the other program instead,
and on a PC with an ARM processor that came back empty for a Correspo that was running, when PowerShell itself ran as a program for Intel.
#>
if(-not ('Correspo.ProgramFile' -as [type])){
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
namespace Correspo
{
    public static class ProgramFile
    {
        [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageName(IntPtr process, uint how, StringBuilder name, ref int size);
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
        /// <summary>Null when it has ended, or when Windows doesn't say.</summary>
        public static string Of(int id)
        {
            var process = OpenProcess(0x1000 /* only what anybody may ask */, false, id); if (process == IntPtr.Zero) return null;
            try { var name = new StringBuilder(32768); int size = name.Capacity; return QueryFullProcessImageName(process, 0, name, ref size) && size > 0 ? name.ToString() : null; }
            finally { CloseHandle(process); }
        }
    }
}
'@
}
# One that runs without saying from where is never passed over in silence: the build would replace the files of an open Correspo.
function Get-Running([string]$Folder){
    @(Get-Process Correspo -ErrorAction SilentlyContinue | Where-Object {
        $file=[Correspo.ProgramFile]::Of($_.Id)
        if(!$file){ if(Get-Process -Id $_.Id -ErrorAction SilentlyContinue){ throw "Correspo runs as process $($_.Id), and Windows doesn't say from which folder." }; return $false }
        $file.StartsWith("$($Folder.TrimEnd('\'))\",[StringComparison]::OrdinalIgnoreCase) })
}
