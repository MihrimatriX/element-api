# ElementAPI sistem kılavuzu

> Kılavuzun giriş sayfası. Ürünün parçalarını, bunların birbiriyle nasıl konuştuğunu ve her dosyadaki fonksiyonların ne yaptığını anlatır.

| Özellik | Değer |
|---|---|
| Ürün | Türkçe kimya atlası: 118 element, 214 bileşik, laboratuvar, öğrenme rotaları, defter ve açık bilim API'si (v2) |
| Arayüz | `web-app`: React 19, TypeScript, Vite, Tailwind 4 |
| Servisler | .NET 10 (gateway, identity, catalog, compound, shipment, notification, science), Node.js 22 (order), Java 21 + Spring Boot (wallet, inventory) |
| Veri | PostgreSQL 16 (servis başına ayrı veritabanı), Redis 7 (gateway kotası, doğrulanmış API anahtarı kaydı ve kapanan oturum işaretleri), depoda tutulan bilimsel JSON dosyaları (`science-service/Data`) |
| Mesajlaşma | RabbitMQ 4.4, MassTransit JSON zarfı; sipariş saga'sı, fiyat ve satış olayları |

## Ürün nedir?

ElementAPI, elementleri ve bileşikleri anlatan Türkçe bir kimya atlasıdır. Kullanıcı periyodik tabloda bir element bulur ve kaynaklı bilimsel kaydını inceler. Laboratuvarda elementleri birleştirip bileşik keşfeder, öğrenme rotalarını tamamlar ve ilerlemesini defterinde tutar. Aynı veriler herkese açık bilim API'sinden (`/api/v2`) de okunabilir; API kayıt ve listelerin yanında arama, karşılaştırma, istatistik, molar kütle ve denklem denkleştirme sunar; anahtar istemez.

Tam platformda bunlara ek olarak ayrı bir sanal ticaret demosu çalışır: piyasa, mağaza, cüzdan, sipariş ve kargo. Para birimi KREDI'dir; gerçek ödeme, gerçek para ve fiziksel teslimat yoktur. Hesaplar kapalı derlemede (`VITE_ACCOUNTS_ENABLED=false`, bağımsız atlas) bu bölüm hiç görünmez.

Bilimsel veri çalışma anında internetten çekilmez. `deploy/scripts/refresh-*.mjs` script'leri veriyi PubChem, RSC, NIST, Wikimedia Commons ve açık lisanslı derlemelerden bir kez indirip `science-service/Data` altına JSON olarak yazar; servis yalnız bu dosyaları okur. Kaynakların listesi `/data` sayfasındadır.

## Nereden başlamalı?

