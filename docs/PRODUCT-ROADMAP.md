# Yol haritası

ElementAPI ne olmak istiyor, neyi bilerek yapmıyor ve sırada ne var? Kod tarafındaki açık riskler [open-risks.md](memory-bank/open-risks.md), yayın adımları [DEPLOY-CHECKLIST.md](DEPLOY-CHECKLIST.md) dosyasındadır.

## Ürün kararı

Ana ürün, Türkçe anlatımlı ve kaynaklı bir kimya atlası ile kısa öğrenme deneyimleridir. Açık API bunun geliştirici yüzüdür. Sanal ticaret (piyasa, mağaza, sipariş) ayrı duran bir teknik demodur; öğrenmek için ondan geçmek gerekmez.

Verdiğimiz söz: "Günlük maddelerin hangi elementlerden oluştuğunu keşfet; kısa görevlerle kimyayı anlamlandır."

**İlk kullanıcı** lise düzeyinde, kimyayı Türkçe ve görerek anlamak isteyen öğrencidir. İlk geri bildirim ortağı öğretmendir. Geliştirici ikinci kullanıcıdır. Bu bir varsayımdır; gerçek kullanıcı görüşmesiyle doğrulanmadı.

**Fark nerede?** Yalnız "118 element ve bir API" yeterli değildir: [RSC](https://periodic-table.rsc.org/) ve [PubChem](https://pubchem.ncbi.nlm.nih.gov/periodic-table/) bunu zaten sunar. Sınanacak değer, Türkçe anlatımın, günlük maddelerin ve yönlendirilmiş öğrenmenin birlikte işe yarayıp yaramadığıdır.

## Neyi koruyoruz, neyi yapmıyoruz?

| Karar | Kapsam | Neden |
|---|---|---|
| Geliştir | Atlas, kaynaklar, element ile bileşik arasındaki bağlar, laboratuvar, bilim API'si | Kullanıcıya doğrudan yarar |
| Ayrı girişte tut | Piyasa, mağaza, sipariş, kargo, webhook | Dağıtık sistem örneği olarak değerli; öğrenme akışının adımı değil |
| Yapma | Gerçek ödeme ve kargo, Kubernetes, geniş izleme yığını ([ADR 0001](adr/0001-observability-metrics.md)), sınıf yönetimi | Talep kanıtlanmadan bakım yükü getirir |
| Değiştirme | `*Elx` alan adları, çalışan saga, Java servisleri | İstemciyi kırar, kullanıcıya bir şey katmaz |

## Öğrenme döngüsü

Kısa amaç → iki kart seç → keşfet → nedenini soran tek soru → ilgili bilimsel kayıt → sıradaki görev.

İlk başarı anı hesap istemez: kullanıcı H ve O'yu seçer, suyu bulur ve formüldeki oranı anlar. Üyelik ancak ilerlemeyi başka cihazda sürdürmek isteyince anlam kazanır.

## Sıradaki işler

Sıra önem sırasıdır.

1. **Yayın.** Sunucu, DNS ve TLS, gerçek sırlar, Turnstile anahtarları: [kontrol listesi](DEPLOY-CHECKLIST.md).
2. **Pilot.** Beş öğrenci ya da öğretmenle oturum. Süreyi, yardım istenen adımı ve yanlış anlaşılan cümleyi yaz; en büyük tek sorunu düzelt.
3. **İçerik incelemesi.** Türkçe açıklamaların ve rota sorularının bir öğretmen ya da kimyacı tarafından okunması.
4. **`main` koruması.** GitHub'da `CI result` kontrolünü zorunlu kılmak ([CI-GITHUB.md](CI-GITHUB.md)).
5. **Canlı test alışkanlığı.** Her yayından önce `npm --prefix web-app run test:e2e:live`.
6. **E-posta.** Şifre kurtarma için Resend ve doğrulanmış alan adı ([karar](LOCAL-VERIFICATION.md#resend-kararı)).
7. **Hafif ürün ölçümü.** Aşağıdaki sorulara yetecek kadar; kimlik ve kişisel içerik toplamadan.

İhtiyaç kanıtlanırsa: webhook'lar için kalıcı teslimat geçmişi (bugün başarısız sipariş bildirimi 10 saniye sonra bir kez yeniden denenir), öğrenme ilerlemesini identity'den ayırmak, Cloudflare proxy.

## Başarıyı nasıl anlarız?

Ana ölçü: haftada en az bir öğrenme rotasını bitiren kişi sayısı. Sayfa görüntüleme ve kayıt sayısı ürünün işe yaradığını göstermez.

| Ölçü | Hangi soruya cevap |
|---|---|
| Laboratuvarı açanlardan ilk keşfi yapanların oranı ve süresi | Başlangıç anlaşılır mı? |
| Başlanan rotaların bitirilme oranı | Görevlerin boyu ve anlatımı doğru mu? |
| Rota öncesi ve sonrası kısa sorunun sonucu | Öğreniyor mu, yoksa eşleştirme mi ezberliyor? |
| Yedi gün içinde geri dönenler | Tek seferlik oyuncak mı, tekrar açılan araç mı? |

İlk 10-20 kişilik örnekte yüzdeler kanıt sayılmaz; gözlemle birlikte okunur.

## Projeyi anlatmak

- **Ürün, üç dakika:** bir günlük madde seç, elementlerine bak, laboratuvarda keşfet, kaynağını aç, ilerlemeyi sürdür. Adımlar: [LOCAL-PRESENTATION.md](LOCAL-PRESENTATION.md).
- **Teknik, beş dakika:** bir sipariş ver ve stok → ödeme → kargo adımlarını göster. Aynı `Idempotency-Key` ile isteği tekrarla, ikinci tahsilat olmadığını göster. Sonra başarısız bir siparişte stoğun ve bakiyenin geri geldiğini göster.
- Ölçülmemiş kullanıcı sayısı, hız ya da çalışma süresi söylenmez. "Üç dil, on servis" tek başına hikâye değildir; neyin neden sadeleştirildiği hikâyedir.
