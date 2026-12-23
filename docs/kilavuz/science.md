# Bilim servisi (science-service)

> Element ve bileşik kataloğunun sahibi: herkese açık, anahtarsız ve salt okunur `/api/v2`. Tam platformda kapının arkasında yalnız API olarak, tek başına ise Türkçe atlas sitesiyle birlikte tek kutu olarak çalışır.

| Özellik | Değer |
|---|---|
| Teknoloji | .NET 10, ASP.NET Core denetleyicileri; ek NuGet paketi ve proje referansı yok |
| Port | Platformda `5009` (yalnız API); tek başına `5080` (site ve API). Konteyner içi `8080` |
| Klasör | `science-service/` |
| Veri | İki JSON dosyası: `Data/scientific-elements.json` (118 element) ve `Data/scientific-compounds.json`. Açılışta belleğe alınır. Veritabanı yok |
| Mesajlaşma | yok |

## Ne işe yarar?

Bu servis üç soruya cevap verir: bir element ya da bileşik hakkında kaynaklı olarak ne biliniyor, hangi kayıtlar bir koşula uyuyor ve bir formülün ya da denklemin hesabı nedir? Fiyat, stok ve hesap bilgisi taşımaz.

İki biçimde çalışır. Kod ve veri aynıdır, yalnız imaj hedefi farklıdır:

| | Tam platform | Tek başına (bilim profili) |
|---|---|---|
| Ne sunar | Yalnız API | Atlas sitesi ve API |
| Adres | Kapıdan `http://localhost:5000/api/v2`, doğrudan `http://127.0.0.1:5009` | `http://127.0.0.1:5080` |
| Compose | `docker-compose.yml` | `docker-compose.science.yml` |
| İmaj hedefi | `api` | `site` (varsayılan) |
| İstemci başına sınır | Kapalı; kapı sınırlar | Dakikada 300 istek, aynı anda 40 açık yanıt |

Hiçbir şey kurmadan denemek için (yalnız .NET 10 SDK gerekir):

```powershell
dotnet run --project science-service -- --urls http://127.0.0.1:5080
```

```bash
curl "http://127.0.0.1:5080/api/v2/elements/fe?fields=symbol,names.tr,atomic_properties.atomic_mass"
curl "http://127.0.0.1:5080/api/v2/elements?category=noble&sort=-density"
curl "http://127.0.0.1:5080/api/v2/compounds?contains=fe,o"
curl "http://127.0.0.1:5080/api/v2/tools/balance?equation=Fe%2BO2-%3EFe2O3"
```

Bir istek şu sırayla ilerler:

1. İstemcinin adresi bulunur. `X-Forwarded-For` yalnız bağlantı aynı makineden ya da özel bir ağdan geldiyse okunur.
2. `X-Request-Id` istekten alınır ya da üretilir; yanıta ve log satırlarına yazılır.
3. Yanıt çıkarken `nosniff`, `no-referrer` ve her siteye açık CORS başlıkları eklenir. 400 ve üstü her yanıt `no-store` olur.
4. İsteğe bir yer ayrılır. Bütün istemcilerin birlikte 400 yeri vardır; boş yer yoksa hemen `503` ve `Retry-After` döner. `/health` yer istemez.
5. İstemcinin sınırlarına bakılır: dakikadaki `/api` isteği ve aynı anda açık yanıtı. Biri dolduysa `429` ve `Retry-After` döner.
6. Denetleyici sorguyu nesnelere çevirir, kataloğa ya da kimya kurallarına sorar.
7. Yanıt yazılır, SHA-256 özeti ETag olur ve gövde sıkıştırılır (Brotli ya da gzip; CSV dahil). Aynı adres az önce istendiyse bunların hiçbiri yapılmaz, bellekteki kopya gönderilir. İstemci aynı ETag'i `If-None-Match` ile gönderdiyse gövdesiz `304` döner.
8. İstemci yanıtı alana kadar istek açık sayılır ve yerini tutar.

Açılışta iki dosya okunur ve denetlenir. Tam 118 element yoksa, bir liste boşsa ya da sayı beklenen yerde metin varsa servis açılmaz. Eksik veriyle "sağlıklı" görünen bir sunucu olmaz.

## Uç noktalar

Hepsi herkese açıktır ve GET ile HEAD kabul eder. Parametrelerin ve alanların tamamı `/api/v2/openapi.json` içindedir.

| Yöntem | Yol | Yetki | Ne yapar |
|---|---|---|---|
| GET | `/api/v2` | Herkese açık | Bütün uçları birer satırla listeler; kayıt sayılarını, belge ve sözleşme adresini verir. |
| GET | `/api/v2/elements` | Herkese açık | Elementleri arar, süzer, sıralar, sayfalar; JSON ya da CSV. |
| GET | `/api/v2/elements/{identifier}` | Herkese açık | Tek element: sembol (`fe`), atom numarası (`26`) ya da id (`fe-26`). |
| GET | `/api/v2/elements/{identifier}/compounds` | Herkese açık | Elementi içeren bileşikler; bileşik listesinin bütün parametrelerini alır. |
| GET | `/api/v2/elements/{identifier}/neighbors` | Herkese açık | Tablodaki önceki, sonraki, üstteki, alttaki element; aynı grup ve periyot. |
| GET | `/api/v2/elements/compare?ids=fe,cu` | Herkese açık | 2 ile 10 elementi yan yana koyar; her özellikte en yükseği ve en düşüğü söyler. |
| GET | `/api/v2/elements/random` | Herkese açık | Süzgeçlere uyan rastgele bir element. |
| GET | `/api/v2/compounds` | Herkese açık | Bileşikleri arar, süzer, sıralar, sayfalar; JSON ya da CSV. |
| GET | `/api/v2/compounds/{identifier}` | Herkese açık | Tek bileşik: slug (`h2o`), PubChem CID (`962`) ya da id. |
| GET | `/api/v2/compounds/random` | Herkese açık | Süzgeçlere uyan rastgele bir bileşik. |
| GET | `/api/v2/search?q=demir` | Herkese açık | İki katalogda birlikte arar; en iyi eşleşme önce gelir. `limit` 1 ile 50 arası, varsayılan 10. |
| GET | `/api/v2/classifications` | Herkese açık | Kategori, blok, grup, periyot ve hâller; her birinin elementleri ve onları süzen adres. |
| GET | `/api/v2/properties` | Herkese açık | Elementlerin sayısal özellikleri: anahtar, birim, kaç elementte değer var, en düşük ve en yüksek. |
| GET | `/api/v2/properties/{key}` | Herkese açık | Tek özellik, bütün elementler: istatistik, sıra, istenirse gruplar (`group_by`); JSON ya da CSV. |
| GET | `/api/v2/tools/molar-mass?formula=H2SO4` | Herkese açık | Mol kütlesi, bileşim ve tanınan bileşikler; `mass_g` ya da `moles` verilirse çevirir. |
| GET | `/api/v2/tools/balance?equation=…` | Herkese açık | Denklemi en küçük tam sayılarla denkleştirir; atomu ve yükü korur. |
| GET | `/api/v2/coverage` | Herkese açık | Kayıt sayıları, verinin alındığı tarih ve hiçbir elementte dolu olmayan bölümler. |
| GET | `/api/v2/openapi.json` | Herkese açık | OpenAPI sözleşmesi. |
| GET | `/health`, `/health/live`, `/health/ready` | Herkese açık | `Healthy`. Veri açılışta denetlendiği için çalışan süreç hazırdır. |
| GET | `/info` | Herkese açık | Servis adı, sürüm (2.0), bağımlılık listesi (boş). |
| Tümü | `/api/**` (eşleşmeyen) | Herkese açık | Adres yoksa `404`, adres var ama yöntem yanlışsa `405` ve `Allow`; ikisi de problem gövdesiyle. |
| GET | `/` ve diğer yollar | Herkese açık | Site varsa dosyayı ya da `index.html`'i sunar. Yalnız API imajında `/` adresi `/api/v2`'ye yönlenir, gerisi JSON `404`'tür. |

