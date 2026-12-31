# Installs WhoAteMyRAM for the current user, or removes it with -Uninstall. Needs no administrator rights.
param([switch] $Uninstall, [switch] $Autostart)
$ErrorActionPreference = 'Stop'
$version = '3.2.0'
$to = Join-Path $env:LOCALAPPDATA 'Programs\WhoAteMyRAM'
$data = Join-Path $env:LOCALAPPDATA 'WhoAteMyRAM'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'WhoAteMyRAM.lnk'
$auto = Join-Path ([Environment]::GetFolderPath('Startup')) 'WhoAteMyRAM.lnk'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WhoAteMyRAM'

# Version 2 was called Strata. Its history and settings move over.
$old = Join-Path $env:LOCALAPPDATA 'Strata'; $oldApp = Join-Path $env:LOCALAPPDATA 'Programs\Strata'
if (-not $Uninstall -and (Test-Path (Join-Path $oldApp 'launch.js'))) {
    $e = $null
    if ([Threading.EventWaitHandle]::TryOpenExisting('Local\Strata.Quit', [ref] $e)) { [void] $e.Set(); $e.Dispose(); foreach ($i in 1..50) { $e = $null; if (-not [Threading.EventWaitHandle]::TryOpenExisting('Local\Strata.Show', [ref] $e)) { break }; $e.Dispose(); Start-Sleep -Milliseconds 100 } }
    if ((Test-Path $old) -and -not (Test-Path $data)) { Move-Item $old $data }
    $oldAuto = Join-Path ([Environment]::GetFolderPath('Startup')) 'Strata.lnk'
    if (Test-Path $oldAuto) { Move-Item $oldAuto $auto -Force } # rewritten below
    foreach ($f in (Join-Path ([Environment]::GetFolderPath('Programs')) 'Strata.lnk'), 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Strata', $oldApp) { if (Test-Path $f) { Remove-Item $f -Recurse -Force } }
}
$quit = $null
if ([Threading.EventWaitHandle]::TryOpenExisting('Local\WhoAteMyRAM.Quit', [ref] $quit)) { # ask a running WhoAteMyRAM to save and close
    [void] $quit.Set(); $quit.Dispose()
    foreach ($i in 1..50) { $e = $null; if (-not [Threading.EventWaitHandle]::TryOpenExisting('Local\WhoAteMyRAM.Show', [ref] $e)) { break }; $e.Dispose(); Start-Sleep -Milliseconds 100 }
}
if ($Uninstall) {
    Set-Location $env:TEMP
    foreach ($f in $menu, $auto, $key, $data, $to) { if (Test-Path $f) { Remove-Item $f -Recurse -Force } }
    'WhoAteMyRAM is removed.'; return
}
if ($PSScriptRoot -ne $to) {
    if (Test-Path $to) { Remove-Item $to -Recurse -Force }
    [void] (New-Item $to -ItemType Directory -Force)
    Copy-Item (Join-Path $PSScriptRoot '*') $to -Include *.cs, launch.js, install.ps1, icon.ico
}
$shell = New-Object -ComObject WScript.Shell
foreach ($link in @($menu) + @($auto | Where-Object { $Autostart -or (Test-Path $_) })) {
    $s = $shell.CreateShortcut($link)
    $s.TargetPath = Join-Path $env:SystemRoot 'System32\wscript.exe'
    $s.Arguments = '"' + (Join-Path $to 'launch.js') + '"' + $(if ($link -eq $auto) { ' hidden' })
    $s.WorkingDirectory = $to; $s.IconLocation = Join-Path $to 'icon.ico'; $s.Description = 'See where your memory and CPU go'; $s.Save()
}
[void] (New-Item $key -Force)
$ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
@{ DisplayName = 'WhoAteMyRAM'; DisplayVersion = $version; Publisher = 'WhoAteMyRAM'; InstallLocation = $to; DisplayIcon = Join-Path $to 'icon.ico'
   UninstallString = "`"$ps`" -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $to 'install.ps1')`" -Uninstall" }.GetEnumerator() | ForEach-Object { Set-ItemProperty $key $_.Key $_.Value }
foreach ($n in 'NoModify', 'NoRepair') { Set-ItemProperty $key $n 1 -Type DWord }
"WhoAteMyRAM $version is installed. Open it from the Start menu."
