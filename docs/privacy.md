# Gizlilik ve güvenlik

## Veri

- Ölçümler, ayarlar ve işlem geçmişi `%LOCALAPPDATA%\Bench` klasöründeki yerel veritabanında durur.
- Dakikalık ölçümler 30 gün saklanır.
- Kurulu programların, sürücülerin, Windows sürümünün ve başlangıç kayıtlarının son listesi tutulur. Listeler arasındaki farklar 90 gün saklanır.
- Hesap, telemetri ve otomatik güncelleme denetimi yoktur.
- Rapor yalnızca seçtiğin yere kaydedilir ve hiçbir yere gönderilmez.

## Ağ

Program yalnızca **Ağ testi** başlatıldığında internete çıkar. Bağlandığı adresler:

- `www.msftconnecttest.com`: Windows'un da kullandığı bağlantı denetimi
- `1.1.1.1`: DNS ve gecikme ölçümü

## Yetki

- Program yönetici yetkisi olmadan çalışır.
- Tüm kullanıcıları etkileyen bir başlangıç kaydını değiştirmek için Windows'tan izin istenir. Yükseltilen işlem yalnızca var olan bir kaydı açar veya kapatır ve kapanır.
- Program `Program Files` altına kurulur; bu klasörü yönetici olmayan bir kullanıcı veya program değiştiremez.

## Değişiklikler

| İşlem | Geri alınabilir mi |
| --- | --- |
| Başlangıç programını kapatma veya açma | Evet. Kayıt silinmez, Görev Yöneticisi ile aynı ayar kullanılır |
| Dosya temizliği | Evet, 7 gün boyunca |
| Saklanan dosyaları kalıcı silme | Hayır |
| Geri Dönüşüm Kutusu'nu boşaltma | Hayır |
| DNS önbelleğini temizleme | Hayır. Windows önbelleği kendisi yeniden doldurur |
| Uygulamayı sonlandırma | Hayır. Windows'un ihtiyaç duyduğu işlemler için sunulmaz |

Geri alınamayan işlemler, onay ekranında böyle belirtilir.

## Kaldırma

Kaldırma işlemi programı ve kaldıran kullanıcının "Windows ile başlat" kaydını siler. Saklanan dosyalar kaybolmasın diye `%LOCALAPPDATA%\Bench` klasörü yerinde kalır; gerek yoksa elle silinebilir.
