# Bileşik servisi (compound-service)

> Salt okunur servis. Elementlere bağlı bileşik, allotrop ve gram preparatlarını, yani mağazanın ürün listesini sunar (API v1).

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10 (ASP.NET Core Web API), EF Core 9 + Npgsql, Serilog, Swashbuckle |
| Port | Docker: `5007` → konteyner `8080` · yerel `dotnet run`: `5007` |
| Klasör | `compound-service/` |
| Veri | PostgreSQL `element_compound_db` (tek tablo: `Compounds`) + `Data/compounds.json`, `Data/compound-properties.json` |
| Mesajlaşma | yok |

## Ne işe yarar?

Mağaza listesi her ürünü bir ana elemente bağlar. Ürün `aucl3` (altın klorür) gibi bir bileşik, bir allotrop ya da `elemental-au` gibi "1 gram saf element" preparatı olabilir. Her ürün `priceMult` (fiyat çarpanı) ve `gramsPerUnit` (birimdeki gram) taşır. Tutarı bu servis hesaplamaz; sipariş tarafı bu iki sayıyı ana elementin fiyatıyla çarpar.

Bilim listesi (v2, aspirin ya da su gibi bilinen moleküller) bu serviste değildir. `science-service`'tedir (platformda host portu `5009`) ve gateway onu `/api/v2/**` altında sunar. `/api/v1` keşif yanıtı v2 adresini yine listeler.

Açılışta `CompoundSeeder` çalışır. `compounds.json` satırlarını okur, eksik alanları güvenli varsayılanlarla doldurur, aynı slug iki kez varsa ilkini alır ve her element için bir `elemental-xx` preparatı ekler (bugün toplam 187 ürün). Veritabanında olmayan slug'lar eklenir, var olanlara dokunulmaz. Yeniden başlatmak ve birden çok kopyayı aynı anda başlatmak bu yüzden güvenlidir.

İstek tarayıcıdan ya da order-service'ten gateway'e (`:5000`), oradan bu servise gelir. `CompoundsController` parametreleri doğrular, listeyi `ICompoundReader`'dan alır ve `CompoundFilter` ile süzer. Ürün tablosu bellekte durur (`CompoundSnapshot`) ve dakikada bir arka planda yeniden okunur; hiçbir istek bu okumayı beklemez. Süzme, arama ve sıralama bellekte yapılır, yani çağıranın yazdığı metin veritabanına hiç gitmez. Controller sonucu sayfalar ve her ürüne `compound-properties.json`'dan gelen PubChem kimliğini (formül, molekül ağırlığı, IUPAC adı) ekler.

Özellik dosyası, migration'lar ve `CompoundSeeder` açılışta bir `try` bloğunun içinde çalışır. Dosya eksikse ya da veritabanı hiç gelmezse servis `Fatal` loglar ve çıkış kodu 1 ile kapanır; ardından yeniden başlatma politikası devreye girer. Liste de açılışta bir kez okunur, yani servis istek almaya başladığında elinde her zaman bir liste vardır. Sonradan veritabanı giderse ya da cevap vermez olursa o liste sunulmaya devam eder; ziyaretçi bunu fark etmez. Ürünler canlı fiyat taşımaz, bu yüzden yanıtlar `Cache-Control: max-age=300` ile döner.

Bu servis stok tutmaz (inventory-service), piyasa fiyatı hesaplamaz (catalog-service), sipariş yazmaz ve RabbitMQ'ya bağlanmaz. Kimlik doğrulama yoktur; gateway'de de tüm GET yolları anahtarsızdır.

