# Bilimsel katalog ve ana sayfa uygulaması

## Ürün akışı

`/periodic` periyodik tabloyu gösterir: 118 hücre, aile renkleri ve değer mercekleri, Türkçe/İngilizce arama, aile filtresi, klavyeyle gezinme, önizleme ve telefonda kart görünümü. Ana sayfa tablodan bir satır gösterir ve oraya götürür. Bir element kendi bilimsel kaydına (`/element/:symbol`) açılır. `/compounds` bileşik aramasını, `/compound/:slug` moleküler, fiziksel, güvenlik ve farmakoloji bölümlerini gösterir. Kaynak bağlantıları, eksik alan görünümü ve JSON indirme iki kayıt sayfasında da vardır.

## Servis sorumlulukları

- science-service: v2'nin tek sahibi ([ADR 0010](../docs/adr/0010-science-service-owns-v2.md)). 118 element, 354 NIST izotop kaydı ve 214 bileşik; sorgu doğrulama, alan seçimi, arama, sayfalama, ETag, sıkıştırma, kimya araçları. 214 kayıt 212 farklı PubChem CID'ye karşılık gelir: HCHO ile CH₂O ve NaClO ile NaOCl aynı maddelerin iki yazımıdır, tekil adresleri korunur. Preparat, ticari ürün ve allotrop kayıtları bu koleksiyona karıştırılmaz.
- Gateway: `/api/v2/**` için GET, HEAD ve OPTIONS'ı science-service'e iletir; her siteye açık CORS ilkesi ve istek sınırı buradadır. Yanıtı science-service sıkıştırır.
- Web: bilimsel listeyi ve kaydı yalnız ihtiyaç anında ister. Fiyat akışı (`/api/v1/market/stream`, EventSource) yalnız mağaza sayfalarında açılır.
- catalog, compound, identity, order, wallet, inventory, shipment ve notification v1 sözleşmeleriyle simülasyonu sürdürür. Bilimsel kayıt okumak için hesap açmak, anahtar üretmek veya sipariş vermek gerekmez.

## v2 sözleşmesi

Listeler varsayılan `view=summary`, tekil kayıtlar `view=full` döndürür. Element kimliği sembol (`fe`), atom numarası (`26`) veya kalıcı kimlik (`fe-26`) olabilir. Bileşiklerde slug (`aspirin`) veya CID (`2244`) kullanılır.

```http
GET /api/v2/elements?view=summary&pageSize=250
GET /api/v2/elements/fe
GET /api/v2/elements/fe?view=summary&include=isotopes,provenance
GET /api/v2/elements/fe?fields=symbol,names.tr,atomic_properties.radii_pm
GET /api/v2/elements?q=demir&block=d
GET /api/v2/compounds?contains=fe,o&sort=-molecular_weight
GET /api/v2/compounds/2244?fields=names,molecular_properties,safety
```

`fields`, `view` ve `include` üzerinde önceliklidir. Nesneler noktalı yollarla, diziler bütün olarak seçilir. En fazla 32 yol ve altı derinlik seviyesi kabul edilir. Boş/yanlış alanlar ve geçersiz sayfalama 400; bulunmayan kimlik 404 döndürür. `pageSize` 1 ile 250 arasındadır, varsayılanı 30'dur. `info.next/prev`, filtre ve alan seçimini koruyan köke göreli bağlantılardır. `q`, Türkçe harflerin ASCII karşılıklarını da arar; farklı filtreler birlikte uygulanır. Bütün uçlar ve parametreler: [kılavuzun science sayfası](../docs/kilavuz/science.md) ve `/api/v2/openapi.json`.

Başarılı bilimsel yanıtlar bir saatlik `public` önbellek ve temsil bazlı zayıf ETag taşır; eşleşen `If-None-Match` 304 döndürür. Rastgele kayıt uçları önbelleğe alınmaz. Hesap, kasa ve sipariş rotalarına ortak önbellek veya açık CORS uygulanmaz. v2 alan adları snake_case biçimindedir.

## Kaynaklar, kapsam ve eksik veriler

PubChem PUG REST periyodik tablosu ve moleküler tanımlayıcıları, RSC sayısal atomik/mekanik verileri, NIST izotop bileşimleri kullanılır. PubChem PUG View deney kayıtları kaynak ve koşullarıyla korunur. Kaynaklar her tam kaydın `provenance` bölümündedir. Türkçe adlar ve tablo yerleşimi editöryeldir.

