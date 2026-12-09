# DR Bypass

Discord ve Roblox için sürücüsüz erişim aracı. Tek `.exe`, yönetici izni gerekmez, **WinDivert kullanmaz**.

Sadece Discord ve Roblox'a dokunur: uygulamalar ve tarayıcıda `discord.com` / `roblox.com`. FiveM, Valorant, diğer oyunlar, diğer siteler ve ödeme sayfaları hiç etkilenmez.

## Neden gerekli?

Türk Telekom ve diğer ISS'ler iki katmanlı engel uyguluyor:

1. **DNS ele geçirme:** 53. port yakalanıyor. DNS'i `1.1.1.1` yapsan bile `discord.com` engel sayfası IP'sine (`195.175.254.2`) çözülüyor.
2. **SNI filtresi (DPI):** Doğru IP'ye bağlansan bile TLS el sıkışmasındaki alan adı görülüp bağlantı RST ile kesiliyor.

Bu yüzden yalnızca DNS değiştirmek yetmiyor.

## Nasıl çalışır?

- `127.0.0.1:18890` üzerinde küçük bir yerel proxy açar.
- Alan adlarını **DNS-over-HTTPS** ile çözer (Cloudflare ve Google, doğrudan IP üzerinden).
- Discord/Roblox alan adlarında TLS ClientHello kaydını SNI'nin ortasından **iki TLS kaydına böler**. Bu geçerli bir TLS'tir, ama DPI alan adını göremez.
- **Discord** `--proxy-server` bayrağı ile, **Roblox** ise `HTTPS_PROXY` ortam değişkeni ile bu proxy'ye yönlendirilir. Bu ayar sadece o süreçlere verilir; sistem proxy'si, DNS veya hosts dosyası değişmez.
- Discord veya Roblox başka bir yoldan bypass olmadan açılırsa (görev çubuğu, Windows açılışı, güncelleme sonrası yeniden başlama, `roblox://` bağlantısı), izleyici bunu yakalar ve aynı argümanlarla bypass açık şekilde yeniden başlatır.
- **Tarayıcı:** Windows'un "kurulum betiği" (PAC) ayarı `http://127.0.0.1:18890/proxy.pac` yapılır. Betik sadece Discord/Roblox alan adlarını proxy'ye, geri kalan her şeyi `DIRECT` gönderir. Chrome, Edge, Opera, Brave ve Firefox (varsayılan "sistem proxy ayarlarını kullan") bunu kullanır. Program kapanınca önceki ayar geri yüklenir; program çökse bile PAC'e ulaşamayan tarayıcı doğrudan bağlanır.
- Listede olmayan bir alan adı ilk denemede RST alırsa, bölme ile otomatik tekrar denenir ve öğrenilir. Diğer alan adları (Stripe, banka 3DS vb.) olduğu gibi geçer.

Roblox sürecine enjeksiyon, bellek okuma veya hook yapılmaz. Hyperion/ban riski oluşturacak bir şey yoktur.

## Kurulum

1. [Releases](../../releases) sayfasından `DRBypass.exe` indir.
2. Sabit bir klasöre koy (örnek: `%LOCALAPPDATA%\Programs\DRBypass\`).
3. Çift tıkla. Sağ alttaki tepside yeşil **DR** simgesi çıkar.
4. İlk çalıştırmada **Windows açılışında başlat** otomatik açılır. Görev Zamanlayıcı'ya "oturum açılınca" görevi (`DRBypass`) ve yedek olarak Run kaydı eklenir. Windows bazen Run kayıtlarını sessizce atladığı için asıl yol görevdir.

Sonrasında Discord ve Roblox'u her zamanki gibi aç. Program devreye kendisi girer.

GooDpi, GoodbyeDPI veya zapret varsa kapat ve başlangıçtan kaldır. Hepsi birlikte çalışırsa trafiği iki kez bozabilirler.

## Tepsi menüsü

| Menü | İşlev |
|---|---|
| Discord'u aç / Roblox'u aç | Uygulamayı bypass ile başlatır |
| Tarayıcıda da etkin | Tarayıcıda discord.com / roblox.com erişimini açar/kapatır |
| Windows açılışında başlat | Açılışta otomatik çalışmayı açar/kapatır |
| Log dosyasını aç | `%LOCALAPPDATA%\DRBypass\log.txt` |
| Kaldır (ayarları geri al) | Otomatik başlatmayı kapatır, tarayıcı proxy ayarını ve `roblox://` bağlantılarını eski haline getirir |
| Çıkış | Programı kapatır (açık Discord/Roblox'un bağlantısı kopar) |

## Kaldırma

Tepsiden **Kaldır (ayarları geri al)** seç, sonra exe'yi sil. Program sadece şunlara dokunur (hepsi `HKCU`, yönetici gerekmez):

- `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\DRBypass`
- Görev Zamanlayıcı → `DRBypass` (sadece bu kullanıcı, yönetici yetkisi yok)
- `HKCU\Software\Classes\roblox-player` ve `HKCU\Software\Classes\roblox` komutları
- Windows internet seçenekleri → "Kurulum betiği kullan" (sadece program açıkken)
- `HKCU\Software\DRBypass` (tarayıcı ayarı)

Komut satırından kapatmak için: `DRBypass.exe --quit`

## Sınırlar

- Firefox'ta proxy ayarı "Sistem proxy ayarlarını kullan" dışında bir şeye çevrildiyse tarayıcı desteği Firefox'ta çalışmaz.
- Discord Stable desteklenir (PTB/Canary değil). Microsoft Store Roblox sürümü desteklenmez, roblox.com'dan kurulan sürüm gerekir.
- Ses, yayın ve oyun verisi (UDP) proxy'den geçmez, doğrudan gider. ISS bunları şu an engellemiyor.

## Derleme

.NET SDK (8 veya üstü) yeterli. Hedef .NET Framework 4.8 olduğu için çıkan exe her Windows 10/11'de ek kurulum olmadan çalışır.

```powershell
dotnet build DRBypass.csproj -c Release -o out
```

Çıktı: `out\DRBypass.exe`. GitHub Actions her `v*` etiketinde exe'yi derleyip Release'e ekler.

## Lisans

MIT