## Uç noktalar

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/api/v1` | Herkese açık | Servisin uç noktalarını örnek bağlantılarla listeler. |
| GET | `/api/v1/compounds` | Herkese açık | Ürünleri sayfalı listeler; `element`, `kind` (allotrope/compound/preparation), `q` (slug, formül, sembol ve iki adda arar; büyük/küçük harf ve Türkçe karakter fark etmez; en çok 120 karakter, aşarsa 400), `page`, `pageSize` (1 ile 100 arası, varsayılan 40) destekler. |
| GET | `/api/v1/compounds/{slug}` | Herkese açık | Tek ürünü slug ile döner (ör. `aucl3`, `elemental-au`); yoksa 404. |
| GET | `/api/v1/elements/{symbol}/compounds` | Herkese açık | Ana elementi bu sembol olan tüm ürünleri sayfasız döner (gateway bu yolu catalog yerine buraya yönlendirir). |
| GET | `/info` | Herkese açık | Servis adı, sürüm, ortam ve bağlantılar. |
| GET | `/health`, `/health/ready` | Herkese açık | PostgreSQL dahil hazır olma kontrolü. |
| GET | `/health/live` | Herkese açık | Sadece sürecin ayakta olduğunu söyler. |
| GET | `/swagger` | Herkese açık | Swagger arayüzü ve `swagger/v1/swagger.json`. |

## Kod haritası

### `Element.Services.Compound.API/Program.cs`
Servisi ayağa kaldıran başlangıç kodu.

| Fonksiyon | Ne yapar |
|---|---|
| `Program` (üst düzey kod) | Loglamayı, `CompoundDbContext`'i, bellekteki listeyi (`CompoundSnapshot`), Swagger'ı ve sağlık kontrolünü kaydeder; `try` içinde özellik dosyasını okur, migration'ları uygular, `CompoundSeeder`'ı çalıştırır, listeyi bir kez okur ve uygulamayı başlatır, hata olursa çıkış kodunu 1 yapar. |

### `Element.Services.Compound.API/Controllers/ApiInfoController.cs`
`/api/v1` keşif uç noktası.

| Fonksiyon | Ne yapar |
|---|---|
| `ApiInfoController(configuration)` | Bağlantı adresi için yapılandırmayı alır. |
| `GetApiInfo()` | v1 uç noktalarının ve science-service'teki v2 listesinin örnek bağlantılarını döner. |

### `Element.Services.Compound.API/Controllers/CompoundsController.cs`
v1 mağaza listesi uç noktaları. Sınıf düzeyinde `[ResponseCache(Duration = 300)]` vardır.

| Fonksiyon | Ne yapar |
|---|---|
| `CompoundsController(compounds, configuration)` | Ürünlerin okunduğu portu (`ICompoundReader`) ve bağlantı adresi için yapılandırmayı alır. |
| `List(element, kind, q, page, pageSize)` | `q` 120 karakteri (`MaxSearchLength`) aşarsa 400 döner; değilse filtreli ürünleri getirir, sayfalar (atlama sayısı taşmasın diye `long` hesap) ve filtreleri koruyan next/prev bağlantıları üretir. |
| `Get(slug)` | Slug ile tek ürünü döner; yoksa 404. |
| `ForElement(symbol)` | Bir elemente bağlı tüm ürünleri döner. |
| `NormalizePageSize(pageSize)` | 1'den küçük boyutu 40'a, 100'den büyüğü 100'e çeker. |
| `BuildFilterQueryPrefix(element, kind, search)` | Aktif filtreleri sayfa bağlantısının başına `?element=..&kind=..&q=..&` biçiminde ekler; filtre yoksa yalnız `?` döner. |
| `Map(compound)` | Varlığı yanıt nesnesine çevirir ve kaynaklı özellikleri ekler. |

### `Element.Services.Compound.API/DTOs/CompoundProperties.cs`
`compound-properties.json` dosyasını bir kez yükleyip slug ile sorgulatır.

| Fonksiyon | Ne yapar |
|---|---|
| `CompoundProperties(...)` | Formül, molekül ağırlığı, IUPAC adı, InChIKey, PubChem kimliği ve kaynak bilgisi taşıyan kayıt. |
| `Get(slug)` | Slug'ın kaynaklı özelliklerini, yoksa `null` döner. |
| `EnsureLoaded()` | Dosyayı açılışta okutur; dosya eksik ya da bozuksa servis açılmaz. |
| `Load()` | JSON dosyasını okuyup slug → özellik sözlüğüne çevirir. |

### `Element.Services.Compound.API/DTOs/CompoundResponseDto.cs`
Sadece veri sınıfları: `CompoundResponseDto` (ürün yanıtı, `priceSource=simulation`, `currency=KREDI`), `PaginatedResponse<T>` ve `PaginationInfo`.

### `Element.Services.Compound.Infrastructure/Entities/ChemicalCompound.cs`
Tablodaki ürün: slug, formül, adlar, tür, ana element, birimdeki gram, fiyat çarpanı, özet, görsel. Bir kez kurulur ve değişmez; `GramsPerUnit` ve `PriceMult` pozitif olmadan kurulamaz.

| Fonksiyon | Ne yapar |
|---|---|
| `CompoundKinds.Parse(text)` | Metni üç türden birine çevirir (`allotrope`, `compound`, `preparation`); tanınmayan değer `compound` olur. |
| `SearchTexts` | Aramanın baktığı beş metin (slug, formül, sembol, iki ad), `SearchText.Fold` ile sadeleştirilmiş. İlk aramada bir kez hesaplanır ve liste bellekte durduğu sürece kalır; tabloda yeri yoktur. |

### `Element.Services.Compound.Infrastructure/Catalogue/CompoundFilter.cs`
Çağıranın aradığı ürünler: ana element, tür, slug ve serbest metin. Boş parça yok sayılır. Metinlerin karşılaştırma biçimi `shared-lib/Text/SearchText.cs`'tedir ve catalog-service ile ortaktır: küçük harf, `İ` ve `ı` yerine `i`, aksansız; `iyot`, `İyot` ve `IYOT` aynı ürünü bulur.

| Fonksiyon | Ne yapar |
|---|---|
| `Apply(compounds)` | Uyan ürünleri sembole, sonra slug'a göre sıralı verir. |
| `HasText(compound, term)` | Aranan metni ürünün `SearchTexts` listesinde arar; yalnız aksandan oluşan metin hiçbir şey bulmaz. |

### `Element.Services.Compound.Infrastructure/Catalogue/ICompoundReader.cs`
Ürünlerin geldiği yer; controller'ın tek portu.

| Fonksiyon | Ne yapar |
|---|---|
| `AllAsync()` | Bütün ürünleri verir. 200'den az ürün olduğu için liste bütün olarak okunur. |

### `Element.Services.Compound.Infrastructure/Persistence/CompoundDbContext.cs`
EF Core bağlamı.

| Fonksiyon | Ne yapar |
|---|---|
| `OnModelCreating(modelBuilder)` | `Compounds` tablosunun anahtarını, benzersiz slug indeksini, uzunluk sınırlarını ve sayı tiplerini tanımlar. |

### `Element.Services.Compound.Infrastructure/Persistence/CompoundSnapshot.cs`
`ICompoundReader` uyarlaması: bellekteki ürün tablosu. Satırlar yalnız yeni sürümle ya da elle değiştiği için eldeki liste, ne kadar beklerse beklesin doğrudur; bu yüzden catalog-service'teki gibi bir yaş sınırı yoktur.

| Fonksiyon | Ne yapar |
|---|---|
| `AllAsync()` | Eldeki listeyi hemen verir. Liste 1 dakikadan eskiyse aynı anda arka planda tek bir okuma başlatır; yeni liste bir sonraki isteklerde görünür. Yalnız henüz hiç liste yokken bekletir ve hatayı çağırana iletir. |
| `ReadAsync()` | Tabloyu 5 saniyelik sınırla okur. Okuma hiçbir isteğe ait değildir: vazgeçen ziyaretçi onu durdurmaz. Başarısız olursa uyarı loglar, eski liste kalır ve 10 saniye sonra yeniden denenir. |

### `Element.Services.Compound.Infrastructure/Persistence/CompoundSeed.cs`
Bir veritabanının başladığı ürünler; veritabanını bilmeyen saf kod.

| Fonksiyon | Ne yapar |
|---|---|
| `Read(json)` | `compounds.json` metnini ürünlere çevirir (sembol ya da slug'ı boş satırı atlar, tekrar eden slug'da ilki kalır) ve her element için `elemental-xx` preparatı ekler. |
| `FromSeedRow(row)` | Boş alanları güvenli değerlerle doldurur; pozitif olmayan gram ya da çarpan 1 olur. |
| `ElementalPreparation(symbol, englishName, turkishName)` | "1 gram saf element" ürününü üretir. |

### `Element.Services.Compound.Infrastructure/Persistence/CompoundSeeder.cs`
Açılışta eksik ürünleri tabloya ekler.

| Fonksiyon | Ne yapar |
|---|---|
| `EnsureSeededAsync(services, env)` | Tek işlemde tabloyu öteki yazanlara kilitler (`SHARE ROW EXCLUSIVE`, okuyanlar beklemez), olmayan slug'ları bulur ve ekler. |
| `FindSeedFile(env)` | `compounds.json` dosyasını önce içerik kökünde, sonra derleme çıktısında arar; bulamazsa hata verir. |

Veri dosyaları `Infrastructure/Data/compounds.json` (mağaza tohumları) ve `compound-properties.json` (PubChem kimlikleri) derlemede `Data/` klasörüne kopyalanır. `Persistence/Migrations/20261223000000_CompoundRules` elle yazılmış, tekrar çalışabilen SQL'dir: iki CHECK kısıtını `NOT VALID` olarak ekler. Tablo kilidini en çok 2 saniye bekler (`SET LOCAL lock_timeout`); uzun bir okuma sürüyorsa geri çekilir, ötekileri bekletmez ve açılış yeniden dener. `Element.Services.Compound.API/Dockerfile` önce yalnız proje dosyalarıyla `restore`, sonra `publish` yapar; konteyner root olmayan `$APP_UID` kullanıcısıyla çalışır.

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | `Host=localhost;Database=element_compound_db;Username=postgres;Password=<yerel-varsayılan>` | PostgreSQL bağlantısı; sağlık kontrolü de bunu kullanır. |
| `PUBLIC_API_BASE` | yok (Docker'da `http://localhost:5000`) | Sayfalama bağlantılarının dış adresi; boşsa istek başlıklarından hesaplanır (`shared-lib/Http/PublicBaseUrl.cs`). |
| `ASPNETCORE_ENVIRONMENT` | `Production` (Docker ve yerelde `Development`) | Ortam adı; `/info` içinde görünür ve üretim kontrollerini açar. |
| `INTERNAL_API_KEY`, `JwtSettings__Secret` | yok | Bu servis kullanmaz; yalnız üretimde tanımlıysa ortak kütüphane zayıf/dev değerleri reddeder. |

