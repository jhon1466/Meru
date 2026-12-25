<#
Builds everything a player needs into release\: the server with the game plugin, the Android package, Meru GM Tools and manifest.json.
GitHub Actions (.github/workflows/release.yml) runs this same script. On this PC, the GM Tools of the release folder install the
server from that folder, without internet.
#>
# Local versions are 0.<year>.<month and day>.<time>: always older than the 1.0.x of GitHub. .NET allows up to 65534 in each part.
param([string]$Version = $(Get-Date | ForEach-Object { '0.{0}.{1}.{2}' -f ($_.Year % 100), ($_.Month * 100 + $_.Day), ($_.Hour * 100 + $_.Minute) }))
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'release'
$work = Join-Path $root 'release\work'
function Invoke-Checked([scriptblock]$Command, [string]$What) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "Fallo: $What" }
}

New-Item -ItemType Directory -Force $out | Out-Null
if (Test-Path $work) { Remove-Item -Recurse -Force $work }

Write-Host "Meru $Version"
Invoke-Checked { dotnet publish "$root\src\Meru\Meru.csproj" -c Release -r win-x64 --self-contained true "-p:Version=$Version" -p:DebugType=none -o "$work\server" } 'servidor'
foreach ($needed in 'Meru.exe', 'ClientPlugin\Meru.ClientRedirect.dll', 'data\schema\dataobjects.json', 'data\seed\api_data_user.bin', 'data\masterdata', 'wwwroot\portal\index.html') {
    if (-not (Test-Path "$work\server\$needed")) { throw "Al paquete del servidor le falta $needed" }
}
# Personal files must never be in the package
$personal = Get-ChildItem "$work\server" -Recurse -File | Where-Object { $_.Name -match '\.db($|-)|\.log$|scene-urls|appsettings\.Local' -or $_.FullName -match '\\(captures|exchanges|accounts)\\' }
if ($personal) { throw "El paquete incluye archivos personales: $($personal.FullName -join ', ')" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = "$out\meru-server-win-x64.zip"
if (Test-Path $zip) { Remove-Item $zip }
[IO.Compression.ZipFile]::CreateFromDirectory("$work\server", $zip, 'Optimal', $false)

& "$PSScriptRoot\build-android.ps1" -Version $Version -Out "$out\meru-android-arm64.zip"

Push-Location "$root\gm-tools"
try {
    $env:MERU_BUILD_VERSION = $Version
    if (-not (Test-Path 'node_modules')) { Invoke-Checked { npm ci } 'npm ci' }
    Invoke-Checked { npm run tauri:build } 'GM Tools'
}
finally { Remove-Item Env:MERU_BUILD_VERSION -ErrorAction SilentlyContinue; Pop-Location }
# Windows lets a running exe be renamed, not replaced
if (Get-Process Meru-GM-Tools -ErrorAction SilentlyContinue | Where-Object Path -eq "$out\Meru-GM-Tools.exe") {
    # an older one may still be running too, so its file cannot be reused
    Remove-Item "$out\Meru-GM-Tools*.old" -Force -ErrorAction SilentlyContinue
    Rename-Item "$out\Meru-GM-Tools.exe" ('Meru-GM-Tools-{0}.old' -f (Get-Date).Ticks)
}
Copy-Item "$root\gm-tools\src-tauri\target\release\meru-gm-tools.exe" "$out\Meru-GM-Tools.exe" -Force
Remove-Item -Recurse -Force $work

$assets = [ordered]@{}
foreach ($name in 'meru-server-win-x64.zip', 'meru-android-arm64.zip', 'Meru-GM-Tools.exe') {
    $file = Get-Item "$out\$name"
    $assets[$name] = [ordered]@{ sha256 = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLower(); size = $file.Length }
}
$json = [ordered]@{ version = $Version; date = (Get-Date).ToUniversalTime().ToString('o'); assets = $assets } | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText("$out\manifest.json", $json)
Write-Host "Listo: $out"
