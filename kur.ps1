# Disk Çıkar kurulumu: programı derler (gerekirse), Program Files'a kopyalar ve oturum açılışında
# yönetici yetkisiyle (UAC sormadan) başlayan bir zamanlanmış görev oluşturur.
param([string]$User)

$ErrorActionPreference = 'Stop'
if (-not $User) { $User = "$env:USERDOMAIN\$env:USERNAME" }

$principalNow = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principalNow.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -User `"$User`""
    exit
}

$logFile = Join-Path $PSScriptRoot 'kur.log'
try {
    $src = Join-Path $PSScriptRoot 'bin\DiskCikar.exe'
    if (-not (Test-Path $src)) { & (Join-Path $PSScriptRoot 'build.ps1') }

    $dir = Join-Path $env:ProgramFiles 'DiskCikar'
    $exe = Join-Path $dir 'DiskCikar.exe'

    Get-Process DiskCikar -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 700
    New-Item -ItemType Directory -Force $dir | Out-Null
    Copy-Item $src $exe -Force
    Copy-Item (Join-Path $PSScriptRoot 'kaldir.ps1') (Join-Path $dir 'kaldir.ps1') -Force

    $action    = New-ScheduledTaskAction -Execute $exe
    $trigger   = New-ScheduledTaskTrigger -AtLogOn -User $User
    $principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Highest
    $settings  = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
                   -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew `
                   -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -Priority 5
    Register-ScheduledTask -TaskName 'DiskCikar' -Action $action -Trigger $trigger -Principal $principal `
        -Settings $settings -Description 'Harici diskler için ekranın üstünde güvenli çıkarma düğmesi.' -Force | Out-Null

    Start-ScheduledTask -TaskName 'DiskCikar'
    "OK $(Get-Date -Format s) exe=$exe" | Out-File $logFile -Encoding utf8
    Write-Host "Disk Çıkar kuruldu ve başlatıldı." -ForegroundColor Green
}
catch {
    "HATA $(Get-Date -Format s) $_" | Out-File $logFile -Encoding utf8
    Write-Host "Kurulum başarısız: $_" -ForegroundColor Red
}
Start-Sleep -Seconds 3
