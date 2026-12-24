# Gizlilik ve güvenlik

## Veri

- Ölçümler, ayarlar ve işlem geçmişi `%LOCALAPPDATA%\Bench` klasöründeki yerel veritabanında durur.
- Dakikalık ölçümler 30 gün saklanır.
- Donma kayıtları 90 gün saklanır: o sıradaki işlemci, disk ve bellek yükü ile en yoğun programların adları. Pencere başlıkları ve içerikleri okunmaz. Donmalar sayfasından kapatılabilir.
- Mavi ekran dökümlerinden yalnızca zaman, durdurma kodu ve sürücü bilgileri 1 yıl saklanır. Dökümdeki bellek içeriği saklanmaz.
- Güvenlik sayfasındaki sonuçlar saklanmaz. Hesap adları ekranda görünür; rapora yalnızca adların gizlenmemesi seçilirse yazılır.
- Performans ve dayanıklılık testleri ile önce/sonra karşılaştırmaları (müşteri adı ve iş numarası dahil), sen silene kadar saklanır.
- Haftalık özetler 400 gün saklanır. Ayarlar sayfasından kapatılabilir.
- Firma adı, iletişim bilgisi ve logo yalnızca yerel veritabanında durur ve servis raporuna yazılır.
- Kurulu programların, sürücülerin, Windows sürümünün ve başlangıç kayıtlarının son listesi tutulur. Listeler arasındaki farklar 90 gün saklanır.
- Hesap, telemetri ve otomatik güncelleme denetimi yoktur.
- Rapor yalnızca seçtiğin yere kaydedilir ve hiçbir yere gönderilmez. PDF, bilgisayardaki Microsoft Edge ile geçici bir profilde hazırlanır; rapor internetten hiçbir şey yüklemez.

## Ağ

Program kendiliğinden internete çıkmaz. **Ağ testi** başlatıldığında bağlandığı adresler:

- `www.msftconnecttest.com`: Windows'un da kullandığı bağlantı denetimi
- `1.1.1.1`: DNS ve gecikme ölçümü

Ayrıca sistem dosyaları onarılırken Windows, bozuk parçaların özgün kopyalarını Windows Update'ten indirebilir. Bu indirmeyi Bench değil, Windows yapar.

**Güncelleme ara** ve **Güncelle** düğmeleri Microsoft'un paket yöneticisi `winget`'i çalıştırır. `winget` program listesini Microsoft'un kataloğundan, kurulum dosyalarını üreticinin adresinden indirir ve kendi gizlilik koşullarına tabidir. Kurulum dosyasının özeti katalogdakiyle uyuşmazsa `winget` kurmaz.

## Yetki

- Program yönetici yetkisi olmadan çalışır.
- Tüm kullanıcıları etkileyen bir başlangıç kaydını değiştirmek için Windows'tan izin istenir. Yükseltilen işlem yalnızca var olan bir kaydı açar veya kapatır ve kapanır.
- Onarım sayfasındaki denetim ve onarımlar için de izin istenir. Yükseltilen işlem yalnızca sabit bir iş adı ve sürücü harfi kabul eder, Windows'un kendi araçlarını tam yoluyla çalıştırır ve bitince kapanır.
- "Dökümleri incele" için de izin istenir, çünkü Windows dökümleri yalnızca yöneticilere açar. Yükseltilen işlem Windows'un küçük döküm klasöründeki en yeni 30 dosyayı okur, durdurma kodu ve sürücü adlarını geri verir ve hiçbir şey yazmaz.
- Sürücü sürümü değiştirmek için de izin istenir. Yükseltilen işlem yalnızca Windows'un zaten sakladığı ve şimdiki sürücüyle aynı üreticiye ait bir sürümü seçebilir; dosya yolu kabul etmez.
- Windows Update'i sıfırlamak da onarımla aynı yükseltilmiş işlemi kullanır.
- Programlar senin yetkinle güncellenir. İzin gerekiyorsa bunu programın kendi kurulumu ister.
- Güvenlik denetimi yönetici yetkisi istemez ve hiçbir ayarı değiştirmez; okunamayan ayar "okunamadı" olarak gösterilir.
- Program `Program Files` altına kurulur; bu klasörü yönetici olmayan bir kullanıcı veya program değiştiremez.

## Değişiklikler

| İşlem | Geri alınabilir mi |
| --- | --- |
| Başlangıç programını kapatma veya açma | Evet. Kayıt silinmez, Görev Yöneticisi ile aynı ayar kullanılır |
| Dosya temizliği | Evet, 7 gün boyunca |
| Saklanan dosyaları kalıcı silme | Hayır |
| Geri Dönüşüm Kutusu'nu boşaltma | Hayır |
| DNS önbelleğini temizleme | Hayır. Windows önbelleği kendisi yeniden doldurur |
| Sistem dosyalarını onarma | Hayır. Bozuk dosyalar özgün kopyalarıyla değiştirilir; onarım başladıktan sonra yarıda kesilmez |
| Disk denetimi | Hayır. Windows, disk kullanımdayken düzeltebildiği hataları hemen düzeltir |
| Sürücü sürümünü değiştirme | Evet, Windows önceki sürümü sakladığı sürece |
| Program güncelleme | Hayır. Başlamış bir kurulum yarıda kesilmez |
| Windows Update'i sıfırlama | Hayır. İndirilen dosyalar ve güncelleme geçmişi silinir, yüklü güncellemeler kalır |
| Uygulamayı sonlandırma | Hayır. Windows'un ihtiyaç duyduğu işlemler için sunulmaz |

Geri alınamayan işlemler, onay ekranında böyle belirtilir.

## Kaldırma

Kaldırma işlemi programı ve kaldıran kullanıcının "Windows ile başlat" kaydını siler. Saklanan dosyalar kaybolmasın diye `%LOCALAPPDATA%\Bench` klasörü yerinde kalır; gerek yoksa elle silinebilir.
