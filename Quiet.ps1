<#
Starts a program on a Windows desktop of its own, so its windows never appear on the screen the owner is working on
and never take the keyboard. The program, and everything it starts, runs exactly as it does when Windows is locked.
The person at this PC goes first. Everything started here runs in one job: below the priority of ordinary programs, on half of the processor, and it ends with the script that started it.
What can't work there: reading real screen pixels. Checks that need that say "untested" and are run with -Visible.
  . .\Quiet.ps1;  $p = Start-Quiet -CommandLine '"C:\x\app.exe" --flag' -Output out.log -ErrorFile err.log
#>
if(-not ('Correspo.QuietDesktop' -as [type])){
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
namespace Correspo
{
    public static class QuietDesktop
    {
        public const string Name = "CorrespoChecks";
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct STARTUPINFO { public int cb; public string lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
        [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
        [StructLayout(LayoutKind.Sequential)] struct SECURITY_ATTRIBUTES { public int nLength; public IntPtr lpSecurityDescriptor; [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle; }
        [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcess(string app, StringBuilder command, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string directory, ref STARTUPINFO start, out PROCESS_INFORMATION made);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateFile(string name, uint access, uint share, ref SECURITY_ATTRIBUTES security, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32")] static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
        [StructLayout(LayoutKind.Sequential)] struct LIMITS { public long PerProcess, PerJob; public uint Flags; public UIntPtr MinSet, MaxSet; public uint Active; public UIntPtr Affinity; public uint Priority, Scheduling; public ulong R, W, O, RB, WB, OB; public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob; }
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateJobObject(IntPtr security, string name);
        [DllImport("kernel32", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int kind, ref LIMITS limits, int size);
        [DllImport("kernel32", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
        [StructLayout(LayoutKind.Sequential)] struct MEMORY { public int Size; public uint Load; public ulong Total, Free, PageTotal, PageFree, VirtualTotal, VirtualFree, Extended; }
        [DllImport("kernel32", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MEMORY memory);
        static IntPtr desktop, half, whole;

        /// <summary>A program and all it starts can't raise the priority of a job by themselves. The browser part would.</summary>
        static IntPtr Job(bool all)
        {
            if ((all ? whole : half) != IntPtr.Zero) return all ? whole : half;
            const uint Affinity = 0x10, Priority = 0x20, EndTogether = 0x2000, BelowNormal = 0x4000; int cores = Environment.ProcessorCount, used = Math.Max(2, cores / 2);
            var limits = new LIMITS { Flags = Priority | EndTogether, Priority = BelowNormal };
            if (!all && used < cores && cores < 64) { limits.Flags |= Affinity; limits.Affinity = (UIntPtr)(((1UL << used) - 1) << (cores - used)); }
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero || !SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits))) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not hold the checks back");
            if (all) whole = job; else half = job; return job;
        }
        /// <param name="all">With every core of the processor, for measuring speed.</param>
        public static void Hold(IntPtr process, bool all) { if (!AssignProcessToJobObject(Job(all), process)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not hold the checks back"); }
        /// <summary>Memory nobody uses at this moment, in gigabytes.</summary>
        public static double Free() { var m = new MEMORY(); m.Size = Marshal.SizeOf(m); return GlobalMemoryStatusEx(ref m) ? m.Free / 1073741824.0 : 0; }

        static IntPtr Open(string file)
        {
            var inherit = new SECURITY_ATTRIBUTES { bInheritHandle = true }; inherit.nLength = Marshal.SizeOf(inherit);
            var handle = CreateFile(file, 0x40000000, 3, ref inherit, 2, 0x80, IntPtr.Zero);
            if (handle == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create " + file);
            return handle;
        }

        /// <summary>The desktop lives while this process holds it or a program still runs on it. Windows removes it afterwards.</summary>
        public static Process Start(string commandLine, string output, string error, string directory, bool all)
        {
            if (desktop == IntPtr.Zero) desktop = CreateDesktop(Name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
            if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the quiet desktop");
            IntPtr o = Open(output), e = Open(error);
            try
            {
                var start = new STARTUPINFO { lpDesktop = "WinSta0\\" + Name, dwFlags = 0x100, hStdOutput = o, hStdError = e }; start.cb = Marshal.SizeOf(start);
                PROCESS_INFORMATION made;
                // Suspended, so the handle that later gives the exit code is taken before the program can end.
                if (!CreateProcess(null, new StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, true, 0x4 | 0x08000000, IntPtr.Zero, directory, ref start, out made))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not start " + commandLine);
                var process = Process.GetProcessById(made.dwProcessId); var keep = process.Handle;
                Hold(made.hProcess, all);
                ResumeThread(made.hThread); CloseHandle(made.hThread); CloseHandle(made.hProcess);
                return process;
            }
            finally { CloseHandle(o); CloseHandle(e); }
        }
    }
}
'@
}
function Start-Quiet([string]$CommandLine,[string]$Output,[string]$ErrorFile,[string]$Directory=(Get-Location).Path,[switch]$WholeProcessor){
    [Correspo.QuietDesktop]::Start($CommandLine,$Output,$ErrorFile,$Directory,$WholeProcessor)
}
