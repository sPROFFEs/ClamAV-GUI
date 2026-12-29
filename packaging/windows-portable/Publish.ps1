param(
    [Parameter(Mandatory)][string]$EngineDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$dest = [System.IO.Path]::GetFullPath($OutputDirectory)
$engine = (Resolve-Path -LiteralPath $EngineDirectory).Path
if (Test-Path -LiteralPath $dest) { throw 'Choose a new output directory.' }
foreach ($name in @('clamscan.exe', 'freshclam.exe')) {
    if (!(Test-Path -LiteralPath (Join-Path $engine $name))) { throw "Missing $name" }
}
New-Item -ItemType Directory -Path $dest | Out-Null
& dotnet publish (Join-Path $root 'src\ClamAVGui.App\ClamAVGui.App.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o (Join-Path $dest 'App')
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
Copy-Item -LiteralPath $engine -Destination (Join-Path $dest 'Engine') -Recurse
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Launch.cmd') -Destination $dest
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $dest
Write-Output 'Published. Include the matching ClamAV source and license notices when distributing.'
