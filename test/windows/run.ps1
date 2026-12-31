# Tests of the Windows app. Usage: run.ps1 unit | live
param([ValidateSet('unit', 'live')] [string] $What = 'unit')
$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot '..\..\windows'
$files = (Get-ChildItem $src -Filter *.cs).FullName + (Join-Path $PSScriptRoot 'Tests.cs')
$temp = foreach ($f in $files) { [IO.File]::ReadAllText($f) } # read as UTF-8
$usings = ($temp | ForEach-Object { [regex]::Matches($_, '(?m)^using [\w.]+;') } | ForEach-Object Value | Sort-Object -Unique) -join "`n"
$code = $usings + "`n" + (($temp | ForEach-Object { $_ -replace '(?m)^using [\w.]+;', '' }) -join "`n")
try { Add-Type -TypeDefinition $code -IgnoreWarnings -ReferencedAssemblies System.Core, Microsoft.CSharp, System.Drawing, System.Windows.Forms, Microsoft.VisualBasic }
catch { $Error | ForEach-Object { "$_".Split("`n")[0] } | Select-Object -First 15; exit 1 }
exit $(if ($What -eq 'unit') { [Tests]::Unit() } else { [Tests]::Live() })