Kaynakta standart atom ağırlığı tek sayı ve belirsizlikle verildiğinde NIST kullanılır; aralık veya bilinmeyen durumda PubChem'in bildirdiği atom kütlesi korunur. PubChem Li, S ve Br değerlerini fazla yuvarladığı için bu üç elementte IUPAC/CIAAW kısaltılmış değeri kullanılır. Tam elektron dizilimi, kaynak kısa diziliminin soy gaz çekirdeği açılarak hesaplanır; elektron toplamı atom numarasıyla doğrulanmadan yayımlanmaz. Kabuk dolulukları aynı dizilimden türetilir. İyonlaşma enerji dizisi RSC; kaynakta bulunmayan dizilerde PubChem ilk enerji değeridir. Enerji, sıcaklık, yarıçap ve ısı kapasitesi dönüşümleri kayıtta açıklanır.

Bu sürümde 118 CAS kaydı, 85 element için birden fazla iyonlaşma enerjisi, 85 özgül ısı kapasitesi ve 62 sayısal hacim modülü vardır. 214 bileşiğin 213'ünde yapı tanımlayıcıları (InChI, SMILES), 214'ünde CAS numarası, 191'inde erime noktası, 195'inde yoğunluk, 191'inde GHS tehlike kodu, 72'sinde NFPA 704 ve 45'inde OSHA sınırı vardır. NIST dizisi tüm radyoaktif izotopların eksiksiz listesi değildir.

Bir alanın şemada bulunması, doğrulanmış değerinin bulunduğu anlamına gelmez. Element görünümü, değerlik elektronu, manyetik düzen, Curie sıcaklığı, köken, evren/Güneş sistemi/insan vücudu bolluğu ile bileşiklerde sayısal LD50, ACGIH TLV ve yarı ömür alanları kaynak eklenene kadar `null` kalır. LD50 raporları kaynağın kendi metniyle alıntılanır; yarı ömür için kaynak bağlantıları vardır. `null`, sıfır veya güvenli anlamına gelmez. Örneğin aspirinde farklı oral sıçan LD50 raporları tek sayıya indirgenmez. Doğal izotop bolluğundan kararlılık/bozunma çıkarılmaz; bu alanlar NUBASE2020'den gelir. Yoğunluk, kaynak koşul belirtmiyorsa STP olarak etiketlenmez. Yükseltgenme, değerlik ve blok sınıflandırmasında yöntem farkları olabilir; mevcut tablonun seri yerleşimi korunur.

## Boş alanları dolduran referans verisi

`deploy/data/element-reference-data.json`, PubChem, RSC ve NIST'in vermediği alanları doldurur. Yalnız kullanılan değerleri taşır; sürüm, lisans, SHA-256, kaynak sütunu, birim dönüşümü ve birincil kaynak dosyanın içindedir. `deploy/scripts/apply-element-reference-data.mjs` bu dosyayı snapshot'a uygular; yenileme betiği aynı adımı kendisi çağırır.

| Kaynak | Lisans | Alanlar |
| --- | --- | --- |
| mendeleev 1.4.0 | MIT | nadir yükseltgenme basamakları, Allen elektronegatifliği, deneysel/çift/üçlü bağ yarıçapı, üçlü ve kritik nokta, molar ısı kapasitesi, buharlaşma entalpisi (metaller), kabuk ve okyanus bolluğu, yarı ömür, spin, bozunma biçimi |
| pymatgen-core 2026.12.15 | MIT | terim sembolü, hesaplanan yarıçap, sertlik, esneklik, ses hızı, özdirenç, ısıl iletkenlik, ısıl genleşme, kırılma indisi |
| chemicals 1.5.2 | MIT | erime entalpisi, buharlaşma entalpisi, erime noktasındaki sıvı yoğunluğu |
| Crystallography Open Database | CC0 | ölçülmüş kristal yapı; her kayıtta COD numarası ve dergi künyesi |
| Wikidata | CC0 | keşfedenler |

Kurallar:

- Yalnız `null` alan doldurulur. Dolu alan farklıysa korunur ve betik bunu yazar. İstisna, dosyadaki `corrections` listesidir; her düzeltmenin eski değeri, yeni değeri, kaynağı ve gerekçesi oradadır.
- `excluded` listesi, kaynakta bulunduğu hâlde alınmayan değerleri nedeniyle birlikte tutar: tahmin, alt sınır, yanlış allotrop, birbiriyle çelişen modül, basım hatası.
- Hacim, sertlik ve bağ yarıçapı alanlarında atom numarası 100 ve üstü boş bırakılır; bu elementlerde ölçüm yoktur.
- Allotrop, sıcaklık ve mol tabanı kaydın `provenance.notes` alanında, kristal ölçüm koşulu `crystallography.conditions` alanındadır. `provenance.sources[].fields`, o kayıtta hangi alanın hangi kaynaktan geldiğini tek tek yazar.
- Elektrik iletkenliği ölçüm değil, özdirencin tersidir (4 anlamlı basamak).
- Köken alanı boştur: açık kaynaktaki metinler İngilizcedir ve hatalıdır; makine çevirisi eklenmez.
- Kristal hücre, yoğunluk ile; molar ısı kapasitesi, özgül ısı ile; yarı ömür ve spin, IAEA ENSDF ile; terim sembolü, NIST ASD ile karşılaştırılarak doğrulanmıştır.

Yeni değer eklemek için JSON dosyasında ilgili `fields` girdisine sembol ve değer yazın, sonra:

```powershell
node deploy/scripts/apply-element-reference-data.mjs   # ikinci çalıştırma fark üretmez
node web-app/scripts/write-schema.mjs
node web-app/scripts/write-coverage.mjs
```

## Bileşik verisi: PubChem'den ne alınır

`refresh-scientific-catalog.mjs --compounds`, `web-app/src/data/known-compounds.json` içindeki her bileşiğin kaydını PubChem'den kurar (`pubchem-compounds.mjs`). Türkçe ad, anlatım, gösterim formülü, bileşim ve slug bu dosyadan gelir; yenileme onlara dokunmaz.

- **Önce kimlik.** PubChem'deki formül bizimkiyle aynı atomları içermiyorsa ya da kaydın adı tanınmıyorsa betik durur. Yanlış CID, sayfaya başka bir maddenin tehlikesini yazar.
- **İfadenin sahibi.** PubChem bir CID altında başka maddelerin ifadelerini de tutar (hidrat, karışım, boya, yanlış eşleşme). Bir ifade yalnız kaynağı bizim bileşiğin adını taşıyorsa alınır. Kuralın tanımadığı ad betiği durdurur; karar `deploy/data/pubchem-review.json` içine yazılır: `same` (aynı madde), `other` (başka madde), `unused_values` (alınmayan değer ve gerekçesi), `cas_cid`, `unused_fields`, `note`.
- **CAS.** Her kayıtta en çok bir numara vardır: denetim basamağı doğru olan ve en çok kaynağın verdiği numara. Bileşiği kendi adıyla anan kaynaklar önce sayılır. Eşitlikte liste boş kalır.
- **GHS.** Kodlar yalnız "GHS Hazard Statements" satırlarından gelir. Bildirimciler ayrıştığında bütün kaynakların kodları birleştirilir; bu yüzden liste tek bir ürünün etiketi değildir. Boş liste "bildirilmedi" demektir, "güvenli" demek değildir; bu not her kayıttadır. Yalnız ECHA'nın bildirdikleri `safety.ghs.non_commercial` içinde ayrıca durur.
- **Deney değerleri.** Alan başına en çok dört ifade, kaynağın kendi metniyle alınır; SI birimli sayılar öndedir. Yer tutucular, birimsiz sayılar, çözelti ve hidrat değerleri alınmaz.
- **Mol kütlesi**, element dosyasındaki atom kütlelerinin toplamıdır; `/api/v2/tools/molar-mass` ile aynı sonucu verir.
- **Boş kalan alanlar** kaydın `provenance.notes` alanında adlarıyla yazılır. Diboran (`b2h6`) kaydında yapı bilgisi boştur, çünkü PubChem bu CID'de iki ayrı BH₃ çizer. Tungsten karbürün (`wc`) CAS numarası başka bir CID'den gelir.

### Kaynakların lisansı

Proje ve API ticari değildir (`docs/API-TERMS.md`). Lisansı ticari kullanımı yasaklayan kaynağın ifadesi yine de kayda alınmaz: bu lisansların çoğu yeniden yayımlamayı da kısıtlar ve alıntı, veriyi alan herkeste serbest kalmalıdır. Tek istisna ECHA'nın GHS kodlarıdır; ticari olmayan kullanım onların şartını karşılar. Kural tek dosyadadır: `deploy/data/source-licenses.json`.