## Tasarım ilkeleri

**1. Sınırlı bağlam.** Bu servis tek bir soruya cevap verir: mağazada bir elemente bağlı hangi ürünler var ve fiyatları hangi çarpanla bulunur? Ürün listesinin tek sahibidir. Element fiyatını (catalog-service), stoğu (inventory-service), siparişi ve tutarı (order-service), bilimsel molekül kaydını (science-service) bilmez.

| Terim | Anlamı | Koddaki tip |
|---|---|---|
| Ürün | Satılan bileşik, allotrop ya da preparat | `ChemicalCompound` |
| Tür (`kind`) | Üçünden hangisi olduğu | `CompoundKinds` |
| Ana element | Fiyatı ürünün fiyatını belirleyen element | `ChemicalCompound.ElementSymbol` |
| Birimdeki gram, çarpan | Tutarın iki katsayısı | `GramsPerUnit`, `PriceMult` |
| Preparat | "1 gram saf element" ürünü (`elemental-xx`) | `CompoundSeed.ElementalPreparation` |

Bağlam haritası:

| Karşı taraf | Yön | Ortak dil |
|---|---|---|
| tarayıcı, order-service | aşağı akış | `/api/v1/compounds` JSON'u (`CompoundResponseDto`) |
| catalog-service | bağlantı yok | yalnız element sembolü ortaktır; fiyatı çağıran birleştirir |
| gateway | aşağı akış | `/api/v1/elements/{symbol}/compounds` yolunu catalog yerine buraya yönlendirir |

