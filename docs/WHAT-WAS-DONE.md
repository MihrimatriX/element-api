# Ne yapıldı?

İş paketleri, en yenisi üstte. Her madde o günü anlatır; sistemin bugünkü hâli [kılavuzdadır](./kilavuz/README.md). API'yi kullananı etkileyen değişikliklerin ayrıntısı: [API-CHANGELOG.md](./API-CHANGELOG.md).

## 23 Aralık 2026 — bilim API'si tek sahipte, her serviste mühendislik turu

- `/api/v2` catalog ve compound'dan science-service'e taşındı ([ADR 0010](./adr/0010-science-service-owns-v2.md)). Arama, karşılaştırma, sınıflar, özellik sıralaması, mol kütlesi, denklem denkleştirme ve CSV eklendi.
- Element verisindeki boşluklar açık lisanslı kaynaklarla dolduruldu, yanlış değerler düzeltildi.
- Her servis DDD, TDD, SOLID ve ACID ölçüsüyle gözden geçirildi ([ADR 0011](./adr/0011-engineering-standard.md)): kurallar tek yerde, veritabanı kısıtları kuralları tekrarlıyor, mimari testler katmanları koruyor.
- Belgeler koda göre yeniden yazıldı.
- Yanıtı okumayan ya da çok yavaş okuyan istemciler Caddy, gateway ve science-service'i çökertebiliyordu. Üçüne de sınır kondu; ölçümler ve Caddy'de kalan sınır [PUBLIC-HOST.md](./PUBLIC-HOST.md) ile [bilim servisi sayfasında](./kilavuz/science.md). Caddy 2.9'dan 2.11'e geçti.
- MassTransit 8.3.4'ten 8.5.5'e geçti: eski sürüm veritabanı kapalıyken durmadan yeniden deniyor ve saniyede yaklaşık bin günlük satırı yazıyordu.
- Veritabanı konteyneri birkaç dakika kapalı kalırsa kargo ve katalog mesajları artık park edilmiyor. Önceden ödenmiş bir sipariş iptal ediliyor, silinen bir hesabın kargo kaydı kalıyordu. Kesintide v1 uçları 5 saniyede `503` ve `Retry-After` döner.

