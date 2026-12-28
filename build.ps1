$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src/RoadRadio.csproj'
$dest = Join-Path $PSScriptRoot 'dist'
dotnet publish $project -c Release -r win-x64 -o $dest --self-contained false `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "RoadRadio build failed" }
foreach ($name in @('RoadRadio.exe', 'cover.png')) {
  if (!(Test-Path -LiteralPath (Join-Path $dest $name))) { throw "Missing artifact $name" }
}
Write-Host "RoadRadio published to $dest"