**Liste parametreleri.** Farklı parametreler birlikte uygulanır (VE). Bir parametredeki virgüllü değerlerin anlamı kendi satırındadır.

| Parametre | Nerede | Anlamı |
|---|---|---|
| `q` | iki liste | Ad, sembol, formül ve kimliklerde arar; 1 ile 120 karakter. Büyük/küçük harf ve aksan fark etmez (`bakir` = `Bakır`). Birden çok kelimenin hepsi kayıtta geçmelidir. |
| `ids` | iki liste | Yalnız bu kayıtlar, verilen sırayla; en çok 250. Biri bile yoksa `400`. |
| `category`, `block`, `group`, `period`, `state` | elementler | Virgül "ya da" demektir: `block=s,p`. `state`: `solid`, `liquid`, `gas`, `expected` (hâli ölçülmemiş, beklenen). |
| `contains`, `made_of` | bileşikler | `contains=fe,o` ikisini de içerenler; `made_of=c,h,o` bunlardan başka element içermeyenler. |
| `hazard` | bileşikler | GHS kodlarından en az biri: `hazard=H301,H311`. |
| `has` | iki liste | Bu alan yollarının hepsi dolu olanlar: `has=crystallography`. |
| `<özellik>_min`, `<özellik>_max` | iki liste | Sınırlar dahildir: `density_min=10`. Değeri olmayan kayıt hiçbir aralığa girmez. |
| `sort` | iki liste | En çok 3 anahtar, `-` azalan: `sort=-density,name`. Değeri olmayan kayıt iki yönde de sona gider. |
| `page`, `pageSize` | iki liste | Sayfa boyutu 1 ile 250, varsayılan 30. Son sayfadan sonrası boş listedir, hata değildir. |
| `view`, `include`, `fields` | liste ve tek kayıt | `summary` (listede varsayılan) ya da `full` (tek kayıtta varsayılan). `include` özete bölüm ekler. `fields` verilirse yalnız o yollar döner. En çok 32 yol, 6 derinlik. |
| `format` | listeler ve tek özellik | `json` ya da `csv`. Tablo vermeyen uçta `csv` istemek `400`'dür ve nerede olduğunu söyler. |

Aralık ve sıralama anahtarları `/api/v2/properties` yanıtındadır (`density`, `melting_point` …); bileşiklerinki `molecular_weight`, `xlogp` gibi dokuz anahtardır ve sözleşmede yazar.

**Yanıt başlıkları.**

| Başlık | Ne zaman |
|---|---|
| `ETag`, `Cache-Control: public, max-age=3600` | Rastgele kayıt dışındaki her başarılı v2 yanıtında |
| `X-Total-Count`, `Link` | Listelerde; toplam kayıt sayısı ve sonraki/önceki sayfa. JSON'da aynı bilgi `info` içindedir. 4096 karakteri aşan `Link` yazılmaz |
| `Retry-After` | `429` ve `503` yanıtında, saniye olarak |
| `Allow` | `405` yanıtında |
| `X-Request-Id` | Her yanıtta |

**Hatalar** `application/problem+json` gövdesiyle gelir. `detail` alanı neyin yanlış olduğunu ve yerine ne yazılacağını söyler.

| Kod | Ne demek |
|---|---|
| `400` | Parametre kullanılamıyor: bilinmeyen alan, sınır dışı sayı, okunamayan formül (konumu ve nedeniyle) |
| `404` | Kayıt ya da adres yok |
| `405` | Bu adres yalnız okunur |
| `422` | Denklem okundu ama tek bir çözümü yok; hangi elementin engel olduğunu yazar |
| `429` | Bu istemcinin sınırı doldu: dakikadaki isteği ya da aynı anda açık yanıtı |
| `503` | Servis taşıyabildiği kadar yanıt gönderiyor (`Too many answers at once`). Sınır herkes içindir; `Retry-After` kadar bekleyip yeniden isteyin |
| `500` | Beklenmeyen hata; yanıttaki `X-Request-Id` ile loglarda aranır |

**Artı işareti.** URL'de `+` boşluk demektir. Denklemde `%2B` yazın: `equation=Fe%2BO2-%3EFe2O3`. Boşlukla ayrılmış türler de okunur, bu yüzden `+` boşluğa dönse bile çoğu denklem çalışır; yük taşıyan bir artı kaybolursa hata bunu söyler.