- `not_quoted`: ifadesi alınmayan kaynaklar. Dört ifadelik yer, sıradaki izinli kaynağa geçer. Neyin bu yüzden eksik olduğu kaydın `provenance.notes` alanında yazar.
- `ghs_codes_from`: `not_quoted` içinde olduğu hâlde GHS kodları alınan kaynaklar; bugün yalnız ECHA. 28 bileşiğin tehlikesini yalnız ECHA bildirir ve eksik bir uyarı, lisans sorusundan daha ağırdır. Yalnız bu kaynağın bildirdiği kodlar `safety.ghs.non_commercial` içinde işaretlidir.
- `sources`: her kaynağın lisansı, bağlantısı, ticari kullanım yanıtı ve dayanağı. Listede olmayan bir kaynak alıntılanacaksa betik durur; önce lisansını bulup yazın.
- Kaynağa verilen bağlantı ile CAS numarası ve ölçülmüş sayı gibi tekil bilgiler bu kuralın dışındadır. RSC'den yalnız sayılar alınır; Young ve kayma modülünün metin hâli (`*_modulus_reported`) bu yüzden boştur.
- Her kayıt, kaynağını lisansıyla gösterir: veri için `provenance.sources`, alıntı için `provenance.quoted_sources`.

Kararı değiştirmek için listeyi düzeltin ve betiği önbellekle çalıştırın (`--compounds`; RSC için bütün betik):

| İstenen | Düzenleme | Sonuç |
| --- | --- | --- |
| ECHA'nın kodları da çıksın | ECHA'yı `ghs_codes_from` listesinden silin | GHS kodu olan bileşik 191'den 163'e iner. UO₂, SO₃, OF₂, IF₅ ve HNO₂ gibi tehlikeli maddelerin listesi boşalır; kaydın notu nedenini ve ECHA'nın adını yazar. `A_dangerous_compound_lists_its_hazard_codes` testi bunu haber vermek için düşer; karar kesinse testi de silin. |
| ECHA'nın kodları geri gelsin | ECHA'yı `ghs_codes_from` listesine yazın | Bugünkü durum: 191 bileşikte kod, yalnız ECHA'nın bildirdikleri işaretli. |
| Başka bir kaynak alıntılansın | Adını `not_quoted` listesinden silin | İfadeleri, dört ifadelik yerlere sırasıyla girer. |

Durum, 23 Aralık 2026 (ayrıntı ve dayanak dosyada):

