# Builds sizels two ways:
#
#   .\build.ps1              .\cmd\   small and quick to start, needs the .NET 10 desktop runtime
#                            .\dist\  one big exe that needs nothing, copy it anywhere
#
#   .\build.ps1 -Test        also run the self-test
#   .\build.ps1 -Install     also put .\cmd on your PATH, so `sizels` works in any terminal
#
param(
    [switch]$Test,
    [switch]$Install
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$cmdDir = Join-Path $root "cmd"
$cmdExe = Join-Path $cmdDir "sizels.exe"
$distExe = Join-Path $root "dist\sizels.exe"

# A running sizels (an open window, or an AI session using its tools) locks these files.
# Windows still allows renaming them, so move them aside and let the old copy finish.
if (Test-Path $cmdDir) {
    Get-ChildItem $cmdDir -Filter *.old | ForEach-Object { try { Remove-Item $_.FullName -Force } catch { } }
    Get-ChildItem $cmdDir -File | Where-Object Extension -in '.exe', '.dll', '.com' | ForEach-Object {
        Rename-Item $_.FullName "$($_.Name).$([guid]::NewGuid().ToString('N').Substring(0, 6)).old"
    }
}

Write-Output "Building cmd\ ..."
dotnet publish "$root\sizels.csproj" -c Release -o $cmdDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "publish (cmd) failed" }

# A terminal does not wait for a window program, so its output lands after the prompt.
# sizels.com is the same small starter with one field changed: "console program".
# Terminals pick .com before .exe, shortcuts keep using the .exe.
$bytes = [IO.File]::ReadAllBytes($cmdExe)
$pe = [BitConverter]::ToInt32($bytes, 0x3C)
$bytes[$pe + 0x5C] = 3
[IO.File]::WriteAllBytes((Join-Path $cmdDir "sizels.com"), $bytes)

Write-Output "Building dist\ ..."
dotnet publish "$root\sizels.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -p:DebugSymbols=false `
    -o "$root\dist" --nologo -v q
if ($LASTEXITCODE -ne 0) { throw "publish (dist) failed" }

# `sizels -docs` opens the README next to the exe.
Copy-Item "$root\README.md" $cmdDir -Force
Copy-Item "$root\README.md" "$root\dist" -Force

Write-Output ("  {0}  ({1:N0} KB)" -f $cmdExe, ((Get-Item $cmdExe).Length / 1KB))
Write-Output ("  {0}  ({1:N1} MB)" -f $distExe, ((Get-Item $distExe).Length / 1MB))

if ($Install) {
    $userPath = [Environment]::GetEnvironmentVariable("Path", "User")
    if (($userPath -split ';') -contains $cmdDir) {
        Write-Output "  $cmdDir is already on your PATH"
    } else {
        [Environment]::SetEnvironmentVariable("Path", ($userPath.TrimEnd(';') + ";" + $cmdDir), "User")
        Write-Output "  added $cmdDir to your PATH, open a new terminal to use it"
    }
}

if ($Test) {
    & (Join-Path $cmdDir "sizels.com") -selftest
    if ($LASTEXITCODE -ne 0) { throw "self-test failed" }
}
