[CmdletBinding()]
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot
$out = Join-Path $repo 'out'
$dist = Join-Path $repo 'dist'
$src = Join-Path $repo 'src'
$version = '2.4.1'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc)) { throw '.NET Framework 4.x C# compiler not found.' }
if ([Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', 0) -lt 528040) { throw '.NET Framework 4.8 or later is required.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$buildDir = Join-Path $out ([Guid]::NewGuid().ToString('N'))
$payload = Join-Path $buildDir 'payload'
New-Item -ItemType Directory -Path $payload,$dist -Force | Out-Null
$utf8 = New-Object System.Text.UTF8Encoding($false)
$references = @('System.dll','System.Core.dll','System.Windows.Forms.dll','System.Drawing.dll','System.Web.Extensions.dll','Microsoft.CSharp.dll')
$common = @('LeigodShutdownGuard.cs','NativeClient.cs','TaskStartup.cs','PauseVerification.cs','BuildInfo.cs') | ForEach-Object { Join-Path $src $_ }
function Compile([string]$Target,[string]$Entry,[string[]]$Sources,[string]$Manifest='', [string[]]$Resources=@(),[switch]$Console) {
    $compilerArgs = @('/nologo','/platform:anycpu','/optimize+','/debug-','/codepage:65001','/utf8output',('/target:' + $(if ($Console) {'exe'} else {'winexe'})),('/main:'+$Entry),('/out:'+$Target))
    $compilerArgs += $references | ForEach-Object { '/reference:' + $_ }
    if ($Manifest) { $compilerArgs += '/win32manifest:' + (Join-Path $src $Manifest) }
    $compilerArgs += $Resources
    $compilerArgs += $Sources
    & $csc @compilerArgs
    if ($LASTEXITCODE -ne 0) { throw ('Compilation failed: ' + $Entry) }
}
# Background guard runs as the current user. Only explicit installation/removal elevates.
Compile (Join-Path $payload 'LeigodShutdownGuard.exe') 'LeigodShutdownGuard.Program' $common 'user.manifest'
Compile (Join-Path $payload 'StartHere.exe') 'ControlPanel' @((Join-Path $src 'ControlPanel.cs'),(Join-Path $src 'BuildInfo.cs')) 'user.manifest'
Compile (Join-Path $payload 'UninstallGuard.exe') 'LeigodShutdownGuard.UninstallEntry' ($common + (Join-Path $src 'UninstallGuard.cs')) 'admin.manifest'
$config = '<?xml version="1.0" encoding="utf-8"?><configuration><startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8"/></startup></configuration>'
Get-ChildItem -LiteralPath $payload -Filter '*.exe' | ForEach-Object { [IO.File]::WriteAllText($_.FullName+'.config',$config,$utf8) }
$helpName = [string]::Concat([char]0x5b89,[char]0x88c5,[char]0x4f7f,[char]0x7528,[char]0x6559,[char]0x7a0b,'.html')
Copy-Item -LiteralPath (Join-Path $src 'help.html') -Destination (Join-Path $payload $helpName)
$names = @(Get-ChildItem -LiteralPath $payload -File | Sort-Object Name | ForEach-Object { $_.Name })
$hashes = @($names | ForEach-Object { (Get-FileHash -LiteralPath (Join-Path $payload $_) -Algorithm SHA256).Hash.ToLowerInvariant() })
$setupText = [IO.File]::ReadAllText((Join-Path $src 'SingleFileSetup.cs'))
$namesLiteral = ($names | ForEach-Object { '"'+$_+'"' }) -join ','
$hashesLiteral = ($hashes | ForEach-Object { '"'+$_+'"' }) -join ','
$setupText = [regex]::Replace($setupText,'public static readonly string\[\] Files=new string\[\]\{.*?\};',('public static readonly string[] Files=new string[]{'+$namesLiteral+'};'))
$setupText = [regex]::Replace($setupText,'static readonly string\[\] Hashes=new string\[\]\{.*?\};',('static readonly string[] Hashes=new string[]{'+$hashesLiteral+'};'))
$generatedSetup = Join-Path $buildDir 'SingleFileSetup.cs'
[IO.File]::WriteAllText($generatedSetup,$setupText,$utf8)
# Include the source used for this build, with generated payload hashes.
$sourceTree = Join-Path $buildDir 'source'
New-Item -ItemType Directory -Path $sourceTree | Out-Null
Copy-Item -LiteralPath $src -Destination $sourceTree -Recurse
Copy-Item -LiteralPath (Join-Path $repo 'tests') -Destination $sourceTree -Recurse
Copy-Item -LiteralPath $generatedSetup -Destination (Join-Path $sourceTree 'src\SingleFileSetup.cs') -Force
foreach ($name in @('build.ps1','README.md','LICENSE','SECURITY.md','PRIVACY.md','CHANGELOG.md')) { Copy-Item -LiteralPath (Join-Path $repo $name) -Destination $sourceTree }
$sourceZip = Join-Path $buildDir 'SourceCode.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($sourceTree,$sourceZip)
$resources = @($names | ForEach-Object { '/resource:'+(Join-Path $payload $_)+',payload.'+$_ })
$resources += '/resource:'+$sourceZip+',source.SourceCode.zip'
$setup = Join-Path $dist ('LeigodPauseGuard_Setup_'+$version+'.exe')
Compile $setup 'SingleFileSetup' ($common + @((Join-Path $src 'InstallGuardV2.cs'),$generatedSetup)) 'admin.manifest' $resources
if ($Test) {
    $testDir = Join-Path $buildDir 'tests'
    $fixtureDir = Join-Path $testDir 'fixtures'
    New-Item -ItemType Directory -Path $testDir | Out-Null
    Copy-Item -LiteralPath (Join-Path $repo 'tests\fixtures') -Destination $testDir -Recurse
    $regression = Join-Path $testDir 'PauseRegressionTests.exe'
    Compile $regression 'PauseRegressionTests' ($common + (Join-Path $repo 'tests\PauseRegressionTests.cs')) -Console
    & $regression (Join-Path $testDir 'regression-result.json')
    if ($LASTEXITCODE -ne 0) { throw 'Regression tests failed.' }
    $verify = Join-Path $testDir 'VerifyPackagedPayload.exe'
    Compile $verify 'VerifyPackagedPayload' @((Join-Path $repo 'tests\VerifyPackagedPayload.cs')) -Console
    $extracted = Join-Path $testDir 'extracted'
    & $verify $setup $extracted (Join-Path $testDir 'payload-result.json')
    if ($LASTEXITCODE -ne 0) { throw 'Payload verification failed.' }
    $protocol = Join-Path $testDir 'ProtocolIntegrationTests.exe'
    Compile $protocol 'ProtocolIntegrationTests' @((Join-Path $repo 'tests\ProtocolIntegrationTests.cs')) -Console
    & $protocol (Join-Path $extracted 'LeigodShutdownGuard.exe') $fixtureDir (Join-Path $testDir 'protocol-result.json')
    if ($LASTEXITCODE -ne 0) { throw 'Protocol tests failed.' }
    # Check security settings on the actual packaged guard, without installing it.
    $testAssembly = [Reflection.Assembly]::LoadFile($regression)
    $securityArgs = New-Object object[] 2
    $securityArgs[0] = [string]$repo
    $securityArgs[1] = [string](Join-Path $extracted 'LeigodShutdownGuard.exe')
    $testAssembly.GetType('PublicReleaseSecurityTests').GetMethod('Run').Invoke($null,$securityArgs)
}
$packageDir = Join-Path $buildDir 'download'
New-Item -ItemType Directory -Path $packageDir | Out-Null
Copy-Item -LiteralPath $setup -Destination $packageDir
foreach ($name in @('README.md','LICENSE','PRIVACY.md','SECURITY.md','CHANGELOG.md')) { Copy-Item -LiteralPath (Join-Path $repo $name) -Destination $packageDir }
$zipPath = Join-Path $dist ('LeigodPauseGuard_'+$version+'.zip')
if (Test-Path -LiteralPath $zipPath) { [IO.File]::Delete($zipPath) }
[IO.Compression.ZipFile]::CreateFromDirectory($packageDir,$zipPath)
$sumLines = @($setup,$zipPath) | ForEach-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant()+'  '+[IO.Path]::GetFileName($_) }
[IO.File]::WriteAllLines((Join-Path $dist 'SHA256SUMS.txt'),$sumLines,$utf8)
Write-Output ('Built version '+$version+'. Output: '+$dist)
