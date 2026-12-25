<#
Builds release\meru-android-arm64.zip: what Meru GM Tools adds to the official APK. The same server as the PC, for Android:
.NET publishes its runtime for Android's C library (linux-bionic) but not ASP.NET, whose files are the same for every system, so the
package joins both. Needs the Android SDK with its NDK (GitHub's Windows machines have them) and a JDK.
#>
param([Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Out)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root 'release\work-android'
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory -Force "$work\native", "$work\classes", "$work\dex" | Out-Null
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
function Invoke-Checked([scriptblock]$Command, [string]$What) {
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "Fallo: $What" }
}
function Get-Pinned([string]$Url, [string]$Sha256, [string]$File) {
    Invoke-WebRequest $Url -OutFile $File -UseBasicParsing
    $hash = (Get-FileHash $File -Algorithm SHA256).Hash
    if ($hash -ne $Sha256) { throw "$Url no es el archivo esperado ($hash)" }
}

$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, "$env:LOCALAPPDATA\Android\Sdk") | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $sdk) { throw 'Falta el SDK de Android' }
function Get-Newest([string]$Folder) { Get-ChildItem $Folder -Directory | Where-Object Name -match '^(android-)?\d+(\.\d+)*$' | Sort-Object { [version](($_.Name -replace '^android-', '') + $(if ($_.Name -notmatch '\.') { '.0' })) } | Select-Object -Last 1 -ExpandProperty FullName }
$clang = "$(Get-Newest "$sdk\ndk")\toolchains\llvm\prebuilt\windows-x86_64\bin\clang.exe"
$platform = "$(Get-Newest "$sdk\platforms")\android.jar"
$d8 = "$(Get-Newest "$sdk\build-tools")\lib\d8.jar"
$java = @($env:JAVA_HOME_17_X64, "$env:ProgramFiles\Android\Android Studio\jbr", $env:JAVA_HOME) | Where-Object { $_ -and (Test-Path "$_\bin\javac.exe") } | Select-Object -First 1
if (-not $java) { throw 'Falta un JDK' }

# The screen that starts the server, and the program that loads .NET
Invoke-Checked { & "$java\bin\javac.exe" -nowarn -encoding UTF-8 --release 11 -cp $platform -d "$work\classes" (Get-ChildItem "$root\android\java\com\meru\*.java").FullName } 'pantalla de Android'
Invoke-Checked { & "$java\bin\java.exe" -cp $d8 com.android.tools.r8.D8 --release --min-api 26 --lib $platform --output "$work\dex" (Get-ChildItem "$work\classes\com\meru\*.class").FullName } 'dex'
Invoke-Checked { & $clang --target=aarch64-linux-android26 -O2 -fPIE -pie '-Wl,-z,max-page-size=16384' -s -o "$work\libmeru.so" "$root\android\native\launcher.c" -ldl } 'lanzador'

