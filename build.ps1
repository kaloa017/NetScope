# Builds NetScope.exe with the C# compiler that ships with Windows (.NET Framework 4.8). No SDK needed.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $out | Out-Null
$src = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
$args = @('/nologo', '/target:winexe', '/optimize+', '/unsafe', '/platform:anycpu', '/utf8output',
    "/out:$out\NetScope.exe",
    "/win32manifest:$root\app.manifest",
    "/resource:$root\countries.dat,NetScope.countries.dat",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:System.Management.dll',
    '/r:System.Web.Extensions.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll')
if (Test-Path "$root\app.ico") { $args += "/win32icon:$root\app.ico" }
& $csc @args @src
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
if (-not (Test-Path "$out\data")) { New-Item -ItemType Directory "$out\data" | Out-Null }
Get-ChildItem "$root\data\*.mmdb" -ErrorAction SilentlyContinue | ForEach-Object {
    $dst = Join-Path "$out\data" $_.Name
    if (-not (Test-Path $dst)) { Copy-Item $_.FullName $dst }
}
Write-Host "Built $out\NetScope.exe"
