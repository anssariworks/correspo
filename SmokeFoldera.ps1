<#
Tests the finished package with the Foldera that is open on this PC, not with a stand-in: Attach is pressed with the mouse, a file is
chosen in Foldera's own Quick Picker, and the draft must hold that file. It fails when Windows' own window appears instead.
Correspo is started with ordinary rights, as from the taskbar, also when this script has administrator rights. A Foldera that has those can't
be reached by it. Then the test is that Correspo says so at once.
Runs on screen and needs the mouse for about half a minute. It uses a practice mailbox and closes only what it opened.
  .\SmokeFoldera.ps1                     the current version for this PC
  .\SmokeFoldera.ps1 -Package <folder>   another build
  .\SmokeFoldera.ps1 -Keep <folder>      also keeps a picture of the screen for each step
#>
[CmdletBinding()]
param([string]$Package, [string]$Keep, [int]$Times=2)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices;
public static class Desk {
  delegate bool Each(IntPtr window, IntPtr data);
  [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int id);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
  [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
  [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int needed);
  // A program this one isn't allowed to ask has more rights than it.
  public static bool Above(int id){ IntPtr p=OpenProcess(0x1000,false,id), t; if(p==IntPtr.Zero) return true; try { if(!OpenProcessToken(p,8,out t)) return true; int on, n; try { return GetTokenInformation(t,20,out on,4,out n) && on!=0; } finally { CloseHandle(t); } } finally { CloseHandle(p); } }
  [DllImport("user32.dll")] static extern bool EnumWindows(Each each, IntPtr data);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint id);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
  [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder text, int size);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
  [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);
  [DllImport("user32.dll",EntryPoint="PostMessageW")] public static extern bool Post(IntPtr window,int message,IntPtr a,IntPtr b);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
  [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] static extern void mouse_event(uint what,uint x,uint y,uint data,IntPtr extra);
  [DllImport("user32.dll")] static extern void keybd_event(byte key,byte scan,uint what,IntPtr extra);
  [StructLayout(LayoutKind.Sequential)] struct Spot { public int X, Y; }
  [DllImport("user32.dll")] static extern bool GetCursorPos(out Spot at);
  [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Spot at);
  // The program whose window lies under the mouse. A click that did nothing may have gone to another one.
  public static int Under(){ Spot at; uint id; GetCursorPos(out at); GetWindowThreadProcessId(WindowFromPoint(at),out id); return (int)id; }
  public static void Click(int x,int y){ SetCursorPos(x,y); System.Threading.Thread.Sleep(80); mouse_event(2,0,0,0,IntPtr.Zero); System.Threading.Thread.Sleep(40); mouse_event(4,0,0,0,IntPtr.Zero); }
  // Windows lets a program bring a window forward only after a key or a click. F24 does nothing anywhere.
  public static bool Front(IntPtr window){ keybd_event(0x87,0,0,IntPtr.Zero); keybd_event(0x87,0,2,IntPtr.Zero); SetForegroundWindow(window); System.Threading.Thread.Sleep(120); return GetForegroundWindow()==window; }
  public static IntPtr Find(uint process,string kind,string title){ IntPtr found=IntPtr.Zero; EnumWindows((h,_)=>{ uint id; GetWindowThreadProcessId(h,out id); if(id==process && IsWindowVisible(h)){ var t=new StringBuilder(200); GetWindowText(h,t,200); var c=new StringBuilder(200); GetClassName(h,c,200); if((string.IsNullOrEmpty(kind)||c.ToString()==kind)&&(string.IsNullOrEmpty(title)||t.ToString()==title)) found=h; } return found==IntPtr.Zero; },IntPtr.Zero); return found; }
  public static bool Seen(IntPtr window){ uint key,flags; byte alpha; return !GetLayeredWindowAttributes(window,out key,out alpha,out flags) || alpha>200; }
}
'@
[void][Desk]::SetProcessDpiAwarenessContext([IntPtr](-4))
$A=[Windows.Automation.AutomationElement]; $Under=[Windows.Automation.TreeScope]::Descendants; $zero=[IntPtr]::Zero; $picker="Foldera $([char]0xB7) Quick Picker"
function New-Rule($Property,$Value){ New-Object Windows.Automation.PropertyCondition($Property,$Value) }
function Get-ById($Root,$Id){ $Root.FindFirst($Under,(New-Rule $A::AutomationIdProperty $Id)) }
function Get-Named($Root,$Name){ $Root.FindFirst($Under,(New-Rule $A::NameProperty $Name)) }
function Wait-For([scriptblock]$What,[double]$Seconds=20){ $end=[DateTime]::UtcNow.AddSeconds($Seconds); while([DateTime]::UtcNow -lt $end){ try { $v=& $What } catch { $v=$null }; if($v){ return $v }; Start-Sleep -Milliseconds 40 } }
function Push-Mouse($Element){ $r=$Element.Current.BoundingRectangle; [Desk]::Click([int]($r.Left+$r.Width/2),[int]($r.Top+$r.Height/2)) }
function Save-Screen($Name){ if(!$Keep){ return }; [void](New-Item -ItemType Directory -Force $Keep); $b=[Windows.Forms.SystemInformation]::VirtualScreen; $m=New-Object Drawing.Bitmap $b.Width,$b.Height; $g=[Drawing.Graphics]::FromImage($m); $g.CopyFromScreen($b.X,$b.Y,0,0,$m.Size); $m.Save("$Keep\$Name.png"); $g.Dispose(); $m.Dispose() }
$script:failed=0; function Test-Fact([string]$What,[bool]$Ok,[string]$Detail=''){ if(!$Ok){ $script:failed++ }; "{0}  {1}{2}" -f $(if($Ok){'PASS'}else{'FAIL'}),$What,$(if($Detail){"  ($Detail)"}) | Out-Host }

