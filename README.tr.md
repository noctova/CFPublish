<img src="brand/cfpublish.svg" width="72" alt="">

# CFPublish

[English](README.md) · **Türkçe**

Cloudflare Pages, statik Workers siteleri ve R2'yi Windows'tan yöneten masaüstü programı. Cloudflare'in resmî ürünü değildir.

- **Yayınla:** Seçilen klasörü tek düğmeyle, zip'lemeden seçilen Pages projesine ya da statik dosyalı Worker'a yükler. Her sitenin klasörü ayrı hatırlanır. Yalnızca yeni ve değişmiş dosyalar gönderilir.
- **Dosyalar:** Bilgisayar, R2 ve Site sekmelerinde klasör klasör gezinir. Masaüstü, İndirilenler, sürücüler ve site klasörleri için kısayollar, klasör içinde arama (Ctrl+F), sütuna göre sıralama ve sağ tık menüsü vardır. Bucket ve site aynı ekrandan seçilir. R2 dosyaları onay alınarak silinir.
- **R2'de URL kopyalama:** Dosyaya sağ tıklayıp **URL'yi kopyala** deyince herkese açık adresi kopyalanır: bucket'a bağlı özel alan adı, yoksa açıksa r2.dev adresi. Bucket herkese açık değilse program çalışmayan bir bağlantı kopyalamak yerine bunu söyler.
- **R2'de sürükle bırak:** Bilgisayar ve R2 yan yana iki panelde durur. Dosya ve klasörler iki yöne de sürüklenir; Windows Gezgini'nden R2'ye, R2'den Gezgin'e ya da masaüstüne de bırakılabilir. R2 içinde bir klasöre bırakmak taşır, Ctrl ile kopyalar. Var olan dosyaların üzerine sormadan yazılmaz.
- **Tarayıcı:** Yayındaki siteni programın içinde gösterir; Yayınla ekranındaki **Siteyi gör** ya da Tarayıcı ekranıyla açılır. Tarayıcı önbelleğini kullanmaz ve yayın bitince kendini yeniler. Alan adında ayrıca Cloudflare önbellek kuralı varsa Cloudflare bir süre eski kopyayı verebilir.
- **Ayarlar:** API anahtarı, hesap, R2 veri bölgesi ve dil. Program Windows'un dilini izler: Türkçe Windows'ta Türkçe, diğerlerinde İngilizce açılır. Ayarlar ekranının üstünden değiştirilebilir.

## Kurulum

1. [Son sürüm sayfasından](https://github.com/noctova/CFPublish/releases/latest) `CFPublish-Kurulum.exe` dosyasını indir.
2. Dosyayı açıp **Kur ve aç**'a bas.

Node.js, .NET, Wrangler ya da yönetici izni gerekmez. Windows 10/11, 64 bit. Program içi tarayıcı Microsoft'un WebView2 bileşenini kullanır; Windows 11'de hazır gelir, Windows 10 bilgisayarların çoğunda da vardır. Yoksa programın geri kalanı çalışır ve nereden indirileceği gösterilir. İstersen [kendin derleyebilirsin](#geliştirme).

Kurulum dosyası dijital olarak imzalı değildir, bu yüzden Windows "Windows kişisel bilgisayarınızı korudu" uyarısını gösterebilir. Dosyayı bu depodan indirdiysen **Ek bilgi**, ardından **Yine de çalıştır** ile açabilirsin. Dosyanın SHA-256 özeti sürüm notlarında yazar; PowerShell'de `Get-FileHash CFPublish-Kurulum.exe` ile karşılaştırabilirsin.

### İlk ayar

1. Cloudflare panelinde özel bir hesap API anahtarı (Account API Token) oluştur. İzinleri: **Account · Cloudflare Pages · Edit**, **Account · Workers Scripts · Edit** ve **Account · Workers R2 Storage · Edit**. Worker siten yoksa Workers Scripts iznini ekleme; bu izin hesaptaki bütün Worker'ları değiştirebilir.
2. CFPublish'te **Ayarlar**'ı aç, anahtarı ve Hesap Kimliği'ni (Account ID) gir, **Kaydet ve bağlan**'a bas.
3. **Yayınla** ekranında siteni ve klasörünü, **Dosyalar** ekranında bucket'ını seç.

Site ve bucket Cloudflare'de önceden oluşturulmuş olmalı.

## Güvenlik

- Anahtar `%APPDATA%\CFPublish\token.bin` dosyasında Windows veri korumasıyla (DPAPI) şifreli durur; başka bir Windows hesabıyla açılamaz.
- Program günlük (log) tutmaz. Cloudflare'e bağlanır; program içi tarayıcı ayrıca içinde açtığın sitelere bağlanır. Bu tarayıcı Microsoft'un WebView2 bileşenidir ve SmartScreen gibi işlevler için kendisi de Microsoft'a bağlanabilir.
- Program içi tarayıcı gizli modda çalışır, çerez ve geçmiş saklamaz. Gösterdiği sayfalar programa ve anahtara erişemez.
- `.env*`, `.git` ve `node_modules` yayına katılmaz.

## Sınırlar

- Yalnızca statik siteler. `functions` klasörü ya da `_worker.js` varsa yayın başlatılmaz.
- Kod içeren Worker'lara yayın yapılmaz. Statik Worker'ın ayarları, bağlamaları ve adresleri korunur; yeni sürümün ayarları canlı sürümle aynı çıkmazsa yayına alınmaz.
- R2'de taşıma, kopyalayıp asıl dosyayı silmektir. Kopya doğrulanmadan asıl dosya silinmez. Yaklaşık 5 GB'tan büyük dosyalar R2 içinde taşınamaz.
- Sitelere Cloudflare dosya başına en çok 25 MiB kabul eder.
- Cloudflare bir yayının dosyalarını listelemez. Site sekmesi, CFPublish'in kendi yayınlarında tuttuğu kaydı gösterir (`%APPDATA%\CFPublish\yayinlar`, son 50 yayın; yalnızca dosya adları ve boyutları).

## Geliştirme

.NET 10 SDK gerekir. `build.ps1` testleri çalıştırır ve `artifacts/CFPublish-Kurulum.exe` dosyasını üretir.

`tools/FakeCloudflare`, gerçek hesaba dokunmadan denemek için yerel bir sahte sunucudur. Debug derlemesini `CFPUBLISH_FAKE=http://localhost:8799` ve `CFPUBLISH_DATA=<boş klasör>` ortam değişkenleriyle aç.

Arayüz metinleri Türkçe ve İngilizce yan yana yazılır: kodda `T("Türkçesi", "English")`, XAML'de `{app:T 'Türkçesi', 'English'}`.

Logo: `brand/cfpublish.svg`. Simge dosyaları `tools/make-icon.ps1` ile üretilir.

## Lisans

[MIT](LICENSE). Başkalarına ait bileşenler: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