| Sorun | Sayfa |
|---|---|
| Bunu nasıl kullanırım, ilk isteği nasıl atarım? | [Kullanım kılavuzu](kullanim.md) |
| Parçalar nasıl konuşur, sipariş nasıl ilerler, biri kapanırsa ne olur? | [Mimari kılavuzu](mimari.md) |
| Hangi araçlar kullanılıyor, neden, neler bilerek yok? | [Teknoloji kılavuzu](teknoloji.md) |
| Bir servisin içinde hangi dosya ne yapar? | Aşağıdaki [servis sayfaları](README.md#bölümler) |

## Yerelde çalıştırma

Tam platform Docker ile tek komutla açılır. Script `docker/.env` yoksa örnekten oluşturur, imajları derler ve adresleri yazdırır. `stop-local.ps1` verileri silmeden durdurur.

```powershell
./deploy/scripts/present-platform.ps1            # derle ve başlat
./deploy/scripts/present-platform.ps1 -NoBuild   # hazır imajlarla başlat
./deploy/scripts/present-local.ps1               # yalnız bağımsız atlas (5080)
./deploy/scripts/stop-local.ps1                  # durdur, veriler kalır
npm --prefix web-app run dev -- --host localhost --port 5173 --strictPort
```

Son satır, platform açıkken yalnız arayüz üzerinde çalışmak içindir: Vite çalışan gateway'e bağlanır, değişiklikler sayfayı yeniden yüklemeden görünür.

| Bileşen | Adres | Not |
|---|---|---|
| web-app | http://localhost:6241 | `WEB_HOST_PORT` ile değişir |
| Vite geliştirme sunucusu | http://localhost:5173 | `npm run dev`; gateway'i kullanır |
| gateway | http://localhost:5000 | API'nin tek kapısı |
| identity · catalog · order | 127.0.0.1:5001 · 5002 · 5003 | Yalnız bu makineden |
| shipment · wallet · notification | 127.0.0.1:5004 · 5005 · 5006 | Yalnız bu makineden |
| compound · inventory · science | 127.0.0.1:5007 · 5008 · 5009 | Yalnız bu makineden |
| Bağımsız atlas | http://127.0.0.1:5080 | `present-local.ps1` |
| PostgreSQL | 127.0.0.1:5432 | `POSTGRES_HOST_PORT` ile değişir |
| Redis | 127.0.0.1:6380 | gateway ve identity kullanır |
| RabbitMQ | 127.0.0.1:5672 · 15672 | 15672 yönetim arayüzü |
| Public Dev · Test · Prod | http://localhost:8080 · 8081 · 8082 | `present-public.ps1`, Caddy arkasında |

## Test etme

| Komut | Ne yapar |
|---|---|
| `./scripts/test.ps1` | Tam kalite kapısı (`deploy/scripts/test-all.ps1`): web lint, test ve derleme; sipariş servisi derleme, kontrol ve testleri; .NET derleme ve birim testleri; npm denetimleri. `-Integration`, `-Live`, `-Browser` eklenebilir. |
| `./scripts/lint.ps1` | Web ESLint ve sipariş servisi TypeScript derlemesi. |
| `npm --prefix web-app test` | Arayüzün birim testleri (Node test koşucusu); bu kılavuzun ayrıştırıcısı da burada sınanır. |
| `npm --prefix web-app run test:e2e` | Playwright, `web-app/e2e`: atlas, kayıt sayfaları, laboratuvar, defter yolu, kılavuz ve hesaplar kapalıyken sayfalar; masaüstü ve telefon. Bilim servisini (5080) ve Vite'ı (5173) kendisi başlatır. Jenkins yalnız bunu çalıştırır; `-Browser` ile de çalışır. |
| `npm --prefix web-app run test:e2e:auth` | Playwright, `web-app/e2e-auth`: kayıt, giriş ve çıkış; kimlik servisi tarayıcı içinde taklit edilir, arka uç gerekmez. Vite'ı 5174'te hesaplar açık başlatır. `-Browser` ile çalışır. |
| `npm --prefix web-app run test:e2e:live` | Playwright, `web-app/e2e-live`: çalışan sistemde tek alışveriş yolculuğu (kayıt, 10.000 KREDI, satın alma, saga "Teslim", geri satış). `WEB_BASE` varsayılanı http://localhost:6241. `-Live` ile çalışır. |
| `npm --prefix order-service test` | Sipariş servisinin testleri. Postgres isteyenler Docker ya da `DATABASE_URL` yoksa atlanır. |
| `./deploy/scripts/test-unit.ps1` | Docker gerektirmeyen .NET birim testleri. |
| `dotnet test deploy/tests/Element.Science.Tests` | Bilim API'sinin testleri; Docker gerekmez. |
| `dotnet test deploy/tests/Element.Services.IntegrationTests --filter "Category=Integration"` | Gerçek Postgres, Redis ve RabbitMQ konteynerleriyle entegrasyon testleri. Docker ve derlenmiş order-service (`npm --prefix order-service run build`) gerekir. `-Integration` bunu ve `Element.Compound.Tests` içindeki Postgres testlerini çalıştırır. |
| `docker run --rm -v "${PWD}:/build" -v element-m2:/root/.m2 -w /build maven:3.9-eclipse-temurin-21 mvn -q -B test` | wallet-service ve inventory-service'in Docker gerektirmeyen Java testleri, Maven kurulu değilse. Servis klasöründe çalıştırılır; Postgres testleri için gereken ek ayar servis sayfasındadır. |
| `./deploy/scripts/test-saga.ps1` | Sipariş saga'sının regresyon kontrolü (`order-service/src/saga.integration.check.ts`), `docker/.env` içindeki yerel Postgres'e karşı. `-Live` ile çalışır. |
| `./deploy/scripts/test-smoke.ps1` | Çalışan sisteme hızlı duman testi: katalog, yetki, satın alma, satış. `-Live` ile çalışır. |
| `node deploy/scripts/test-e2e.mjs` | Uçtan uca regresyon: idempotent sipariş, saga, holdings, eşzamanlı satış. `-Live` ile çalışır. |
| `node deploy/scripts/test-scientific-api.mjs` | Çalışan bilim API'sinin (v2) sözleşme kontrolü; adresi `SCIENCE_API_BASE` seçer, varsayılan gateway'dir (5000). `-Live` ile çalışır. |
| `node deploy/scripts/test-platform.mjs` | Çalışan platform: her servis portunun health/info yanıtı, derlenmiş arayüzün rotaları ve dosyaları, gateway üzerinden üç rota (bilim API'si, fiyat, stok). `-Live` ile çalışır. |
| `node deploy/scripts/test-backup-restore.mjs` | PostgreSQL yedek ve geri yükleme provası; uygulama veritabanlarına dokunmaz. `-Recovery` ile çalışır. |
| `node deploy/scripts/test-db-roles.mjs` | Her servis rolünün yalnız kendi veritabanına girebildiğini sınar (yerel yığın açıkken). |

Her servisin kendi testleri ve nasıl çalıştırıldığı o servisin sayfasındaki "Testler" bölümündedir.

## Bölümler

| Bölüm | Ne işe yarar |
|---|---|
| [API kapısı (gateway)](gateway.md) | Her HTTP isteğini karşılar, hız sınırı uygular, API anahtarını doğrular ve isteği doğru servise yönlendirir. |
| [Ortak kütüphane (shared-lib)](shared-lib.md) | .NET servislerinin paylaştığı olay sözleşmeleri, loglama ve sağlık uçları. |
| [Bilim servisi (science-service)](science.md) | Açık v2 API'nin tamamı: element ve bileşik kayıtları, arama, karşılaştırma, istatistik ve kimya hesapları. Tek başına çalışınca atlas sayfasını da sunar. |
| [Katalog servisi (catalog-service)](catalog.md) | 118 elementin sanal KREDI fiyatı, canlı fiyat akışı, piyasa tahtası, kategoriler ve istatistikler. |
| [Bileşik servisi (compound-service)](compound.md) | Mağazadaki bileşik, allotrop ve preparat ürünleri ve fiyat çarpanları. |
| [Kimlik servisi (identity-service)](identity.md) | Hesaplar, oturumlar, API anahtarları, webhook kayıtları ve öğrenme ilerlemesi. |
| [Sipariş servisi (order-service)](order.md) | Alış emrini fiyatlar, kaydeder ve stok, ödeme ve kargo adımlarından oluşan saga'yı yönetir. |
| [Cüzdan servisi (wallet-service)](wallet.md) | KREDI bakiyesi, hareket defteri, holdings, ödeme, iade ve masaya geri satış. |
| [Stok servisi (inventory-service)](inventory.md) | Element başına gram stoğu; sipariş için ayırır, bırakır ve kesinleştirir. |
| [Kargo servisi (shipment-service)](shipment.md) | Ödenen siparişe sahte kargo kaydı açar ve takip numarası üretir. |
| [Bildirim servisi (notification-service)](notification.md) | Sipariş durumu veya fiyatlar değişince müşterinin adreslerine imzalı webhook gönderir. |
| [Altyapı ve operasyon](altyapi.md) | Docker Compose, script'ler, Caddy, Jenkins, entegrasyon testleri ve veri yenileme. |
| [Arayüz (web-app)](web-app.md) | Tarayıcıda çalışan React uygulaması: atlas, laboratuvar, defter, geliştirici sayfaları ve KREDI demosu. |

Kodun neden böyle kurulduğunu [mimari karar kayıtları](../adr/) anlatır; ortak kurallar [ADR 0011](../adr/0011-engineering-standard.md) içindedir.

## Bu kılavuzu güncellemek

Kılavuz bu klasördeki Markdown dosyalarından oluşur ve uygulamada `/kilavuz` adresinde okunur. `web-app/scripts/write-guide.mjs` dosyaları `web-app/src/data/guide.json` dosyasına çevirir; `npm run dev`, `npm run build` ve `npm test` bunu kendiliğinden çalıştırır.

Kullanım, mimari ve teknoloji sayfaları özet, özellik tablosu ve `##` bölümlerinden oluşur; `###` yalnız kod haritasındaki dosyalar içindir. Her servis sayfası ise aynı kalıbı izler; kalıba uymayan dosyada script satır numarasıyla hata verir:

- `# Başlık (klasör-adı)` ve hemen altında `>` ile başlayan tek cümlelik özet.
- `| Özellik | Değer |` tablosu: Teknoloji, Port, Klasör, Veri, Mesajlaşma.
- `##` bölümleri: Ne işe yarar?, Uç noktalar, Mesajlar, Kod haritası, Yapılandırma, Tasarım ilkeleri, Testler.
- Kod haritasında her dosya için `###` ile ters tırnak içinde dosya yolu, bir satırlık amaç ve `| Fonksiyon | Ne yapar |` tablosu.

Tablo hücresinde düz çizgi karakteri gerekiyorsa `\|` yazılır. Başka bir kılavuz sayfasına bağlantı `[metin](order.md)` biçimindedir; henüz yazılmamış sayfaya verilen bağlantı uygulamada düz metin olarak görünür.