**Eksik değer `null` kalır.** Hiçbir değer tahmin edilmez, sıfır yazılmaz. Tam kaydın `provenance` bölümü hangi alanın hangi kaynaktan geldiğini, `provenance.notes` neyin neden boş kaldığını söyler. Boş bir GHS listesi "bildirilmedi" demektir, "güvenli" demek değildir; her bileşikte `safety.ghs.note` bunu yazar. Lisansı ticari kullanımı yasaklayan kaynağın ifadesi kayda alınmaz. Tek istisna ECHA'nın GHS kodlarıdır; yalnız ticari olmayan amaçla yeniden kullanılabilirler ve yalnız ECHA'nın bildirdikleri `safety.ghs.non_commercial` içinde ayrıca sayılır. Kaynakların lisansı `provenance.sources` ve `provenance.quoted_sources` içindedir; gösterirken neye uyacağınızı `docs/API-TERMS.md` anlatır. Alanların doluluğu veriyle birlikte değişir; güncel durum `/api/v2/coverage` ve `/api/v2/properties` yanıtlarındadır. Kaynaklar ve yenileme adımları: `deploy/scientific-catalog.md`.

## Kod haritası

### `science-service/Program.cs`
Süreci kurar: bağlantı ve tampon sınırları, denetleyiciler, sıkıştırma, CORS, istemci sınırları, başlıklar, sağlık uçları ve varsa site.

| Fonksiyon | Ne yapar |
|---|---|
| (üst düzey başlangıç kodu) | `ScienceData`'yı sunucu açılmadan kurar, ara katmanları sırayla ekler. `wwwroot/index.html` varsa siteyi sunar, yoksa kökü `/api/v2`'ye yönlendirir. |
| `IsApi(context)`, `Client(context)` | Sınırların neyi saydığı: yol `/api` altında mı, istemcinin ağı hangisi. Dakikalık sınır yalnız `/api` içindir; açık yanıtlar API'de 40, sitede 100 ile sınırlıdır. |
| `StaticFileCacheControl(path)` | `/assets` için bir yıl ve `immutable`, `/media` ile `/brand` için bir hafta, gerisi için `no-cache`. `web-app/nginx.conf` ile aynı kural. |

### `science-service/ScienceData.cs`
Bütün v2 uçlarının arkasındaki değişmez veri: iki katalog, kimya için element tablosu, alım tarihi, boş bölümler ve sözleşme dosyası.

| Fonksiyon | Ne yapar |
|---|---|
| `ScienceData()`, `ScienceData(folder)` | Klasördeki dosyaları okur ve denetler; eksik ya da bozuksa hata fırlatır ve süreç açılmaz. Klasör verilmezse programın yanındaki `Data` okunur. |
| `ToChemicalElement(record)` | Kayıttan yalnız kimyanın gerek duyduğunu alır: numara, sembol, ad, kütle (`decimal`). |

### `science-service/RequestIdMiddleware.cs`
Her isteğe bir `X-Request-Id` verir, yanıta ve log kapsamına yazar. Kural kapıdakiyle aynıdır, bu yüzden tek kimlik iki serviste de aranabilir.

| Fonksiyon | Ne yapar |
|---|---|
| `InvokeAsync(context)` | Kimliği belirler, başlığa koyar, isteği o kapsamda çalıştırır. |
| `Resolve(request)` | İstemcinin kimliğini alır ve uzunsa keser; yoksa ya da başlıkta taşınamıyorsa yenisini üretir. |

### `science-service/Catalog/ScientificCatalog.cs`
Bir kataloğun kayıtları ve onları bulma kuralları. HTTP bilmez.

| Fonksiyon | Ne yapar |
|---|---|
| `ScientificCatalog(records, kind, elementCatalog)` | Kayıtları bellekte tam olarak açar (JSON düğümleri ilk erişimde kurulur ve bu iş parçacığı güvenli değildir), arama metnini bir kez hazırlar, hiç değeri olmayan özellikleri listeden çıkarır. |
| `Find(identifier)`, `FindAll(identifiers, parameter)` | Kimlikle bulur. `FindAll` sırayı korur, tekrarı atar ve bilinmeyenleri (en çok 10 tanesini) hata mesajında sayar. |
| `FindProperty(key)` | Sayısal özelliği anahtarıyla bulur. |
| `Search(phrase)` | Her kelimesi kayıtta geçenler. |
| `Select(query)` | Bir `RecordQuery`'nin bütün koşullarını ve sırasını uygular. |
| `RequirePaths(paths)` | Alan yollarının gerçekten var olduğunu denetler. |

### `science-service/Catalog/CatalogKind.cs`
İki katalog arasındaki bütün farklar: ad, kimlik alanları, kendine özgü süzgeçler, sayısal özellikler ve özet alanları (`Elements`, `Compounds`).

### `science-service/Catalog/RecordQuery.cs`
Ne istendiğini taşıyan değerler. Parçaları kurulurken kendini denetler.

| Fonksiyon | Ne yapar |
|---|---|
| `RecordQuery` | Arama ifadesi, koşullar, seçili kayıtlar ve sıralama anahtarları. |
| `PageRequest(number, size)` | 1 ile 250 arası sayfa; dışındaki değerle kurulamaz. `Of(matches)` sayfayı keser. |
| `RecordPage` | Bir sayfanın satırları, toplam ve sonraki/önceki sayfa numarası. |

### `science-service/Catalog/RecordFilter.cs`
Sorgu koşullarının kapalı listesi. Hepsi aynı soruyu cevaplar: `Includes(record)`.

| Fonksiyon | Ne yapar |
|---|---|
| `ClassificationFilter` | Kategori, blok, grup, periyot ya da hâl; bilinmeyen hâli reddeder. |
| `ContainsFilter`, `MadeOfFilter` | Bu elementlerin hepsi var; bunlardan başkası yok. |
| `HazardFilter` | GHS kodlarından en az biri. |
| `HasDataFilter` | Bu yolların hepsinde veri var. |
| `PropertyRange` | Sayı iki sınırın arasında, sınırlar dahil. Alt sınırı üst sınırdan büyük bir aralık kurulamaz. |
| `Composition` | Bir bileşik kaydının sembolleri ve atom sayıları. |

