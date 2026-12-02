# Disk Çıkar

Windows için harici diskleri güvenle çıkarma düğmesi. Disk takılınca ekranın üst ortasında küçük bir çubuk belirir; tıklayınca diski kullanan programları bulur, istersen kapatır ve diski çıkarır.

![Ekranın üstündeki çubuk](docs/bar.png)

*English summary below.*

## Neden?

Windows'un "Donanımı güvenle kaldır" penceresi çoğu zaman sadece *"aygıt kullanımda"* der ama hangi programın kullandığını söylemez. Disk Çıkar bunu bulur ve gösterir:

- Diskte dosya ya da klasör açık tutan programlar
- Diskten çalışan programlar
- Diski tutan Windows hizmetleri (ör. *Dağıtılmış Bağlantı İzleme İstemcisi*)
- Windows çıkarmayı reddederse, olay günlüğüne göre engelleyen program

## Özellikler

- **Otomatik görünür:** Harici disk takılınca düğme birkaç saniye içinde belirir, disk çıkınca kaybolur. Yalnızca Windows'un güvenle kaldırılabilir saydığı diskler (USB, Thunderbolt, harici NVMe kutuları) gösterilir; sistem diski asla gösterilmez.
- **Tek tıkla çıkarma:** Diski kullanan bir şey yoksa hemen çıkarır.
- **Engelleyenleri kapatma:** Liste halinde gösterir, seçtiklerini kapatır.
  - Programlara önce normal kapatma isteği gönderilir. Kapanmazlarsa (ör. "kaydedilsin mi?" soruyorlarsa) zorla kapatmadan önce sana sorulur.
  - Dosya Gezgini kapatılmaz, sadece o diskteki klasör pencereleri kapatılır.
  - Tek bir hizmet barındıran Windows hizmetleri durdurulabilir; kritik sistem süreçlerine dokunulmaz.
- **Net sonuç:** İşlem bitince *"Diski artık fiziksel olarak çıkarabilirsin."* mesajı çıkar.
- **Sağ tık menüsü:** Bir diskin düğmesini gizle, gizlenenleri geri getir, programı kapat.
- Çoklu disk ve yüksek DPI desteği, Windows 11 yuvarlak köşeleri.

## Gereksinimler

- Windows 10 veya 11 (64 bit)
- .NET Framework 4.x (Windows'ta hazır gelir)
- Kurulum için yönetici yetkisi

Visual Studio ya da .NET SDK gerekmez; derleyici Windows'un içinde gelir.

## Kurulum

```powershell
git clone https://github.com/ozcanosx-afk/DiskCikar.git
cd DiskCikar
powershell -ExecutionPolicy Bypass -File .\kur.ps1
```

`kur.ps1`:
1. `bin\DiskCikar.exe` yoksa `build.ps1` ile derler,
2. programı `C:\Program Files\DiskCikar\` klasörüne kopyalar,
3. oturum açılışında yönetici yetkisiyle başlayan `DiskCikar` adlı bir zamanlanmış görev oluşturur ve programı başlatır.

Kurulum sırasında bir kez UAC onayı istenir; sonraki açılışlarda istenmez.

### Kaldırma

```powershell
powershell -ExecutionPolicy Bypass -File "C:\Program Files\DiskCikar\kaldir.ps1"
```

### Sadece derlemek

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Çıktı: `bin\DiskCikar.exe`. Kurmadan denemek için doğrudan çalıştırabilirsin; yönetici olarak çalıştırılmazsa bazı programların açık dosyalarını göremez ama diski yine çıkarır.

## Neden Windows hizmeti değil de zamanlanmış görev?

Windows hizmetleri masaüstünde pencere gösteremez. Diski kullanan *tüm* programları (diğer kullanıcılara ve sisteme ait olanlar dahil) görebilmek için ise yönetici yetkisi gerekir. Oturum açılışında "en yüksek yetkiyle" çalışan bir zamanlanmış görev ikisini birden sağlar ve her açılışta UAC sormaz.

## Nasıl çalışır?

| Adım | Yöntem |
|---|---|
| Harici diskleri bulma | Sürücü harfi → disk numarası (`IOCTL_STORAGE_GET_DEVICE_NUMBER`) → aygıt ağacında yukarı çıkıp "çıkarılabilir" işaretli ilk aygıt (`CM_DEVCAP_REMOVABLE`) |
| Diski kullananları bulma | Sistemdeki tüm dosya tanıtıcıları (`NtQuerySystemInformation`), diskteki yollara göre süzülür; ayrıca diskten çalışan programlar |
| Çıkarma | `CM_Request_Device_Eject`, Windows'un kendi "güvenle kaldır" işleminin aynısı |
| Engelleyeni bulma | Windows olay günlüğü, Kernel-PnP olay 225 |

Takılabilecek tanıtıcılar (ör. senkron borular) ayrı bir iş parçacığında zaman aşımıyla sorgulanır; tarama donmaz.

Belleğe eşlenmiş dosyalar (önizleme, küçük resim, yüklü DLL) da taranır; bunlar tanıtıcı olmadan da diski tutabilir. İçine bakılamayan korumalı süreçler (ör. Defender) çıkarma başarısız olursa ayrıca listelenir.

Hata günlüğü: `%LOCALAPPDATA%\DiskCikar\hata.log`

### Tanı modu

Bir disk bir türlü çıkmıyorsa, diski tutan her şeyi bir metin dosyasına yazdırabilirsin (diski çıkarmaz). Tam sonuç için yönetici olarak çalıştır:

```powershell
& "C:\Program Files\DiskCikar\DiskCikar.exe" --tani F,H "$env:USERPROFILE\Desktop\disk-tani.txt"
```

## İpucu: yazma önbelleği

Harici diskte yüksek yazma hızı için Aygıt Yöneticisi → disk → **İlkeler** → **Daha iyi performans** seçeneğini açabilirsin. Bu ayar açıkken diski çıkarmadan önce mutlaka güvenle kaldırmak gerekir. Disk Çıkar bunun için var.

---

## English summary

**Disk Çıkar** ("Disk Eject") is a small Windows utility that shows a floating eject button at the top of the screen whenever an ejectable disk (USB / Thunderbolt / external NVMe) is connected. Clicking it finds which processes hold files on that disk (via a system-wide handle scan), lets you close them (gracefully first, forced only with confirmation; Explorer folder windows and single-service Windows services are handled specially), ejects the device with `CM_Request_Device_Eject`, and tells you when it is safe to unplug. If Windows still vetoes the eject, the blocking process is read from the Kernel-PnP event log (event 225).

Build with `build.ps1` (uses the C# compiler bundled with .NET Framework 4.x, no SDK needed), install with `kur.ps1` (copies to Program Files and registers an elevated at-logon scheduled task), uninstall with `kaldir.ps1`. The UI is in Turkish.

## Lisans

[MIT](LICENSE)
