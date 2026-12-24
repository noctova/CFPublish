<img src="brand/cfpublish.svg" width="72" alt="">

# CFPublish

Cloudflare Pages ve R2'yi Windows'tan yöneten masaüstü programı. Cloudflare'in resmî ürünü değildir.

- **Yayınla:** Seçilen klasörü tek düğmeyle, zip'lemeden Pages'e yükler. Yalnızca yeni ve değişmiş dosyalar gönderilir.
- **Dosyalar:** Bilgisayar, R2 ve Pages sekmelerinde klasör klasör gezinir (geri, ileri, üst klasör, adres yolu). R2 dosyalarını sürükle bırakla yükler, onay alarak siler.
- **Ayarlar:** API anahtarı, hesap, klasör, proje ve bucket bilgileri.

## Kurulum

`CFPublish-Kurulum.exe` dosyasını açıp **Kur ve aç**'a bas. Hazır dosyan yoksa [kendin derleyebilirsin](#geliştirme). Node.js, .NET, Wrangler ya da yönetici izni gerekmez. Windows 10/11, 64 bit.

### İlk ayar

1. Cloudflare panelinde özel bir hesap API anahtarı (Account API Token) oluştur. İzinleri: **Account · Cloudflare Pages · Edit** ve **Account · Workers R2 Storage · Edit**.
2. CFPublish'te **Ayarlar**'ı aç, anahtarı ve Hesap Kimliği'ni (Account ID) gir, **Bağlan ve listeleri getir**'e bas.
3. Sitenin klasörünü, Pages projesini ve R2 bucket'ını seçip kaydet.

Pages projesi ve bucket Cloudflare'de önceden oluşturulmuş olmalı.

## Güvenlik

- Anahtar `%APPDATA%\CFPublish\token.bin` dosyasında Windows veri korumasıyla (DPAPI) şifreli durur; başka bir Windows hesabıyla açılamaz.
- Program günlük (log) tutmaz ve Cloudflare dışında hiçbir yere bağlanmaz.
- `.env*`, `.git` ve `node_modules` yayına katılmaz.

## Sınırlar

- Yalnızca statik siteler. `functions` klasörü ya da `_worker.js` varsa yayın başlatılmaz.
- Pages dosya başına en çok 25 MiB kabul eder.
- Cloudflare bir yayının dosyalarını listelemez. Pages sekmesi, CFPublish'in kendi yayınlarında tuttuğu kaydı gösterir (`%APPDATA%\CFPublish\yayinlar`, son 50 yayın; yalnızca dosya adları ve boyutları).

## Geliştirme

.NET 10 SDK gerekir. `build.ps1` testleri çalıştırır ve `artifacts/CFPublish-Kurulum.exe` dosyasını üretir.

`tools/FakeCloudflare`, gerçek hesaba dokunmadan denemek için yerel bir sahte sunucudur. Debug derlemesini `CFPUBLISH_FAKE=http://localhost:8799` ve `CFPUBLISH_DATA=<boş klasör>` ortam değişkenleriyle aç.

Logo: `brand/cfpublish.svg`. Simge dosyaları `tools/make-icon.ps1` ile üretilir.

## Lisans

[MIT](LICENSE)