### `science-service/Catalog/SortKey.cs`
Bir sıralama anahtarı. Değeri olmayan kayıt iki yönde de sona gider; Türkçe adlar Türk alfabesiyle sıralanır.

| Fonksiyon | Ne yapar |
|---|---|
| `Parse(catalog, text)` | `density` ya da `-density` okur; bilinmeyen anahtarda kullanılabilecekleri sayar. |
| `Then(records)` | Önceki anahtarların eşit bıraktığı kayıtları sıralar. |

### `science-service/Catalog/Projection.cs`
Yanıtta hangi alanların, hangi sırayla görüneceği.

| Fonksiyon | Ne yapar |
|---|---|
| `Full(catalog)`, `Summary(catalog, include)` | Bütün bölümler; özet alanları ve istenen bölümler. |
| `Write(writer, record)` | Alanları doğrudan ortak kayıttan yazar, kopya çıkarmaz. |
| `WriteCsv(target, records)` | Aynı alanları tablo olarak yazar; sütunlar sayfaya göre değişmez. |

### `science-service/Catalog/RecordPath.cs`
Noktalı alan yolları (`atomic_properties.atomic_mass`) ve "veri" sayılmanın kuralı.

| Fonksiyon | Ne yapar |
|---|---|
| `At(record, path)`, `Exists(record, path)` | Yoldaki değer; yolun var olup olmadığı. |
| `HasData(node)` | İçinde en az bir dolu değer varsa doğru. Boş metin, boş liste ve `null` veri değildir. |

### `science-service/Catalog/SearchText.cs`
Aramanın metin kuralları.

| Fonksiyon | Ne yapar |
|---|---|
| `SearchPhrase(text)` | 1 ile 120 karakterlik arama ifadesi; boş, uzun ya da bozuk Unicode metinle kurulamaz. |
| `SearchPhrase.Matches(folded)` | Her kelime metinde geçiyor mu? |
| `SearchText.Fold(value)` | Küçük harfe çevirir ve aksanı atar; Türkçe `İ` önce ele alınır. |
| `SearchText.Of(record)` | Bir kaydın aranan bütün metni. |

### `science-service/Catalog/CatalogSearch.cs`
`/search` ucunun sıralaması: tam eşleşme, sonra baştan eşleşme, sonra gerisi (`SearchMatch`). Aynı sırada, ifadeyi bütün olarak içeren kayıt öne geçer.

### `science-service/Catalog/Classification.cs`
Periyodik tablonun beş sınıflaması ve Türkçe/İngilizce etiketleri. `Of` bir elementin değerini, `Groups` bir sınıflamanın bütün gruplarını verir.

### `science-service/Catalog/NumericProperty.cs`
Sayısal özelliklerin listesi: anahtar, kayıttaki yol, birim, ad. Sıralama, aralık, karşılaştırma ve `/properties` aynı listeyi kullanır.

### `science-service/Catalog/PropertyReport.cs`
Tek özelliğin istatistiği: ortalama, ortanca, standart sapma, sıra ve gruplar. Değeri olmayan element sayılmaz; eşit değerler aynı sırayı alır.

### `science-service/Catalog/ElementAnalysis.cs`
Birden çok elementi birlikte gören yanıtlar.

| Fonksiyon | Ne yapar |
|---|---|
| `Neighbors(elements, element)` | Tablodaki komşular, aynı grup ve periyot. |
| `Compare(elements, properties)` | Özellik başına değerler; beraberlikte ya da tek değerde en yüksek ve en düşük boş kalır. |

### `science-service/Catalog/Csv.cs`
RFC 4180 biçiminde CSV: virgül, CRLF, başlık satırı, yalnız gerektiğinde tırnak.

### `science-service/Catalog/MiniElement.cs`
Analiz uçlarının kısa element biçimi (numara, sembol, iki dilde ad) ve `LocalName`.

### `science-service/Catalog/JsonText.cs`
Bütün yanıtların JSON yazımı: snake_case adlar, `\u` kaçışı olmayan okunur metin.

### `science-service/Catalog/SignificantDigits.cs`
Hesaplanan sayıları on anlamlı basamağa yuvarlar; `0.1 + 0.2` türü ikili artıklar yanıta çıkmaz.

### `science-service/Catalog/InvalidQueryException.cs`
"İstemci bizde olmayan bir şey istedi." Mesajı istemci için yazılır. Başka her istisna bizim hatamızdır ve `500` olur.

### `science-service/Chemistry/ChemicalFormula.cs`
Bir formülün atomları ve yükü. En çok 200 karakter; `Parse` okur, `Hill` Hill sırasıyla yazar.

### `science-service/Chemistry/FormulaReader.cs`
Formül ve denklem metni üzerinde ilerleyen okuyucu: parantez, hidrat noktası, alt ve üst simge, yük, hâl etiketi. Okunamayan metinde konumu ve nedeni söyler. En çok 16 iç içe parantez ve bir milyon atom.

### `science-service/Chemistry/Equation.cs`
Tepkime denklemi ve denkleştirme. En çok 500 karakter ve 20 tür.

| Fonksiyon | Ne yapar |
|---|---|
| `Parse(text, isElement)` | `Fe + O2 -> Fe2O3` okur; ok biçimlerini, yazılmış katsayıları ve hâl etiketlerini tanır. |
| `IsBalancedAsWritten` | Yazıldığı hâliyle zaten denk mi? |
| `Balance()` | Her element ve yük için bir satır kurar, `BigInteger` ile kesirsiz Gauss-Jordan elemesi yapar ve en küçük pozitif katsayıları bulur. |

### `science-service/Chemistry/BalanceResult.cs`
Denkleştirmenin üç sonucu; dördüncüsü yazılamaz: `Balanced`, `Impossible` (nedeniyle), `Underdetermined` (birden çok bağımsız çözüm).

### `science-service/Chemistry/MolarMass.cs`
Mol kütlesi, element payları ve gram, mol, tanecik çevirisi. Toplam `decimal` ile yapılır, dört ondalığa en sonda yuvarlanır.

| Fonksiyon | Ne yapar |
|---|---|
| `MolarMass(formula, elements)` | Atomları Hill sırasıyla toplar. |
| `OfGrams(grams)`, `OfMoles(moles)` | Miktarı üç biçimde verir; sıfır, eksi ya da 10^12'den büyük miktarı reddeder. |
| `Note` | Sayıya güvenmek için bilinmesi gereken: hidrat noktası, iyon, standart atom ağırlığı olmayan element. |

