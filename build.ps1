# Builds dist\KhademSetup.exe with the C# compiler that ships with Windows (.NET Framework 4.8) - nothing to install.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path (Join-Path $root 'khadem.ico'))) { & (Join-Path $root 'make-icon.ps1') }
New-Item -ItemType Directory -Force (Join-Path $root 'dist') | Out-Null
$refs = 'System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Net.Http.dll',
        'System.IO.Compression.dll','System.IO.Compression.FileSystem.dll','System.Web.Extensions.dll','System.Security.dll',
        'System.DirectoryServices.dll','System.DirectoryServices.AccountManagement.dll'
$args = @('/nologo','/target:winexe','/platform:anycpu','/optimize+','/codepage:65001','/warn:3',
          "/out:$(Join-Path $root 'dist\KhademSetup.exe')",
          "/win32manifest:$(Join-Path $root 'app.manifest')",
          "/win32icon:$(Join-Path $root 'khadem.ico')") + ($refs | ForEach-Object { "/r:$_" }) + "/recurse:$(Join-Path $root 'src\*.cs')"
& $csc @args
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Write-Host "Built: $(Join-Path $root 'dist\KhademSetup.exe')"

