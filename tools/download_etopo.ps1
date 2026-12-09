# Downloads the ETOPO 2022 15 arc-second surface elevation tiles for the whole world
# (288 files of 15 x 15 degrees, about 7 GB) into tools\data_raw\etopo15s\.
#
# Run from the repository folder in PowerShell:
#   powershell -ExecutionPolicy Bypass -File tools\download_etopo.ps1
#
# You can stop it (Ctrl+C) and run it again at any time: finished files are skipped.

$ErrorActionPreference = 'Stop'
$baseUrl = 'https://www.ngdc.noaa.gov/mgg/global/relief/ETOPO2022/data/15s/15s_surface_elev_gtif/'
$dest = Join-Path $PSScriptRoot 'data_raw\etopo15s'
New-Item -ItemType Directory -Force -Path $dest | Out-Null

function LatName([int]$lat) { if ($lat -ge 0) { 'N{0:D2}' -f $lat } else { 'S{0:D2}' -f (-$lat) } }
function LonName([int]$lon) { if ($lon -lt 0) { 'W{0:D3}' -f (-$lon) } else { 'E{0:D3}' -f $lon } }

$lats = 90, 75, 60, 45, 30, 15, 0, -15, -30, -45, -60, -75      # upper edge of each tile row
$lons = for ($l = -180; $l -lt 180; $l += 15) { $l }           # left edge of each tile column
$total = $lats.Count * $lons.Count
$i = 0
$failed = @()

foreach ($lat in $lats) {
    foreach ($lon in $lons) {
        $i++
        # The equator row may be named N00 or S00; try both.
        $latNames = if ($lat -eq 0) { @('N00', 'S00') } else { @(LatName $lat) }
        $done = $false
        foreach ($ln in $latNames) {
            $name = "ETOPO_2022_v1_15s_$ln$(LonName $lon)_surface.tif"
            $file = Join-Path $dest $name
            if (Test-Path $file) { Write-Host "[$i/$total] $name already there"; $done = $true; break }
            Write-Host "[$i/$total] downloading $name"
            $tmp = "$file.part"
            & curl.exe -f -L -s -S --retry 3 --retry-delay 5 -o $tmp ($baseUrl + $name)
            if ($LASTEXITCODE -eq 0) { Move-Item -Force $tmp $file; $done = $true; break }
            if (Test-Path $tmp) { Remove-Item $tmp }
        }
        if (-not $done) { $failed += "$(LatName $lat)$(LonName $lon)" }
    }
}

Write-Host ""
if ($failed.Count -eq 0) {
    Write-Host "All $total tiles are in $dest"
} else {
    Write-Host "Finished, but these tiles failed: $($failed -join ', ')"
    Write-Host "Run the script again to retry them."
}