### `science-service/Chemistry/ChemicalElement.cs`
Kimya kurallarının bir element hakkında bildiği: numara, sembol, ad, atom kütlesi; `HasStandardAtomicWeight`.

### `science-service/Chemistry/KnownCompounds.cs`
Aynı atomlara sahip bileşik kayıtlarını bulur. İzomerler aynı bileşimi paylaştığı için sonuç birden çok olabilir; iyon hiçbiriyle eşleşmez.

### `science-service/Http/CatalogRequest.cs`
Sorgu dizesini kataloğun değer nesnelerine çevirir.

| Fonksiyon | Ne yapar |
|---|---|
| `Query(catalog, query)` | `q`, `ids`, `sort`, `has`, aralıklar ve kataloğun kendi süzgeçleri. Öbür kataloğun süzgeci verilirse bunu söyler. |
| `Fields(catalog, query, defaultView)` | `fields`, `view` ve `include`'dan `Projection` kurar. |
| `Page(query)` | `page` ve `pageSize`. |

### `science-service/Http/CatalogResponses.cs`
Kataloğa soran üç uç biçimi.

| Fonksiyon | Ne yapar |
|---|---|
| `Read(request, identifier)` | Tek kayıt ya da arama adresini gösteren `404`. |
| `List(request, always)` | Sayfa, `info`, `X-Total-Count`, `Link`; JSON ya da CSV. `always` elementin bileşikleri için eklenen koşuldur. |
| `Random(request)` | Süzgeçlere uyan bir kayıt; saklanmaz. |

### `science-service/Http/QueryValues.cs`
Tek parametre okur: `List`, `Items`, `PositiveInt`, `Number` (yalnız nokta ile), `OneOf`, `IsCsv`, `FormulaText`. Boş değer "verilmedi" sayılır, kullanılamayan değer `InvalidQueryException` olur.

### `science-service/Http/ApiResult.cs`
Bütün uçların kullandığı yanıt biçimleri: saklanabilir gövde, saklanamaz gövde ve problem.

| Fonksiyon | Ne yapar |
|---|---|
| `Answer(request, endpoint)` | Ucu çalıştırır; `InvalidQueryException`'ı nedeniyle birlikte `400`'e çevirir. |
| `Json(…)`, `Csv(request, name, write)` | ETag'li ve bir saat saklanabilen gövde. |
| `Uncached(write)` | ETag'siz, `no-store` gövde (rastgele kayıt). |
| `BadQuery(…)`, `Problem(…)` | Önbelleğe girmeyen `application/problem+json`. |

### `science-service/Http/Utf8Answer.cs`
UTF-8 gövdeli bir `200`. Gövdeyi `FinishedAnswers`'tan alır, ETag, `Cache-Control` ve `Content-Encoding` başlıklarını koyar ve bloklar hâlinde gönderir. ETag tutuyorsa `304`, bellek yoksa `503` döner.

### `science-service/Http/FinishedAnswers.cs`
Yazılmış ve sıkıştırılmış yanıtlar. Veri değişmediği için aynı adresi isteyen herkes aynı baytları okur: dört yüz istemciye tek liste yeter.

| Fonksiyon | Ne yapar |
|---|---|
| `FinishedAnswer.Build(write, compression)` | Gövdeyi yazar, özetini alır, sıkıştırır. Sıkıştırıcının belleği daha gönderim başlamadan geri verilir. |
| `GetAsync(question, build, aborted)` | Bellekteki yanıtı ya da yenisini verir. 64 KB'a kadar yanıtlar paylaşılmaz ve sayılmaz. Bellek dolunca en uzun süredir istenmeyen yanıt atılır; hepsi okunuyorsa ya da sıra 5 saniyede gelmezse `null` döner. Son gelen istek sırada öne geçer. |

### `science-service/Http/PooledBytes.cs`
Havuzdan alınan 64 KB'lık bloklarda duran baytlar ve özetleri.

### `science-service/Http/ServiceCapacity.cs`
Bir sürecin aynı anda taşıdığı yük; hepsi tek yerde. Sayılar `docker-compose.yml` içindeki 512 MB'a göredir (Yapılandırma bölümü).

### `science-service/Http/ServiceBusy.cs`
Dolu servisin `503` yanıtı ve yerleri sayan ara katman (`OpenRequestLimit`).

### `science-service/Http/Delivery.cs`
Yanıtı istemciye varana kadar izler. Kestrel için yanıt, çekirdek onu kabul edince biter; ama çekirdek onu istemci okuyana kadar tutar ve bu da konteynerin belleğidir. Yalnız Linux kalan baytı söyler; başka sistemde bu sınıf bir şey yapmaz.

| Fonksiyon | Ne yapar |
|---|---|
| `Begin(context)` | Bundan sonra bağlantı kapanırsa gönderilmemiş baytlar beklemez, atılır. |
| `CompleteAsync(context, atMost)` | Bağlantı sürüyorsa en çok 4 KB, bu yanıtla bitiyorsa hiç bayt kalmayana kadar bekler. 20 saniyede almayan istemcinin bağlantısını keser. |

### `science-service/Http/Answers.cs`
Arama, sınıflama ve tanınan bileşik yanıtlarının JSON biçimleri (`SearchResult`, `ClassificationEntry`, `KnownCompound`).

### `science-service/Http/Links.cs`
Yanıtlardaki adresleri kuran tek yer. Katalog kendi adresini bilmez.

### `science-service/Http/CsvSupport.cs`
`[AnswersCsv]` işareti ve onu denetleyen süzgeç (`JsonOnlyFilter`): işaretsiz uçta `format=csv` `400` olur.

### `science-service/Http/ClientNetwork.cs`
İstek sınırının neyi saydığı: IPv4'te adres, IPv6'da `/64` ağı.

### `science-service/Http/UnmatchedRequest.cs`
Hiçbir uca uymayan isteğin cevabı: adres varsa `405` ve izin verilen yöntemler, yoksa `404`.

### `science-service/Controllers/ElementsController.cs`
Element uçları: `List`, `Random`, `Compare`, `Get`, `Compounds`, `Neighbors`. Her biri birkaç satırdır.

