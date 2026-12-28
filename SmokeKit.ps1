<# What Smoke.ps1 and SmokeStore.ps1 share: starting a finished Correspo and driving it from outside, through Windows' accessibility interface. Dot-source it. #>
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
$A=[Windows.Automation.AutomationElement]; $Under=[Windows.Automation.TreeScope]::Descendants
$results=[Collections.Generic.List[object]]::new(); $script:started=@()
function Test-Fact([string]$Id,[bool]$Ok,[string]$Detail=''){ $results.Add([pscustomobject]@{check=$Id;ok=$Ok;detail=$Detail}); "{0}  {1}{2}" -f $(if($Ok){'PASS'}else{'FAIL'}),$Id,$(if($Detail){"  ($Detail)"}) | Out-Host }
function Wait-For([scriptblock]$What,[string]$Name,[double]$Seconds=20){ $end=[DateTime]::UtcNow.AddSeconds($Seconds); while([DateTime]::UtcNow -lt $end){ try { $v=& $What } catch { $v=$null }; if($v){ return $v }; Start-Sleep -Milliseconds 80 }; throw "Timed out waiting for $Name" }
function Get-ById($Root,[string]$Id){ $Root.FindFirst($Under,(New-Object Windows.Automation.PropertyCondition($A::AutomationIdProperty,$Id))) }
function Get-ByName($Root,[string]$Name){ $Root.FindFirst($Under,(New-Object Windows.Automation.PropertyCondition($A::NameProperty,$Name))) }
function Get-Field($Root,[string]$Name){ $Root.FindFirst($Under,(New-Object Windows.Automation.AndCondition((New-Object Windows.Automation.PropertyCondition($A::NameProperty,$Name)),(New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty,[Windows.Automation.ControlType]::Edit))))) }
function Invoke-Element($Element){ $Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Set-Text($Element,[string]$Text){ $Element.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($Text) }
function Get-Text($Element){ if(!$Element){return ''}; $p=$null; if($Element.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$p)){ $p.Current.Value } else { $Element.Current.Name } }
# Leaves the introduction for the practice mailbox and returns how long the mailbox took.
function Open-Practice($Window){
    Invoke-Element (Get-ById $Window 'Welcome.Skip'); $choice=Wait-For { Get-ById $Window 'SignIn.Practice' } 'the choice of a mailbox'; $clock=[Diagnostics.Stopwatch]::StartNew(); Invoke-Element $choice
    [void](Wait-For { $s=Get-ById $Window 'Reader.ReplyAll'; if($s -and !$s.Current.IsOffscreen){ $s } } 'the first email' 40); $clock.ElapsedMilliseconds
}
# Windows starts an installed package by its name. A program file that is started directly would run without the package around it.
function Start-Program([string]$Folder,[string]$Profile){
    $with="--profile `"$Profile`""; $p=if($Installed -and $Folder -eq $Package){ Get-Process -Id ([Packaged.Launcher]::Start("$Installed!Correspo",$with)) }else{ Start-Process -FilePath "$Folder\Correspo.exe" -ArgumentList $with -PassThru }
    $null=$p.Handle; $script:started+=$p; $p
}
function Start-Correspo([string]$Folder,[string]$Profile,[switch]$Welcome){
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $p=Start-Program $Folder $Profile
    # Asked for too early, Windows hands out a view of the window that never fills in. So the window is looked up afresh on each try.
    # The program's windows are asked for by process, not by "main window": off-screen, Windows adds an input indicator of its own
    # to every program, and that would be taken for the main window.
    $mine=New-Object Windows.Automation.PropertyCondition($A::ProcessIdProperty,$p.Id)
    $w=Wait-For { $p.Refresh(); if($p.HasExited){ return $null }; foreach($now in $A::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$mine)){ if($now.Current.ClassName -like 'UAC*'){ continue }; foreach($sign in 'Reader.ReplyAll','Compose.Subject','News.Delete'){ $s=Get-ById $now $sign; if($s -and !$s.Current.IsOffscreen){ return $now } }; if(Get-ById $now 'Welcome.Skip'){ return $now } } } 'the first window' 40
    $took=$clock.ElapsedMilliseconds; if(!$Welcome -and (Get-ById $w 'Welcome.Skip')){ $took=Open-Practice $w }
    # After an update an email with the news lies over the mailbox. It is looked at and deleted, as a person would.
    $news=Get-ById $w 'News.Delete'; if($news){ Invoke-Element $news; [void](Wait-For { $s=Get-ById $w 'Reader.ReplyAll'; if($s -and !$s.Current.IsOffscreen){ $s } } 'the mailbox behind the news' 20) }
    [pscustomobject]@{Process=$p;Window=$w;Milliseconds=$took;News=[bool]$news}
}
function Stop-Correspo($App){ $App.Window.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close(); $App.Process.WaitForExit(20000) }
function Get-Rows($Window){ $Window.FindAll($Under,(New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty,[Windows.Automation.ControlType]::ListItem))) | ForEach-Object { $_.Current.Name } }
# Starts a program that Windows has installed as a package, the way the Start menu does. "Open" is what a click on a link or a file does.
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
namespace Packaged {
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint process);
    }
    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] class ActivationManager { }
    public static class Launcher {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Order { public int Size; public uint Mask; public IntPtr Window; public string Verb, File, Arguments, Folder; public int Show; public IntPtr Instance, List; public string Class; public IntPtr Key; public uint Hot; public IntPtr Icon, Process; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool ShellExecuteEx(ref Order order);
        static IApplicationActivationManager Manager { get { return (IApplicationActivationManager)new ActivationManager(); } }
        public static uint Start(string id, string arguments) { uint p; int r = Manager.ActivateApplication(id, arguments, 0, out p); if (r < 0) Marshal.ThrowExceptionForHR(r); return p; }
        public static void Open(string kind, string what) { var o = new Order { Mask = 0x401, Class = kind, File = what, Show = 1 }; o.Size = Marshal.SizeOf(typeof(Order)); if (!ShellExecuteEx(ref o)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()); }
    }
}
'@
