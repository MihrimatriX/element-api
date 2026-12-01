# ElementAPI sistem kılavuzu

> Kılavuzun giriş sayfası. Ürünün parçalarını, bunların birbiriyle nasıl konuştuğunu ve her dosyadaki fonksiyonların ne yaptığını anlatır.

| Özellik | Değer |
|---|---|
| Ürün | Türkçe kimya atlası: 118 element, 214 bileşik, laboratuvar, öğrenme rotaları, defter ve açık bilim API'si (v2) |
| Arayüz | `web-app`: React 19, TypeScript, Vite, Tailwind 4 |
| Servisler | .NET 10 (gateway, identity, catalog, compound, shipment, notification, science), Node.js 22 (order), Java 21 + Spring Boot (wallet, inventory) |
| Veri | PostgreSQL 16 (servis başına ayrı veritabanı), Redis 7 (gateway kotası, doğrulanmış API anahtarı kaydı ve kapanan oturum işaretleri), depoda tutulan bilimsel JSON snapshot'ları |
| Mesajlaşma | RabbitMQ 4.4, MassTransit JSON zarfı; sipariş saga'sı, fiyat ve satış olayları |

## Ürün nedir?

ElementAPI, elementleri ve bileşikleri anlatan Türkçe bir kimya atlasıdır. Kullanıcı periyodik tabloda bir element bulur ve kaynaklı bilimsel kaydını inceler. Laboratuvarda elementleri birleştirip bileşik keşfeder, öğrenme rotalarını tamamlar ve ilerlemesini defterinde tutar. Aynı veriler herkese açık bilim API'sinden (`/api/v2`) de okunabilir; API alan seçimi, sayfalama ve ETag destekler.

Tam platformda bunlara ek olarak ayrı bir sanal ticaret demosu çalışır: piyasa, mağaza, cüzdan, sipariş ve kargo. Para birimi KREDI'dir; gerçek ödeme, gerçek para ve fiziksel teslimat yoktur. Hesaplar kapalı derlemede (`VITE_ACCOUNTS_ENABLED=false`, bağımsız atlas) bu bölüm hiç görünmez.

Bilimsel veri çalışma anında internetten çekilmez. `deploy/scripts/refresh-*.mjs` script'leri PubChem, RSC, NIST ve Wikimedia Commons'tan veriyi bir kez indirip depoya JSON olarak yazar; servisler yalnız bu dosyaları okur.

## Mimari

Tarayıcı sayfayı web-app'ten alır, bütün API isteklerini ise tek kapıdan, gateway'den yapar. Gateway isteğin yoluna bakıp doğru servise iletir; başka siteden gelen değişiklik isteklerini durdurur, korumalı rotalarda API anahtarını identity'ye sorar (cevabı Redis'te 30 saniye hatırlar; identity iptal edilen anahtarı orada işaretler) ya da web oturumunun httpOnly erişim çerezini identity ile paylaştığı sırla kendisi doğrular (ADR 0009) ve arka servise kullanıcı kimliğini (`X-User-Id`) ve iç servis anahtarını (`INTERNAL_API_KEY`) ekler. Servisler birbirine yalnız bu iç anahtarla ulaşır.

```mermaid
flowchart LR
  client["Tarayıcı veya API istemcisi"]
  web["web-app · 6241"]
  gateway["gateway · 5000"]
  redis[("Redis")]
  rabbit{{"RabbitMQ"}}
  postgres[("PostgreSQL")]

  client -->|sayfa| web
  client -->|"/api/v1 · /api/v2"| gateway
  gateway -.->|anahtar kotası ve kaydı| redis
  identity -.->|iptal işareti| redis
  gateway --> identity["identity · 5001"]
  gateway --> catalog["catalog · 5002"]
  gateway --> compound["compound · 5007"]
  gateway --> order["order · 5003"]
  gateway --> wallet["wallet · 5005"]
  gateway --> inventory["inventory · 5008"]
  gateway --> shipment["shipment · 5004"]
  order <-->|saga olayları| rabbit
  rabbit <--> inventory
  rabbit <--> wallet
  rabbit <--> shipment
  rabbit <--> catalog
  rabbit --> notification["notification · 5006"]
  identity -->|hesap silme duyurusu| rabbit
  identity & catalog & compound & order & wallet & inventory & shipment --> postgres
```

