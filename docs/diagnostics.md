# Teşhis kuralları

Her bulgu sabit bir kurala dayanır ve ölçülen değerle birlikte gösterilir. Ölçüm alınamadıysa kural çalışmaz.

Kod: `src/Bench.Core/Diagnostics/DiagnosticEngine.cs`. Bir eşik değişirse bu sayfa da değişmelidir.

| Bulgu | Koşul | Önem |
| --- | --- | --- |
| Disk alanı azalıyor | Boş alan %12'nin **ve** 40 GB'ın altında. 32 GB'tan küçük, sistem dışı bölümler hariç | Dikkat |
| | Boş alan %5'in **ve** 10 GB'ın altında | Kritik |
| Disk sağlığı | Windows diski "uyarı" veya "sağlıksız" bildiriyor | Kritik |
| Disk aşınması | Aşınma %90 veya üzeri | Dikkat |
| Bellek yetersiz | Son bir dakikanın ortalamasında fiziksel veya ayrılan bellek %90 veya üzeri | Dikkat |
| | Ayrılan bellek %95 veya üzeri | Kritik |
| Yüksek sıcaklık | Bir ısı bölgesi 95 °C veya üzeri | Dikkat |
| Pil yıpranması | Kapasite, tasarım değerinin %60'ının altında | Bilgi |
| Tekrarlayan çökme | Aynı uygulama 7 günde 3 veya daha çok kez çöktü ya da dondu | Dikkat |
| Mavi ekran | Son 30 günde 1 | Dikkat |
| | Son 30 günde birden çok | Kritik |
| Beklenmedik kapanma | Son 30 günde 2 veya daha çok | Dikkat |
| Donanım veya disk hatası | Son 30 günde kayıt var | Dikkat; kayıt kritikse Kritik |
| Başlangıç yükü | Yüksek etkili 1 veya 2 program | Bilgi |
| | Yüksek etkili 3 veya daha çok program | Dikkat |
| Açılış yavaşladı | Son 3 açılışın ortancası, önceki en çok 10 açılışın ortancasından en az %30 ve 5 saniye uzun. En az 6 kayıt gerekir | Dikkat |
| Bellek sürekli artıyor | En az 30 ölçümde düzenli artış (R² ≥ 0,85), en az 100 MB ve %20 | Dikkat |
| Sürekli işlemci kullanımı | Son ölçümlerin ortalaması %15 veya üzeri | Bilgi |
| Uzun çalışma süresi | 14 gün veya daha uzun süredir yeniden başlatılmadı | Bilgi |

## Hatadan önce ne değişti?

Program açıkken saatte bir ve her yenilemede kurulu programları, Microsoft dışındaki sürücüleri, Windows sürümünü ve başlangıç kayıtlarını önceki listeyle karşılaştırır. İlk çalıştırmada karşılaştıracak liste yoktur; yalnızca Windows'un son 30 gün içinde tarih verdiği kurulumlar gösterilir.

Bir değişiklik, tekrarlayan çökme veya mavi ekran bulgusunda ancak şu koşulların **hepsi** sağlanırsa gösterilir:

- Aynı türden en az 2 hata var.
- Günlük, değişiklikten önceki en az 7 günü kapsıyor ve bu sürede aynı hata yok.
- İlk hata değişiklikten sonra, en çok 3 gün içinde görülmüş.
- Değişikliğin zamanı en çok 1 günlük aralıkla biliniyor.
- Çökmede: çöken dosya, değişen programın klasöründe. Mavi ekranda: değişen şey bir sürücü veya Windows ve durdurma kodu donanım ya da disk arızası bildirmiyor.

Kaldırılan öğeler sebep olarak gösterilmez. En çok 3 değişiklik listelenir. Eşleşme kesin kanıt değildir ve ekranda da böyle yazılır.

"Açılış yavaşladı" bulgusu, son hızlı açılıştan sonra eklenen başlangıç programlarını da gösterir.

## Başlangıç etkisi

1. Windows açılış günlüğünde program için gecikme kaydı varsa etki **yüksek** sayılır ve süre gösterilir.
2. Kayıt yoksa programın şu anki belleğine bakılır: 300 MB ve üzeri yüksek, 100 MB ve üzeri orta, altı düşük.
3. Program çalışmıyorsa ve kayıt da yoksa etki **bilinmiyor** olarak kalır.

Windows açılış günlüğünü yalnızca yöneticilere açar.

## Bilinen sınırlar

- Microsoft Store uygulamalarının kurulumu ve güncellemesi izlenmez.
- Program kapalıyken yapılan bir değişikliğin zamanı, Windows tarih vermediyse yalnızca iki denetim arası olarak bilinir.
- Sıcaklık, anakartın bildirdiği ısı bölgesidir; işlemci çekirdeğinin sıcaklığı değildir. Birçok bilgisayar bu değeri vermez.
- Bazı USB ve RAID diskleri sağlık bilgisi vermez.
- Modem ping'e yanıt vermiyorsa, ötesindeki bağlantı çalıştığı sürece bu bir arıza sayılmaz.
