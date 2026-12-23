# Yerel geliştirme ve doğrulama

Varsayılan: her servis kendi konteynerinde. Kurulum ve sorun giderme: [YEREL-CALISTIRMA.md](../YEREL-CALISTIRMA.md). Bütün komutların tablosu: [altyapi.md](../kilavuz/altyapi.md).

## Aç ve kapat

- Tam platform: `./deploy/scripts/present-platform.ps1` (http://localhost:6241); hazır imajlarla `-NoBuild`
- Bağımsız atlas: `./deploy/scripts/present-local.ps1` (http://127.0.0.1:5080)
- Yalnız bilim API'si, Docker'sız: `dotnet run --project science-service -- --urls http://127.0.0.1:5080`
- Public yığın: `./deploy/scripts/present-public.ps1 -Environment Dev` (Test, Prod) ya da `-All`
- Durdur: `./deploy/scripts/stop-local.ps1` (veriler kalır); public için `-Public`

Portlar: gateway 5000, servisler 5001–5009 (yalnız 127.0.0.1), web 6241, Postgres 5432, Redis 6380, RabbitMQ 5672/15672. Public yığında hepsi kapalıdır, yalnız Caddy açıktır.

## Günlük döngü

- Tek satırlık bir değişiklik için bütün imajları yeniden derleme.
- Arayüz: gateway açıksa `npm --prefix web-app run dev -- --host localhost --port 5173 --strictPort`.
- Tek servis: `docker compose --env-file docker/.env up -d --build <servis>`.
- `docs/kilavuz/*.md` değişince `node web-app/scripts/write-guide.mjs` kalıba uymayan satırı söyler. `dev`, `build` ve `test` bunu kendisi çalıştırır.
- Bilim verisi değişince science-service imajını (ve sitemap için web-app'i) yeniden derle. Yenileme: `node deploy/scripts/refresh-scientific-catalog.mjs`; kurallar [scientific-catalog.md](../../deploy/scientific-catalog.md).
- Tasarım vitrini: geliştirme sunucusunda `/_ui`.

## Kontroller

Hangi değişiklikte neyin çalıştırılacağı: [LOCAL-VERIFICATION.md](../LOCAL-VERIFICATION.md). En sık kullanılanlar:

- Hepsi: `./deploy/scripts/test-all.ps1`; ağır gruplar `-Integration`, `-Browser`, `-Live`, `-Recovery`
- .NET birim: `./deploy/scripts/test-unit.ps1`
- order-service: `npm --prefix order-service test` · Java: `mvn -f wallet-service test`, `mvn -f inventory-service test`
- Site: `npm --prefix web-app run lint`, `npm --prefix web-app test`, `npm --prefix web-app run test:e2e`
- Çalışan bilim API'si: `node deploy/scripts/test-scientific-api.mjs` (`SCIENCE_API_BASE` adresi seçer)

Pull request kapısı GitHub Actions'tır: [CI-GITHUB.md](../CI-GITHUB.md).