$foldera=Get-Process Foldera -ErrorAction SilentlyContinue | Select-Object -First 1
if(!$foldera){ 'Not tested: Foldera is not open.'; exit 2 }
if([Desk]::Find($foldera.Id,$null,$picker) -ne $zero){ 'Not tested: a Quick Picker is open. Close it first.'; exit 2 }
if(!$Package){ $Package="$PSScriptRoot\dist\Correspo-win-$(if($env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -or $env:PROCESSOR_ARCHITEW6432 -eq 'ARM64'){'arm64'}else{'x64'})" }
$work="$PSScriptRoot\TestData\foldera-$(Get-Date -Format 'yyyyMMdd-HHmmss')"; [void](New-Item -ItemType Directory $work)
$above=[Desk]::Above($foldera.Id)
if([Desk]::Above($PID)){
    # Explorer starts it, so it gets the rights the person has.
    $at=0; $explorer=(New-Object -ComObject Shell.Application).Windows().FindWindowSW([ref]0,[ref]$null,8,[ref]$at,1)
    $explorer.Document.Application.ShellExecute("$Package\Correspo.exe","--profile `"$work\mail`"",$Package,'open',1)
    $app=Wait-For { Get-CimInstance Win32_Process -Filter "Name='Correspo.exe'" | Where-Object { $_.CommandLine -and $_.CommandLine.Contains($work) } | ForEach-Object { Get-Process -Id $_.ProcessId } | Select-Object -First 1 } 15
    if(!$app){ throw 'Correspo did not start.' }
} else { $app=Start-Process "$Package\Correspo.exe" -ArgumentList '--profile',"`"$work\mail`"" -PassThru }
$null=$app.Handle; $apart=$above -and ![Desk]::Above($app.Id)
function Get-Window($Holds){ foreach($w in $A::RootElement.FindAll([Windows.Automation.TreeScope]::Children,(New-Rule $A::ProcessIdProperty $app.Id))){ if(Get-ById $w $Holds){ return $w } } }
try {
    # The practice mailbox, then a reply to the email that is open.
    $first=Wait-For { Get-Window 'Welcome.Skip' } 30; if(!$first){ throw 'The introduction did not appear.' }
    (Get-ById $first 'Welcome.Skip').GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); (Wait-For { Get-ById $first 'SignIn.Practice' }).GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    $main=Wait-For { $w=Get-Window 'Reader.Reply'; if($w -and !(Get-ById $w 'Reader.Reply').Current.IsOffscreen){ $w } } 40; if(!$main){ throw 'The practice mailbox did not open.' }
    $top=[IntPtr]$main.Current.NativeWindowHandle; if(![Desk]::Front($top)){ throw 'Correspo could not be brought to the front.' }
    Push-Mouse (Get-ById $main 'Reader.Reply'); $attach=Wait-For { Get-ById $main 'Compose.Attach' }; if(!$attach){ throw 'The reply did not open.' }
    for($n=1;$n -le $Times;$n++){
        if(![Desk]::Front($top)){ throw 'Correspo could not be brought to the front.' }
        Push-Mouse $attach; $hit=(Get-Process -Id ([Desk]::Under()) -ErrorAction SilentlyContinue).Name; $clock=[Diagnostics.Stopwatch]::StartNew(); $pick=$windows=$zero
        while($clock.ElapsedMilliseconds -lt 12000 -and $pick -eq $zero -and $windows -eq $zero){ $pick=[Desk]::Find($foldera.Id,$null,$picker); $box=[Desk]::Find($app.Id,'#32770',$null); if($box -ne $zero -and [Desk]::Seen($box)){ $windows=$box }; Start-Sleep -Milliseconds 15 }
        $took=$clock.ElapsedMilliseconds; Start-Sleep -Milliseconds 600; Save-Screen "attach-$n"
        if($apart){
            Test-Fact "with a Foldera that runs as administrator, Windows' window comes without a wait, time $n" ($windows -ne $zero -and $took -lt 3000) "$took ms"
            Test-Fact 'and Correspo says why' ([bool](Wait-For { foreach($e in $main.FindAll($Under,(New-Rule $A::ControlTypeProperty ([Windows.Automation.ControlType]::Text)))){ if($e.Current.Name -like 'Foldera is running as administrator*'){ return $true } } } 3))
            if($windows -ne $zero){ [void][Desk]::Post($windows,0x111,[IntPtr]2,$zero); Start-Sleep -Milliseconds 500 }; continue
        }
        Test-Fact "Attach opens Foldera, time $n" ($pick -ne $zero -and $windows -eq $zero) $(if($pick -ne $zero){"$took ms"}elseif($windows -ne $zero){"Windows' window after $took ms"}else{"nothing opened; the click went to $hit"})
        if($windows -ne $zero){ [void][Desk]::Post($windows,0x111,[IntPtr]2,$zero); Start-Sleep -Milliseconds 500 }; if($pick -eq $zero){ continue }
        if($n -lt $Times){ [void][Desk]::Post($pick,0x10,$zero,$zero); [void](Wait-For { [Desk]::Find($foldera.Id,$null,$picker) -eq $zero } 5); Start-Sleep -Milliseconds 300; Test-Fact 'closing it attaches nothing' (!(Get-Named $main 'Attachments, 1')); continue }
        # The last time a file is chosen: the last row in the picker that is a file.
        $view=$A::FromHandle($pick); $file=$null; foreach($i in $view.FindAll($Under,(New-Rule $A::ControlTypeProperty ([Windows.Automation.ControlType]::ListItem)))){ $c=$i.Current; if(!$c.IsOffscreen -and $c.Name -match "^(?<n>[^\r\n]+\.[A-Za-z0-9]{2,5})[\r\n]" -and $c.Name -notmatch '(?m)Folder$'){ $file=$i; $name=$Matches.n } }
        if(!$file){ 'Not tested: the folder open in the picker holds no file.'; [void][Desk]::Post($pick,0x10,$zero,$zero); continue }
        Push-Mouse $file; $use=Wait-For { $u=Get-Named $view 'Use file'; if($u -and $u.Current.IsEnabled){ $u } } 5
        if(!$use){ Test-Fact 'a file can be chosen' $false $name; [void][Desk]::Post($pick,0x10,$zero,$zero); continue }
        Push-Mouse $use; $held=Wait-For { foreach($e in $main.FindAll($Under,(New-Rule $A::ControlTypeProperty ([Windows.Automation.ControlType]::ListItem)))){ if($e.Current.Name.Contains($name)){ return $true } }; foreach($e in $main.FindAll($Under,(New-Rule $A::ControlTypeProperty ([Windows.Automation.ControlType]::Text)))){ if($e.Current.Name -eq $name){ return 'held' }; if($e.Current.Name.StartsWith("Could not attach $name. Files over ")){ return 'too large' } } } 8
        Start-Sleep -Milliseconds 300; Save-Screen 'attached'; # The folder is whichever is open in Foldera. A file too large for an email has to arrive as well, and be refused with the reason.
        if($held -eq 'too large'){ Test-Fact 'the file chosen in Foldera arrived, and the draft says that it is too large for an email' $true } else { Test-Fact 'the file chosen in Foldera is on the draft' ([bool]$held) }
    }
}
catch { Test-Fact 'every step could be done' $false $_.Exception.Message }
finally {
    $left=[Desk]::Find($foldera.Id,$null,$picker); if($left -ne $zero){ [void][Desk]::Post($left,0x10,$zero,$zero) }
    $null=$app.CloseMainWindow(); if(!$app.WaitForExit(9000)){ Stop-Process -Id $app.Id }
    Start-Sleep -Milliseconds 500; try { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction Stop } catch { "Left behind: $work" }
}
if($script:failed){ "$($script:failed) failed"; exit 1 }; 'All passed'
