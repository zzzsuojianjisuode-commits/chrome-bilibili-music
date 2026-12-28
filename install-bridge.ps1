param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$manifest = Join-Path $PSScriptRoot 'Bridge\com.roadradio.chrome.json'
$exe = Join-Path $PSScriptRoot 'Bridge\RoadRadioHost.exe'
$subkey = 'Software\Google\Chrome\NativeMessagingHosts\com.roadradio.chrome'
$root = [Microsoft.Win32.Registry]::CurrentUser
$current = [Microsoft.Win32.Registry]::GetValue("HKEY_CURRENT_USER\$subkey",'',$null)
if ($current -and $current -ne $manifest) { throw "Existing registration belongs to another installation: $current" }
if ($Uninstall) {
    if ($current -eq $manifest) { $root.DeleteSubKey($subkey) }
    return
}
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Missing RoadRadioHost.exe' }
$config = [ordered]@{
    name = 'com.roadradio.chrome'
    description = 'RoadRadio Chrome bridge'
    path = $exe
    type = 'stdio'
    allowed_origins = @('chrome-extension://mimloadobohlokopelibdoijnmfkmkdp/')
}
[IO.File]::WriteAllText($manifest, ($config | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
$key = $root.CreateSubKey($subkey)
try { $key.SetValue('', $manifest) } finally { $key.Dispose() }
Write-Host "Registered RoadRadio for this user. Load unpacked extension from $PSScriptRoot\Chrome"
