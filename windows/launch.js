// Starts WhoAteMyRAM without a console window. Run by Windows Script Host: wscript.exe launch.js [hidden]
// Windows PowerShell compiles the C# files next to this one in memory; there is no .exe, because Smart App Control blocks unsigned ones.
var sh = new ActiveXObject('WScript.Shell'), env = sh.Environment('Process');
env('WAMR_HOME') = WScript.ScriptFullName.replace(/\\[^\\]*$/, '');
env('WAMR_HIDDEN') = WScript.Arguments.length ? '1' : '';
sh.CurrentDirectory = env('WAMR_HOME');
var run = [
  "$e = $null",
  "if ([Threading.EventWaitHandle]::TryOpenExisting('Local\\WhoAteMyRAM.Show', [ref]$e)) { if (-not $env:WAMR_HIDDEN) { [void]$e.Set() }; exit }", // already running: show that one
  "try { $p = New-Object CodeDom.Compiler.CompilerParameters",
  "$p.GenerateInMemory = $true; $p.CompilerOptions = '/optimize+ /nowarn:1701,1702'",
  "$p.ReferencedAssemblies.AddRange(@('System.dll', 'System.Core.dll', 'Microsoft.CSharp.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll'))",
  "Add-Type -Path (Get-ChildItem $env:WAMR_HOME -Filter *.cs).FullName -CompilerParameters $p",
  "[WhoAteMyRAM.Program]::Run($env:WAMR_HOME, [bool]$env:WAMR_HIDDEN) }",
  "catch { [void](New-Object -ComObject WScript.Shell).Popup('WhoAteMyRAM could not start. ' + $_.Exception.Message, 0, 'WhoAteMyRAM', 16) }"
].join('; ').replace('}; catch', '} catch');
sh.Run('"' + sh.ExpandEnvironmentStrings('%SystemRoot%') + '\\System32\\WindowsPowerShell\\v1.0\\powershell.exe" -NoProfile -NonInteractive -Sta -Command "' + run + '"', 0, false);