Her servisin kendi veritabanı vardır ve başka bir servisin tablosuna dokunmaz. Servisler arası iş akışı RabbitMQ olaylarıyla yürür: olayı yayınlayan servis onu önce kendi veritabanına yazar (outbox), dinleyen servis aynı mesajı ikinci kez işlemez (`processed_messages`). Redis yalnız gateway'de kullanılır: API anahtarı ve oturumlu hesap başına saniyelik kotayı sayar, doğrulanmış anahtarları hatırlar ve identity'nin yazdığı iptal ve oturum kapandı işaretlerini tutar.

Hesap silme de bir olaydır. identity-service hesabı silerken `UserDeletedEvent` yayınlar ve yaklaşık yarım saat sonra bir kez daha yayınlar; wallet cüzdanı ve defteri, shipment kargo kayıtlarını siler; order bitmemiş siparişleri durdurur ve bitmiş siparişleri siler. İkinci duyuru, silme anında süren bir siparişin sonradan yazdıklarını temizler (ayrıntı: [kimlik servisi](identity.md), [ADR 0006](../adr/0006-account-deletion-reaches-every-service.md), [ADR 0008](../adr/0008-order-cancellation-is-a-failed-order.md)).

Bağımsız atlas (`science-service`, 5080) bu yapının dışında kalır: tek bir süreç hem web sayfasını hem de salt okunur `/api/v2` yanıtlarını sunar; veritabanı, broker ve hesap yoktur.

## Sipariş saga'sı

Mağazada "satın al" düğmesi bir sipariş açar; siparişin geri kalanı servisler arasında olaylarla ilerler. order-service bu akışın yöneticisidir (orkestratör), parayı ve stoğu kendisi tutmaz.

1. Tarayıcı `POST /api/v1/orders` isteğini gateway'e yollar. Gateway API anahtarını doğrular, isteğe `X-User-Id` ve `INTERNAL_API_KEY` ekleyip order-service'e iletir.
2. order-service gövdeyi ve `Idempotency-Key` başlığını doğrular; catalog'dan anlık alış fiyatını, inventory'den satılabilir gramı, compound'dan bileşik çarpanını alır, 50.000 KREDI tavanını ve cüzdan bakiyesini kontrol eder.
3. Sipariş, saga satırı ve ilk olaylar tek bir veritabanı işleminde yazılır; istemci hemen 202 Accepted alır. Sipariş durumu: Submitted.
4. Outbox dağıtıcısı `OrderSubmittedEvent` yayınlar. inventory-service stoğu ayırır ve `StockReservedEvent` gönderir. Sipariş durumu: StockReserved.
5. order-service `PaymentRequestedEvent` yayınlar. wallet-service tutarı bakiyeden düşer ve `PaymentProcessedEvent` gönderir. Sipariş durumu: Shipping.
6. order-service `ShipmentRequestedEvent` yayınlar. shipment-service sahte bir kargo kaydı açıp takip numarası üretir ve `ShipmentDispatchedEvent` gönderir.
7. Sipariş Completed olur. `AssetsCreditedEvent` ile wallet alınan gramları kullanıcının varlıklarına (holdings) ekler; `OrderCompletedEvent` ile inventory ayrılan stoğu kesinleştirir ve catalog fiyatı alış yönünde biraz yukarı iter.
8. Her durum değişikliğinde `UpdateOrderStatusEvent` yayınlanır; notification-service müşterinin kayıtlı adreslerine imzalı `order.updated` webhook'u gönderir.