### `science-service/Controllers/CompoundsController.cs`
Bileşik uçları: `List`, `Random`, `Get`.

### `science-service/Controllers/ReferenceController.cs`
Bütünü anlatan uçlar: `Index`, `Search`, `Classifications`, `Properties`, `Property`, `Coverage`, `OpenApi`.

### `science-service/Controllers/ToolsController.cs`
Hesap uçları: `MolarMass`, `Balance`. Okunamayan metni `400`'e, çözümü olmayan denklemi `422`'ye çevirir.

### `science-service/Element.Science.csproj`
`Data/` dosyalarını ve yayımlanan sözleşmeyi (`web-app/public/openapi.json`) çıktıya koyar. Paket ve proje referansı yoktur.

### `science-service/Dockerfile`
Tek dosyadan iki imaj. `--target api` yalnız servisi derler, Node indirmez. Varsayılan `site` hedefi web uygulamasını hesaplar kapalı derleyip `wwwroot/` içine koyar. Süreç root olmayan kullanıcıyla çalışır ve diske yazmaz.

## Yapılandırma

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `Api__RequestsPerMinute` | `300` | İstemci başına dakikalık `/api` isteği. `0` istemci başına bütün sınırları kapatır, açık yanıt sınırını da. Yalnız önünde sınır koyan bir kapı varsa kapatın (`docker-compose.yml` böyle yapar). |
| `ASPNETCORE_HTTP_PORTS` | `8080` (.NET imajından gelir) | Konteyner içinde dinlenen port. |
| `VITE_PUBLIC_SITE_URL` | `http://127.0.0.1:5080` | Derleme argümanı, yalnız `site` hedefinde: sitenin dışarıdan görünen adresi. |

`site` hedefi web uygulamasını `VITE_ACCOUNTS_ENABLED=false` ve `VITE_API_BASE_URL=/api/v1` ile derler; bunlar `Dockerfile` içinde sabittir. Sır yoktur. Log seviyeleri `appsettings.json` içindedir.

Veriyi değiştirmek için JSON dosyası güncellenir ve imaj yeniden derlenir; çalışan süreç dosyayı bir daha okumaz.

**Yük sınırları.** Ortam değişkeni değildir, koddadır (`ServiceCapacity.cs` ve `Program.cs`): sayılar birbirine ve 512 MB belleğe bağlıdır. Konteynerin belleğini azaltırsanız bunları da azaltın.

| Sınır | Değer | Dolunca |
|---|---|---|
| Açık istek, bütün istemciler | 400 | `503`, `Retry-After: 5` |
| 64 KB'tan büyük yanıtların belleği | 96 MB | Yeni bir büyük yanıta `503`; küçük yanıtlar ve bellekteki listeler gelmeye devam eder |
| Yazılma sırası bekleme | 5 saniye | `503` |
| Açık yanıt, bir istemci (kapının arkasında kapı sayar) | API 40, site dosyası 100 | `429`, `Retry-After: 1` |
| Okuma hızı | Ortalama saniyede yaklaşık 4 KB | Bağlantı kesilir, yanıt yarım kalır |
| Bağlantı | 5000 | Yeni bağlantı yanıtsız kapanır; `/health` için de |
| İstek satırı, başlıkların toplamı | 8 KB, 8 KB | `414`, `431` |

Ölçüm: 512 MB bellekli konteyner, yük aynı makinedeki başka bir konteynerden, istemci başına sınır kapalı. İki sayı varsa ilki 1 işlemciyle, ikincisi işlemci sınırı olmadan. Eski sürüm bu yüklerin çoğunda ölüyordu.

| Yük | `200` | `503` | En çok bellek | En yavaş `/health` |
|---|---|---|---|---|
| Aynı anda 400 tam element listesi, sıkıştırmasız | 400 | 0 | 172 / 158 MB | 0,3 / 0,1 sn |
| Aynı anda 600 tam bileşik listesi, sıkıştırmasız | 400 | 200 | 174 / 215 MB | 0,3 / 0,1 sn |
| Aynı anda 600 istek, her birinde başka `fields` | 256 / 400 | 344 / 200 | 194 / 213 MB | 0,4 / 0,1 sn |
| Aynı anda 3000 tam bileşik listesi | 400 | 2600 | 199 / 219 MB | 0,8 / 0,1 sn |
| 10 saniyede 60 yeni liste, saniyede 1 KB okuyan istemciler, 110 sn (400 sınırının hemen altında) | 552–660 | 0–108 | 187 / 161 MB | 0,1 sn |
| Hiç okumayan 20.000 bağlantı, 30 KB'lık yanıt | – | – | 138 / 136 MB | 0,1 sn |
| 16 MB'ı hızla okuyup duran 390 istemci | 390 | 0 | 166 / 173 MB | 0,2 / 0,1 sn |
| Hepsi birden: okumayan istemciler, bitmeyen başlıklar, istenmemiş gövdeler | – | – | 339 / 358 MB | 1,1 / 0,1 sn |
| Site: bellek listelerle dolu, bütün yerler yavaş okunan dosyalarda, 4300 bitmemiş istek | – | – | 445–478 / 447 MB | 0,7 / 0,1 sn |

Son iki satır en kötü durumdur; 512 MB'a kalan pay odur. Son satırın 22–57 MB'ı dosya önbelleğidir, çekirdek gerekirse geri alır. Okumayan istemciler yerleri doldurduğunda sıradan istekler de `503` alır, bu yüzden istemci başına sınır açık kalmalı ya da önde bir kapı durmalıdır.

## Tasarım ilkeleri

Bu servis yalnız okur. Bu yüzden aşağıda **aggregate, veritabanı işlemi, outbox ya da inbox aramayın: yoktur ve eklenmemelidir.** Aggregate, zamanla değişen bir durumun kuralını korur; burada açılıştan sonra hiçbir şey değişmez. İşlem ve outbox, yarım kalabilecek bir yazmayı korur; burada yazma yoktur. Genel çerçeve: [ADR 0011](../adr/0011-engineering-standard.md), v2'nin neden tek serviste olduğu: [ADR 0010](../adr/0010-science-service-owns-v2.md).