Yukarı akışı ve mesajı yoktur. PubChem verisi çalışma anında çağrılmaz, dosya olarak gelir.

**2. DDD.** Aggregate ve alan olayı yoktur, çünkü hiçbir şey değişmez: ürün açılışta bir kez yazılır, sonra yalnız okunur. Koruyacak durum geçişi olmayan bir servise ayrı bir alan projesi eklemek boş bir katman olurdu. Kurallar yine de tek yerdedir: `Catalogue/` ve `Entities/` klasörleri EF Core'u, Npgsql'i ve ASP.NET'i bilmez ve bunu mimari testi korur. `CompoundFilter` değer nesnesidir; `ChemicalCompound` kurulduktan sonra değişmez.

| Kural | Kodda | Veritabanında |
|---|---|---|
| Birimdeki gram ve çarpan pozitiftir | `ChemicalCompound` kurulurken; dosyadaki bozuk değer `CompoundSeed`'de 1 olur | `CK_Compounds_PriceFactors_Positive` |
| Tür üç değerden biridir | `CompoundKinds.Parse` | `CK_Compounds_Kind` |
| Slug tektir | `CompoundSeed` tekrarı atar | unique `IX_Compounds_Slug` |
| Elle eklenen ya da değiştirilen satır ezilmez | `CompoundSeeder` yalnız olmayan slug'ı ekler | yok |