| Kaynak | Lisans | Ticari kullanım | Kayıtlarda |
| --- | --- | --- | --- |
| PubChem | [Public domain (US government)](https://www.ncbi.nlm.nih.gov/home/about/policies/) | evet | evet |
| Hazardous Substances Data Bank (HSDB) | [Public domain (US government)](https://www.nlm.nih.gov/web_policies.html) | evet | evet |
| CAMEO Chemicals | [CAMEO Chemicals terms and conditions](https://cameochemicals.noaa.gov/help/reference/terms_and_conditions.htm) | **belirsiz** | evet |
| ILO-WHO International Chemical Safety Cards (ICSCs) | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) | evet | evet |
| NITE-CMC | [NITE-CHRIP terms of use](https://www.chem-info.nite.go.jp/en/chem/chrip/chrip_search/html/condUse.html) | evet | evet |
| European Chemicals Agency (ECHA) | [ECHA legal notice, non-commercial use only](https://echa.europa.eu/legal-notice) | **hayır** | yalnız GHS kodları |
| Regulation (EC) No 1272/2008 of the European Parliament and of the Council | [EUR-Lex reuse (Decision 2011/833/EU), consolidated texts CC BY 4.0](https://eur-lex.europa.eu/content/legal-notice/legal-notice.html) | evet | evet |
| EU Food Improvement Agents | [EUR-Lex reuse (Decision 2011/833/EU), consolidated texts CC BY 4.0](https://eur-lex.europa.eu/content/legal-notice/legal-notice.html) | evet | evet |
| Hazardous Chemical Information System (HCIS), Safe Work Australia | [CC BY 4.0, © Commonwealth of Australia](https://www.safeworkaustralia.gov.au/copyright) | evet | evet |
| Occupational Safety and Health Administration (OSHA) | [Public domain (US government)](https://www.dol.gov/general/aboutdol/copyright) | evet | evet |
| PAC Chemical Database, U.S. Department of Energy | [Public domain (US government)](https://www.energy.gov/web-policies) | evet | evet |
| The National Institute for Occupational Safety and Health (NIOSH) | [Public domain (US government)](https://www.cdc.gov/other/agencymaterials.html) | evet | evet |
| ChEMBL | [CC BY-SA 3.0](https://creativecommons.org/licenses/by-sa/3.0/) | evet | evet |
| DrugBank | [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/) | **hayır** | yalnız bağlantı |
| Human Metabolome Database (HMDB) | [CC BY-NC 4.0](https://www.hmdb.ca/about) | **hayır** | hayır |
| Toxin and Toxin Target Database (T3DB) | [Commercial use only with permission](http://www.t3db.ca/downloads) | **hayır** | yalnız bağlantı |
| Haz-Map, Information on Hazardous Chemicals and Occupational Diseases | All rights reserved, personal use only | **hayır** | yalnız bağlantı |
| Joint FAO/WHO Expert Committee on Food Additives (JECFA) | [CC BY-NC-SA 3.0 IGO](https://www.who.int/about/policies/publishing/copyright) | **hayır** | hayır |
| NORMAN Suspect List Exchange | [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) | evet | yalnız bağlantı |
| UniProt | [CC BY 4.0](https://www.uniprot.org/help/license) | evet | evet |
| Royal Society of Chemistry | [Personal, non-commercial, non-public use only](https://periodic-table.rsc.org/Help/References) | **hayır** | yalnız sayılar |
| NIST | [NIST data licence, royalty-free](https://www.nist.gov/open/license) | evet | evet |
| CIAAW / IUPAC | [© CIAAW/IUPAC, 2007-2026, reuse with acknowledgement](https://www.ciaaw.org/impressum.htm) | **belirsiz** | evet |
| mendeleev 1.4.0 | [MIT, Copyright (c) 2015 Lukasz Mentel](https://pypi.org/project/mendeleev/1.4.0/) | evet | evet |
| pymatgen-core 2026.12.15 | [MIT, Copyright (c) 2011-2012 MIT & The Regents of the University of California, through Lawrence Berkeley National Laboratory](https://pypi.org/project/pymatgen-core/2026.12.15/) | evet | evet |
| chemicals 1.5.2 | [MIT, Copyright (C) 2016-2021 Caleb Bell](https://pypi.org/project/chemicals/1.5.2/) | evet | evet |
| Crystallography Open Database | [CC0 1.0](https://www.crystallography.net/cod/) | evet | evet |
| Wikidata | [CC0 1.0](https://www.wikidata.org/wiki/Wikidata:Licensing) | evet | evet |

"Belirsiz" kaynaklar kullanılır; karar proje sahibinindir. NFPA 704 dereceleri HSDB ve OSHA'dan alınır, ancak CAMEO'nun koşulları bu derecelerin NFPA'ya ait olduğunu söyler.

Yeni bileşik eklemek için `known-compounds.json` dosyasına yazın, sonra:

```powershell
node deploy/scripts/refresh-scientific-catalog.mjs --compounds   # ikinci çalıştırma fark üretmez
node deploy/scripts/refresh-atlas.mjs --fetch --structures-only  # eksik ya da CID'i değişen yapı görselleri
node web-app/scripts/write-schema.mjs
node web-app/scripts/write-coverage.mjs
```

## Yenileme ve doğrulama

```powershell
node deploy/scripts/refresh-scientific-catalog.mjs   # yalnız bileşikler ya da değişen lisans listesi için --compounds
# Dış kaynakları tekrar almak için --force; varsayılanda artifacts/science-cache (ya da SCIENCE_CACHE) tekrar kullanılır.
./deploy/scripts/start-local.ps1 -Configuration Science
node deploy/scripts/test-scientific-api.mjs
./deploy/scripts/test-unit.ps1 -Configuration Science
npm --prefix web-app run build
npm --prefix web-app run lint
```

Kaynak HTTP hataları sessizce boş kayıt üretmez; yenileme başarısız olur. Snapshot dosyaları build/publish çıktısına kopyalanır; API okumaları dış kaynaklara istek atmaz. Yeni snapshot'ın etkinleşmesi için ilgili servisi yeniden derleyip başlatın. `Science` derleme yapılandırması, yerel Release çıktısını kilitleyen araçlardan bağımsız doğrulama sağlar. İnternetten erişim için mevcut Docker public profili bir sunucu üzerinde yayınlanmalıdır; localhost, internete yayın anlamına gelmez.
