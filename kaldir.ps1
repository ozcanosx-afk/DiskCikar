# Disk Çıkar'ı kaldırır: zamanlanmış görevi siler, programı kapatır ve dosyalarını temizler.
$principalNow = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principalNow.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`""
    exit
}

Unregister-ScheduledTask -TaskName 'DiskCikar' -Confirm:$false -ErrorAction SilentlyContinue
Get-Process DiskCikar -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 700
$dir = Join-Path $env:ProgramFiles 'DiskCikar'
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue }
Write-Host "Disk Çıkar kaldırıldı." -ForegroundColor Green
Start-Sleep -Seconds 3