**3. SOLID ve OOP.**

- Tek sorumluluk: tohum dosyasını okuyan kod (`CompoundSeed`) ile veritabanına yazan kod (`CompoundSeeder`) ayrıdır; ilki veritabanı olmadan sınanır.
- Açık/kapalı: yeni bir süzgeç `CompoundFilter`'a bir alan ve bir koşul ekler; okuyucu ve veritabanı değişmez. Slug ile tek kayıt da böyle bir alandır.
- Yerine geçebilirlik: `ICompoundReader`'ın iki uygulaması vardır (`CompoundSnapshot` ve testteki sabit liste) ve controller ikisini ayırt edemez. Kalıtım yalnız `ControllerBase` ve `DbContext`'tedir.
- Arayüz ayrımı: tek port tek metotludur.
- Bağımlılığın tersine çevrilmesi: port kuralların yanında (`Catalogue/`) tanımlanır, uygulaması `Persistence/`'tadır. Saat `TimeProvider`'dır. Controller ile port arasında ayrı bir sorgu sınıfı yoktur: tek işi süzgeci çağırmaktı, bu yüzden kaldırıldı.

**4. ACID.** Müşterinin başlattığı hiçbir yazma yoktur; tek işlem açılıştaki tohumlamadır.

| İş akışı | İşlem sınırı | Kilit | Tekrar anahtarı |
|---|---|---|---|
| Tohumlama (`EnsureSeededAsync`) | tek işlem: eksikleri bul, ekle, onayla | `Compounds` tablosu yazmaya kapalı, okumaya açık | slug |
| Okumalar | işlem yok, tek `SELECT` | yok | gerekmez |

Tohumlama sırasında servis çökerse işlem geri alınır, tabloda yarım liste kalmaz ve sonraki açılış baştan ekler. İki kopya birlikte açılırsa ikincisi kilitte bekler, sonra eksik slug bulamaz. Kilit yokken ikisi de aynı slug'ları eksik görüyor, biri unique index hatasıyla kapanıyordu. İşlem sırasında ağ çağrısı yoktur, outbox ve inbox gerekmez.

**5. TDD.**

| Katman | Dosya | Test | Ne kanıtlar |
|---|---|---|---|
| Kurallar | `CompoundRulesTests` | 21 | geçersiz ürün kurulamaz, arama, metnin bir kez sadeleşmesi, sıralama, dosyadan ürüne çeviri |
| Bellekteki liste | `CompoundSnapshotTests` | 6 | tek okuma, 1 dakika, veritabanı yokken ya da susunca eski liste, vazgeçen ziyaretçi |
| Controller | `CompoundsControllerTests` | 14 | süzgeç, sayfalama, bağlantılar, 400 ve 404 |
| Mimari | `CompoundArchitectureTests` | 5 | klasörlerin yönü, değişmeyen ürün, modelin migration'larla uyumu |
| Gerçek PostgreSQL | `CompoundPostgresTests` (`Category=Integration`) | 20 | JSON'un harfi harfine hali, CHECK kısıtları, birlikte açılan 6 tohumlama, cevap vermeyen veritabanı, kilit bekleyen migration |

Hangi kuralı hangi test korur (her biri kural bilerek bozularak denendi ve kırmızıya döndü):

| Bozulan kural | Kırmızıya dönen test |
|---|---|
| Tohumlama tabloyu kilitlemez | `ReplicasThatStartTogetherOnAnEmptyDatabase_FillItOnce` |
| Herkes tabloyu kendisi okur | `A_crowd_that_arrives_together_causes_one_read` |
| Veritabanı yokken eski liste verilmez | `While_the_database_is_down_the_last_list_is_served_and_one_request_in_ten_seconds_looks_again` |
| Okuma isteğe bağlıdır, vazgeçen ziyaretçi onu durdurur | `A_visitor_who_leaves_does_not_stop_the_read_the_others_wait_for` |
| İstekler okumayı bekler | `While_the_database_hangs_nobody_waits_for_it` ve `ADatabaseThatHangs_IsNotNoticedByTheVisitors` |
| Okumanın süre sınırı kalkar | `WithoutAnEarlierList_ADatabaseThatHangs_IsReportedAfterFiveSeconds` |
| Liste açılışta okunmaz | `TheFirstVisitor_NeedsNoDatabase_BecauseTheStartHasReadTheList` |
| Metin her aramada yeniden sadeleştirilir | `A_product_is_folded_once_and_not_for_every_search` |
| Migration kilidi süresiz bekler | `TheRulesMigration_BehindALongReader_LetsTheOtherReadersThrough_AndEndsWhenTheReaderDoes` |
| Çarpan 0 kabul edilir | `A_product_with_a_price_factor_that_is_not_positive_cannot_exist` |
| Kurallar veritabanını kullanır | `A_folder_does_not_use_what_lies_outside_it` |

