# Ortak kutu (`shared-lib`)

shared-lib çalışan bir servis değil, .NET projelerinin paylaştığı bir kütüphanedir. NuGet’e yayımlanmaz; projeler onu `ProjectReference` ile bağlar.

Amacı, sağlık uçlarının her serviste aynı olmasını ve kuyruk mesaj zarfının Node/Java tarafıyla uyuşmasını sağlamak.

| | |
|--|--|
| **Çıktı** | `Element.Shared` kütüphanesi |
| **Teknoloji** | .NET 10 |
| **Port** | Yok; process açmaz |

Kütüphaneyi kullanan .NET servisleri: gateway, identity, catalog, compound, shipment, notification. science-service kullanmaz; bilim API'si tek başına çalışabilmelidir. Order (Node) ve wallet/inventory (Java) bu DLL’i yüklemez; yalnız olay isimlerini ve URN’yi aynen kullanır. URN her yerde aynıdır: `Element.Shared.Events:*`.

## İçinde ne var?

| Klasör | Düz dil |
|--------|---------|
| `Events/` | Sipariş, stok, ödeme, kargo, fiyat ve hesap silme olay tipleri (18 olay). Olay tanımlarının asıl kaynağı burasıdır; bir ismi değiştirmek üç dilde migrasyon ister. |
| `Extensions/ServiceOpsExtensions` | `/info`, `/health/live`, `/health/ready` |
| `Health/` | Kısa `/health` JSON |
| `Extensions/RabbitMqExtensions` | `ConfigureRabbitMqHost` (MassTransit 8.5.5) |
| `Http/` | `ProblemResponse`: ara katmanların yazdığı hata gövdesinin tek yazıcısı; `PublicBaseUrl`: yanıtlardaki bağlantıların dış adresi |
| `Database/` | `DatabaseOutage`: hatanın sebebi ulaşılamayan veritabanı mı? (kuyruk kuralı ve 503 yanıtı kullanır) |
| `Messaging/` | `DatabaseOutageRequeue`: veritabanı yokken mesajları park etmeyip kuyrukta tutan kural (catalog + shipment) |
| `Middleware/` | genel hata yakalama; her isteğe `X-Request-Id` |
| `Text/` | `SearchText`: v1 aramalarının ortak karşılaştırma biçimi (küçük harf, Türkçe `i`, aksansız) |
| `Sessions/` | Web oturumunun çerezleri, token ayarları ve Redis'teki kapandı işareti (gateway + identity) |
| `ApiKeys/` | Gateway'in Redis'te hatırladığı API anahtarı kaydı ve identity'nin iptalde yazdığı işaret (anahtar adı, değerler, süreler) |
| `Extensions/LoggingExtensions` | JSON konsol log; `UseRequestLogging` istek kimliğini de ekler |
| `Extensions/DatabaseExtensions` | Açılışta migration; Postgres hazır değilse ya da tablo kilidi alınamıyorsa bekler ve yeniden dener |
| `Extensions/ProductionConfiguration` | Production'da geliştirme sırlarını reddeder |

Ayrıntılı anlatım ve tasarım ilkeleri: [docs/kilavuz/shared-lib.md](../docs/kilavuz/shared-lib.md).

## Sağlık ucunu takmak

```csharp
app.MapStandardOpsEndpoints("Element.MyService", new Dictionary<string, string>
{
    ["api"] = "/api/v1"
});
```

Önce `AddHealthChecks()` kaydını yap. Liveness ucu bağımlılıkları kontrol etmez; readiness DB ve kuyruğu kontrol eder. `/metrics` ve `/health-ui` bilinçli olarak yok.

## Derleme

```powershell
dotnet build shared-lib/Element.Shared.csproj
```

Diğer projeler kütüphaneyi `ProjectReference` ile bağlar. Tek başına çalıştırılacak bir şey yok. Testleri `deploy/tests/Element.Services.UnitTests/Shared/` altındadır:

```powershell
dotnet test deploy/tests/Element.Services.UnitTests/Element.Services.UnitTests.csproj --filter "FullyQualifiedName~Shared"
```

## Olay sözleşmesi — dikkat

`PaymentRequested`, `StockReserved`, `OrderCompleted`, `AssetsCredited` ve diğer olay tipleri burada tanımlı. Bir tipi değiştirirken şu üç yeri birlikte güncelle:

1. `shared-lib/Events/` (kaynak)
2. order-service TypeScript zarfı / URN
3. wallet-service ve inventory-service Java consumer string’leri

Üçü aynı `Element.Shared.Events:*` namespace’ini kullanmazsa saga hata vermeden durur. `EventContractTests` record'ları, URN'yi ve Java/Node kaynak kodundaki adları karşılaştırır ve ayrışmayı testte yakalar.

.NET `decimal` alanları metin olarak yazar, Java okuyucuları ise yalnız sayı okur. .NET'ten Java'ya `decimal` taşıyan bir olay eklemeden önce Java okuyucusu metni de kabul etmelidir.

## Bozulursa (dolaylı)

| Belirti | Muhtemel neden |
|---------|----------------|
| Bir .NET servisin health ucu yok | `MapStandardOpsEndpoints` çağrılmamış |
| Node/Java event’i tüketmiyor | URN veya property adı uyuşmuyor |
| Servis açılışta `Configure a production value` diyor | Production'da kısa, örnek ya da bilinen bir geliştirme sırrı verilmiş |

[← Ana README](../README.md) · [Servis kılavuzu](../docs/SERVIS-KILAVUZU.md) · [Deploy AGENTS](../deploy/AGENTS.md)
