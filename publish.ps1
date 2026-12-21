# Builds the standalone program into publish\PcTuner: PcTuner.App.exe (the dashboard), PcTuner.Service.exe
# (the collector it starts) and rules.json (the thresholds). Both programs carry their own copy of .NET,
# so the folder runs on any 64-bit Windows 10 or 11 PC with nothing installed.
#
#   .\publish.ps1
#
# The result is not code-signed, so Windows SmartScreen will warn when it is first run on another PC.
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

Get-ChildItem $out -File | ForEach-Object { '{0,-22} {1,7:N1} MB' -f $_.Name, ($_.Length / 1MB) }
"Published to $out"