- Ürünün ticari kullanılmayacağı kararlaştırıldı; [şartlar](./API-TERMS.md) ve site bunu yazar.
- Üç yeni kılavuz: [kullanım](./kilavuz/kullanim.md), [mimari](./kilavuz/mimari.md), [teknoloji](./kilavuz/teknoloji.md). Örneklerin hepsi çalışan sistemde denendi.
- Kesintide yanlış cevap veren yerler düzeltildi: cüzdan fiyatı soramayınca, kimlik servisi posta gönderemeyince ve gateway arkadaki servise ya da Redis'e ulaşamayınca `503`/`502`, okunur bir gövde ve `Retry-After` döner. Silinen hesaba gelen ödeme mesajı artık hata kuyruğuna düşmez.
- Yerelde bütün portlar yalnız `127.0.0.1`'e bağlıdır; kimlik servisi de artık root kullanıcısıyla çalışmaz.
- Sipariş servisi PostgreSQL ya da RabbitMQ kapanınca artık çıkmıyor; bekliyor ve dönünce kaldığı yerden sürüyor.
- Kapanmayıp donan bir veritabanı ya da mesaj kuyruğu da fark ediliyor: sorgunun ve kalp atışının sınırı var. Önceden giriş 30 saniye bekletiyor, Java servislerinde bir iş parçacığı sonsuza kadar asılı kalabiliyordu.
- v1'de olmayan adres, yanlış yöntem ve eksik oturum da açıklamalı bir gövdeyle yanıtlanıyor; önceden gövde boştu.
- Denendi: her parça tek tek durduruldu ([tablo](./kilavuz/mimari.md#bir-parça-kapanırsa)), altı servis ikinci kopyasıyla çalışırken beş konteyner sipariş ortasında öldürüldü, yayın düzeni gerçek HTTPS ile açıldı.

## 22 Aralık 2026 — anahtarsız bilim API'si

- Sorgu kurucu (`/docs`), güncel OpenAPI belgesi ve atlası tek başına yayınlama adımları.
- PubChem numarası düzeltmeleri; aynı maddenin iki yazımı laboratuvarda birlikte açılıyor.

## 4 Aralık 2026 — park edilen mesajlar görünür

- `GET /api/v1/status/messages`: bütün denemelerden sonra bekleyen mesaj varsa `503`.

## 30 Kasım 2026 — piyasa, hesap ve oturum

- Stok tek kaynaktan geliyor ([ADR 0004](./adr/0004-stock-single-source.md)); fiyatlar canlı akışla ve webhook'la duyuruluyor ([ADR 0005](./adr/0005-price-events-stream-and-webhooks.md)).
- Hesap silme cüzdan, sipariş ve kargoya da ulaşıyor ([ADR 0006](./adr/0006-account-deletion-reaches-every-service.md)).
- Gateway doğrulanan API anahtarını 30 saniye hatırlıyor, iptal hemen etkili ([ADR 0007](./adr/0007-api-key-cache-with-revoked-mark.md)).
- Sipariş iptali ([ADR 0008](./adr/0008-order-cancellation-is-a-failed-order.md)) ve cüzdan hareket defteri.
- Web oturumu httpOnly çerezlerde ([ADR 0009](./adr/0009-web-session-in-httponly-cookies.md)).
- RabbitMQ 3.13'ten 4.4'e geçiş ([runbook](./runbooks/RABBITMQ-4.md)).

## 28 Kasım 2026 — birleştirme kapısı GitHub Actions

- Kapı Jenkins'ten GitHub Actions'a taşındı; işler değişen yollara göre çalışıyor ([CI-GITHUB.md](./CI-GITHUB.md)).

## 14 Kasım 2026 — yayın hazırlığı

- Tek komutla sunucu kurulumu (`server-up.sh`) ve yayındaki siteye salt okunur kontrol (`test-public.mjs`).
- Tek hata biçimi (`application/problem+json`), servis başına veritabanı kullanıcısı, haftalık stok takviyesi, Spring Boot 4.

## 2 Ekim 2026 — Mineral arayüzü, okunabilirlik turu, sistem kılavuzu, testler

Dal `redesign`. Kullanıcının isteği: her satır temiz ve anlaşılır olsun, üst düzey cila.

- Servisler: her serviste davranışı değiştirmeyen okunabilirlik turu (gateway, shared-lib, science, catalog, compound, identity, order, wallet, inventory, shipment, notification, deploy/altyapı).
- Sistem kılavuzu: `docs/kilavuz/` altında giriş sayfası, servis başına bir sayfa, `altyapi.md` ve `web-app.md`. Her sayfa aynı kalıpta: ne işe yarar, uçlar, mesajlar, dosya dosya kod haritası, yapılandırma, testler. Uygulamada `/kilavuz` adresinde aranabilir olarak okunur; `web-app/scripts/write-guide.mjs` sayfaları `src/data/guide.json` dosyasına çevirir (git'e girmez, dev/build/test öncesi yeniden üretilir).
- Arayüz: "Mineral" tasarım sistemi. Yalnız koyu tema, tek vurgu rengi kuprit, Bricolage Grotesque + Geist + Geist Mono. Jetonlar `web-app/src/styles.css`, bileşenler `src/components/ui/`, vitrin `/_ui` (yalnız dev). Bütün sayfalar yeniden kuruldu; beş eski CSS dosyası (`index.css`, `science.css`, `atlas.css`, `design-system.css`, `product.css`) silindi. Kurallar: [design-system.md](./memory-bank/design-system.md).
- Testler: iki eskimiş entegrasyon testi düzeltildi; cüzdan testi artık Testcontainers ile gerçek wallet-service konteynerine karşı koşar (18/18). Yeni Playwright paketleri: `e2e/` (hesaplar kapalı), `e2e-auth/` (taklit identity API), `e2e-live/` (tam platformda ticaret yolculuğu). Test matrisi kök README'de.
- Ayrıntı: [recent-work.md](./memory-bank/recent-work.md).

Aşağıdaki bölümler (19 Eylül ve öncesi) o günün durumunu anlatır; dosya adları ve portlar değişmiş olabilir.

---

## 19 Eylül — public dev/test/prod

Public stack üç ortama ayrıldı: `docker/.env.public.{dev,test,prod}.example`, `present-public.ps1 -Environment Dev|Test|Prod` veya `-All` (yerel HTTP :8080/:8081/:8082, ayrı compose project). Caddy `{$CADDY_SITE}`; gerçek domain/TLS için prod env'de site + 80/443. Ayrıntı: [PUBLIC-HOST.md](./PUBLIC-HOST.md). Commit yok.

---

## 19 Eylül — tek compose + domain (Phase A)


Public yayın artık host'ta ayrı Caddy gerektirmiyor: `docker-compose.public.yml` içinde Caddy (`:80`/`:443`), diğer portlar kapalı. Caddyfile `deploy/Caddyfile.elements-api`. Komut: `present-public.ps1` veya `docker compose --env-file docker/.env -f docker-compose.yml -f docker-compose.public.yml up -d --build`. Gateway rate limit Docker private peer'de XFF okur. `web-app/scripts` build yardımcıları geri yüklendi. Ayrıntı: [PUBLIC-HOST.md](./PUBLIC-HOST.md). DNS/sırlar sunucuda. Phase B (web-app ürün) sonraki. Commit yok.

---

## 18 Eylül — tek domain (elements-api.ahmetfuzunkaya.com)

Public yayın yolu netleştirildi: Caddy tek host; `/` web'e, `/api*` `/hub*` `/swagger*` gateway'e gider; same-origin `VITE_API_BASE_URL=/api/v1`. Gateway hız sınırı Caddy arkasında gerçek istemci IP'sini okur. Adım adım: [PUBLIC-HOST.md](./PUBLIC-HOST.md). DNS/TLS/sırlar sunucuda. Commit yok.

---

## 17 Eylül — de-slop + el kitabı + API ürünü (kapanış)

Üç paralel iş kolu bitti; bu son adımda yalnız doğrulama ve kapanış yapıldı. Kullanıcıya görünen değişiklikler:

- Görsel dil sadeleşti: gökkuşağı şerit, rozet, stok 3D sahne ve ölü stiller silindi; hareket tek sistem (Framer), kısa ve sakin.
- `/collection` artık "Defterim" diliyle konuşuyor (nav, Lab, atlas-only ekranı dahil); el kitabı `/nasil` "ilk 10 dakika" + SSS oldu ve nav'da üstte.
- Üyelik vaadi tek cümle: defter eşitlenir, 10.000 kredi ve API anahtarı, sipariş geçmişi. Kayıt/giriş ve hesap ekranları aynı dili söylüyor.
- Yeni `/developers` sayfası (TR + EN özet), statik `openapi.json`, doğru rate limit metni (gateway 100/10sn), webhook + v1 yüzeyi, [API şartları](./API-TERMS.md) ve [değişiklik kaydı](./API-CHANGELOG.md).
- `og.png` zaten mevcutmuş (1.4MB); sosyal önizleme referansı boş değil. Test: `npm test` 24/24, `npx vite build` yeşil. Commit yok.

---

## 17 Eylül — defter şeridi, Spline, GSAP, Framer

Admin sidebar kalktı; üst defter şeridi + renkli tablo sahne. Spline yalnız laboratuvar keşif inset'inde (resmi Spline "design" örneği; ana tabloya konmadı). GSAP tablo/lab, Framer rota/kart/dialog. Reduced-motion ve mobilde 3D yok. Commit yok.

---

## 17 Eylül — kicker, kesim, public host

ALL-CAPS kicker cümle haline geldi (slogan yok). Catalog Redis DTO cache ve ölü sarmalayıcılar silindi; ticaret yığını duruyor. Public: [PUBLIC-HOST.md](./PUBLIC-HOST.md). Caddy 443'ü `:3000`'e, `/api*` `/hub*` yollarını `:5000`'e yönlendirir. Commit yok.

---

## 17 Eylül — servis kılavuzu

Servisler uç tablosu yerine günlük dille anlatıldı. Okumaya [docs/SERVIS-KILAVUZU.md](./SERVIS-KILAVUZU.md) ile başla; her klasörün README'si "ne yapar / yapmaz / nasıl açılır". `science-service` artık kendi README'sine sahip.

---

Ana sayfa sage/beyaz kiremit + 2 px şerit duruyordu. Hücreler kategori rengini doldurur; krem kâğıt kabuk; `El` pembe kiremit; Laboratuvar mercan. Slogan yok. Aç: `http://127.0.0.1:5173`.

---

Compose Element servisleri healthy. Aç: `http://127.0.0.1:5173` (Docker web yok; :3000 başka uygulama). Gateway `http://127.0.0.1:5000`, science `http://127.0.0.1:5080`. UI: krom kabuk, auth sayfa formu, mağaza/piyasa kart, öğrenme kartı sol şerit. `docker down` yapılmadı.

---

## 1. Büyük resim

ElementAPI iki dünyayı birleştirir:

1. Bilimsel katalog: 118 element + 167 bileşik; 51'i tam PubChem anlık görüntüsü, yeniler eğitim kaydı. Kaynaklı özellikler, Türkçe anlatım (atlas), görseller, Wikipedia/PubChem linkleri, açık API (`/api/v2/...`).
2. Simülasyon piyasası: Kredi bakiyesi, mağaza, sipariş saga'sı. Gerçek para / fiziksel teslimat yok.

Son iş paketi özellikle atlas + laboratuvar (`/lab`) + altyapı sadeleştirme etrafındaydı. ChatGPT çoğu parçayı yazmış ama Fe fotoğrafı (FAL lisansı) ve dokümantasyon/`/metrics` temizliği yarım kalmıştı; Cursor oturumunda bunlar tamamlandı.

---

## 2. Atlas katmanı nedir?

Ham bilimsel JSON (PubChem vb.) zaten vardı. Atlas bunun üstüne anlatım ve medya ekler:

| Parça | Dosya / konum | Ne işe yarar |
|-------|----------------|--------------|
| Editöryel metin | `deploy/data/atlas-editorial.mjs` | Her element/bileşik için TR `summary`, `uses`, `story`, bileşiklerde `display_formula` |
| Medya manifesti | `deploy/data/atlas-media.json` | İndirilen fotoğraf/yapı URL'leri, lisans, Wikipedia linki |
| Statik dosyalar | `web-app/public/media/atlas/` | `fe.jpg`, `h2o-structure.png` vb. |
| Uygulama scripti | `deploy/scripts/refresh-atlas.mjs` | Manifest + editöryeli bilimsel JSON'a yazar |

API kaydında tipik alanlar:

- `editorial`: özet, kullanım, hikâye, kaynaklar
- `media.photo` / `media.structure`: görsel meta + `/media/atlas/...` yolu
- `external_links.wikipedia` / `pubchem`
- Bileşiklerde `composition` (formülden türetilir; moleküler formülle tutarlılık kontrolü var)

### Script nasıl çalışır?

```powershell
# İnternetsiz: mevcut manifest + editöryeli JSON’a basar
node deploy/scripts/refresh-atlas.mjs

# İnternetli: Wikipedia/Commons + PubChem yapı PNG (yavaş, rate-limit)
node deploy/scripts/refresh-atlas.mjs --fetch
```

`--fetch` kabaca:

1. Element/bileşik adlarıyla Wikipedia batch sorgusu (yönlendirme + TR dil linki + pageimage).
2. Elementlerde yalnız numune benzeri dosya adları kabul edilir (portre, diyagram, spektrum tüpü vb. elenir).
3. Commons'tan lisans okunur; izin listesindeyse dosya `web-app/public/media/atlas/` altına indirilir.
4. Bileşiklerde PubChem 2D yapı PNG'si indirilir (`{slug}-structure.png`).
5. Sonunda tüm kayıtlara editorial/media/external_links yazılır.

Bilimsel özellik yenilemesi (`refresh-scientific-catalog.mjs`) bittikten sonra atlas otomatik olarak yeniden uygulanır; böylece özellik güncellemesi atlas alanlarını silmez.

---

## 3. FAL lisansı ve Demir (Fe) fotoğrafı

Sorun: Wikimedia'daki bilinen element numune fotoğraflarının bir kısmı (Alchemist-hp) FAL / Free Art License ile yayımlanıyor. Script başlangıçta yalnız CC BY / CC0 / Public domain kabul ediyordu, bu yüzden Fe için uygun görsel varken `media.photo` null kalıyordu.

Çözüm: Lisans regex'ine `FAL` ve `Free Art License` eklendi. Sonra `--fetch` ile Fe çekildi:

- Dosya: `web-app/public/media/atlas/fe.jpg`
- Manifest: `deploy/data/atlas-media.json` içinde `"Fe".photo.license = "FAL"`
- API: `GET /api/v2/elements/fe?fields=...media` yanıtında `url: "/media/atlas/fe.jpg"`

Bilinçli eksik: Tüm 118 elemente fotoğraf yok (~40 fotoğraf). Gazlar, sentetikler veya lisans/heuristik uymayanlar `null` kalır; arayüz şematik görsele düşer. Bu bir bug değil, politika.

---

## 4. Laboratuvar sayfası (`/lab`)

Eski stack / gözlemlenebilirlik tanıtım sayfası ürün yüzeyi olmaktan çıktı. Yerine eğitim keşif oyunu geldi.

| Dosya | Rol |
|-------|-----|
| `web-app/src/pages/Laboratory.tsx` | UI: elementler, atom sayısı, birleştir, ipucu, defter |
| `web-app/src/services/chemistry.ts` | Formül ayrıştırma, stoikiometri, bilinen-molekül bakışı |
| `web-app/src/services/lab.ts` | Katalog, localStorage, keşif kaydı |
| `web-app/tests/chemistry.test.mjs` | H2O/NaCl/CH5/HO ve parantezli formüller |
| `web-app/src/atlas.css` + `AtlasVisual.tsx` | Görsel dil / yapı veya fotoğraf (`atlas.css` 2 Ekim 2026'da silindi; stil artık `styles.css` jetonlarında) |

Davranış özeti (17 Eylül 2026):

- Tüm kimya elementleri açık; 167 bilinen formül stoikiometri ile kurulur (2 H + 1 O → H₂O).
- Laboratuvar girişinde üç oyun: Birleştir, Formülü kur (`/lab/formula`), Element dedektifi (`/lab/detective`). Oyun skorları `elementapi:games:v1`; keşif defterine yazılmaz.
- Altı öğrenme rotası (`lessons.json`); eski üç kimlik korunur. Yeni rotalarda iki soru vardır.
- İlerleme yalnız tarayıcıda (`localStorage`); cüzdan/siparişi etkilemez. Hesaplı keşif eşitlemesi identity'nin `known-compounds.json` + `lessons.json` izin listesine bağlıdır.
- `/lab?material=H` gibi deep-link.
- Nav'da "Laboratuvar" var; eski `/stack` adresi `/hakkinda`'ya yönlendirilir.
- Sitemap'e `/lab`, `/lab/formula`, `/lab/detective` eklendi.

Test: `npm --prefix web-app test` (chemistry + lab + learning).

---

## 5. Altyapı sadeleştirme (observability kaldırma)

Amaç: günlük geliştirmede ELK/Grafana/Prometheus yığınını zorunlu kılmamak ve makineyi ısıtmamak.

Kaldırılan / temizlenen örnekler:

- `docker/observability/**` (Prometheus, Grafana, Loki, ELK, hub, …)
- Compose içindeki observability servisleri ve volume'lar
- .NET: OpenTelemetry paketleri, `MapPrometheusScrapingEndpoint`, HealthChecks UI, Seq/OTLP ayarları
- `shared-lib` OpenTelemetry eklentisi
- Order: `prom-client` / `/metrics`
- Payment: micrometer/otel/logstash bağımlılıkları; `logback-spring.xml` (Logstash appender) silindi
- `deploy/helm`, `deploy/k8s` ağaçları
- Platform testinden metrics/observability assert'leri; `/stack` yerine `/lab`

Kasıtlı 404: `GET /metrics` ve `GET /health-ui` bulunamaz. Sağlık için `/health`, `/health/live`, `/health/ready`, `/info` kaldı.

Yardımcı script (bir kerelik rewrite): `artifacts/simplify-infra.mjs`. Yalnız geçmiş için referans; her gün çalıştırmak gerekmez.

---

## 6. Dokümantasyon senkronu

Kök README ve servis README'leri laboratuvarı, atlas yenilemeyi ve "izleme araçları günlük geliştirme için gerekli değil" notunu yansıtacak şekilde güncellendi. `test-platform.mjs` derlenmiş web'de `/lab` arar. 2026-09-07'de ikinci bir README turu v2 gateway rotalarını, catalog/compound bilimsel uçlarını, payment/order'daki Prometheus/Logstash/ELX drift'ini ve host-first çalıştırma notlarını hizaladı. Aynı günün devamında KREDI kullanıcı yüzü + legacy wire (`balanceElx`, `INSUFFICIENT_ELX`, …) tek kaynak olarak kök README'de sabitlendi; kırıcı rename yok. 17 Eylül 2026: uygulama `/docs` Fe+H₂O curl, parametre tablosu, ETag/304 ve 400/404 örnekleriyle genişledi; `/sozluk` tezgâh diline çekildi. Aynı günün devamında kopyanın üstüne görsel geçiş: formül damgaları, grup rengi, sözlük kartları, boş durum çağrıları; slogan yığını geri gelmedi. Bu dosya (`WHAT-WAS-DONE.md`) "her en ufak şey" anlatımı içindir; hızlı başlangıç hâlâ kök README'dedir.

---

## 7. Sistem nasıl çalışır? (kısa tur)

Güncel hâli (2 Ekim 2026; o günkü "payment" servisi yerini wallet + inventory'ye bıraktı):

```
Tarayıcı :5173 (dev) veya :6241 (docker web)
    → API istekleri gateway :5000
        → identity / catalog / compound / order / wallet / inventory / shipment
Sipariş saga → RabbitMQ → inventory (stok) → wallet (KREDI) → shipment; notification webhook
Veri → PostgreSQL (servis başına ayrı DB); Redis yalnız gateway kotası
Atlas medyası → web’in statik /media/atlas (gateway üzerinden değil, SPA origin)
```

Ayrıntı: [kilavuz/mimari.md](./kilavuz/mimari.md).

Bilimsel keşif için tipik çağrılar:

- `GET /api/v2/elements/fe`
- `GET /api/v2/compounds/h2o`
- `fields=symbol,names,editorial,media` ile daraltma

Laboratuvar tamamen istemci tarafı; API şart değil ama sonuç kartlarında yapı görseli için compound API kullanılır.

---

## 8. Nasıl doğrularsın? (full Docker rebuild yok)

```powershell
npm --prefix web-app test
npm --prefix web-app run build
dotnet build catalog-service/Element.Services.Element.API/Element.Services.Element.API.csproj
# Gateway zaten ayaktaysa:
#   /api/v2/elements/fe?fields=symbol,names,editorial,media
#   /lab  ve  /media/atlas/fe.jpg
#   /metrics ve /health-ui → 404
```

Ayrıntı: [`memory-bank/local-dev.md`](./memory-bank/local-dev.md) ve `.cursor/rules/local-dev.mdc`.

---

## 9. Ne tamamlandı / ne bilinçli eksik?

### Tamamlandı (bu iş paketi)

- Atlas script + editorial + medya pipeline
- `/lab` oyunu + testler + build
- Fe FAL fotoğrafı API + statik dosya
- Observability yığını ve `/stack` kaldırma; docs `/lab` ile uyumlu
- Host-local doğrulama: web test/build, .NET build, canlı Fe/`/lab`/404 metrics
- KREDI sözleşmesi: UI/docs Kredi; wire `*Elx` / `INSUFFICIENT_ELX` bilinçli korunur

### Bilinçli / ayrı konu

- Eksik element fotoğrafları (filtre politikası)
- Çok büyük uncommitted diff; kullanıcı istemediği için commit yapılmadı
- Saga/smoke bu host'ta 2026-09-07'de 20/20 geçti; yine de uncommitted ağaç commit edilene kadar kayıp riski var

---

## 10. İleride agent’lar için

Çalışmaya başlamadan [`docs/memory-bank/`](./memory-bank/) klasörünü oku. Cursor kuralı: `.cursor/rules/memory-bank.mdc` (alwaysApply). Ayrı bir "skill" yok; tek bellek kaynağı bu klasör + bu anlatım.
