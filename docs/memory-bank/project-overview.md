# ElementAPI — ürün özeti

Türkçe kimya atlası, laboratuvar ve herkese açık bilim API'si. Ana akış: element bul, kaynağını incele, laboratuvarda bileşik keşfet, öğrenme rotasını tamamla, koleksiyonunu koru.

- **Atlas:** 118 element ve 214 bileşik, her değerin kaynağıyla. Kaynağı olmayan değer boş bırakılır. Lisanslı numunesi bulunmayan elementlerin fotoğrafı bilerek yoktur.
- **Laboratuvar:** serbest tezgâh; paletten taşı, sonra Dene (tıklama, klavye ya da sürükleme). Formülü kur ve Element dedektifi isteğe bağlı oyunlardır. Gerçek deney tarifi değildir.
- **Öğrenme:** 6 rota. Misafir ilerlemesi tarayıcıda durur, JSON olarak indirilip aktarılabilir. Hesaplı kurulumda sunucuda saklanır ve cihazlar arasında birleştirilir.
- **Bilim API'si (v2):** anahtarsız. Arama, süzme, sıralama, karşılaştırma, CSV, mol kütlesi ve denklem denkleştirme. Sahibi science-service'tir.
- **Ticaret demosu:** tam platformda sanal piyasa, mağaza, sipariş ve kargo. Para birimi KREDI; gerçek ödeme ve teslimat yoktur.
- **Sistem kılavuzu:** `docs/kilavuz/`, uygulamada `/kilavuz`.

## Kullanıcının tercihleri

- Yazılar ve arayüz sade olsun: kısa cümle, somut bilgi, pazarlama dili yok.
- Ürün hem yerelde hem public compose ile sunuma hazır dursun ([PUBLIC-HOST.md](../PUBLIC-HOST.md)). Yayın kararı: e-postasız beta; sağlayıcı tercihi Resend, sonraya kaldı.
- Slogan "Atomdan bileşiğe." Ölçek kimyadır, biyoloji değil.
- Arayüz Mineral sistemi: yalnız açık tema, tek vurgu kuprit. Ayrıntı: [design-system.md](design-system.md).
- Mühendislik ölçüsü: DDD, TDD, SOLID ve ACID, koruduğu bir kural olan yerde ([ADR 0011](../adr/0011-engineering-standard.md)).

## Kaynak dosyalar

- Bilim verisi: `science-service/Data/scientific-elements.json` ve `scientific-compounds.json`.
- Laboratuvarın bileşik listesi: `web-app/src/data/known-compounds.json`; rotalar: `web-app/src/data/lessons.json`.
- Mağaza ürünleri: compound-service `Data/compounds.json` (bilim verisinden ayrıdır).
- Görseller: `deploy/data/atlas-media.json` ve `web-app/public/media/atlas`.
- Arayüz: `web-app/src`; kod haritası [kilavuz/web-app.md](../kilavuz/web-app.md).

[Senaryolar](../PRODUCT-SCENARIOS.md) sunumda yapılabilen işleri ve sınırlarını anlatır.
