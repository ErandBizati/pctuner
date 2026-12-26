# Builds the standalone program into publish\PcTuner: PcTuner.App.exe (the dashboard), PcTuner.Service.exe
# (the collector it starts) and rules.json (the thresholds). Both programs carry their own copy of .NET,
# so the folder runs on any 64-bit Windows 10 or 11 PC with nothing installed.
#
#   .\publish.ps1         the folder
#   .\publish.ps1 -Zip    the folder, then publish\PcTuner-<version>-win-x64.zip and its SHA-256
#
# The result is not code-signed, so Windows SmartScreen will warn when it is first run on another PC.
param([switch]$Zip)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSCommandPath
$out = Join-Path $root 'publish\PcTuner'

if (Get-Process PcTuner.App, PcTuner.Service -ErrorAction SilentlyContinue) {
    throw 'PcTuner is running. Close it first, or the files cannot be replaced.'
}
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

$common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '--nologo', '-v', 'q',
    '-p:PublishSingleFile=true', '-p:EnableCompressionInSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:DebugType=none', '-p:ValidateExecutableReferencesMatchSelfContained=false', '-o', $out)

# The dashboard first; it references the collector, so its output includes a stub of the collector's exe.
# Publishing the collector second replaces that stub with the real standalone one.
dotnet publish (Join-Path $root 'src\PcTuner.App') @common
if ($LASTEXITCODE -ne 0) { throw 'Publishing the dashboard failed.' }
dotnet publish (Join-Path $root 'src\PcTuner.Service') @common
if ($LASTEXITCODE -ne 0) { throw 'Publishing the collector failed.' }
dotnet build-server shutdown | Out-Null

# Anything the single-file programs do not need beside them.
Get-ChildItem $out -File | Where-Object { $_.Name -notin 'PcTuner.App.exe', 'PcTuner.Service.exe', 'rules.json' } | Remove-Item -Force

# The terms of everything in the folder: PcTuner's own, and those of the .NET runtime inside the programs.
$app = Join-Path $root 'src\PcTuner.App\PcTuner.App.csproj'
$runtime = (dotnet msbuild $app -getProperty:BundledNETCoreAppPackageVersion).Trim()
$packages = (dotnet msbuild $app -getProperty:NuGetPackageRoot).Trim()
$licences = Join-Path $out 'licences'
New-Item -ItemType Directory $licences | Out-Null
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $out 'LICENSE.txt')
Copy-Item (Join-Path $root 'tools\START-HERE.txt') $out
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $licences
Copy-Item (Join-Path $packages "microsoft.netcore.app.runtime.win-x64\$runtime\LICENSE.TXT") (Join-Path $licences 'dotnet-LICENSE.txt')
Copy-Item (Join-Path $packages "microsoft.netcore.app.runtime.win-x64\$runtime\THIRD-PARTY-NOTICES.TXT") (Join-Path $licences 'dotnet-THIRD-PARTY-NOTICES.txt')
Copy-Item (Join-Path $packages "microsoft.windowsdesktop.app.runtime.win-x64\$runtime\LICENSE") (Join-Path $licences 'dotnet-windowsdesktop-LICENSE.txt')

Get-ChildItem $out -File | ForEach-Object { '{0,-22} {1,7:N1} MB' -f $_.Name, ($_.Length / 1MB) }
"Published to $out"

if ($Zip) {
    $version = (dotnet msbuild $app -getProperty:Version).Trim()
    $file = Join-Path $root "publish\PcTuner-$version-win-x64.zip"
    if (Test-Path $file) { Remove-Item $file -Force }
    Compress-Archive $out $file
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path $file -Leaf)" | Out-File "$file.sha256" -Encoding ascii
    "Zipped to $file"
    "SHA-256 $hash"
}