Herhangi bir adım başarısız olursa (stok yetmez, bakiye yetmez, kargo reddeder) sipariş Failed olur ve iki telafi olayı gider. `OrderStockReleaseEvent` ayrılan stoğu geri bıraktırır, `PaymentRefundRequestedEvent` çekilen KREDI'yi iade ettirir. Bir durumda fazla bekleyen siparişleri zaman aşımı süpürücüsü Failed yapar (Submitted ve StockReserved için 120 sn, Shipping için 180 sn). Failed bir siparişe geç gelen olay siparişi yeniden açmaz, yalnız telafiyi yeniden ister.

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
| gateway | http://localhost:5000 | Dışarıya açık tek API kapısı |
| identity · catalog · order | 127.0.0.1:5001 · 5002 · 5003 | Yalnız bu makineden |
| shipment · wallet · notification | 127.0.0.1:5004 · 5005 · 5006 | Yalnız bu makineden |
| compound · inventory | 127.0.0.1:5007 · 5008 | Yalnız bu makineden |
| Bağımsız atlas | http://127.0.0.1:5080 | `present-local.ps1` |
| PostgreSQL | 127.0.0.1:5432 | `POSTGRES_HOST_PORT` ile değişir |
| Redis | 127.0.0.1:6380 | Yalnız gateway kullanır |
| RabbitMQ | 127.0.0.1:5672 · 15672 | 15672 yönetim arayüzü |
| Public Dev · Test · Prod | http://localhost:8080 · 8081 · 8082 | `present-public.ps1`, Caddy arkasında |

## Test etme

| Komut | Ne yapar |
|---|---|
| `./scripts/test.ps1` | Tam kalite kapısı (`deploy/scripts/test-all.ps1`): web lint, test ve derleme; sipariş servisi derleme, kontrol ve birim testleri; .NET derleme ve birim testleri; npm denetimleri. `-Integration`, `-Live`, `-Browser` eklenebilir. |
| `./scripts/lint.ps1` | Web ESLint ve sipariş servisi TypeScript derlemesi. |
| `npm --prefix web-app test` | Arayüzün birim testleri (Node test koşucusu); bu kılavuzun ayrıştırıcısı da burada sınanır. |
| `npm --prefix web-app run test:e2e` | Playwright, `web-app/e2e`: atlas, kayıt sayfaları, laboratuvar, defter yolu, kılavuz ve hesaplar kapalıyken sayfalar; masaüstü ve telefon. Bilim servisini (5080) ve Vite'ı (5173) kendisi başlatır. Jenkins yalnız bunu çalıştırır; `-Browser` ile de çalışır. |
| `npm --prefix web-app run test:e2e:auth` | Playwright, `web-app/e2e-auth`: kayıt, giriş ve çıkış; kimlik servisi tarayıcı içinde taklit edilir, arka uç gerekmez. Vite'ı 5174'te hesaplar açık başlatır. `-Browser` ile çalışır. |
| `npm --prefix web-app run test:e2e:live` | Playwright, `web-app/e2e-live`: çalışan sistemde tek alışveriş yolculuğu (kayıt, 10.000 KREDI, satın alma, saga "Teslim", geri satış). `WEB_BASE` varsayılanı http://localhost:6241. `-Live` ile çalışır. |
| `npm --prefix order-service test` | Sipariş servisinin birim testleri: istek doğrulama, iç anahtar kontrolü, bileşik fiyatı, ödeme kararı ve saga durumları. |
| `./deploy/scripts/test-unit.ps1` | Docker gerektirmeyen .NET birim testleri. |
| `dotnet test deploy/tests/Element.Services.IntegrationTests --filter "Category=Integration"` | Gerçek Postgres, Redis ve RabbitMQ konteynerleriyle entegrasyon testleri (Docker gerekir). `-Integration` ile çalışır. |
| `docker run --rm -v "${PWD}:/build" -v element-m2:/root/.m2 -w /build maven:3.9-eclipse-temurin-21 mvn -q -B test` | wallet-service ve inventory-service Java birim testleri, Maven kurulu değilse Docker içinde; servis klasöründe çalıştırılır. |
| `./deploy/scripts/test-saga.ps1` | Sipariş saga'sının regresyon kontrolü (`order-service/src/saga.integration.check.ts`), `docker/.env` içindeki yerel Postgres'e karşı. `-Live` ile çalışır. |
| `./deploy/scripts/test-smoke.ps1` | Çalışan sisteme hızlı duman testi: katalog, yetki, satın alma, satış. `-Live` ile çalışır. |
| `node deploy/scripts/test-e2e.mjs` | Uçtan uca regresyon: idempotent sipariş, saga, holdings, eşzamanlı satış. `-Live` ile çalışır. |
| `node deploy/scripts/test-scientific-api.mjs` | Açık bilim API'sinin (v2) sözleşme kontrolü. `-Live` ile çalışır. |
| `node deploy/scripts/test-platform.mjs` | Çalışan platform: her servis portunun health/info yanıtı, derlenmiş arayüzün rotaları ve dosyaları, gateway üzerinden iki servisler arası rota. `-Live` ile çalışır. |
| `node deploy/scripts/test-backup-restore.mjs` | PostgreSQL yedek ve geri yükleme provası; uygulama veritabanlarına dokunmaz. `-Recovery` ile çalışır. |
| `node deploy/scripts/test-db-roles.mjs` | Her servis rolünün yalnız kendi veritabanına girebildiğini sınar (yerel yığın açıkken). |

