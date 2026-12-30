# Usage: .\wiztree.ps1 C path\to\sizels.com path\to\WizTree64.exe [rounds]
# Run it from an administrator terminal to let WizTree read the MFT.
param([string]$Drive, [string]$Sizels, [string]$WizTree, [int]$Rounds = 3)
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators')
$csv = Join-Path $env:TEMP 'wiztree-bench.csv'
function Timed($exe, $list) {
    $w = [Diagnostics.Stopwatch]::StartNew()
    Start-Process $exe -ArgumentList $list -Wait -WindowStyle Hidden
    [math]::Round($w.Elapsed.TotalSeconds, 2)
}
$null = Timed $Sizels @("${Drive}:/", '-limit', '1')
foreach ($i in 1..$Rounds) {
    $a = Timed $Sizels @("${Drive}:/", '-limit', '1')
    $b = Timed $WizTree @("${Drive}:", "/export=$csv", "/admin=$([int]$admin)", '/exportfiles=0', '/exportmaxdepth=1')
    "round $i  admin $admin  sizels $a  wiztree $b"
}
