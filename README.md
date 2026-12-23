# ElementAPI

[![CI](https://github.com/MihrimatriX/element-api/actions/workflows/ci.yml/badge.svg)](https://github.com/MihrimatriX/element-api/actions/workflows/ci.yml)

Türkçe bir kimya atlası ve ona ait ücretsiz, anahtarsız bir bilim API'si: 118 element, 214 bileşik, her değerin kaynağıyla birlikte. Tarayıcıda periyodik tablo, laboratuvar ve öğrenme rotaları; API'de arama, karşılaştırma, istatistik, molar kütle ve denklem denkleştirme.

Aynı repoda, atlastan ayrı bir sanal ticaret demosu da vardır: piyasa, sipariş, cüzdan ve kargo adımlarını .NET, Node.js ve Java servisleri olaylarla yürütür. Para birimi KREDI'dir; gerçek ödeme ve teslimat yoktur.

![Periyodik tablo: seçili element paneli ve aile filtreleri](docs/screenshots/periodic-table.jpg)

| Kayıt | Laboratuvar |
|---|---|
| ![Altın kaydı: özet, özellikler ve kaynaklı fotoğraf](docs/screenshots/element-record.jpg) | ![Laboratuvar: elementleri sürükleyip bileşik keşfetme](docs/screenshots/laboratory.jpg) |

## İlk istek

Yalnız Docker gerekir. Bu komut atlası ve API'yi tek konteynerde açar:

```sh
docker compose -f docker-compose.science.yml up -d --build
curl 'http://127.0.0.1:5080/api/v2/elements/fe?fields=symbol,names.tr,atomic_properties.atomic_mass'
```

```json
{"symbol":"Fe","names":{"tr":"Demir"},"atomic_properties":{"atomic_mass":55.845}}
```

Site http://127.0.0.1:5080, istekleri tarayıcıda deneyebileceğin sayfa http://127.0.0.1:5080/docs adresindedir. Durdurmak için `docker compose -f docker-compose.science.yml down`. Windows PowerShell'de `curl` yerine `curl.exe` yaz.

## API ile neler yapılır?

Aşağıdaki yolları `http://127.0.0.1:5080` adresinin sonuna ekle. Hepsi `GET`'tir ve anahtar istemez.

| İhtiyaç | Yol |
|---|---|
| Tek kayıt: sembol, atom numarası, slug ya da PubChem CID ile | `/api/v2/elements/fe` · `/api/v2/elements/26` · `/api/v2/compounds/h2o` · `/api/v2/compounds/2244` |
| Türkçe adla, aksansız da arama | `/api/v2/search?q=demir` |
| Süzme ve sıralama: 4. periyodun d bloğu, erime noktasına göre | `/api/v2/elements?period=4&block=d&sort=-melting_point&fields=symbol` |
| Aralık: yoğunluğu 20 g/cm³ ve üstü | `/api/v2/elements?density_min=20&fields=symbol` |
| İçinde hem demir hem oksijen olan bileşikler | `/api/v2/compounds?contains=fe,o&fields=slug,names.tr` |
| Elementleri yan yana koyma | `/api/v2/elements/compare?ids=fe,cu,al&properties=density,melting_point` |
| Bir özelliğin istatistiği ve sıralaması | `/api/v2/properties/density?group_by=block` |
| Molar kütle | `/api/v2/tools/molar-mass?formula=CuSO4.5H2O` |
| Denklem denkleştirme (`+` ve `>` kodlanır) | `/api/v2/tools/balance?equation=Fe%2BO2-%3EFe2O3` |
| Bütün elementler tablo olarak | `/api/v2/elements?format=csv&pageSize=250` |

Molar kütle ve denkleştirme yanıtlarından birer parça:

```json
{"formula":"CuSO4.5H2O","molar_mass_g_mol":249.677}
{"balanced":"4 Fe + 3 O2 -> 2 Fe2O3"}
```

Bilmen gerekenler:

- **Eksik değer `null`'dır, sıfır değildir.** Hangi sayının hangi kaynaktan geldiği kaydın `provenance` bölümündedir.
- **Listeler sayfalıdır.** `pageSize` en çok 250'dir, yani bütün katalog tek isteğe sığar. Sonraki sayfa `info.next` içindedir.
- **Önbellek kullan.** Yanıt bir saat geçerlidir. `ETag` değerini `If-None-Match` ile geri gönderirsen değişmeyen yanıt için gövdesiz `304` alırsın.
- **Hız sınırı vardır.** Bağımsız atlasta IP başına dakikada 300, tam platformda (gateway) 10 saniyede 60 istek. `429` alırsan `Retry-After` kadar saniye bekle.
- **Hatalar `application/problem+json` biçimindedir**; `detail` isteğin nasıl düzeltileceğini yazar.

Siteyi, API'yi ve ticaret demosunu adım adım anlatan sayfa: **[kullanım kılavuzu](docs/kilavuz/kullanim.md)**. Bütün uçlar ve parametreler: [bilim servisi kılavuzu](docs/kilavuz/science.md) · [OpenAPI](web-app/public/openapi.json) (çalışırken `/api/v2/openapi.json`) · [değişiklikler](docs/API-CHANGELOG.md) · [kullanım şartları](docs/API-TERMS.md). Verinin kaynakları ve yenilenmesi: [bilimsel katalog](deploy/scientific-catalog.md).

## Tam platform

Hesap, piyasa, mağaza ve sipariş akışı dahil her şey, her servis kendi konteynerinde (Docker Desktop gerekir):

```powershell
./deploy/scripts/present-platform.ps1            # derle ve başlat
./deploy/scripts/present-platform.ps1 -NoBuild   # hazır imajlarla başlat
./deploy/scripts/stop-local.ps1                  # durdur, veriler kalır
```

| Adres | Ne |
|---|---|
| http://localhost:6241 | Site. `127.0.0.1` ile değil `localhost` ile aç; oturum çerezleri öyle çalışır |
| http://localhost:5000 | Gateway: `/api/v2` ve hesaplı `/api/v1` |

Linux ve macOS komutları, env dosyası, Vite ile arayüz geliştirme ve sorun giderme: [Yerelde çalıştırma](docs/YEREL-CALISTIRMA.md).

## Mimari

```mermaid
flowchart LR
  client["Tarayıcı veya API istemcisi"] --> gateway["gateway · 5000"]
  gateway -->|"/api/v2"| science["science · 5009"]
  gateway -->|"/api/v1"| identity["identity · 5001"]
  gateway --> catalog["catalog · 5002"]
  gateway --> compound["compound · 5007"]
  gateway --> order["order · 5003"]
  gateway --> wallet["wallet · 5005"]
  gateway --> inventory["inventory · 5008"]
  gateway --> shipment["shipment · 5004"]
  order <--> rabbit{{"RabbitMQ"}}
  wallet <--> rabbit
  inventory <--> rabbit
  shipment <--> rabbit
  catalog <--> rabbit
  identity --> rabbit
  rabbit --> notification["notification · 5006"]
```

| Servis | Teknoloji | Ne yapar |
|---|---|---|
| [web-app](docs/kilavuz/web-app.md) | React 19, TypeScript, Vite | Site: atlas, laboratuvar, defter, geliştirici sayfaları, ticaret demosu |
| [gateway-service](docs/kilavuz/gateway.md) | .NET 10, YARP | Dışarıya açık tek API kapısı: yönlendirme, kimlik doğrulama, hız sınırı |
| [science-service](docs/kilavuz/science.md) | .NET 10 | Bilim API'si (v2). Veritabanı yok; tek başına çalışınca siteyi de sunar |
| [identity-service](docs/kilavuz/identity.md) | .NET 10 | Hesap, oturum, API anahtarı, webhook kaydı, öğrenme ilerlemesi |
| [catalog-service](docs/kilavuz/catalog.md) | .NET 10 | Elementlerin sanal fiyatı, piyasa panosu, canlı fiyat akışı |
| [compound-service](docs/kilavuz/compound.md) | .NET 10 | Mağazanın bileşik ürünleri |
| [order-service](docs/kilavuz/order.md) | Node.js 22, TypeScript | Sipariş ve saga: stok → ödeme → kargo, hata olursa telafi |
| [wallet-service](docs/kilavuz/wallet.md) | Java 21, Spring Boot | KREDI bakiyesi, hareket defteri, varlıklar, geri satış |
| [inventory-service](docs/kilavuz/inventory.md) | Java 21, Spring Boot | Gram stoğu ve rezervasyon |
| [shipment-service](docs/kilavuz/shipment.md) | .NET 10 | Sahte kargo kaydı ve takip numarası |
| [notification-service](docs/kilavuz/notification.md) | .NET 10 | Sipariş ve fiyat webhook'ları |
| [shared-lib](docs/kilavuz/shared-lib.md) | .NET 10 | Ortak olay sözleşmeleri, günlük ve sağlık uçları |

Yapıyı ayakta tutan kurallar:

- Her servisin kendi PostgreSQL veritabanı ve kullanıcısı vardır; başkasının tablosuna bağlanamaz.
- Olay, iş verisiyle aynı veritabanı işleminde yazılır (outbox). Tekrar gelen mesaj ikinci kez işlenmez.
- Para ve stok satırı kilitlenerek değişir; veritabanı kısıtları çift ödemeyi ve fazla satışı ayrıca engeller.
- Yarıda kalan sipariş zaman aşımına uğrar, stoğu bırakır ve ödemeyi bir kez iade eder.

Her servis sayfasının "Tasarım ilkeleri" bölümü hangi kuralın nerede korunduğunu ve nasıl test edildiğini anlatır. Kararların gerekçeleri: [mimari kararlar](docs/README.md#mimari-kararlar). Siparişin adım adım yolu: [mimari kılavuzu](docs/kilavuz/mimari.md#sipariş-sagası). Hangi araç neden seçildi: [teknoloji kılavuzu](docs/kilavuz/teknoloji.md). Aynı kılavuz uygulamada `/kilavuz` adresinde aranabilir.

## Testler

| Ne | Komut | Gereken |
|---|---|---|
| .NET birim testleri | `./deploy/scripts/test-unit.ps1` | .NET 10 SDK |
| Yalnız bilim API'si | `dotnet test deploy/tests/Element.Science.Tests` | .NET 10 SDK |
| order-service | `npm --prefix order-service test` | Node 22; Docker yoksa Postgres testleri atlanır |
| wallet ve inventory | `mvn -f wallet-service test` · `mvn -f inventory-service test` | Java 21, Maven; Docker yoksa Postgres testleri atlanır |
| Site | `npm --prefix web-app test` | Node 22 |
| Tarayıcı | `npm --prefix web-app run test:e2e` · `test:e2e:auth` | Node 22, .NET 10 SDK; bir kez `npx playwright install chromium` (`web-app` içinde) |
| .NET entegrasyon | `./deploy/scripts/test-all.ps1 -Integration` | Docker |
| Çalışan API'nin sözleşmesi | `node deploy/scripts/test-scientific-api.mjs` | Çalışan API; adres `SCIENCE_API_BASE` ile seçilir |

Node projelerinde önce bir kez `npm --prefix <klasör> ci` çalıştır. Hepsi tek komutla: `./deploy/scripts/test-all.ps1`; `-Integration`, `-Browser`, `-Live` ve `-Recovery` daha ağır testleri ekler. Java testleri bu betikte yoktur. Pull request'lerde neyin koştuğu: [CI](docs/CI-GITHUB.md).

## API sözleşmesinde bilerek eski kalan adlar

Ekranda ve `currency` alanında para birimi `KREDI`'dir. Bazı v1 alanları ve hata kodları geçmişten kalan `Elx` adını taşır: `balanceElx`, `avgCostElx`, `proceedsElx`, `requiredElx`, `INSUFFICIENT_ELX`; veritabanında `balance_elx`, `avg_cost_elx`, `elx`. Değerler KREDI'dir. Adları değiştirmek istemcileri kıracağı için değiştirilmez.

## Yayınlama

Yalnız atlası ya da bütün platformu kendi alan adında, HTTPS ile yayınlamak: [PUBLIC-HOST.md](docs/PUBLIC-HOST.md). Yayından önce: [kontrol listesi](docs/DEPLOY-CHECKLIST.md). Bilinen sınırlar ve riskler: [open-risks.md](docs/memory-bank/open-risks.md). Sıradaki işler: [yol haritası](docs/PRODUCT-ROADMAP.md).

## Belgeler ve katkı

Bütün belgelerin dizini [docs/README.md](docs/README.md), kısa servis turu [docs/SERVIS-KILAVUZU.md](docs/SERVIS-KILAVUZU.md), katkı kuralları [CONTRIBUTING.md](CONTRIBUTING.md) dosyasındadır.

Kod MIT lisanslıdır ([LICENSE](LICENSE)); açık API ve verisi yalnız ticari olmayan kullanım içindir ([şartlar](docs/API-TERMS.md)). Fotoğraf ve yapı görselleri kendi lisanslarını taşır; lisans her görselin yanında yazar. Veriyi kullanırken [Veri: ElementAPI](https://github.com/MihrimatriX/element-api) bağlantısını göster.
