# Yerel doğrulama

Bir değişikliğin çalıştığını kendi makinende nasıl kanıtlarsın? Bu sayfa testleri tek tek anlatmaz; hangi durumda neyi çalıştıracağını söyler. Komutların tam listesi: [altyapi.md](kilavuz/altyapi.md). Uzak kontroller: [CI-GITHUB.md](CI-GITHUB.md).

## Hangi değişiklikte ne çalıştırılır?

| Durum | Komut | Gerekenler |
|---|---|---|
| Her değişiklikten önce ve sonra | `./deploy/scripts/test-all.ps1` | .NET 10 SDK, Node 22 |
| Veritabanına ya da mesaja dokundun | `./deploy/scripts/test-all.ps1 -Integration` | ayrıca Docker |
| Sayfaya dokundun | `./deploy/scripts/test-all.ps1 -Browser` | ayrıca Playwright Chromium |
| Servisler arası bir akışa dokundun | `./deploy/scripts/test-all.ps1 -Live` | açık platform (`present-platform.ps1`) |
| Java servisine dokundun | `mvn test` (`wallet-service/` ya da `inventory-service/` içinde) | JDK 21, Maven; depo testleri için Docker |
| Yedekten dönebildiğini görmek istiyorsun | `./deploy/scripts/test-all.ps1 -Recovery` | açık platform |

Anahtarlar birlikte verilebilir: `-Integration -Live -Browser -Recovery`. `./scripts/test.ps1` aynı kapının kısa yoludur (`-Recovery` dışında).

## Her grup neyi kanıtlar?

- **Anahtarsız koşu:** web lint, test ve derleme; sipariş servisinin tür denetimi ve testleri; bütün .NET projelerinin derlenmesi ve birim testleri; yayına giden npm bağımlılıklarının güvenlik taraması. Java testlerini çalıştırmaz.
- **`-Integration`:** `Element.Services.IntegrationTests` ve `Element.Compound.Tests`. Gerçek Postgres, Redis ve RabbitMQ konteynerleri açar, bitince siler.
- **`-Browser`:** `test:e2e` (atlas) ve `test:e2e:auth` (hesap sayfaları, taklit identity ile). Gereken sunucuları kendisi başlatır.
- **`-Live`:** çalışan sisteme karşı saga, bilim API'si, uçtan uca alışveriş, duman testi, platform kontrolü ve `test:e2e:live`. Geçici hesaplar açar ve sanal işlem yapar; gerçek ödeme ve e-posta yoktur.
- **`-Recovery`:** aşağıdaki yedek provası.

Docker yoksa bazı testler atlanır ve çıktı bunu söyler; atlanan test geçmiş sayılmaz. Bir işi "doğrulandı" diye yazarken çalıştırdığın komutu ve sonucunu yaz.

## Yedek ve geri yükleme provası

`node deploy/scripts/test-backup-restore.mjs` yedi uygulama veritabanının her birini `pg_dump` ile yedekler, geçici bir veritabanına geri yükler ve her tablonun satır sayısı ile içerik özetini karşılaştırır. Kaynak yalnız okunur. Geçici veritabanları ve dosyalar her durumda silinir. Sonuç: `artifacts/local/backup-restore-report.json`.

Bu prova şunları kanıtlamaz: şifreli dış yedek, belirli bir ana dönüş, başka makineye taşıma, identity'nin DataProtection anahtarları, RabbitMQ ve Redis verisi. Yedekler servis başınadır; hepsi tek bir ana ait değildir.

## Otomatik testlerin görmediği

Fiziksel telefon, Safari ve Firefox, gerçek e-posta teslimatı ve gerçek kullanıcılar. Türkçe açıklamalar bir öğretmen ya da kimyacı tarafından bütünüyle incelenmedi. Sıradaki işler: [PRODUCT-ROADMAP.md](PRODUCT-ROADMAP.md).

## Resend kararı

Yayın kararı: e-postasız beta. `SMTP_HOST` ve `SMTP_FROM` boş kalır, şifre kurtarma ve e-posta doğrulama kapalıdır. `GET /api/v1/auth/capabilities` bunu `passwordRecovery: false` ile bildirir, arayüz de kullanıcıya söyler.

Sağlayıcı tercihi Resend'dir. Açmak için ortam dosyasına (ör. `docker/.env.public.prod`) şunları yaz:

```bash
SMTP_HOST=smtp.resend.com
SMTP_PORT=587
SMTP_ENABLE_SSL=true
SMTP_USER=resend
SMTP_PASSWORD=<Resend_API_key>
SMTP_FROM=noreply@your-verified-domain
```

Doğrulanmış bir alan adı gerekir. [Resend'in SMTP belgesi](https://resend.com/docs/send-with-smtp) · [adım adım](ops/SMTP.md)
