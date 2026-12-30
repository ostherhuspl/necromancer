param([ValidateRange(1,86400)][int]$Seconds=120,[ValidateRange(1,60)][int]$Interval=2)
$ErrorActionPreference='Stop'
$dir=Join-Path (Get-Location) ('Necromancer-'+(Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $dir | Out-Null
$csv=Join-Path $dir 'telemetry.csv'
$hw=[ordered]@{CPU=@(Get-CimInstance Win32_Processor | Select-Object Name,NumberOfCores,NumberOfLogicalProcessors);GPU=@(Get-CimInstance Win32_VideoController | Select-Object Name,DriverVersion);RAMBytes=(Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory}
$hw | ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 (Join-Path $dir 'hardware.json')
$clock=[Diagnostics.Stopwatch]::StartNew()
while($clock.Elapsed.TotalSeconds -lt $Seconds){
 $cpu=Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -Filter "Name='_Total'"
 $mem=Get-CimInstance Win32_OperatingSystem
 $disk=Get-CimInstance Win32_PerfFormattedData_PerfDisk_PhysicalDisk -Filter "Name='_Total'" -ErrorAction SilentlyContinue
 $ram=[math]::Round(100*(1-$mem.FreePhysicalMemory/$mem.TotalVisibleMemorySize),2)
 $row=[pscustomobject][ordered]@{Timestamp=(Get-Date -Format o);'CPU utilization'=$cpu.PercentProcessorTime;'Physical Memory Load'=$ram;'Disk active time'=if($disk){$disk.PercentDiskTime}else{$null}}
 $row | Export-Csv -Path $csv -NoTypeInformation -Append -Encoding UTF8
 Write-Host ("CPU {0}% | RAM {1}% | Disk {2}%" -f $cpu.PercentProcessorTime,$ram,$row.'Disk active time')
 Start-Sleep -Seconds $Interval
}
Write-Host "Capture saved to $dir"
