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
$bridge = Join-Path $dest 'Bridge'
dotnet publish (Join-Path $PSScriptRoot 'host/RoadRadioHost.csproj') -c Release -r win-x64 -o $bridge --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE -ne 0) { throw "Chrome bridge build failed" }
$chrome = Join-Path $dest 'Chrome'
[void][IO.Directory]::CreateDirectory($chrome)
foreach ($name in @('manifest.json','worker.js')) {
  Copy-Item -LiteralPath (Join-Path $PSScriptRoot "extension/$name") -Destination $chrome
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install-bridge.ps1') -Destination $dest
