<#
.SYNOPSIS
    Builds OutfitterProbe.dll (SKSE plugin) with Ninja and the Visual Studio 2022 C++ tools.
    The first build downloads CommonLibSSE-NG and what it needs (see CMakeLists.txt).

.PARAMETER Checkouts
    A folder with commonlibsse-src, spdlog-src, directxtk-src and rapidcsv-src, to download nothing.

.EXAMPLE
    .\build.ps1
#>
param(
    [string] $VsPath = "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools",
    [string] $Checkouts,
    [string] $Build = (Join-Path $PSScriptRoot "build\ninja")
)

$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$vcvars = Join-Path $VsPath "VC\Auxiliary\Build\vcvars64.bat"
cmd /c "`"$vcvars`" >nul 2>nul && set" | ForEach-Object {
    if ($_ -match "^([^=]+)=(.*)$") { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2] }
}
$local = @(if ($Checkouts) {
    foreach ($name in "commonlibsse", "spdlog", "directxtk", "rapidcsv") { "-DFETCHCONTENT_SOURCE_DIR_$($name.ToUpper())=$(Join-Path $Checkouts "$name-src")" }
})
cmake -S $here -B $build -G Ninja -DCMAKE_BUILD_TYPE=Release @local
if ($LASTEXITCODE -ne 0) { throw "CMake configure failed." }
cmake --build $build --config Release
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
Write-Host "Built $(Join-Path $build 'OutfitterProbe.dll')" -ForegroundColor Green
