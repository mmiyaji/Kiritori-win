param([Parameter(Mandatory=$true)][string]$AssemblyPath)
$ErrorActionPreference = 'Stop'
$resolvedAssembly=(Resolve-Path -LiteralPath $AssemblyPath).Path
$workspace=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$directory=Join-Path $workspace ("Kiritori.Tests/TestResults/AnnotationGestureSafety/"+[Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($directory) | Out-Null
$exe=Join-Path $directory 'AnnotationGestureSafetyProbe.exe'
$log=Join-Path $directory 'results.txt'
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$compiler=& $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild/Current/Bin/Roslyn/csc.exe' | Select-Object -First 1
if (!$compiler) { throw 'Roslyn compiler not found' }
& $compiler /nologo /langversion:7.3 /platform:x64 /target:exe /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$exe" (Join-Path $PSScriptRoot 'AnnotationGestureSafetyProbe.cs')
if($LASTEXITCODE -ne 0){throw 'Gesture safety probe compilation failed'}
Copy-Item -LiteralPath (Join-Path $workspace 'Kiritori/App.config') -Destination "$exe.config"
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class PrivateDesktopLauncher {
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] struct STARTUPINFO {
 public int cb; public string lpReserved,lpDesktop,lpTitle; public uint dwX,dwY,dwXSize,dwYSize,dwXCountChars,dwYCountChars,dwFillAttribute,dwFlags; public ushort wShowWindow,cbReserved2; public IntPtr lpReserved2,hStdInput,hStdOutput,hStdError;}
 [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION {public IntPtr hProcess,hThread;public uint dwProcessId,dwThreadId;}
 [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateDesktop(string n,string dev,IntPtr dm,uint f,uint access,IntPtr attrs);
 [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr d);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool CreateProcess(string app,StringBuilder cmd,IntPtr pa,IntPtr ta,bool inherit,uint flags,IntPtr env,string cwd,ref STARTUPINFO si,out PROCESS_INFORMATION pi);
 [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h,uint ms);
 [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h,uint code); [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h,out uint code);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
 public static uint Run(string exe,string arguments,string cwd){
 string name="KiritoriProbe-"+Guid.NewGuid().ToString("N");
 IntPtr d=CreateDesktop(name,null,IntPtr.Zero,0,0x1ff,IntPtr.Zero);if(d==IntPtr.Zero)throw new System.ComponentModel.Win32Exception();
 try { var si=new STARTUPINFO{cb=Marshal.SizeOf(typeof(STARTUPINFO)),lpDesktop="WinSta0\\"+name};PROCESS_INFORMATION pi;
 if(!CreateProcess(exe,new StringBuilder("\""+exe+"\" "+arguments),IntPtr.Zero,IntPtr.Zero,false,0x08000000,IntPtr.Zero,cwd,ref si,out pi))throw new System.ComponentModel.Win32Exception();
 try{if(WaitForSingleObject(pi.hProcess,30000)==258){TerminateProcess(pi.hProcess,124);WaitForSingleObject(pi.hProcess,5000);}uint code;GetExitCodeProcess(pi.hProcess,out code);return code;}finally{CloseHandle(pi.hThread);CloseHandle(pi.hProcess);}
 }finally{CloseDesktop(d);}
 }
}
"@

$code=[PrivateDesktopLauncher]::Run($exe,('"{0}" "{1}"' -f $resolvedAssembly,$log),$directory)
if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log }
if ($code -ne 0) { throw "Gesture safety probe failed: $code ($log)" }
Write-Output "PASS exact assembly SHA256: $((Get-FileHash -LiteralPath $resolvedAssembly).Hash)"
