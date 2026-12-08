# Compiles the engine + SelfTest.cs into tests\env\KhademTest.exe (console) and runs it.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$env_ = if ($env:KHADEM_TEST_ENV) { $env:KHADEM_TEST_ENV } else { Join-Path $PSScriptRoot 'env' }
New-Item -ItemType Directory -Force $env_ | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$src = 'Core.cs','Config.cs','Catalog.cs','Installer.cs','Services.cs','Setup.cs','Server.cs','VcRedist.cs','Ports.cs' | ForEach-Object { Join-Path $root "src\$_" }
$refs = 'System.dll','System.Core.dll','System.Net.Http.dll','System.IO.Compression.dll','System.IO.Compression.FileSystem.dll','System.Web.Extensions.dll','System.Security.dll','System.DirectoryServices.dll','System.DirectoryServices.AccountManagement.dll'
& $csc /nologo /target:exe /platform:anycpu /codepage:65001 "/out:$(Join-Path $env_ 'KhademTest.exe')" ($refs | ForEach-Object { "/r:$_" }) $src (Join-Path $PSScriptRoot 'SelfTest.cs')
if ($LASTEXITCODE -ne 0) { throw 'test build failed' }
$env:KHADEM_REG_NAME = 'KhademSelfTest'; $env:KHADEM_NO_SHORTCUTS = '1'; $env:KHADEM_SRV_NAME = 'KhademSrvTest'
& (Join-Path $env_ 'KhademTest.exe')
exit $LASTEXITCODE


