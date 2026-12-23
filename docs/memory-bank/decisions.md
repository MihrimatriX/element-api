# Decisions

Product and contract decisions worth keeping in mind. The architecture decisions have their own records: [docs/README.md](../README.md#mimari-kararlar).

## science-service owns the scientific API — 23 Aralık 2026

**Decision:** `/api/v2`, its data and its chemistry rules live only in science-service. catalog-service and compound-service keep v1 (prices, market, shop).

**Why:** Search across elements and compounds, molar mass and equation balancing need both catalogues in one process, and the atlas-only product must offer the same API as the platform.

**Where:** [ADR 0010](../adr/0010-science-service-owns-v2.md); service page [science.md](../kilavuz/science.md).

## The project is not commercial — 23 Aralık 2026

**Decision:** Neither the project nor its API is for commercial use. The RSC numbers and the GHS codes of ECHA stay. The rule that no statement is quoted from a source whose licence forbids commercial use stays as well.

**Why:** The owner decided it. It meets the terms of ECHA and settles the open question about CAMEO, CIAAW and NFPA, whose terms do not mention commercial use. It does not settle everything: the terms of RSC also say "non-public". Only single numbers are taken from RSC, never its text, and every record names it.

**Where:** [API-TERMS.md](../API-TERMS.md); [scientific-catalog.md](../../deploy/scientific-catalog.md), section "Kaynakların lisansı". Before any commercial use, read both again: ECHA's codes and the RSC numbers would have to go or be licensed.

## A pattern goes in when it protects a rule — 23 Aralık 2026

**Decision:** DDD, TDD, SOLID, OOP and ACID apply in every service, but only where they protect a rule, remove real duplication or make a rule testable. A rule counts as tested only if breaking it turns a test red.

**Why:** ADR 0003 was followed unevenly; copying its layers into read-only services would have added empty classes.

**Where:** [ADR 0011](../adr/0011-engineering-standard.md); section "Tasarım ilkeleri" of each page in [docs/kilavuz](../kilavuz/README.md).

## Brand slogan: Atomdan bileşiğe.

**Decision:** Product tagline is "Atomdan bileşiğe." (Landing h1 + ProductShell footer). Do not use "Hücreden moleküle."

**Why:** Element Market / ElementAPI is periodic table + compounds + lab. Cell to molecule is the biology scale and direction; atom to compound matches the product.

## FAL (Free Art License) for element photos

**Decision:** Treat FAL / Free Art License as openly reusable, same bucket as CC BY / CC0 / Public domain.

**Why:** Alchemist-hp Commons element specimens (including Fe) are often FAL. Rejecting FAL left Iron without a photo despite a valid specimen image.

**Where:** `deploy/scripts/refresh-atlas.mjs` license regex.

## No observability stack in default platform

**Decision:** Remove Prometheus scraping endpoint, HealthChecks UI, Seq, ELK, Grafana, Loki, OTLP/OpenTelemetry packages and compose services. Delete helm/k8s deploy trees in the same simplification pass.

**Keep:** `/info`, `/health`, `/health/live`, `/health/ready`.

**Why:** Daily local work overheated on full stacks; observability was not required for the scientific/Atlas product track.

**2026-09-26:** Affirmed in [ADR 0001](../adr/0001-observability-metrics.md). The alternative is a private Prometheus later, not a public `/metrics`. Gateway emits/forwards `X-Request-Id`.

## `/lab` replaces `/stack`

**Decision:** Product surface is the discovery laboratory. Old stack/ops page is deleted; `/stack` redirects to `/hakkinda`.

**Why:** Educational discovery is the user-facing story; infra dashboards are not.

## Atlas media pipeline shape

**Decision:** Curated editorial in `atlas-editorial.mjs` + durable manifest `atlas-media.json` + static files under `web-app/public/media/atlas/`. Script reapplies into scientific JSON so API remains source of truth for clients.

**Photo policy:** Prefer named element specimens; skip portraits, diagrams, discharge tubes, Bohr icons, etc. Compounds get PubChem 2D structure PNGs.

## Missing element photos are OK

**Decision:** Leave `media.photo = null` when Commons has no license/heuristic match. UI falls back to schematic visuals (`AtlasVisual`). Do not force low-quality or wrongly licensed images.

**15 Eylül 2026 güncellemesi:** Kullanıcı fotoğraf eksiklerini aktif olarak ele almamızı istedi. Null değeri koruma kararı eksikleri araştırmadan bırakma gerekçesi değildir. Gerçek numune fotoğrafı bulunamayanlarda açık etiketli şema veya ayrı bağlam görseli kullanılır. Eski numune seçim filtresini gevşeterek bağlam görselini numune fotoğrafı gibi sunma. [Aktif plan](content-and-games-plan.md).

## Memory bank over a custom skill

**Decision:** Persist agent context as `docs/memory-bank/*` + alwaysApply Cursor rule. Do not also create a project skill that duplicates the same content.

## KREDI currency; keep legacy ELX wire names

**Decision:** User-facing currency is KREDI. Do not rename wire/API fields or reason codes (`balanceElx`, `avgCostElx`, `proceedsElx`, `requiredElx`, `INSUFFICIENT_ELX`, DB `*_elx`) without an explicit breaking migration. Values are Kredi; clients should trust `currency: "KREDI"`.

**Why:** Renaming would break smoke/e2e, web-app types, and any external API-key clients for no product gain. UI copy already says "kredi".

**23 Eylül 2026:** KREDI, wallet-service bounded context'inde; order saga `PaymentRequestedEvent` yayınlar. Stok inventory-service'te. Ayrı payment JVM yok.

**22 Eylül 2026:** 50.000 KREDI tavanı (wallet debit + order pre-check). Stok iadesi ve iade yolu saga'da `PaymentRefundRequestedEvent` + `OrderStockReleaseEvent`.

**Where documented:** root [README.md](../../README.md#api-sözleşmesinde-bilerek-eski-kalan-adlar) (canonical list).

## Full Docker is the default run path — 15 Eylül 2026

**Decision:** Run every service in its own container via `docker compose` / `present-platform.ps1`. Atlas-only uses `docker-compose.science.yml`. Do not require host .NET/Node/Java + `artifacts/` for the product demo.

**Keep:** Host Vite/`dotnet run` only as a fast single-surface edit loop against an already-running stack, not as the primary way to start it.

**Why:** User preference; avoids portable toolchain / log folders; matches production-shaped topology.

## Ürün ve ön yüz kararı — 15 Eylül 2026

Ana yüzey bilimsel atlas ve öğrenme. Ticaret ayrı sanal demo; gerçek ödeme/teslimat yok. Yerelde sunum hedefi korunur; e-posta sağlayıcısı tercihi Resend, bağlantısı henüz yok.

Ön yüz için shadcn kalıbında Radix + Tailwind 4 kullanılır. Pazarlama sloganları ve dekoratif kart yığını yok. Mevcut bilimsel API ve öğrenme kuralları görsel değişiklik için değiştirilmez. Görsel dil 2 Ekim 2026'da Mineral sistemiyle değişti (aşağıda); "krem kâğıt zemin" artık geçerli değil.

## Mineral tasarım sistemi — 2 Ekim 2026

**Decision:** Arayüz tek tasarım sistemiyle kurulur: "Mineral". Yalnız açık tema, tek vurgu rengi kuprit, periyodik tablo için aile renkleri; Geist (başlık ve gövde), Geist Mono (sembol, formül, kod). İlk sürüm koyu temaydı. Jetonlar yalnız `web-app/src/styles.css`, paylaşılan bileşenler yalnız `web-app/src/components/ui/`; bileşende ham renk yazılmaz. Eski beş CSS dosyası silindi, geri gelmez.

**Why:** Kullanıcı "her satır temiz ve anlaşılır, üst düzey cila" istedi; üst üste binmiş eski stil katmanları (~12 bin satır) bunu imkânsız kılıyordu.

**Where:** [design-system.md](design-system.md); vitrin `/_ui` (yalnız dev).

## Sistem kılavuzu tek kaynak: `docs/kilavuz/` — 2 Ekim 2026

**Decision:** Her servisin ne yaptığı, uçları, mesajları, yapılandırması ve dosya dosya kod haritası `docs/kilavuz/` altında, servis başına bir Markdown sayfasında tutulur. Uygulamadaki `/kilavuz` bu sayfalardan üretilir (`web-app/scripts/write-guide.mjs` bunları `src/data/guide.json` dosyasına yazar); üretilen JSON git'e girmez, `predev` / `build` / `pretest` yeniden üretir. Kalıba uymayan sayfada script satır numarasıyla durur.

**Why:** Belge ile uygulama içi kılavuz ayrı kopyalar olursa kayar. Servis README'leri "nasıl açılır" notu olarak kalır; iç ayrıntılar kılavuzdadır.

## Bilimsel bileşik kataloğu mağaza SKU’su değildir — 17 Eylül 2026

**Decision:** Eğitim/oyun kataloğu (`known-compounds.json` / `scientific-compounds.json`) büyüyebilir. Mağaza `compounds.json` SKU listesi otomatik büyümez.

**Why:** Ticaret ayrı sanal sözleşmedir; eğitim kataloğundaki 214 molekülün tamamı satılık ürün değildir.