Her servisin kendi testleri ve nasıl çalıştırıldığı o servisin sayfasındaki "Testler" bölümündedir.

## Bölümler

| Bölüm | Ne işe yarar |
|---|---|
| [API kapısı (gateway)](gateway.md) | Her HTTP isteğini karşılar, hız sınırı uygular, API anahtarını doğrular ve isteği doğru servise yönlendirir. |
| [Ortak kütüphane (shared-lib)](shared-lib.md) | .NET servislerinin paylaştığı olay sözleşmeleri, loglama, sağlık uçları ve bilimsel katalog motoru. |
| [Bilim atlası (science-service)](science.md) | Ticaret yığını olmadan atlası ve salt okunur v2 API'yi tek süreçte sunar. |
| [Katalog servisi (catalog-service)](catalog.md) | 118 elementin bilimsel kaydı, sanal KREDI fiyatı, kategoriler ve istatistikler. |
| [Bileşik servisi (compound-service)](compound.md) | Bileşikler, allotroplar, mağaza preparatları ve bilimsel bileşik kayıtları. |
| [Kimlik servisi (identity-service)](identity.md) | Hesaplar, oturumlar, API anahtarları, webhook kayıtları ve öğrenme ilerlemesi. |
| [Sipariş servisi (order-service)](order.md) | Alış emrini fiyatlar, kaydeder ve stok, ödeme ve kargo adımlarından oluşan saga'yı yönetir. |
| [Cüzdan servisi (wallet-service)](wallet.md) | KREDI bakiyesi, hareket defteri, holdings, ödeme, iade ve masaya geri satış. |
| [Stok servisi (inventory-service)](inventory.md) | Element başına gram stoğu; sipariş için ayırır, bırakır ve kesinleştirir. |
| [Kargo servisi (shipment-service)](shipment.md) | Ödenen siparişe sahte kargo kaydı açar ve takip numarası üretir. |
| [Bildirim servisi (notification-service)](notification.md) | Sipariş durumu değişince müşterinin adreslerine imzalı webhook gönderir. |
| [Altyapı ve operasyon](altyapi.md) | Docker Compose, script'ler, Caddy, Jenkins, entegrasyon testleri ve veri yenileme. |
| [Arayüz (web-app)](web-app.md) | Tarayıcıda çalışan React uygulaması: atlas, laboratuvar, defter, geliştirici sayfaları ve KREDI demosu. |

## Bu kılavuzu güncellemek

Kılavuz bu klasördeki Markdown dosyalarından oluşur ve uygulamada `/kilavuz` adresinde okunur. `web-app/scripts/write-guide.mjs` dosyaları `web-app/src/data/guide.json` dosyasına çevirir; `npm run dev`, `npm run build` ve `npm test` bunu kendiliğinden çalıştırır.

Her servis sayfası aynı kalıbı izler; kalıba uymayan dosyada script satır numarasıyla hata verir:

- `# Başlık (klasör-adı)` ve hemen altında `>` ile başlayan tek cümlelik özet.
- `| Özellik | Değer |` tablosu: Teknoloji, Port, Klasör, Veri, Mesajlaşma.
- `##` bölümleri: Ne işe yarar?, Uç noktalar, Mesajlar, Kod haritası, Yapılandırma, Testler.
- Kod haritasında her dosya için `###` ile ters tırnak içinde dosya yolu, bir satırlık amaç ve `| Fonksiyon | Ne yapar |` tablosu.

Tablo hücresinde düz çizgi karakteri gerekiyorsa `\|` yazılır. Başka bir kılavuz sayfasına bağlantı `[metin](order.md)` biçimindedir; henüz yazılmamış sayfaya verilen bağlantı uygulamada düz metin olarak görünür.
