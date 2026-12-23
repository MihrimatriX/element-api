# Altyapı ve operasyon (deploy, docker, scripts)

> Platformu yerelde, sunucuda, GitHub Actions'ta ve Jenkins'te derleyen, başlatan ve test eden dosyalar. Bilimsel veriyi yenileyen script'ler de burada.

| Özellik | Değer |
|---|---|
| Teknoloji | PowerShell 7 (pwsh) script'leri, Node.js ESM (`.mjs`) script'leri, Docker Compose, Caddy 2.11, GitHub Actions, Jenkins (Groovy pipeline), .NET 10 + xUnit + Testcontainers |
| Port | gateway 5000 · identity 5001 · catalog 5002 · order 5003 · shipment 5004 · wallet 5005 · notification 5006 · compound 5007 · inventory 5008 · science 5009 · web 6241 (`WEB_HOST_PORT`) · atlas 5080 · public Dev/Test/Prod 8080/8081/8082 · Jenkins 8085 · Postgres 5432 · Redis 6380 · RabbitMQ 5672/15672 (gateway ve web dışındakiler yalnız 127.0.0.1'e bağlı) |
| Klasör | `deploy/scripts/`, `scripts/`, `docker/`, `deploy/tests/`, `.github/`, kökte `docker-compose*.yml`, `Jenkinsfile`, `deploy/Caddyfile*` |
| Veri | Postgres 16 (tek sunucu, servis başına veritabanı), Redis 7, RabbitMQ 4.4; Docker volume'ları; script'lerin yazdığı JSON snapshot'lar ve `artifacts/local/` raporları |
| Mesajlaşma | yok; RabbitMQ'yu yalnız ayağa kaldırır |

## Ne işe yarar?

Bu bölüm ürünü değil, ürünü çalıştıran altyapıyı anlatır. `docker-compose.yml` bütün platformu (Postgres, Redis, RabbitMQ, yedi .NET servisi, Node sipariş servisi, iki Java servisi ve web uygulaması) tek komutla kurar. `docker-compose.public.yml` aynı yığını Caddy arkasına alır. Dışarıya yalnız Caddy açılır, diğer bütün portlar kapanır. `docker-compose.science.yml` veritabanı ve broker olmadan yalnız bilim atlasını açar.

Günlük işler `deploy/scripts/` altındaki PowerShell script'leriyle yapılır: `present-*.ps1` başlatır, `stop-local.ps1` durdurur (verileri silmez), `test-*.ps1` ve `test-*.mjs` çalışan sistemi kontrol eder. Kökteki `scripts/` klasörü bunların kısa yollarıdır. Birleştirme kapısı GitHub Actions'tır; `Jenkinsfile` aynı kontrollerin kendi makinende çalışan sürümüdür. İkisi de değişen yollara bakar ve yalnız etkilenen işleri çalıştırır.

Bilimsel veri (118 element, bileşikler, fotoğraflar) API çalışırken internetten çekilmez. `refresh-*.mjs` script'leri kaynaklardan indirdiğini `science-service/Data/` içindeki iki JSON dosyasına yazar; servis yalnız bu dosyaları okur. Dış kaynak kesilse de canlı sistem çalışır. Kaynakların listesi ve alanların anlamı: `deploy/scientific-catalog.md`.

Burada iş kuralı yoktur; fiyat, sipariş ve cüzdan mantığı servislerdedir. Script'ler sırları ekrana yazmaz. Gerçek sunucu modunda (`-Server`) yer tutucu sırlarla açılmayı reddeder. Hiçbir komut volume silmez; bunu yalnız sen `down -v` ile yaparsın.

Makine yeniden başlayınca (reboot) servisler kendiliğinden kalkar. Compose'taki her servis `restart: unless-stopped` ile çalışır ve log'ları `json-file` ile 3×10 MB olarak döner. Uygulama servisleri `init: true` (tini) sayesinde SIGTERM'i düzgün alır ve elindeki işi bitirip kapanır: boştayken iki saniyenin altında, en çok on saniyede. Docker onları 15 saniyeden (`stop_grace_period`), PostgreSQL ile RabbitMQ'yu 30 saniyeden önce öldürmez. Docker açılışta `depends_on` sırasını uygulamaz. Bu yüzden uygulama servisleri altyapının (Postgres, Redis, RabbitMQ) "healthy" olmasını, birbirlerinin ise yalnız "başladı" olmasını bekler. Gateway arka servis açılana kadar 502 döner, sonra kendiliğinden bağlanır. `stop-local.ps1` / `docker compose stop` ile durdurulan servis reboot'ta kalkmaz; bu bilerek böyledir.

Web portu `WEB_HOST_PORT` ile değişir (varsayılan 6241). Compose'taki CORS listesi ve `PUBLIC_WEB_ORIGIN` / `VITE_PUBLIC_SITE_URL` varsayılanları bu değeri izler. `docker/.env` içindeki iki origin'i portla aynı tut. Konteynersiz eski yolun (`start-local.ps1 -WebOrigin`) varsayılanı ise 3000'dir; web'i başka portta açıyorsan parametreyi ver.

## Uç noktalar

Bu bölümün kendi HTTP uç noktası yoktur. Script'lerin çağırdığı adresler aşağıdaki "Komutlar" ve "Kod haritası" bölümlerindedir. Servis uçları her servisin kendi kılavuzunda anlatılır.

## Mesajlar

Altyapının kendi olayı yoktur; olayların listesi README sayfasındadır. Yalnız entegrasyon testleri, o testte çalışmayan bir servisin yerine olay yayınlar (`SagaEventPublisher`, `BrokerSpy`).

## Komutlar

| Komut | Ne yapar |
|---|---|
| `./deploy/scripts/present-platform.ps1` | Tam platformu Docker ile derleyip başlatır; `docker/.env` yoksa örnekten oluşturur |
| `./deploy/scripts/present-platform.ps1 -NoBuild` | Aynısı, imajları yeniden derlemeden |
| `./scripts/present.ps1` | `present-platform.ps1` kısa yolu (parametreleri aynen geçirir) |
| `./scripts/up.ps1` | `docker compose --env-file docker/.env up -d --build` kısa yolu |
| `./deploy/scripts/present-local.ps1` | Yalnız bilim atlasını açar: http://127.0.0.1:5080 |
| `./deploy/scripts/present-public.ps1 -Environment Dev` | Caddy arkasında public Dev yığını: http://localhost:8080 (Test 8081, Prod 8082) |
| `./deploy/scripts/present-public.ps1 -All` | Dev, Test ve Prod'u yan yana başlatır |
| `./deploy/scripts/present-public.ps1 -Server` | Gerçek alan adıyla Prod'u 80/443'te açar; ayarlar eksikse durur |
| `./deploy/scripts/server-up.sh <alan-adı>` | Aynı işi PowerShell'siz yapar (Linux sunucu): ilk çalıştırmada sırları üretir, imajları sırayla derler, hepsi sağlıklı olana kadar bekler. Güncelleme: `git pull && ./deploy/scripts/server-up.sh` |
| `./deploy/scripts/stop-local.ps1` | Yerel platformu, public projeleri ve atlası durdurur; veriler kalır |
| `./deploy/scripts/stop-local.ps1 -Public` | Yalnız public projeleri durdurur (`-Environment Prod` ile tek ortam) |
| `docker compose --env-file docker/.env down -v` | Yerel platformu verileriyle birlikte siler (sıfırdan başlamak için) |
| `./deploy/scripts/start-local.ps1` | Eski yol: .NET servislerini ve sipariş servisini konteynersiz, doğrudan makinede başlatır |
| `./deploy/scripts/build-all.ps1` | Bütün .NET servislerini ve test projelerini derler |
| `./deploy/scripts/test-unit.ps1` | .NET birim testlerini çalıştırır (Docker gerekmez) |
| `./scripts/test.ps1` | Tam kalite kapısı (`test-all.ps1 -Configuration Review`); `-Integration`, `-Live`, `-Browser` eklenebilir |
| `./deploy/scripts/test-all.ps1 -Recovery` | Kalite kapısına yedekten geri yükleme provasını da ekler |
| `./scripts/lint.ps1` | Web ESLint + sipariş servisinin tür denetimi (`npm run check`) |
| `./deploy/scripts/test-smoke.ps1 -WebBase http://localhost:6241` | Çalışan sisteme hızlı duman testi (katalog, bilim API'si, yetki, satın alma, satış) |
| `node deploy/scripts/test-e2e.mjs` | Uçtan uca regresyon: idempotent sipariş, saga, holding, eşzamanlı satış, sipariş iptali, cüzdan defteri, çerezli web oturumu |
| `node deploy/scripts/test-platform.mjs` | Her servisin health/info uçları, SPA sayfaları ve gateway üzerinden üç rota (bilim API'si, ticker, stok) |
| `node deploy/scripts/test-public.mjs https://<alan-adı>` | Yayındaki siteye salt-okunur duman testi (hesap açmaz): güvenlik başlıkları, açık bilimsel API, özel ve iç rotaların kapalı olması; `--rate-limit` ile 429 + `Retry-After` |
| `node deploy/scripts/test-scientific-api.mjs` | Açık bilim API'sinin (v2) canlı sözleşme kontrolü; varsayılan adres gateway, atlas için `SCIENCE_API_BASE=http://127.0.0.1:5080` |
| `./deploy/scripts/test-saga.ps1` | Sipariş servisinin saga regresyon kontrolü (yerel Postgres ile) |
| `node deploy/scripts/test-backup-restore.mjs` | Her veritabanını yedekleyip geçici veritabanına geri yükler ve içerik eşitliğini doğrular |
| `node deploy/scripts/test-db-roles.mjs` | Her servis rolünün yalnız kendi veritabanına girebildiğini sınar: kendi şifresiyle girer, yanlış şifre ve diğer altı veritabanı reddedilir |
| `node --test deploy/tests/public-env-matrix.test.mjs` | Public ortam şablonlarının port/sır kurallarını kontrol eder |
| `dotnet test deploy/tests/Element.Services.IntegrationTests --filter "Category=Integration"` | Docker'da gerçek Postgres/Redis/RabbitMQ ve Dockerfile'dan derlenen wallet-service konteyneriyle entegrasyon testleri |
| `dotnet test deploy/tests/Element.Compound.Tests --filter "Category=Integration"` | compound-service'in gerçek Postgres'e karşı testleri |
| `node deploy/scripts/secret-scan.mjs` | Çalışma ağacında sızmış anahtar/demo şifre arar |
| `./deploy/scripts/fill-public-prod-env.ps1` | `docker/.env.public.prod` dosyasını yeni rastgele sırlarla üretir (`-ServerTemplate` gerçek host için) |
| `./deploy/scripts/probe-dns.ps1` | Alan adının DNS kayıtlarını ve HTTPS cevabını gösterir |
| `./deploy/scripts/jenkins-up.ps1` | Yerel Jenkins'i http://127.0.0.1:8085 adresinde başlatır (`-Down` durdurur) |
| `node deploy/scripts/refresh-scientific-catalog.mjs` | İki bilim dosyasını kaynaklardan yeniden üretir; `--compounds` elementlere dokunmaz, `--force` önbelleği yok sayar |
| `node deploy/scripts/apply-element-reference-data.mjs` | Element dosyasındaki boşlukları `deploy/data/element-reference-data.json` ile doldurur, listelenen düzeltmeleri uygular (internet gerekmez) |
| `node deploy/scripts/refresh-atlas.mjs` | Editoryal metin, fotoğraf ve linkleri snapshot'lara yeniden uygular (`--fetch` ile indirir) |
| `node deploy/scripts/write-media-inventory.mjs` | `docs/ELEMENT-MEDIA-INVENTORY.md` raporunu yeniden yazar |
| `./deploy/scripts/migrate-all.ps1` | Migration klasörü olmayan servislere ilk EF Core migration'ını ekler |

## Kod haritası

### `deploy/scripts/build-all.ps1`
Depoda `.sln` olmadığı için bütün .NET projelerini tek tek derleyen liste.

| Fonksiyon | Ne yapar |
|---|---|
| `-Configuration` | Parametre: derleme yapılandırması (varsayılan `Release`). |
| (ana akış) | Listedeki projeleri sırayla `dotnet build` eder; biri hata verirse proje adıyla durur. |

### `deploy/scripts/fill-public-prod-env.ps1`
`docker/.env.public.prod` dosyasını örnekten, sırları yeni üreterek oluşturur; sırları asla ekrana yazmaz.

| Fonksiyon | Ne yapar |
|---|---|
| `-Force` | Parametre: dosya zaten varsa üzerine yazar (yoksa dokunmadan çıkar). |
| `-ServerTemplate` | Parametre: CADDY_SITE, 80/443 ve https origin'lerini gerçek alan adına göre yazar. |
| `-DeployHostIp` | Parametre: dosyanın sonuna beklenen DNS A kaydı IP'sini not olarak ekler. |
| `New-HexSecret(byteCount)` | Kriptografik rastgele bayt üretip küçük harfli hex metne çevirir (32 bayt = 64 karakter). |
| `Get-ReplacementLine(Line, Values)` | Satır verilen anahtarlardan birini atıyorsa `ANAHTAR=yeni değer` döndürür, değilse boş döner. |
| (ana akış) | Örneği satır satır kopyalar, bütün sırları (ve istenirse sunucu ayarlarını) değiştirir, operatöre kalan işleri dipnot olarak ekler. |

### `deploy/scripts/jenkins-compose-smoke.ps1`
Jenkins'te isteğe bağlı (`RUN_COMPOSE_SMOKE=1`) kontrol: gateway ve arkasındaki bilim API'si cevap veriyor mu.

| Fonksiyon | Ne yapar |
|---|---|
| (ana akış) | Gateway `/health` cevap vermiyorsa platformu `-NoBuild` ile başlatır, sonra `/health`, `/health/live`, `/health/ready` ve `/api/v2/elements/fe` adreslerinin 200 döndüğünü doğrular. |

### `deploy/scripts/jenkins-up.ps1`
Yerel Jenkins kontrolcüsünü `docker-compose.jenkins.yml` ile başlatır veya durdurur.

| Fonksiyon | Ne yapar |
|---|---|
| `-Down` | Parametre: Jenkins projesini kapatır ve çıkar. |
| `-Detach` | Parametre: geriye uyumluluk için duruyor; Jenkins her zaman arka planda (`-d`) başlar. |
| `-PrintAdminPassword` | Parametre: geriye uyumluluk için duruyor; ilk kurulum şifresi varsa her zaman yazdırılır. |
| (ana akış) | Konteyneri başlatır, `/login` cevap verene kadar (en çok 60 deneme) bekler, ilk yönetici şifresini gösterir. |

### `deploy/scripts/migrate-all.ps1`
Migration klasörü olmayan Identity, Element (catalog) ve Shipment servislerine `InitialCreate` migration'ı ekler; var olanlara dokunmaz.

| Fonksiyon | Ne yapar |
|---|---|
| (ana akış) | Her hedef için migration klasörü yoksa `dotnet ef migrations add InitialCreate` çalıştırır (dotnet-ef aracı gerekir). |

### `deploy/scripts/present-local.ps1`
Yalnız bilim atlasını (`docker-compose.science.yml`) http://127.0.0.1:5080 adresinde açar.

| Fonksiyon | Ne yapar |
|---|---|
| `-NoBuild` | Parametre: imajı yeniden derlemeden başlatır. |
| (ana akış) | `docker compose -f docker-compose.science.yml up -d [--build]` çalıştırır. |

### `deploy/scripts/present-platform.ps1`
Tam yerel platformu `docker/.env` ile başlatır.

| Fonksiyon | Ne yapar |
|---|---|
| `-NoBuild` | Parametre: imajları yeniden derlemeden başlatır. |
| (ana akış) | `docker/.env` yoksa örnekten kopyalar, sonra `docker compose --env-file docker/.env up -d [--build]` çalıştırır ve http://localhost:6241 (API http://localhost:5000) adresini yazdırır. |

### `deploy/scripts/present-public.ps1`
Public tek-host yığınını (compose + public overlay + Caddy) Dev/Test/Prod olarak başlatır.

| Fonksiyon | Ne yapar |
|---|---|
| `-Environment` | Parametre: `Dev`, `Test` veya `Prod` (varsayılan Dev). |
| `-All` | Parametre: üç ortamı yan yana başlatır (8080/8081/8082). |
| `-NoBuild` | Parametre: imajları yeniden derlemez. |
| `-Server` | Parametre: gerçek sunucu modu; yalnız Prod, 80/443 ve gerçek sırlar şart. |
| `Assert-PublicEnvMatrix()` | İki ortamın aynı portu veya aynı compose proje adını kullanmadığını doğrular. |
| `Ensure-EnvFile(EnvFile, Example)` | Ortam dosyası yoksa örneğinden kopyalar. Prod için kopyalamaz: servisler Production'da örnekteki `replace-with-…` sırlarını reddettiğinden `fill-public-prod-env.ps1` ile gerçek sır üretir. |
| `Read-DotEnv(EnvFile)` | `.env` dosyasındaki ANAHTAR=DEĞER satırlarını sözlüğe çevirir (yorum ve boş satırları atlar). |
| `Assert-ServerProdEnv(EnvFile)` | `-Server` için CADDY_SITE'ın gerçek alan adı, portların 80/443 ve JWT_SECRET/INTERNAL_API_KEY'in en az 32 karakterlik gerçek sır olduğunu kontrol eder. |
| `Start-PublicEnv(Name, EnvFile, Example)` | Bir ortamı `element-<ad>` compose projesi olarak başlatır. |
| (ana akış) | Matrisi kontrol eder, mod seçimine göre bir veya üç ortamı başlatır ve adresleri yazdırır. |

### `deploy/scripts/probe-dns.ps1`
Public alan adının DNS kayıtlarını ve HTTPS başlıklarını gösteren salt-okunur kontrol.

| Fonksiyon | Ne yapar |
|---|---|
| `-Name` / `-Apex` / `-DnsServer` | Parametreler: sorgulanan host, kök alan adı ve kullanılacak DNS sunucusu (varsayılan 8.8.8.8). |
| `Show-Dns(QueryName, RecordType)` | Bir adın (isteğe bağlı kayıt tipiyle) DNS cevabını tablo olarak ekrana basar, çözüldüyse `$true` döner. |
| (ana akış) | Host, kök ve NS kayıtlarını gösterir; host çözülüyorsa `curl -sI` ile HTTPS başlıklarını alır. |

### `deploy/scripts/start-local.ps1`
Eski yöntem: .NET servislerini ve Node sipariş servisini konteyner kullanmadan doğrudan makinede başlatır (altyapı konteynerleri çalışıyor olmalı).

| Fonksiyon | Ne yapar |
|---|---|
| `-NoBuild` | Parametre: derlemeden mevcut çıktıyı başlatır. |
| `-Restart` | Parametre: önce bu projenin çalışan süreçlerini durdurur. |
| `-WebOrigin` | Parametre: servislerin güvendiği web adresi (varsayılan http://localhost:3000). |
| `-Configuration` | Parametre: `Debug`, `Release` (varsayılan) veya `Science`. |
| `Get-Setting(name, fallback)` | `docker/.env` değerini, yoksa varsayılanı döndürür. |
| `Test-PortListening(port)` | Makinede o TCP portu dinleniyor mu söyler. |
| `Find-ProjectProcess(processName, path)` | Komut satırında bu projenin dosya yolu geçen süreçleri bulur (başka projelere dokunmamak için). |
| `Stop-LocalProcess(processName, path, port)` | Bu projenin sürecini durdurur ve port boşalana kadar bekler. |
| `Wait-LocalService(process, port, name)` | Yeni başlayan servis portu dinleyene kadar bekler (en çok 90 sn); süreç ölürse log yolunu söyleyerek durur. |
| `Save-LocalProcesses()` | Başlatılan/benimsenen süreçleri `artifacts/local/processes.json` dosyasına yazar. |
| (ana akış) | `.env` okur, ortak ortam değişkenlerini ayarlar, her servisi sırayla derler/başlatır (science-service'in istek sınırı platformdaki gibi kapalıdır), en son sipariş servisini `npm run build` + `node dist/index.js` ile açar. |

### `deploy/scripts/stop-local.ps1`
`present-*.ps1` ile açılan Docker yığınlarını durdurur; volume'lar (veriler) korunur.

| Fonksiyon | Ne yapar |
|---|---|
| `-Environment` | Parametre: yalnız o public ortamı durdurur. |
| `-Public` / `-All` | Parametre: yalnız public projeleri (element-dev/test/prod) durdurur. |
| `Stop-PublicProject(Project)` | Bir public compose projesini, env dosyası varsa onunla birlikte durdurur. |
| (ana akış) | Parametre yoksa yerel platformu, kalan public projeleri ve atlası durdurur. |

### `deploy/scripts/test-all.ps1`
Tam kalite kapısı: her zaman çalışan kontroller + isteğe bağlı ağır test grupları.

| Fonksiyon | Ne yapar |
|---|---|
| `-Configuration` | Parametre: .NET yapılandırması (varsayılan `Review`). |
| `-Integration` / `-Live` / `-Browser` / `-Recovery` | Parametreler: Docker entegrasyon testleri (`Element.Services.IntegrationTests` ve `Element.Compound.Tests`), çalışan sisteme karşı canlı testler, Playwright tarayıcı testleri, yedekten geri yükleme provası. |
| `-WebBase` | Parametre: canlı testlerde web adresi (varsayılan http://localhost:6241). |
| `Invoke-Checked(Command, Arguments)` | Harici komutu çalıştırır, sıfır olmayan çıkış kodunda hata fırlatır. |
| (ana akış) | Git'te izlenen bin/obj/.env dosyası olmadığını kontrol eder; web lint/test/build, sipariş build/check/test, .NET build + birim test, yayına giden bağımlılıklar için `npm audit --omit=dev` ve seçilen ek grupları çalıştırır; değiştirdiği ortam değişkenlerini geri yükler. |

### `deploy/scripts/test-saga.ps1`
Sipariş servisinin saga regresyon kontrolünü (`src/saga.integration.check.ts`) yerel Postgres'e karşı çalıştırır.

| Fonksiyon | Ne yapar |
|---|---|
| (ana akış) | `docker/.env`'den veritabanı bilgisini okur, geçici DATABASE_URL ile `npx tsx` çalıştırır, sonra eski DATABASE_URL'i geri koyar. |

### `deploy/scripts/test-smoke.ps1`
Çalışan sisteme karşı duman testi; en sonda başarısız kontrol varsa hata verir.

| Fonksiyon | Ne yapar |
|---|---|
| `-WebBase` / `-ApiBase` | Parametreler: web adresi (varsayılan http://localhost:5173) ve gateway adresi (varsayılan http://localhost:5000). |
| `Write-Pass(Message)` | Yeşil `[OK]` satırı yazar ve başarı sayacını artırır. |
| `Write-Fail(Message)` | Kırmızı `[FAIL]` satırı yazar ve hata sayacını artırır. |
| `Assert-Status(Name, Url, Expected, Headers)` | Adrese GET atar, HTTP kodunun beklenenlerden biri olduğunu kontrol eder. |
| `Wait-OrderStatus(OrderId, ApiKey, TargetStatuses, TimeoutSec)` | Sipariş hedef durumlardan birine gelene kadar 2 sn arayla sorar, son görülen durumu döndürür. |
| `Wait-GoldHolding(ApiKey)` | Saga bittikten sonra Au holding satırı görünene kadar (en çok 30 deneme) bekler. |
| `Test-OrderLifecycle(ApiKey)` | 1 g altın alır, saga'nın tamamlandığını, holding'in geldiğini ve masada 1 g satışın gelir getirdiğini kontrol eder. |
| (ana akış) | Açık katalog uçlarını ve `/api/v2/elements/fe`'yi, yetkisiz erişim reddini, kayıt → giriş → API anahtarı, 10000 Kredi hoş geldin bakiyesini ve sipariş yaşam döngüsünü sırayla dener. |

### `deploy/scripts/test-unit.ps1`
Docker gerektirmeyen .NET birim test projelerini çalıştırır (Integration kategorisi hariç).

| Fonksiyon | Ne yapar |
|---|---|
| `-Configuration` | Parametre: yapılandırma (varsayılan `Debug`). |
| (ana akış) | `artifacts/dotnet` varsa onu DOTNET_ROOT yapar, Gateway, Compound, Science ve Services birim testlerini `dotnet test` ile çalıştırır. |

### `deploy/scripts/fix-element-photos.mjs`
Yanıltıcı element fotoğraflarını küratörlü Commons dosyalarıyla değiştirir veya bilerek boşaltır.

| Fonksiyon | Ne yapar |
|---|---|
| `commonsInfo(file)` | Commons'tan dosyanın URL ve lisans bilgisini alır; hız sınırında artan aralıklarla 5 kez dener. |
| `downloadPhoto(symbol, file, caption)` | Açık lisanslı ve izinli MIME türündeki fotoğrafı indirir, manifest kaydını döndürür; uygun değilse hata verir. |
| `removeAtlasFile(photoUrl)` | Eski fotoğraf dosyasını siler (zaten yoksa sorun etmez). |
| `tryDownload(symbol, spec)` | Önce tercih edilen dosyayı, sonra yedekleri dener; ilk başarılıyı döndürür. |
| `main()` | `NULL_OUT` listesindeki fotoğrafları kaldırır, `REPLACE` listesini indirir, iki atlas JSON dosyasını ve `artifacts/local/photo-fix-report.json` raporunu yazar. |

### `deploy/scripts/refresh-atlas.mjs`
Editoryal metin, medya ve dış linklerden oluşan "atlas katmanını" element ve bileşik snapshot'larına uygular; `--fetch` ile önce medyayı indirir.

| Fonksiyon | Ne yapar |
|---|---|
| `--fetch` / `--only=Fe,Au,...` / `--structures-only` | CLI bayrakları: medyayı indir, yalnız verilen sembol/slug'larla sınırla, yalnız eksik yapı görsellerini indir. |
| `today()` | Bugünün tarihini `YYYY-AA-GG` olarak verir. |
| `pause(ms)` | Verilen milisaniye kadar bekler. |
| `emptyManifestEntry()` | Boş manifest kaydı (photo, structure, wikipedia = null) üretir. |
| `cleanMetadataText(value)` | Wikimedia meta verisinden HTML etiketlerini ve `&amp;` kodunu temizler (dışa açık). |
| `photoCreator(metadata)` | Commons dosyasının yazarını verir; Commons kimseyi adlandırmıyorsa null döner (dışa açık). |
| `imageExtension(mime)` | MIME türünü dosya uzantısına çevirir: png, webp, aksi halde jpg (dışa açık). |
| `writeSnapshot(path, records)` | JSON'u yalnız içerik değiştiyse geçici dosya + yeniden adlandırma ile yazar; Windows kilidine karşı 5 kez dener. |
| `retryDelayMs(response)` | Başarısız HTTP cevabında bekleme süresini hesaplar (429'da Retry-After, en az 10 sn). |
| `fetchWithRetry(url)` | User-Agent ve zaman aşımıyla istek atar, başarısızlıkta yeniden dener. |
| `fetchJson(url)` | `fetchWithRetry` cevabını JSON olarak döndürür. |
| `composition(formula)` | `Ca(OH)2` gibi formülü `[{symbol, count}]` listesine çevirir; iç içe parantezi destekler (dışa açık). |
| `escapeRegExp(text)` | Metni düzenli ifadede güvenle kullanılacak hale getirir. |
| `specimenPhotoFile(record, page, selection)` | Element için kullanılacak numune fotoğrafını seçer; küratör seçimi önceliklidir, aksi halde yanıltıcı görselleri eler. |
| `downloadSpecimenPhoto(key, record, sample, selection)` | Açık lisanslı Commons fotoğrafını indirip manifest kaydını döndürür; uygun değilse boş döner. |
| `wikipediaBatchUrl(titles)` | En çok 5 başlık için Wikipedia sorgu adresini (yönlendirme, sayfa görseli, Türkçe link) kurar. |
| `resolvedTitle(query, requestedTitle)` | Wikipedia'nın bildirdiği normalleştirme/yönlendirme adımlarını izleyip son başlığı bulur. |
| `refreshWikipediaAndPhotos(records, manifest, photoSelections)` | Kayıtlar için Wikipedia linklerini ve element fotoğraflarını 5'erli gruplar halinde çeker, her grupta manifesti kaydeder. |
| `refreshStructures(compounds, manifest)` | Yapı görseli olmayan ya da CID'i değişmiş bileşiklerin PubChem 2D PNG'sini indirir. |
| `bySymbol(left, right)` | Atom listelerini sembole göre sıralamak için karşılaştırıcı. |
| `applyAtlasLayer(record, manifest, knownEditorial)` | Bir kayda editoryal metin, medya ve linkleri yazar; bileşikte gösterim formülünün PubChem formülüyle aynı atomları içerdiğini doğrular. |
| `mergeCompoundSnapshot(previous, refreshed, known)` | Yeni kayıtları aynı slug'lı eskilerin yerine koyar, sırayı bozmaz; atlastaki bir bileşik eksikse ya da CID'i farklıysa durur (dışa açık). |
| `refreshAtlas(fetchMedia, only, structuresOnly, refreshed)` | Ana iş: verileri okur, istenirse medyayı indirir, atlas katmanını uygular ve iki dosyayı yazar (dışa açık; `refresh-scientific-catalog.mjs` de çağırır). |

### `deploy/scripts/refresh-compound-properties.mjs`
`compound-properties.json` dosyasını (formül, ağırlık, IUPAC adı, InChIKey, CID) PubChem'den yeniler.

| Fonksiyon | Ne yapar |
|---|---|
| `--force` | CLI bayrağı: kaydı olan satırları da yeniden çeker. |
| (ana akış) | Her bileşik ürününü adla (demir oksitlerde sabit CID ile) arar, 404'te formülle tekrar dener, her satırdan sonra dosyayı kaydeder; hata varsa çıkış kodu 1 olur. |

### `deploy/scripts/refresh-element-properties.mjs`
`element-properties.json` dosyasını PubChem periyodik tablosundan yeniden üretir; tam 118 element gelmezse yazmaz.

| Fonksiyon | Ne yapar |
|---|---|
| `numericValue(row, column)` | Bir PubChem hücresini sayıya çevirir, boşsa null döner, sayı değilse hata verir. |
| (ana akış) | Tabloyu indirir, sütunları satırlarla eşler, her element için sayısal alanları, elektron dizilimini ve keşif yılını yazar. |

### `deploy/scripts/refresh-scientific-catalog.mjs`
`science-service/Data/` içindeki iki dosyayı baştan kurar: elementler PubChem, RSC ve NIST'ten gelir, sonra `apply-element-reference-data.mjs` boşlukları doldurur; bileşikleri `pubchem-compounds.mjs` kurar. En sonda atlas katmanını uygular.

| Fonksiyon | Ne yapar |
|---|---|
| `--compounds` | CLI bayrağı: yalnız bileşikleri yeniler, elementlere dokunmaz. |
| `--force` | CLI bayrağı: indirme önbelleğini yok sayıp her şeyi yeniden indirir. |
| `rounded(n)` | Birim dönüşümündeki kayan nokta gürültüsünü temizler. |
| `evToKj(value)` | eV/parçacık değerini kJ/mol'e çevirir. |
| `temperature(value)` | Kelvin değerinden `{k, c}` çifti üretir. |
| `clean(s)` | HTML tablo hücresini düz metne çevirir. |
| `expandConfiguration(config, seen)` | `[Ne] 3s2` gibi soy gaz çekirdeklerini açarak tam elektron dizilimini üretir. |
| `fact(label)` / `strictFact(label)` | RSC sayfasındaki etiketin yanındaki hücreyi metin / sayı olarak verir. |
| `quote(label)` | Hücrenin metnini olduğu gibi verir; RSC `not_quoted` listesindeyse `null`. |
| (ana akış) | 118 elementi kurup yazar, kullanılmayan referans değerlerini ekrana bildirir, bileşikleri kurdurur ve `refreshAtlas()` çağırır. |

### `deploy/scripts/pubchem-compounds.mjs`
`web-app/src/data/known-compounds.json` içindeki her bileşik için PubChem'den bir bilim kaydı kurar. PubChem aynı numara altında başka maddelere ait ifadeleri de tutar; bu yüzden bir ifade yalnız kaynağı bizim bileşiğin adını taşıyorsa alınır. Hiçbir kuralın tanımadığı bir ad script'i durdurur ve `deploy/data/pubchem-review.json` içinde elle karara bağlanır.

| Fonksiyon | Ne yapar |
|---|---|
| `isCasNumber(text)` | CAS numarasının biçimini ve denetim basamağını sınar (dışa açık). |
| `PubChemRecord` | Bir PubChem kaydını başlıklarına göre okur; yalnız kaynağı bizim bileşiği anlatan ifadeleri verir (dışa açık). |
| `compoundRecord(compound, descriptors, view, masses, casView)` | Tek bir bileşik kaydını kurar; PubChem'deki formül bizimkiyle aynı atomları içermiyorsa durur (dışa açık). |
| `buildCompounds()` | Gerekenleri indirir ya da önbellekten okur, bütün kayıtları döndürür; dosya yazmaz (dışa açık). |

### `deploy/scripts/science-sources.mjs`
Veri yenileyen script'lerin ortak parçası: önbellekli ve yavaş indirme, sayı çevirme, kaynak kaydı ve kaynakların lisansı. Lisanslar `deploy/data/source-licenses.json` dosyasındadır; `not_quoted` listesindeki kaynağın ifadesi kayıtlara girmez, `ghs_codes_from` listesindekinin yalnız GHS kodları girer.

| Fonksiyon | Ne yapar |
|---|---|
| `download(url, name, options)` | Önbellekte varsa oradan, yoksa internetten okur; başarısız isteği artan aralıklarla yineler. |
| `number(value)` | Sonlu sayıya çevirir; boş/geçersizse null döner. |
| `source(id, name, url, fields)` | Kaynak kaydını lisansıyla kurar; tarih olarak gerçekten indirilen adresin edinme tarihini kullanır. |
| `mayQuote(name)` | Kaynağın ifadesi alınabilir mi; `not_quoted` listesindeyse hayır. |
| `mayTakeGhsCodes(name)` | Kaynağın GHS kodları alınabilir mi; `ghs_codes_from` listesi `not_quoted` listesinden önce gelir. |
| `nonCommercial(name)` | Kaynağın lisansı ticari kullanımı yasaklıyor mu. |
| `credit(name)` | Alıntılanan kaynağın adı, lisansı, lisans bağlantısı ve ticari kullanım yanıtı. Lisansı dosyada olmayan kaynakta durur. |
| `licensed(source)` | Kaynak kaydına lisansını ekler. |

### `deploy/scripts/apply-element-reference-data.mjs`
Element dosyasındaki boş alanları `deploy/data/element-reference-data.json` içindeki açık lisanslı değerlerle doldurur ve listelenen düzeltmeleri uygular. Dolu bir alanın üstüne yazmaz; farklı değeri ekrana bildirir. İki kez çalıştırmak sonucu değiştirmez.

| Fonksiyon | Ne yapar |
|---|---|
| `applyReferenceData(elements)` | Verilen element listesini yerinde tamamlar; kullanılmayan değerleri `kept` olarak döndürür (dışa açık). |

### `deploy/scripts/secret-scan.mjs`
Çalışma ağacında sızmış anahtar ve demo şifre arayan hafif tarayıcı; JSON rapor basar.

| Fonksiyon | Ne yapar |
|---|---|
| `isAllowlistedPath(path)` | Görsel, kilit dosyası, tarama belgeleri ve script'in kendisi gibi gürültü kaynaklarını atlar. |
| `walk(dir)` | Klasörü özyineli dolaşır, 1,5 MB altındaki metin dosyalarında desenleri arar. |
| (ana akış) | Git geçmişinde eski demo şifresini arar, raporu yazar; docs/ dışında özel anahtar, AWS anahtarı veya demo şifre bulursa çıkış kodu 1 olur. |

### `deploy/scripts/test-backup-restore.mjs`
Yerel PostgreSQL kurtarma provası: her veritabanını yedekler, geçici veritabanına geri yükler ve içeriğin birebir aynı olduğunu doğrular.

| Fonksiyon | Ne yapar |
|---|---|
| `quote(value)` | SQL tanımlayıcısını (tablo/veritabanı adı) güvenle tırnaklar. |
| `dockerExec(...args)` | Postgres konteynerinde komut çalıştırır (pg_dump, pg_restore, rm). |
| `fingerprint(client)` | Her tablonun satır sayısını ve tüm satırların MD5 özetini çıkarır. |
| (ana akış) | Aynı anlık görüntüden parmak izi + yedek alır, geri yükler, karşılaştırır; geçici veritabanını ve dosyayı her durumda siler, raporu `artifacts/local/` altına yazar. |

### `deploy/scripts/test-e2e.mjs`
Çalışan yerel sisteme karşı uçtan uca regresyon; yalnız simülasyonu kullanır, gerçek ödeme yapmaz.

| Fonksiyon | Ne yapar |
|---|---|
| `check(name, test)` | Senkron doğrulamaları çalıştırır, başarılıysa `PASS` yazar ve sayar. |
| `pause(ms)` | Bekler. |
| `call(path, options)` | API'yi çağırır, HTTP kodunu doğrular, 429'da biraz bekleyip tekrar dener; JSON/metin döndürür. |
| `createAccount()` | Yeni hesap açar, giriş yapar ve API anahtarı üretir. |
| `waitForCompletedOrder(id, key)` | Sipariş Completed olana kadar bekler; Failed görürse hemen hata verir. |
| `waitForHoldings(key, isReady, label)` | Holding listesi koşulu sağlayana kadar bekler. |
| `waitUntilSettled(read, isSettled, label)` | Bir değeri 500 ms arayla okur ve koşul art arda dört kez sağlanınca döner; mesajla gelen ve arkasından geç bir etki gelebilen sonuçlar içindir (iptalden sonra gelen tahsilat ve iadesi). |
| `fetchLedger(key, pageSize)` | Cüzdan defterini `nextCursor` imlecini izleyerek `pageSize` satırlık sayfalarla baştan sona okur; hiçbir sayfanın sınırdan uzun olmadığını da doğrular. |
| `fetchAllPages(firstPath)` | Sayfalı listenin `next` linklerini izleyerek bütün sonuçları toplar. |
| `setCookies(response)` | Yanıtın kurduğu çerezleri ad → değer ve küçük harfli özellikler olarak okur. |
| `browserCall(path, options)` | Siteden gelen bir tarayıcı isteği gibi çağırır: verilen çerezleri `Cookie` başlığına koyar ve `Sec-Fetch-Site` (varsayılan `same-origin`) ekler; ham yanıtı döner. |
| (ana akış) | Katalog, geçersiz girdi, idempotent ödeme, saga, hesaplar arası yalıtım, bileşik siparişi, satış ve eşzamanlı satış kontrollerini sırayla yapar. Sonra iptali dener: teslim edilmiş sipariş 409 (`ORDER_NOT_CANCELLABLE`), başka hesabın siparişi 404, anahtarsız istek 401 alır; ardından bir sipariş verip hemen iptal eder. Bu istek saga ile yarışır ve iki sonuç da geçerlidir: iptal kazanırsa sipariş Failed kalır, bakiye eski değerine oturur ve varlık eklenmez; saga kazanırsa yanıt 409'dur, sipariş tamamlanır, gram varlıklara eklenir ve tutar bir kez çekilir. En sonda defteri ikişer satırlık sayfalarla okur: her hareket bir kez ve en yeniden eskiye gelir, tuz siparişinin alışı ve satışı listededir, satırların toplamı bakiyeye eşittir ve uydurma imleç 400 alır. Son olarak web oturumunu dener (ADR 0009): giriş `HttpOnly`, `SameSite=Strict` iki çerez kurar ve yenileme çerezinin yolu `/api/v1/auth/session`'dır; erişim çereziyle cüzdan anahtarsız açılır; çerezle başka siteden ya da kaynağı belirsiz gelen POST 403 alır; yenileme iki çerezi de değiştirir; çıkış 204 döner ve sonrasında erişim çerezi gateway'de, yenileme çerezi identity'de 401 alır. |

### `deploy/scripts/test-platform.mjs`
Her servisin health/info uçlarını, derlenmiş SPA sayfalarını ve gateway üzerinden üç rotayı kontrol eder.

| Fonksiyon | Ne yapar |
|---|---|
| `check(name, run)` | Bir kontrolü çalıştırır, sonucu kaydeder; hata fırlatmaz, bütün kontroller çalışır. |
| `request(url, options)` | 15 sn içinde HTTP 200 dönmesini şart koşan istek atar. |
| `json(url, options)` | `request` cevabını JSON olarak döndürür. |
| (ana akış) | Servis portlarını, web sayfalarını ve varlık dosyalarını, sonra bilim API'si, ticker ve stok rotalarını dener; JSON özet basar. |

### `deploy/scripts/test-scientific-api.mjs`
Açık bilim API'sinin (v2) canlı sözleşme kontrolü; gateway'e, atlasa ya da tek başına science-service'e karşı çalışır.

| Fonksiyon | Ne yapar |
|---|---|
| `send(path, options)` | İstek atar; 429 gelirse `Retry-After` kadar bekleyip yeniden dener. |
| `check(path, status, headers)` | GET atar ve HTTP kodunu doğrular. |
| (ana akış) | Bilinen değerleri, alan seçimini, listeleri (filtre, sıralama, aralık, sayfa, CSV), karşılaştırma ve arama uçlarını, formül ve denklem araçlarını, hataları, ETag/304, HEAD, CORS ve gzip'i dener. Gateway önündeyse v1 uyumunu ve özel rotaların kapalı olduğunu da dener. |

### `deploy/scripts/write-media-inventory.mjs`
`docs/ELEMENT-MEDIA-INVENTORY.md` raporunu (element başına fotoğraf/şema, lisans, inceleme durumu) yeniden üretir.

| Fonksiyon | Ne yapar |
|---|---|
| `reviewStatus(symbol, photo)` | Son sütundaki Türkçe inceleme durumunu seçer. |
| (ana akış) | Fotoğraf yolunun güvenli ve dosyanın dolu olduğunu kontrol eder, tabloyu ve özet satırını yazar. |

### `scripts/lint.ps1`
Hızlı statik kapı: web ESLint + sipariş servisinin tür denetimi (testler dahil).

| Fonksiyon | Ne yapar |
|---|---|
| (ana akış) | `npm --prefix web-app run lint` ve `npm --prefix order-service run check` çalıştırır; hata varsa aynı kodla çıkar. |

### `scripts/present.ps1`
`deploy/scripts/present-platform.ps1` kısa yolu; bütün argümanları aynen geçirir.

| Fonksiyon | Ne yapar |
|---|---|
| (ana akış) | `present-platform.ps1 @args` çağırır. |

### `scripts/test.ps1`
`deploy/scripts/test-all.ps1` kısa yolu (`-Configuration Review` ile).

| Fonksiyon | Ne yapar |
|---|---|
| `-Integration` / `-Live` / `-Browser` | Parametreler: `test-all.ps1`'e aynı adla geçirilir. |
| (ana akış) | Argüman listesini kurup `test-all.ps1` çağırır. |

### `scripts/up.ps1`
Tam platformu `docker/.env` ile derleyip başlatan tek satırlık kısa yol (`.env` önceden var olmalı).

| Fonksiyon | Ne yapar |
|---|---|
| (ana akış) | `docker compose --env-file docker/.env up -d --build` çalıştırır. |

### `Jenkinsfile`
Değişen yollara göre çalışan Multibranch pipeline (Windows ajan, `bat`).

| Fonksiyon | Ne yapar |
|---|---|
| `changedFiles()` | PR hedef dalına (yoksa HEAD~1'e) göre değişen dosyaları bulur; bulamazsa `FORCE_ALL` döndürür. |
| `touchesAny(files, prefixes...)` | Değişen bir dosya verilen öneklerden biriyle başlıyor mu söyler (`FORCE_ALL`'da hep evet). |
| `isDocsOnly(files)` | Değişiklik yalnız belge mi (docs/, .md, TODO, LICENSE) söyler. |
| (aşamalar) | `Detect paths` değişen yollardan `RUN_*` bayraklarını kurar (`science-service/Data/` web'i, `science-service/` .NET ve Playwright aşamalarını da açar); order-service, web-app, dotnet unit, wallet-service, inventory-service, Playwright smoke ve isteğe bağlı compose sağlık kontrolü aşamaları bu bayraklarla açılır. |

### `.github/workflows/ci.yml`
PR'larda ve `main` push'larında çalışan GitHub Actions hattı; birleştirme kapısı. Her iş yalnız okuduğu yollar değişince çalışır.

| Fonksiyon | Ne yapar |
|---|---|
| `changes` | Değişen yolları bulur (PR'da hedef dala, push'ta önceki commit'e göre; bulamazsa `FORCE_ALL`) ve `changed-paths.sh` çıktısını diğer işlere verir. |
| `web`, `order` | web-app için lint + test + build; order-service için check + test + build. |
| `dotnet`, `java` | `test-unit.ps1`'deki dört .NET test projesi; değişen Java servisi için `mvn -B -q test`. |
| `integration` | order-service'i derler, sonra `Element.Services.IntegrationTests` ve `Element.Compound.Tests`'in Docker isteyen testleri. |
| `e2e` | science-service'e karşı Playwright `test:e2e`. |
| `images` | Girdisi değişen her servis için `docker compose build <servis>` (sunucuda `server-up.sh`'in yaptığı derleme). science-service imajını ayrıca başlatır ve `test-scientific-api.mjs` ile dener. |
| `result` | `CI result` kontrolü: çalışan işlerden biri kırmızıysa kırmızı olur; `main` için zorunlu tutulacak tek kontrol. |

### `.github/scripts/changed-paths.sh`
Değişen yollardan hangi CI işlerinin gerektiğini çıkarır.

| Fonksiyon | Ne yapar |
|---|---|
| `touches(prefixes...)` | Değişen bir yol verilen öneklerden biriyle başlıyor mu söyler (`FORCE_ALL`'da hep evet). |
| `flag(command...)` | Komut başarılıysa `true`, değilse `false` yazar. |
| `add_image(service, compose, prefixes...)` | Girdileri değişen imajı `images` listesine ekler. |
| (ana akış) | Yolları işlerin gerçekten okuduğu dosyalara göre eşler (ör. `docs/kilavuz/` ve iki bilim dosyası web'i, `web-app/public/openapi.json` .NET testlerini açar); `web`, `order`, `dotnet`, `integration`, `e2e` bayraklarını ve `java`, `images` JSON listelerini `GITHUB_OUTPUT` biçiminde yazar. |

### `docker-compose.yml`
Tam yerel platform. Ortak ayarlar iki YAML çapasındadır: `x-base` (`restart: unless-stopped`, ağ, 3×10 MB log) ve uygulama servisleri için `x-app` (`x-base` + `init: true` + bellek ve işlemci sınırı).

| Konu | Nasıl |
|---|---|
| Portlar | Gateway ve web dahil hepsi yalnız `127.0.0.1`'e bağlıdır; ağdaki başka bir makine bağlanamaz. Dışarıya açmak public yığının işidir. |
| Postgres bağlantıları | Sunucuda servislere 97 bağlantı kalır. Paylaşım: catalog 30, identity 20, shipment 10, compound 5; order, wallet ve inventory'de kütüphane varsayılanı olan 10. Bir servisin ikinci kopyası kendi payını ister. |
| science-service | Veritabanı, broker ve sır almaz; verisi imajın içindedir. İstek sınırı kapalıdır, sınırı gateway koyar. |
| identity-service | RabbitMQ ve Redis'in yalnız "başladı" olmasını bekler. Broker kapalıyken de açılır (hesap silme duyurusu outbox'ta bekler), Redis kapalıyken de (ADR 0007). |
| Sağlık kontrolü | Postgres `pg_isready -h 127.0.0.1` ile yoklanır, ilk kurulumdaki geçici sunucu hazır sayılmaz. RabbitMQ'da AMQP portuna bakılır. |
| Temiz kapanış | Postgres ve RabbitMQ'ya 30 sn verilir. |
| RabbitMQ verisi | `hostname: rabbitmq` sabittir, yoksa yeniden oluşturmada kalıcı kuyruklar kaybolur. Volume adı 4.4 ile `rabbitmq4_data` oldu; eskisi geri dönüş için durur (`docs/runbooks/RABBITMQ-4.md`). |

### `docker-compose.public.yml`
Public overlay: bütün host portlarını kapatır, Production ayarlarını ve zorunlu sırları (`${VAR:?}`; `INTERNAL_API_KEY` shipment'a da verilir) ister, wallet'a `ELEMENT_ENV` geçirir (zayıf sır korumasının prod'u tanıması için), yalnız Caddy'yi (80/443 veya CADDY_HTTP_PORT/CADDY_HTTPS_PORT) yayınlar. Caddy web-app ve gateway'in yalnız "başladı" olmasını bekler, log'ları 3×10 MB ile döner; volume'lar caddy_data, caddy_config.

### `docker-compose.science.yml`
Bağımsız atlas: web uygulamasını da içeren `science-service` imajını salt-okunur dosya sistemiyle 127.0.0.1:5080'de çalıştırır. Veritabanı, broker ve sır istemez.

### `docker-compose.jenkins.yml`
Yerel Jenkins LTS kontrolcüsü (8085 arayüz, 50000 ajan portu, `element-jenkins-home` volume'u).

### `deploy/Caddyfile.elements-api`
Compose içindeki Caddy ayarı: HSTS dahil güvenlik başlıkları, inline script'e izin vermeyen CSP (`form-action 'self'`; stil için `'unsafe-inline'` kalır), 1 MB gövde sınırı, `/api*` ve `/swagger*` → gateway, geri kalan her şey → web-app. Arkadaki geçit ya da site kapalıysa Caddy'nin kendi yanıtı da açıklar: `/api*` için problem gövdesi, site için Türkçe bir cümle, ikisinde de `Retry-After: 5` (`handle_errors`). Güvenlik başlıkları bir parçada (`security_headers`) durur ve iki yerde kullanılır, çünkü Caddy onları hata yanıtına kendiliğinden eklemez.

### `deploy/Caddyfile.elements-api.example`
Caddy'nin konteyner yerine host üzerinde çalıştığı düzen için örnek (gateway 127.0.0.1:5000, web 127.0.0.1:6241).

### `docker/Dockerfile.postgres`
`postgres:16-alpine` imajına `init-scripts/` klasörünü gömen Postgres imajı.

### `docker/init-scripts/init.sh`
Boş volume ile ilk açılışta yedi servis veritabanını (identity, market, order, wallet, inventory, shipment, compound) ve her biri için ayrı bir giriş rolü oluşturur (`element_identity`, `element_catalog`, …; şifreleri `DB_PASSWORD_*`). Veritabanının sahibi kendi rolüdür ve `PUBLIC`'in bağlanma hakkı kaldırılır: bir servis ele geçirilse de başka servisin verisine bağlanamaz. Süper kullanıcı bu betik, yedek ve elle bakım için kalır.

### `docker/.env.example`
Yerel tam platform için örnek ortam dosyası; `docker/.env` olarak kopyalanır, public sunucuda kullanılmaz.

### `docker/.env.public.example`
Eski tek dosyalık public şablon; Prod yerel duman ayarlarının kopyası.

### `docker/.env.public.dev.example`
Public Dev ortamının şablonu (Caddy 8080, Development ayarları); `docker/.env.public.dev` olarak kopyalanır.

### `docker/.env.public.test.example`
Public Test ortamının şablonu (Caddy 8081, Staging ayarları); `docker/.env.public.test` olarak kopyalanır.

### `docker/.env.public.prod.example`
Public Prod ortamının şablonu (yerelde Caddy 8082); gerçek sunucuya geçiş adımlarını da anlatır, `fill-public-prod-env.ps1` bundan üretir.

### `docker/README.md`
Docker klasörünün, ortam değişkenlerinin, portların ve sık sorunların Türkçe açıklaması.

### `deploy/tests/public-env-matrix.test.mjs`
Fonksiyon içermeyen test dosyası: public şablonların port, proje adı ve sır kurallarını ve `present-public.ps1` ile uyumunu doğrular.

### `deploy/tests/caddy-outage.test.mjs`
Gerçek bir Caddy'yi yayındaki ayarla ve arkasında kimse olmadan açar; geçit ya da site kapalıyken ne yanıt verdiğini doğrular. Docker yoksa atlanır.

### `deploy/tests/Element.Services.IntegrationTests/Element.Services.IntegrationTests.csproj`
Entegrasyon test projesi: xUnit, Testcontainers (Postgres, Redis, RabbitMQ), MassTransit ve gateway, catalog, identity, shipment, notification servislerinin proje referansları. Testlerin adları denetlenen davranışı söyler; aşağıda her dosyanın neyi kanıtladığı yazar.

### `deploy/tests/Element.Services.IntegrationTests/Properties/AssemblyInfo.cs`
Testlerin paralel çalışmasını kapatan tek satırlık ayar.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/IntegrationTestContainers.cs`
Test sınıfı başına compose'takiyle aynı imajlardan geçici Postgres, Redis ve RabbitMQ açar, servis veritabanlarını oluşturur, iş bitince siler. Postgres ve RabbitMQ ayrıca ortak bir Docker ağındadır; konteynerde çalışan bir servis onlara `postgres` ve `rabbitmq` adıyla ulaşır.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/IntegrationTestSettings.cs`
Test edilen .NET servisini konteynerlerin Postgres ve RabbitMQ adreslerine bağlayan ayarlar.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/IdentityApp.cs`
Konteynerlere bağlı identity-service: kayıt, giriş ve yenileme kısayolları, veritabanına ikinci bir bağlantı (kilit tutup iki isteği üst üste getirmek için) ve gateway'in Redis'te okuduğu oturum işareti.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/OrderNodeTestHost.cs`
Node order-service'i konteynerlere bağlı ayrı bir süreç olarak boş bir portta başlatır, `/health` cevap verene kadar bekler ve test bitince kapatır. `order-service` önceden derlenmiş olmalıdır.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/WalletServiceContainers.cs`
Java wallet-service'i `wallet-service/Dockerfile`'dan derleyip ortak ağda çalıştırır; yanında sabit alış fiyatı dönen küçük bir catalog taklidi açar. `element-wallet-service-it` imajı bilerek silinmez, sonraki derleme önbellekten hızlı geçer. İlk çalıştırma Maven bağımlılıklarını indirdiği için birkaç dakika sürer.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/SagaEventPublisher.cs`
Çalışmayan bir servisin yerine MassTransit zarfıyla olay yayınlar ve bir kuyruktan sıradaki mesajı alır.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/BrokerSpy.cs`
Bir .NET servisinin yayınladığı olayı Java ve Node tüketicilerinin aldığı haliyle yakalar; aynı mesajı verilen kimlikle yeniden göndererek brokerın tekrar teslimini oynar.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/InboxConcurrencyAssert.cs`
Bir servisin inbox satırında çalışan bir eşzamanlılık belirteci olduğunu denetler: yeniden teslim araya girerse ilk teslimin son yazması `DbUpdateConcurrencyException` vermelidir. Belirteç yokken iki teslim de tüketiciyi çalıştırır.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/ProblemAssert.cs`
Hata yanıtının bütün servislerin söz verdiği biçimde (`application/problem+json`, `status`, `title`) olduğunu denetler.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/OrderApiModels.cs`
Testlerin kullandığı sipariş isteği ve yanıtı kayıtları.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/TestHttpBridge.cs`
Bellek içi test sunucusunu gerçek bir porta açar; ayrı süreçteki Node servisi catalog'a böyle ulaşır.

### `deploy/tests/Element.Services.IntegrationTests/Infrastructure/BufferingLogger.cs`
Testcontainers'ın yazdıklarını (docker derleme çıktısı dahil) bellekte tutar; bir imaj derlenemezse son satırlar hata mesajına eklenir.

### `deploy/tests/Element.Services.IntegrationTests/CatalogConcurrencyIntegrationTests.cs`
Üst üste binen fiyat adımları, satışlar ve stok kopyaları hiçbir güncellemeyi kaybetmez ve kilitlenmez; yarıda kalan bir tüketici iz bırakmaz; aynı anda gelen kalabalık veritabanına en çok birkaç sorguya mal olur.

### `deploy/tests/Element.Services.IntegrationTests/CatalogDatabaseRulesIntegrationTests.cs`
Fiyat ve stok kuralını bozan satırı veritabanının kendisi reddeder; kuralları ekleyen migration bozuk satırlı bir veritabanında da çalışır.

### `deploy/tests/Element.Services.IntegrationTests/CatalogHttpContractIntegrationTests.cs`
catalog-service v1 yanıtlarının metnini sabitler: alan adları ve sırası, ondalıklar, varsayılanlar, durum kodları, önbellek başlıkları. Burada kırmızı bir test, bir istemcinin fark edeceği bir değişiklik demektir.

### `deploy/tests/Element.Services.IntegrationTests/CatalogOutboxIntegrationTests.cs`
Fiyat değişikliği ile olayı birlikte yazılır ya da birlikte geri alınır; yeniden teslim edilen satış fiyatı bir kez oynatır.

### `deploy/tests/Element.Services.IntegrationTests/CatalogPriceStreamIntegrationTests.cs`
Bir simülatör adımı bütün fiyatlarla tek olaydır; yazılan fiyat açık canlı akışa ulaşır; dolu kopya yeni bağlantıya 503 ve `Retry-After` döner.

### `deploy/tests/Element.Services.IntegrationTests/CatalogStockCopyIntegrationTests.cs`
inventory'nin duyurduğu stok element satırına ve ticker'a ulaşır; geç gelen eski değer bir şey değiştirmez; açılışta okunan raf kalan elementleri doldurur.

### `deploy/tests/Element.Services.IntegrationTests/GatewayApiKeyIntegrationTests.cs`
Gateway, gerçek identity ve Redis birlikte: açık rotalar anahtarsız çalışır; anahtar identity'ye bir kez sorulur; iptal edilen, şifresi değişen ya da silinen hesabın anahtarı sonraki istekte reddedilir; identity kapalıyken hatırlanan anahtar çalışır (ADR 0007).

### `deploy/tests/Element.Services.IntegrationTests/WebSessionIntegrationTests.cs`
Web oturumu (ADR 0009): giriş iki `httpOnly` çerez kurar, yenileme token'ı değiştirir, geri gelen eski token oturumu kapatır; çıkış, yeni şifre ve hesap silme oturumu bitirir. Aynı kurallar gateway önünde de denenir; başka siteden gelen istek reddedilir.

### `deploy/tests/Element.Services.IntegrationTests/IdentityServiceIntegrationTests.cs`
Kayıt → giriş → API anahtarı → iç doğrulama akışı ve webhook abonelikleri.

### `deploy/tests/Element.Services.IntegrationTests/IdentityConcurrencyIntegrationTests.cs`
Hesap sınırları aynı anda gelen isteklerde de tutar: beş yanlış şifre, yirmi oturum, adres başına tek hesap; yeni şifre ya da silme ile çakışan giriş açık oturum bırakmaz.

### `deploy/tests/Element.Services.IntegrationTests/IdentityDatabaseIntegrationTests.cs`
Identity veritabanı domain'in yazmayacağı satırı reddeder; son migration'dan önceki bir veritabanı yerinde yükselir ve anahtarları ile oturumları çalışmaya devam eder.

### `deploy/tests/Element.Services.IntegrationTests/IdentitySecurityIntegrationTests.cs`
Yanıt ve log satırları sır sızdırmaz, bilinmeyen adres bilinen gibi cevap alır; Redis yokken biten oturum, Redis dönünce işaretlenir.

### `deploy/tests/Element.Services.IntegrationTests/IdentityAccountErasureIntegrationTests.cs`
Hesap silme ve `UserDeletedEvent` tek yazımdır; olay gecikmeden sonra bir kez daha duyurulur; gerçek order ve shipment servisleri hesabın satırlarını siler (ADR 0006).

### `deploy/tests/Element.Services.IntegrationTests/LearningIntegrationTests.cs`
Öğrenme ilerlemesi cihazlar arasında birleşir; şifre değiştirme, e-posta bağlantıları, dışa aktarma, hesap silme ve anahtar sınırı.

### `deploy/tests/Element.Services.IntegrationTests/NotificationPriceWebhookIntegrationTests.cs`
Fiyat olayları her aboneye imzalı tek bir `price.updated` teslimatı olur; kapanan bir kopyanın yarım bıraktığı sipariş bildirimini sonraki kopya aynı kimlikle gönderir; bir müşterinin ölü adresi diğerini bekletmez.

### `deploy/tests/Element.Services.IntegrationTests/OrderServiceIntegrationTests.cs`
Gerçek Node süreci ve gerçek broker: siparişin sahibi, yetki, sağlık, iptal, hesap silme ve kimsenin okuyamadığı mesajın ayrılması. Kuralların tamamı order-service'in kendi testlerindedir.

### `deploy/tests/Element.Services.IntegrationTests/SagaFlowIntegrationTests.cs`
Gerçek order, catalog ve shipment ile bir satın alma Completed'a ulaşır. Java servisleri açılmaz; stok ve ödeme olaylarını test yayınlar. Java'lı tam akışı `test-e2e.mjs` dener.

### `deploy/tests/Element.Services.IntegrationTests/ShipmentOutboxIntegrationTests.cs`
Bir sipariş için aynı anda gelen ve yinelenen istekler tek kargo açar; her yanıt takip numarasını taşır; eski bir veritabanı içinde ne olursa olsun yükselir.

### `deploy/tests/Element.Services.IntegrationTests/WalletServiceIntegrationTests.cs`
Konteynerdeki gerçek Java wallet-service: hoş geldin Kredisi, sipariş başına tek borç, anahtarlı satışın bir kez yapılması, defterin sayfaları ve silinen hesabın cüzdanı. Ödeme olaylarını test yayınlar.

**Script'lerin veri dosyaları** `deploy/data/` altındadır: `atlas-editorial.mjs` (editoryal metinler), `atlas-media.json` (medya listesi), `atlas-photo-selections.json` (elle seçilen fotoğraflar), `element-reference-data.json` (element boşluklarını dolduran değerler ve düzeltmeler), `pubchem-review.json` (PubChem ifadeleri için elle verilen kararlar). `deploy/jenkins/` gece işinin ve Job DSL'in tanımlarını tutar.

## Yapılandırma

Şifre ve anahtarların yerel geliştirme değerleri bu kılavuzda `<yerel-varsayılan>` olarak gösterilir; gerçek değerler `docker/.env.example` dosyasındadır. Production modunda servisler bu varsayılanlarla açılmayı reddeder.

| Değişken | Varsayılan | Ne işe yarar |
|---|---|---|
| `POSTGRES_USER` / `POSTGRES_PASSWORD` | `postgres` / `<yerel-varsayılan>` | Postgres süper kullanıcısı: ilk kurulum betiği, yedek ve elle bakım için. Servisler bununla bağlanmaz. |
| `DB_PASSWORD_IDENTITY`, `_CATALOG`, `_COMPOUND`, `_ORDER`, `_WALLET`, `_INVENTORY`, `_SHIPMENT` | `<yerel-varsayılan>` (public'te zorunlu) | Her servisin kendi veritabanı rolünün şifresi. Yedi ayrı sır: biri sızarsa diğer veritabanları açılmaz. |
| `POSTGRES_HOST_PORT` | `5432` | Postgres'in host'ta yayınlandığı port (dolu ise ör. 5434). |
| `JWT_SECRET` | yerelde `<yerel-varsayılan>`; public'te zorunlu | Identity'nin JWT imza anahtarı; compose aynı değeri gateway'e de verir, gateway web oturumunun token'ını bununla doğrular. |
| `INTERNAL_API_KEY` | yerelde `<yerel-varsayılan>`; public'te zorunlu | Servisler arası iç uçların anahtarı. |
| `WEB_HOST_PORT` | `6241` | Web uygulamasının host portu; compose'taki CORS listesi ve origin varsayılanları bunu izler. |
| `PUBLIC_WEB_ORIGIN` | `http://localhost:${WEB_HOST_PORT:-6241}` | Web uygulamasının adresi: gateway CORS ve köken denetiminde, identity e-posta linklerinde kullanır. |
| `VITE_PUBLIC_SITE_URL` | `http://localhost:${WEB_HOST_PORT:-6241}` | Web paketine gömülen canonical/OG/sitemap adresi (değişince web imajı yeniden derlenir). |
| `VITE_API_BASE_URL` | yerelde `http://localhost:5000/api/v1`, public'te `/api/v1` | Tarayıcının çağırdığı API kökü (derleme anında gömülür). |
| `VITE_CAPTCHA_SITE_KEY` / `CAPTCHA_SECRET_KEY` | boş | Cloudflare Turnstile anahtarları; boşsa captcha kapalı. |
| `PUBLIC_API_BASE` | `http://localhost:5000` | Catalog/compound HATEOAS ve swagger linklerinin kökü. |
| `TRUSTED_PROXY_CIDRS` | yerelde boş, public'te `10.0.0.0/8,172.16.0.0/12,192.168.0.0/16` | Gateway'in `X-Forwarded-For` yazmasına güvendiği proxy ağları. Boşsa bütün özel ağlara güvenir; hatalı bir CIDR gateway'in açılışını durdurur. |
| `RABBITMQ_DEFAULT_USER` / `RABBITMQ_DEFAULT_PASS` | `guest` / `<yerel-varsayılan>` | Broker kullanıcı bilgileri (servislere de aktarılır). |
| `SMTP_HOST` / `SMTP_PORT` / `SMTP_FROM` / `SMTP_USER` / `SMTP_PASSWORD` / `SMTP_ENABLE_SSL` | boş / `587` / boş / boş / boş / `true` | E-posta gönderimi; host boşsa şifre kurtarma kapalıdır. |
| `ELEMENT_ENV` | `prod` | Public yığında konteyner adlarının ön eki (`element-<env>-...`). |
| `ASPNETCORE_ENVIRONMENT` / `NODE_ENV` | yerelde `Development` / `development`, public'te `Production` / `production` | Servislerin çalışma ortamı (env dosyasından ezilebilir). |
| `CADDY_SITE` | public'te zorunlu (yerel `http://:80`) | Caddy'nin site adresi; gerçek sunucuda yalnız alan adı. |
| `CADDY_HTTP_PORT` / `CADDY_HTTPS_PORT` | `80` / `443` | Caddy'nin host portları (yerel şablonlar 8080-8082 / 8443-8445). |
| `WALLET_WELCOME_GRANT` | public'te `1000` (servis varsayılanı 10000) | Yeni cüzdana verilen hoş geldin Kredisi. Compose aynı değeri web derlemesine `VITE_WELCOME_GRANT` olarak geçirir; sayfadaki tutar cüzdanın verdiğiyle aynı kalır (değişince web imajını yeniden derle). |
| `SAGA_TIMEOUT_SUBMITTED_SEC` / `SAGA_TIMEOUT_STOCK_RESERVED_SEC` / `SAGA_TIMEOUT_SHIPPING_SEC` | `120` / `120` / `180` (compose'ta sabit) | Satın alma saga'sının durum başına zaman aşımı. |
| `DEFAULT_STOCK_GRAMS` | `100000` (compose'ta sabit) | Inventory servisinde element başına başlangıç stoğu. |
| `STOCK_RESTOCK_CRON` | `0 0 4 * * MON` | Haftalık stok takviyesinin zamanı (Spring cron, altı alan; konteyner saati UTC). `-` yazılırsa takviye kapanır. |
| `Shipment__FailQuantityGte` | `0` (kapalı, compose'ta sabit) | Test kancası: bu gramdan büyük/eşit kargoları reddeder. Sayı olmayan bir değer servisi açtırmaz. |
| `Market__SpreadPct` | `0.008` (compose'ta sabit) | Catalog'un alış/satış makası (%0,8). 1 ve üstü servisi açtırmaz. |
| `Api__RequestsPerMinute` | platformda `0`, tek başına `300` | science-service'in IP başına istek sınırı. Platformda kapalıdır, çünkü bütün istekler gateway'in adresinden gelir ve sınırı gateway koyar. |
| `APP_MEM_LIMIT` / `APP_CPUS` / `JAVA_MEM_LIMIT` | `512m` / `1.0` / `640m` | Uygulama konteynerlerinin bellek ve işlemci sınırı; Java servislerinin belleği ayrıdır. |
| `POSTGRES_MEM_LIMIT` / `RABBITMQ_MEM_LIMIT` | `1g` / `512m` | Postgres ve RabbitMQ konteynerlerinin bellek sınırı. |
| `Inventory__BaseUrl` | `http://inventory-service:8080` (compose'ta sabit) | Catalog'un stok kopyası için rafın tamamını okuduğu inventory adresi (açılışta ve 5 dakikada bir). Boşsa okuma yapılmaz, kopya yalnız olaylarla güncellenir. |
| `API_BASE` | `http://localhost:5000` | `test-e2e.mjs` ve `test-platform.mjs` için gateway adresi (yalnız localhost). |
| `SCIENCE_CACHE` | `artifacts/science-cache/` | Bilim verisini yenileyen script'lerin indirme önbelleği. Dolu bir önbellekle script internetsiz çalışır. |
| `WEB_BASE` | `http://localhost:6241` | `test-platform.mjs` için web adresi (`test-all.ps1 -Live` bunu `-WebBase` ile doldurur). |
| `SCIENCE_API_BASE` | `http://localhost:5000` | `test-scientific-api.mjs` için API adresi. |
| `RUN_COMPOSE_SMOKE` | yok | Jenkins'te `1` ise compose sağlık aşaması çalışır. |
| `CHANGE_TARGET` | `main` | Jenkins'in değişiklikleri karşılaştırdığı hedef dal (PR'larda Jenkins doldurur). |

## Testler

- `deploy/tests/public-env-matrix.test.mjs`: public Dev/Test/Prod şablonlarının port ve proje adları çakışmıyor mu, sırlar yeterince uzun mu, `present-public.ps1` sunucu korumasını içeriyor mu. Çalıştır: `node --test deploy/tests/public-env-matrix.test.mjs`
- `deploy/tests/caddy-outage.test.mjs`: geçit kapalıyken Caddy'nin `502` yanıtı; problem gövdesi, `Retry-After`, güvenlik başlıkları, v2'nin her siteden okunabilmesi ve sitenin Türkçe cümlesi. Çalıştır: `node --test deploy/tests/caddy-outage.test.mjs` (Docker gerekir)
- .NET birim testleri (Docker gerekmez): `./deploy/scripts/test-unit.ps1` Gateway, Compound, Science ve Services projelerini çalıştırır. Her projenin ne sınadığı kendi servisinin sayfasındadır.
- Entegrasyon testleri (Docker gerekir): önce `npm --prefix order-service ci` ve `npm --prefix order-service run build`, sonra `dotnet test deploy/tests/Element.Services.IntegrationTests --filter "Category=Integration"` ve `dotnet test deploy/tests/Element.Compound.Tests --filter "Category=Integration"`. `./deploy/scripts/test-all.ps1 -Integration` ikisini de çalıştırır.
- Canlı sistem kontrolleri (platform açıkken): `./deploy/scripts/test-smoke.ps1`, `node deploy/scripts/test-e2e.mjs`, `node deploy/scripts/test-platform.mjs`, `node deploy/scripts/test-scientific-api.mjs`, `./deploy/scripts/test-saga.ps1`, `node deploy/scripts/test-backup-restore.mjs`. Hepsini sırayla çalıştırmak için: `./deploy/scripts/test-all.ps1 -Live -Recovery`
- Script sözdizimi: her `.ps1` için `pwsh -NoProfile -Command "$null = [System.Management.Automation.Language.Parser]::ParseFile('<yol>', [ref]$null, [ref]$errs); $errs"` hiçbir şey yazmamalı; her `.mjs` için `node --check <dosya>`; compose için `docker compose -f docker-compose.yml --env-file docker/.env.example config -q`.