# The server
$app = "$work\app"
Invoke-Checked { dotnet publish "$root\src\Meru\Meru.csproj" -c Release -r linux-musl-arm64 --self-contained true "-p:Version=$Version" -p:DebugType=none -p:ServerGarbageCollection=false -o $app } 'servidor de Android'
$runtime = (Get-Content "$app\Meru.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App' | Select-Object -ExpandProperty version
$id = 'microsoft.netcore.app.runtime.linux-bionic-arm64'
Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$id/$runtime/$id.$runtime.nupkg" -OutFile "$work\runtime.zip" -UseBasicParsing
[IO.Compression.ZipFile]::ExtractToDirectory("$work\runtime.zip", "$work\runtime")
$bionic = "$work\runtime\runtimes\linux-bionic-arm64"
Get-ChildItem $app -File | Where-Object { $_.Name -like '*.so' -or $_.Name -in 'createdump', 'Meru', 'web.config' } | Remove-Item
Remove-Item -Recurse -Force "$app\ClientPlugin"
Copy-Item "$bionic\lib\net10.0\*.dll", "$bionic\native\*.so", "$bionic\native\System.Private.CoreLib.dll" $app -Force
# SQLite for Android, and OpenSSL 3 as KDAB builds it for Qt. .NET looks for libssl.so before the phone's own, which is another library.
Get-Pinned 'https://api.nuget.org/v3-flatcontainer/sqlitepclraw.lib.e_sqlite3.android/2.1.14/sqlitepclraw.lib.e_sqlite3.android.2.1.14.nupkg' 'ca0abf7f28d6559c8cf7b767a70ef6ec2109cb9bdd93dfe6266c65d893788fdf' "$work\sqlite.zip"
[IO.Compression.ZipFile]::ExtractToDirectory("$work\sqlite.zip", "$work\sqlite")
Copy-Item (Get-ChildItem "$work\sqlite\lib" -Recurse -Filter *.aar | Select-Object -First 1).FullName "$work\aar.zip"
[IO.Compression.ZipFile]::ExtractToDirectory("$work\aar.zip", "$work\aar")
Copy-Item "$work\aar\jni\arm64-v8a\libe_sqlite3.so" $app
$kdab = 'https://raw.githubusercontent.com/KDAB/android_openssl/b71f1470962019bd89534a2919f5925f93bc5779/ssl_3/arm64-v8a'
Get-Pinned "$kdab/libssl_3.so" '01d2bd0baac626efd3309f35f99c4b826dd9b885a7e4d14d5b12b3603d3a407f' "$app\libssl.so"
Get-Pinned "$kdab/libcrypto_3.so" '1e6c12ae0c2dadfe9d178d7f80f0ab248a1877a234066098bf5594e5205e5740' "$app\libcrypto_3.so"

# The list of files .NET loads must match the ones that are really there
$deps = Get-Content "$app\Meru.deps.json" -Raw | ConvertFrom-Json
$target = $deps.targets.($deps.runtimeTarget.name)
foreach ($library in $target.PSObject.Properties) {
    foreach ($kind in 'native', 'runtime') {
        $files = $library.Value.$kind
        if (-not $files) { continue }
        foreach ($name in @($files.PSObject.Properties.Name)) { if (-not (Test-Path "$app\$(Split-Path $name -Leaf)")) { $files.PSObject.Properties.Remove($name) } }
        if ($library.Name -like 'runtimepack.Microsoft.NETCore.App.*' -and $kind -eq 'native') {
            foreach ($so in Get-ChildItem "$bionic\native\*.so") { if (-not $files.($so.Name)) { $files | Add-Member $so.Name ([pscustomobject]@{ fileVersion = '0.0.0.0' }) } }
        }
    }
}
[IO.File]::WriteAllText("$app\Meru.deps.json", ($deps | ConvertTo-Json -Depth 20))
foreach ($needed in 'Meru.dll', 'libcoreclr.so', 'libhostfxr.so', 'libe_sqlite3.so', 'data\schema\dataobjects.json', 'data\seed\api_data_user.bin', 'data\masterdata', 'wwwroot\portal\phone.html', 'wwwroot\portal\gm.html') {
    if (-not (Test-Path "$app\$needed")) { throw "Al servidor de Android le falta $needed" }
}
$personal = Get-ChildItem $app -Recurse -File | Where-Object { $_.Name -match '\.db($|-)|\.log$|scene-urls|appsettings\.Local' -or $_.FullName -match '\\(captures|exchanges|accounts)\\' }
if ($personal) { throw "El paquete incluye archivos personales: $($personal.FullName -join ', ')" }

function New-Zip([string]$File, [hashtable]$Content) {
    if (Test-Path $File) { Remove-Item $File }
    $zip = [IO.Compression.ZipFile]::Open($File, 'Create')
    try { foreach ($name in $Content.Keys) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $Content[$name], $name, 'Optimal') } } finally { $zip.Dispose() }
}
$all = @{}
Get-ChildItem $app -Recurse -File | ForEach-Object { $all[$_.FullName.Substring($app.Length + 1).Replace('\', '/')] = $_.FullName }
New-Zip "$work\server.zip" $all
[IO.File]::WriteAllText("$work\version.txt", $Version)
# the server can update itself inside the app while this number does not change
$shell = [regex]::Match((Get-Content "$root\android\java\com\meru\Server.java" -Raw), 'SHELL = (\d+)').Groups[1].Value
if (-not $shell) { throw 'Falta SHELL en Server.java' }
[IO.File]::WriteAllText("$work\shell.txt", $shell)
New-Zip $Out @{ 'classes.dex' = "$work\dex\classes.dex"; 'libmeru.so' = "$work\libmeru.so"; 'server.zip' = "$work\server.zip"; 'version.txt' = "$work\version.txt"; 'shell.txt' = "$work\shell.txt" }
Remove-Item -Recurse -Force $work
Write-Host "Android: $Out"
