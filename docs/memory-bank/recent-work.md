# Son çalışma — 23 Aralık 2026 (bilim API'si tek sahipte, her serviste mühendislik turu)

İstek: her serviste DDD, TDD, SOLID, OOP ve ACID'in bugünkü en iyi hâli, bilim API'sinin gerçekten yararlı olması ve her servisin ayrıntılı ama sade anlatılması.

- **Bilim API'si taşındı.** `/api/v2` artık yalnız science-service'te; catalog ve compound v1'de kaldı, veri `science-service/Data/` içinde. Platformda yeni bir konteyner (5009), gateway'de tek rota. Karar: [ADR 0010](../adr/0010-science-service-owns-v2.md).
- **Yeni uçlar:** birlikte arama, karşılaştırma, komşular, sınıflar, özellik sıralaması, mol kütlesi, denklem denkleştirme, CSV. Liste: [API-CHANGELOG.md](../API-CHANGELOG.md).
- **Veri:** element boşlukları açık lisanslı kaynaklardan dolduruldu, yanlış değerler düzeltildi. Bileşik kayıtları PubChem'den yeniden kuruldu; yanlış maddeye ait numaralar ve ifadeler çıkarıldı. Kurallar: [scientific-catalog.md](../../deploy/scientific-catalog.md).
- **Servisler:** iş kuralları controller'lardan domain ve kullanım durumu sınıflarına taşındı; her kural veritabanı kısıtıyla da korunuyor; her serviste mimari test var. Ölçü: [ADR 0011](../adr/0011-engineering-standard.md). Her servis kendini kılavuz sayfasındaki "Tasarım ilkeleri" bölümünde anlatır.
- **Site:** geliştirici sayfaları (`/developers`, `/docs`) yeni API'yi anlatır; kayıt sayfası kaynağı değerin yanında gösterir.
- **Dayanıklılık:** yanıtı okumayan ya da çok yavaş okuyan istemciler Caddy, gateway ve science-service'i çökertebiliyordu; üçü de artık sınırlı bellekle çalışıyor. Aşırı yükte v2 `503` ve `Retry-After` döner. MassTransit 8.5.5, Caddy 2.11.
- **Karar:** ürün ticari kullanılmayacak ([decisions.md](decisions.md)).
- **Kılavuzlar:** [kullanım](../kilavuz/kullanim.md), [mimari](../kilavuz/mimari.md) ve [teknoloji](../kilavuz/teknoloji.md) sayfaları; uygulamada `/kilavuz` altında "Başlangıç".
- **Kesinti kuralı tek:** cevap veremeyen her parça `502`/`503`/`504`, problem gövdesi ve `Retry-After: 5` döner; mesajlar kuyruğa geri gider. Tablo: [mimari kılavuzu](../kilavuz/mimari.md#bir-parça-kapanırsa).
- **Donan parça:** kapanmayan ama susan bir veritabanı 10 saniyede, susan bir broker kalp atışıyla (10 sn) fark edilir. Ayarlar: `Command Timeout` (.NET bağlantı dizesi), `socketTimeout` (Java), `query_timeout` (order). Migration'lar bu sınırın dışındadır.
- **Belgeler:** README, docs dizini, kılavuz ve bu klasör koda göre yeniden yazıldı; eski değerlendirme ve test raporları silindi.
- **Yayında dikkat:** gateway ve science-service birlikte çıkmalı; bazı hatalı ayarlar artık servisi açtırmaz. [Kontrol listesi](../DEPLOY-CHECKLIST.md#one-time-science-service-owns-v2-and-the-services-got-stricter).

Daha önceki işler: [WHAT-WAS-DONE.md](../WHAT-WAS-DONE.md).
