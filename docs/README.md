# Belgeler

Projeyi ilk kez açıyorsan sıra şöyle: [ana README](../README.md) ürünü ve ilk isteği gösterir, [kullanım kılavuzu](./kilavuz/kullanim.md) siteyi ve API'yi kullandırır, [mimari kılavuzu](./kilavuz/mimari.md) sistemi anlatır, [kilavuz/](./kilavuz/README.md) kodun içini gösterir.

## Sistem nasıl çalışır?

| Belge | İçerik |
|-------|--------|
| [kilavuz/kullanim.md](./kilavuz/kullanim.md) | Siteyi, bilim API'sini ve ticaret demosunu adım adım kullanmak |
| [kilavuz/mimari.md](./kilavuz/mimari.md) | Parçalar, istek ve sipariş yolu, veri sahipliği, kesintide ne olur |
| [kilavuz/teknoloji.md](./kilavuz/teknoloji.md) | Kullanılan araçlar, gerekçeleri, bilerek kullanılmayanlar, sürüm yükseltme |
| [SERVIS-KILAVUZU.md](./SERVIS-KILAVUZU.md) | Hangi servis ne işe yarar, hangisini açmalıyım |
| [kilavuz/](./kilavuz/README.md) | Her servisin uçları, mesajları, ayarları, tasarım ilkeleri ve dosya dosya kod haritası; uygulamada `/kilavuz` |
| [index.html](./index.html) | Mimari ve sipariş akışının tek sayfalık, senaryolu anlatımı (tarayıcıda aç) |
| [adr/](#mimari-kararlar) | Neden böyle yapıldı: karar kayıtları |
| [memory-bank/](./memory-bank/README.md) | Güncel durumun kısa özeti: ürün, mimari, son işler, kararlar, riskler, tasarım sistemi |
| [WORKSPACE.md](./WORKSPACE.md) | Repo klasörleri ve kısayol komutları |

## API

| Belge | İçerik |
|-------|--------|
| [kilavuz/science.md](./kilavuz/science.md) | Bilim API'si (v2): uçlar, parametreler, hatalar |
| [../deploy/scientific-catalog.md](../deploy/scientific-catalog.md) | Bilimsel verinin kaynakları ve yenilenmesi |
| [API-CHANGELOG.md](./API-CHANGELOG.md) | API değişiklik günlüğü |
| [API-TERMS.md](./API-TERMS.md) | Kullanım şartları ve hız sınırları |
| [ELEMENT-MEDIA-INVENTORY.md](./ELEMENT-MEDIA-INVENTORY.md) | Element fotoğraf envanteri |

## Çalıştırma, test, yayın

| Belge | İçerik |
|-------|--------|
| [YEREL-CALISTIRMA.md](./YEREL-CALISTIRMA.md) | Tam platformu yerelde açmak ve sorun giderme |
| [../docker/README.md](../docker/README.md) | Env dosyaları, portlar, veritabanı kurulumu |
| [../deploy/README.md](../deploy/README.md) | Script'ler |
| [../CONTRIBUTING.md](../CONTRIBUTING.md) | Commit dili ve komut listesi |
| [CI-GITHUB.md](./CI-GITHUB.md) | GitHub Actions PR kapısı |
| [CI-JENKINS.md](./CI-JENKINS.md) | Jenkins hattı (isteğe bağlı) |
| [LOCAL-VERIFICATION.md](./LOCAL-VERIFICATION.md) | Hangi değişiklikte hangi test çalışır, yedek provası, e-posta kararı |
| [PUBLIC-HOST.md](./PUBLIC-HOST.md) | Alan adı, TLS ve public kurulum |
| [DEPLOY-CHECKLIST.md](./DEPLOY-CHECKLIST.md) | Yayın öncesi kontrol ve bir kerelik adımlar |

Yayın ayarları tek tek: [PROD-ENV](./ops/PROD-ENV.md) · [DNS-TLS](./ops/DNS-TLS.md) · [INTERNAL-API-KEY](./ops/INTERNAL-API-KEY.md) · [TURNSTILE](./ops/TURNSTILE.md) · [SMTP](./ops/SMTP.md) · [SECRET-SCAN](./ops/SECRET-SCAN.md)

Olay müdahalesi: [AUTH-XSS](./runbooks/AUTH-XSS.md) · [AUTH-COOKIE-BACKLOG](./runbooks/AUTH-COOKIE-BACKLOG.md) · [RABBITMQ-4](./runbooks/RABBITMQ-4.md)

## Ürün

| Belge | İçerik |
|-------|--------|
| [LOCAL-PRESENTATION.md](./LOCAL-PRESENTATION.md) | Üç dakikalık sunum |
| [PRODUCT-SCENARIOS.md](./PRODUCT-SCENARIOS.md) | Sunumda yapılabilen işler ve sınırları |
| [PRODUCT-ROADMAP.md](./PRODUCT-ROADMAP.md) | Ürün kararı ve sıradaki işler |
| [PRODUCT-DELIVERY.md](./PRODUCT-DELIVERY.md) | Teslim kaydı |
| [WHAT-WAS-DONE.md](./WHAT-WAS-DONE.md) | İş paketlerinin tarihli anlatımı, en yenisi üstte |

## Mimari kararlar

| ADR | Karar |
|-----|-------|
| [0001](./adr/0001-observability-metrics.md) | Prometheus, `/metrics` ve izleme yığını yok |
| [0002](./adr/0002-java-wallet-inventory.md) | wallet ve inventory Java'da kalır |
| [0003](./adr/0003-service-layering-outbox-tdd.md) | Servis katmanları, outbox ve önce test |
| [0004](./adr/0004-stock-single-source.md) | Stoğun tek sahibi inventory; katalog kopya gösterir |
| [0005](./adr/0005-price-events-stream-and-webhooks.md) | Fiyatlar tek olayla çıkar; canlı akış ve webhook "olursa olur" teslimdir |
| [0006](./adr/0006-account-deletion-reaches-every-service.md) | Silinen hesap iki kez duyurulur, her servis kendi satırlarını siler |
| [0007](./adr/0007-api-key-cache-with-revoked-mark.md) | Gateway doğrulanmış anahtarı 30 saniye hatırlar, iptal hemen işaretlenir |
| [0008](./adr/0008-order-cancellation-is-a-failed-order.md) | İptal edilen sipariş, başarısız sipariştir |
| [0009](./adr/0009-web-session-in-httponly-cookies.md) | Web oturumu iki httpOnly çerezdedir |
| [0010](./adr/0010-science-service-owns-v2.md) | v2'nin tek sahibi science-service |
| [0011](./adr/0011-engineering-standard.md) | DDD, TDD, SOLID ve ACID: hangi servis neye ihtiyaç duyar |

Ayrıca: [sadeleştirme yol haritası](./adr/SIMPLIFICATION-ROADMAP.md) · [nadiren dokunulan servisler](./adr/RARELY-TOUCHED.md)

## Belge güncellemek

Kod değişince ilgili `kilavuz/` sayfasını da güncelle; kalıba uymayan sayfayı `web-app/scripts/write-guide.mjs` satır numarasıyla reddeder. Her bilgi tek yerde durur, başka belgeler oraya bağlantı verir.

[← Ana README](../README.md)