Yerlerini üç şey tutar: geçersiz hâli kurulamayan **kapalı değer tipleri**, açılışta denetlenen **değişmez katalog** ve mimari testiyle korunan **tek yönlü katmanlar**.

**1. Sınırlı bağlam.** Servis bilimsel kaydın sahibidir: değer, birim, kaynak ve bunlar üzerindeki kimya hesapları. Fiyatın ve stok görünümünün (catalog-service), mağaza ürünlerinin (compound-service) ve oyundaki keşiflerin (identity-service) sahibi değildir. Mağazadaki "Su" ile buradaki "Su" ayrı kayıtlardır: birinin fiyat çarpanı, öbürünün PubChem numarası vardır.

| Terim | Anlamı | Koddaki tip |
|---|---|---|
| Kayıt | Bir elementin ya da bileşiğin JSON belgesi | `ScientificCatalog.Records` |
| Katalog | Aynı türden kayıtlar ve onları bulma kuralları | `ScientificCatalog`, `CatalogKind` |
| Özellik | Sıralanıp karşılaştırılabilen sayı; anahtarı, yolu ve birimi vardır | `NumericProperty` |
| Sorgu, koşul | Hangi kayıtlar, hangi sırayla | `RecordQuery`, `RecordFilter`, `SortKey` |
| Arama ifadesi | Harf ve aksandan bağımsız karşılaştırılan metin | `SearchPhrase` |
| Görünüm | Yanıtta hangi alanların olduğu | `Projection` |
| Formül, tür, denklem | Atomlar ve yük; katsayılı bir taraf üyesi; iki taraf | `ChemicalFormula`, `Species`, `Equation` |
| Denkleştirme sonucu | Denk, imkânsız ya da belirsiz | `BalanceResult` |

Bağlam haritası:

```text
PubChem, RSC, NIST, açık lisanslı derlemeler
        |   üst akış; yenileme betikleri (deploy/scripts) çevirir, çalışma anında çağrı yok
        v
science-service/Data/*.json ---> web-app derlemesi (kapsam sayıları, şemalar, çevrimdışı yedek)
        |
        v
 science-service   yayımlanmış dil: web-app/public/openapi.json
        |
        +--> gateway (/api/v2/**) --> tarayıcı, betikler
        +--> kendi sitesi (tek kutu)
```

Hiçbir servise istek atmaz ve hiçbir servis ona bağımlı değildir; kapı yalnız iletir.

**2. DDD.** Alan kodu iki klasördür: `Catalog/` ve `Chemistry/`. Kurallar değer nesnelerinin içindedir ve hepsi kurulurken denetlenir; yanlış bir sorgu kataloğa hiç ulaşmaz.

| Kural | Nerede korunur | Hangi test bekçilik eder |
|---|---|---|
| Atomlar ve yük korunur | `Equation.Balance` | `Random_equations_never_fail_and_every_answer_is_conserved` |
| Denkleştirmenin üç sonucu vardır, belirsizlik tek cevap gibi sunulmaz | `BalanceResult` (gizli kurucu) | `Several_independent_solutions_are_not_one_answer` |
| Mol kütlesi, kaydın kendi kütlesiyle tutar | `MolarMass`, `decimal` | `Every_snapshot_compound_parses_to_its_own_composition_and_mass` |
| Okunamayan formül konumuyla reddedilir | `FormulaReader` | `Unreadable_formulas_name_the_position_and_the_reason` |
| Ters ya da sonsuz aralık kurulamaz | `PropertyRange` kurucusu | `AnImpossibleRangeCannotBeCreated` |
| Sayfa 1 ile 250 arasındadır | `PageRequest` kurucusu | `APageOutsideTheLimitsCannotBeCreated` |
| Olmayan değer hiçbir aralığa girmez ve en sona sıralanır | `PropertyRange.Includes`, `SortKey` | `ARangeIncludesItsLimitsAndNeverAMissingValue`, `Sort_puts_missing_values_last_in_both_directions` |
| Tanımlanan her süzgeç gerçekten okunur | `CatalogKind.Filters`, `CatalogRequest` | `EveryFilterOfAKindIsReadFromTheQuery` |
| Sözleşme ile servis ayrışmaz | `openapi.json` | `OpenApiContractTests` |
| 118 element yoksa açılmaz | `ScienceData` | `Any_other_number_of_elements_stops_the_start` |

Alan olayı yoktur, çünkü bu serviste bir şey olmaz; yalnız sorulur.

**3. SOLID ve OOP.**

- **S:** `CatalogRequest` sorguyu okur, `ScientificCatalog` bulur, `CatalogResponses` yazar. Yeni bir çıktı biçimi kataloğa, yeni bir koşul yanıt yazımına dokunmaz.
- **O:** yeni bir sayısal özellik `NumericProperty` listesine bir satırdır; sıralama, aralık, karşılaştırma, istatistik ve CSV onu kendiliğinden alır. Yeni bir koşul yeni bir `RecordFilter` alt sınıfıdır.
- **L:** kalıtım yalnız kapalı kümelerdedir (`RecordFilter`, `BalanceResult`). Her koşul aynı soruya cevap verir; katalog hangisi olduğunu sormaz.
- **I:** kimya, element kaydının tamamını değil dört alanlı `ChemicalElement`'i görür.
- **D:** `Catalog/` ve `Chemistry/` web çerçevesini tanımaz; bağımlılık içe doğrudur. Port ve arayüz yoktur, çünkü dış dünya yoktur: veritabanı, kuyruk, saat ya da başka servis çağrılmaz. Testler gerçek veriyle çalışır.
- **OOP:** bütün tipler değişmezdir ve geçerli kurulur. Karar veriyi tutan tiptedir (`phrase.Matches`, `filter.Includes`, `equation.Balance`), çağıran sormaz.

**4. ACID yerine değişmezlik.** Yazma olmadığı için atomiklik, yalıtım ve kalıcılık sorusu doğmaz. Geriye iki soru kalır:

