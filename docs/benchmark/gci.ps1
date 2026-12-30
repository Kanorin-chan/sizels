param($Root)
$rows = Get-ChildItem $Root -Force | ForEach-Object {
  if ($_.PSIsContainer) { $m = Get-ChildItem $_.FullName -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum; [pscustomobject]@{ Name=$_.Name; Size=$m.Sum; Files=$m.Count } }
  else { [pscustomobject]@{ Name=$_.Name; Size=$_.Length; Files=1 } } }
$t = $rows | Measure-Object Size -Sum; $f = $rows | Measure-Object Files -Sum
"$($f.Sum) files $([math]::Round($t.Sum/1GB,1)) GiB"