Yeni bir kural önce testle yazılır. Arama böyle düzeltildi: `q=İyot` hiçbir ürün bulmuyordu, çünkü .NET küçültürken `İ`'yi koruyor, PostgreSQL korumuyordu.

1. `CompoundPostgresTests`'e `Search_FindsATurkishName_HoweverItIsTyped` yazıldı; eski kodda `İyot` için `count: 0` geldiği görüldü.
2. Kural tek bir fonksiyona yazıldı (bugün `SearchText.Fold`) ve `CompoundRulesTests`'te veritabanı olmadan da sınandı. Controller değişmedi.

**6. Bilinen sınırlar ve bilinçli tercihler.**

- Elle değiştirilen bir ürün, 1 dakika dolduktan sonraki ilk isteğin başlattığı okuma bitince görünür; o ilk istek hâlâ eski listeyi alır. Tarayıcı kendi kopyasını 5 dakika tutabilir.
- `compounds.json`'da değişen bir satır, slug'ı zaten varsa veritabanına yansımaz. Var olan ürünü değiştirmek migration ya da elle `UPDATE` ister. Böylece elle yapılan düzeltmeler her açılışta kaybolmaz.
- Bütün liste bellekten süzülür. 187 ürün için doğru olan budur; on binlerce ürün olsaydı süzme SQL'e dönmeliydi.
- CHECK kısıtları `NOT VALID`'dir: yeni ve değişen satırları denetler, eskileri denetlemez.
- Tür tanınmazsa hata yerine `compound` yazılır; dosyadaki bir yazım hatası açılışı durdurmaz ama fark edilmeyebilir.

## Testler

Testler `deploy/tests/Element.Compound.Tests/` projesindedir (66 test):

- `CompoundsControllerTests.cs`: element, tür ve metin süzgeçleri; 120 karakterden uzun aramada `400`; sayfa boyutunun düzeltilmesi (0 ya da eksi → 40, 100'den büyük → 100); süzgeçleri koruyan ve kaçışlayan `next`/`prev` bağlantıları; çok büyük sayfada boş sonuç; slug ile tek kayıt ve `properties`; bilinmeyen slug'da `404`.
- `CompoundRulesTests.cs`: pozitif olmayan çarpanla ürün kurulamaz; tanınmayan tür `compound` olur; Türkçe harfler ve aksanlar aramayı etkilemez; hiçbir üründe bulunmayan metin (tek başına aksan, geçersiz Unicode) boş sonuç verir; dosyadaki boşluklar doldurulur, tekrar eden slug'da ilk satır kalır.
- `CompoundSnapshotTests.cs`: elle ilerletilen saatle; aynı anda gelen 100 istek tek okuma yapar, yeni satır 1 dakika sonra görünür, veritabanı yokken ve cevap vermezken eski liste beklemeden sunulur.
- `CompoundArchitectureTests.cs`: klasörlerin yönü, ürünün açık `set`'inin olmaması, `The_migrations_match_the_model`.
- `CompoundPostgresTests.cs` (`Category=Integration`, Docker gerekir): yanıtların harfi harfine hali ve `Cache-Control`; boş karakter ve geçersiz Unicode içeren metin; tablo kilidiyle cevap vermez hale getirilen veritabanı; uzun bir okumanın arkasında bekleyen migration; birlikte açılan 6 tohumlamanın listeyi bir kez doldurması; kuralı çiğneyen satırın reddedilmesi.

```bash
# Docker gerekmeyen testler
dotnet test deploy/tests/Element.Compound.Tests/Element.Compound.Tests.csproj --filter "Category!=Integration"

# Hepsi (Docker gerekir)
dotnet test deploy/tests/Element.Compound.Tests/Element.Compound.Tests.csproj
```