| Soru | Cevap |
|---|---|
| Aynı anda okuyan istekler birbirini bozar mı? | Hayır. Kayıtlar sunucu açılmadan tam olarak kurulur ve bir daha yazılmaz; kilit yoktur. |
| Yanıtın yarısı eski, yarısı yeni veriden gelebilir mi? | Hayır. Süreç boyunca tek veri vardır; yenisi yeni imajla gelir. |
| Önbellek eski yanıtı verir mi? | En çok bir saat. Sonra ETag sorulur: veri değiştiyse yeni gövde, değişmediyse `304` döner. |
| Süreç istek ortasında ölürse? | Hiçbir şey yarım kalmaz; istemci aynı isteği yeniden gönderir. |
| İki kopya çalışırsa? | Aynı imaj aynı baytları ve aynı ETag'i üretir. Yalnız sınırlar kopya başına sayılır. |

**5. TDD.** Testler `deploy/tests/Element.Science.Tests/` altındadır, Docker istemez ve gerçek veriyle çalışır (659 durum, birkaç saniye). On test yalnız Linux'ta çalışır, çünkü çekirdeğin bağlantı bilgisine bakar; Windows'ta atlanır, CI'da koşar.

| Katman | Dosyalar |
|---|---|
| Kurallar (G/Ç yok) | `CatalogEngineTests`, `FinishedAnswersTests`, `Chemistry/ChemicalFormulaTests`, `Chemistry/EquationTests`, `Chemistry/MolarMassTests` |
| Açılış denetimi | `ScienceDataTests` (eksik, fazla, yarım dosya) |
| Uçlar, bellekte açılan servisle | `ScienceApiTests`, `ScientificCatalogTests`, `SearchTests`, `ToolsEndpointTests` |
| Sunucu davranışı | `ScienceHostTests` (sınır, başlıklar, site); gerçek soketle `TransportTests` (HEAD, her sıkıştırma aynı gövdeye açılır) ve `OverloadTests` (okumayan istemciler, dolu servis) |
| Sözleşme | `OpenApiContractTests` |
| Mimari | `ArchitectureTests` |

Testlerin kuralı gerçekten tuttuğu, kural bilerek bozularak denendi:

| Bozulan kural | Kırmızıya dönen test |
|---|---|
| Aralığın alt sınırı dahil değil | `ARangeIncludesItsLimitsAndNeverAMissingValue`, `Range_is_inclusive_and_leaves_out_missing_values` |
| Değersiz kayıt başa sıralanır | `Sort_puts_missing_values_last_in_both_directions`, `Sort_takes_several_keys_and_knows_the_turkish_alphabet` |
| Denkleştirme yükü saymaz | `Finds_the_textbook_coefficients` ve beş test daha |
| Her bağlantının `X-Forwarded-For`'una güvenilir | `Only_a_private_peer_may_name_the_client` |
| Alan kodu `HttpContext` kullanır | `DomainTypesDoNotKnowTheWebFrameworkOrTheEdge` |
| Açılışta element sayısına bakılmaz | `Any_other_number_of_elements_stops_the_start` |
| Yanıt bitmeden yer boşalır | `A_small_answer_is_open_too_until_its_reader_has_it` |
| `/health` da yer ister | `When_every_place_is_taken_new_requests_are_refused_but_health_is_not` |

Yeni bir süzgeç (ör. bileşiklerde CAS numarası) önce testle eklenir:

1. `ScienceApiTests` içine davranış yazılır: `/api/v2/compounds?cas=7732-18-5` tek kayıt döner. Kırmızıdır, çünkü bilinmeyen parametre yok sayılır ve liste süzülmez.
2. `CatalogKind.Compounds.Filters` listesine `"cas"` eklenir. Şimdi `EveryFilterOfAKindIsReadFromTheQuery` de kırmızıdır: "declared in CatalogKind but not read here".
3. `RecordFilter.cs` içine `CasFilter`, `CatalogRequest.KindFilters` içine bir satır yazılır. İkisi de yeşile döner.
4. Parametre `web-app/public/openapi.json` dosyasına örneğiyle yazılır; `OpenApiContractTests` örneği çalıştırır.

**6. Bilinen sınırlar ve bilinçli tercihler.**

- Kayıtlar tipli sınıflar değil JSON düğümleridir. Bir elementte yüzden çok alan vardır ve yanıt kaydın kendisidir; her alana bir sınıf özelliği yazmak aynı bilgiyi iki kez tutmak olurdu. Biçimi `OpenApiContractTests` her tam kayıtta denetler.
- Arama bütün kayıtları gezer. Birkaç yüz kayıtta dizin kurmak kazanç getirmez.
- Yük sınırları süreci korur, herkese yanıt sözü vermez. Çok sayıda adresten gelen okumayan istemciler bütün yerleri tutarsa başkaları `503` alır; 5000 bağlantı açılırsa `/health` de cevapsız kalır. Bunu ancak öndeki kapı ya da ağ durdurur.
- Bilinmeyen sorgu parametresi yok sayılır. Yazım hatası olan bir süzgeç hata vermez, süzmez.
- `/api/v2/coverage` anahtarları camelCase'dir (`retrievedAt`). Diğer yanıtlardan eskidir; bozmamak için böyle kaldı.
- Sıralamada `category` gibi metin alanları yoktur, yalnız ad, kısa anahtar ve sayılar vardır.
- `error` metinleri İngilizcedir; API uluslararası kullanılır, arayüz kendi Türkçe metinlerini yazar.
- Sınırlar süreç belleğindedir; ikinci bir kopya ikinci bir hak verir.
- Hesaplanan sayılar bir laboratuvar değeri değildir: mol kütlesi kayıttaki atom kütlelerinden toplanır, denkleştirme tepkimenin gerçekten olduğunu söylemez.

## Testler

```powershell
dotnet build science-service/Element.Science.csproj
dotnet test deploy/tests/Element.Science.Tests/Element.Science.Tests.csproj
```

Çalışan bir adresi denetlemek için (kapının arkasında `http://localhost:5000`):

```bash
SCIENCE_API_BASE=http://127.0.0.1:5080 node deploy/scripts/test-scientific-api.mjs
```

Hangi dosyanın neyi sınadığı yukarıda, Tasarım ilkeleri bölümündedir. Siteyle birlikte davranışı (kayıt sayfası, laboratuvar, API kapalıyken yedek veri) `web-app/e2e/` altındaki Playwright testleri sınar; servisi kendileri açarlar: `npm --prefix web-app run test:e2e`.
