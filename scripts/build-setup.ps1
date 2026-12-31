# Builds dist\WhoAteMyRAM-Setup-<version>.exe with the C# compiler that is part of Windows. Sign it before publishing:
#   signtool sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /a dist\WhoAteMyRAM-Setup-<version>.exe
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot; $src = Join-Path $root 'windows'; $dist = Join-Path $root 'dist'
$version = (Get-Content (Join-Path $root 'package.json') -Raw | ConvertFrom-Json).version
if ((Get-Content (Join-Path $src 'install.ps1') -Raw) -notmatch "\`$version = '$([regex]::Escape($version))'") { throw 'install.ps1 has another version than package.json' }
[void] (New-Item $dist -ItemType Directory -Force)
$temp = Join-Path $env:TEMP "wamr-setup-$([guid]::NewGuid().ToString('N')).cs"; $out = Join-Path $dist "WhoAteMyRAM-Setup-$version.exe"
[IO.File]::WriteAllText($temp, [IO.File]::ReadAllText((Join-Path $src 'setup\Setup.cs')).Replace('"VERSION"', "`"$version.0`""), (New-Object Text.UTF8Encoding $true))
try {
    $files = Get-ChildItem $src -File | Where-Object { $_.Name -match '\.cs$|^launch\.js$|^install\.ps1$|^icon\.ico$' }
    & (Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:winexe /optimize+ /platform:anycpu "/out:$out" "/win32icon:$(Join-Path $src 'icon.ico')" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll @($files | ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }) "/resource:$(Join-Path $root 'web\icon.png'),logo.png" $temp
    if ($LASTEXITCODE) { throw 'The setup program could not be compiled.' }
} finally { Remove-Item $temp -ErrorAction SilentlyContinue }
$out
