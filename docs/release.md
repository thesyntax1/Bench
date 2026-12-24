# Yayın

## 1. Sürüm

`Directory.Build.props` içindeki `Version` değerini artır. MSI yükseltmesi ilk üç sayıya bakar.

## 2. İmza

İmzasız kurulum dosyasında Windows SmartScreen "bilinmeyen yayıncı" uyarısı gösterir. Kod imzalama sertifikası sertifika otoritesinden kimlik doğrulamasıyla alınır. Sertifika kullanıcının deposundayken:

```powershell
.\build.ps1 -CertificateThumbprint <parmak izi>
```

Program dosyaları, MSI, kurulum motoru ve kurulum programı imzalanır ve zaman damgası eklenir. Sertifika veya parolası depoya konmaz.

## 3. Elle denetim

Her gönderimde GitHub, kurulum programını Windows Server üzerinde kurar, on altı sayfayı açar, bilerek dondurulan bir pencerenin yakalandığını, Windows'a hazırlattığı bir mavi ekran dökümünde sürücünün bulunduğunu, performans testini, dayanıklılık testini, önce/sonra ölçümünü ve PDF servis raporunu dener, ölçer ve kaldırır (`tools/smoke.ps1`). Sonuçlar çalıştırmanın özetinde, ekran görüntüleri `Screenshots` dosyasındadır. Sürüm etiketlerinde ve ileti metninde `[repair]` geçen gönderimlerde ayrıca bir Windows dosyası bilerek bozulur ve Bench ile onarılır. `[stress]` geçenlerde dayanıklılık testi durdurulmaz, beş dakika sonuna kadar çalışır. Aşağıdakiler temiz bir Windows 10 ve Windows 11 kurulumunda elle denenir:

- [ ] Kurulum, başlatma, eski sürümün üzerine yükseltme ve kaldırma
- [ ] Kurulum ekranı Türkçe Windows'ta Türkçe, diğerlerinde İngilizce açılıyor
- [ ] Türkçe ve İngilizce; açık, koyu ve yüksek karşıtlık tema; %100, %150 ve %200 ölçek
- [ ] Bir başlangıç programını kapat, Görev Yöneticisi'nde doğrula, geri al. Aynısını tüm kullanıcılara ait bir kayıtla yap
- [ ] Temizlik yap ve geri al; dosyaların yerine döndüğünü doğrula
- [ ] Onarım: denetimi durdur, yönetici iznini reddet, denetim sürerken pencereyi kapat; sonuç bildirim olarak gelmeli
- [ ] Hata geçmişi > Değişiklikler: ilk açılışta son 30 günün kurulumları görünüyor; bir program kurup "Yeniden kontrol et" deyince o da ekleniyor. Bir sürücü güncelle ve aynısını doğrula. USB aygıtı çıkarıp takmak kayıt oluşturmamalı
- [ ] Mavi ekranlar: "Dökümleri incele" ile yönetici iznini hem reddet hem onayla
- [ ] Güvenlik: standart kullanıcıyla ve başka marka virüsten koruma kuruluyken sonuçları Windows Güvenliği ile karşılaştır; her "Ayarı aç" düğmesini dene
- [ ] Dayanıklılık testi: gerçek ekran kartında 1 saat; test sürerken güç düğmesiyle kapat, açılışta sonucu gör; dizüstünü prizden çek
- [ ] Haftalık özet: bilgisayar saatini 7 gün ileri al, bildirim alanında bildirimi bekle
- [ ] Servis raporu: logolu PDF yazdır
- [ ] Disk sağlığı, sıcaklık ve pil bilgisi olan ve olmayan bilgisayar
- [ ] İnternet varken, yokken ve DNS bozukken ağ testi
- [ ] Yalnızca klavye ve Ekran Okuyucusu ile kullanım

## 4. Kaynak kullanımı

Bench açıkken, istenen durumda (pencere açık, simge durumunda, bildirim alanında):

```powershell
.\tools\measure.ps1 -Seconds 300
```

Sonuçlar ölçülmeden herhangi bir bellek veya işlemci iddiası yayımlanmaz.

## 5. Yayımlama

`artifacts` içindeki kurulum programı, MSI, ZIP ve `SHA256SUMS.txt` birlikte yayımlanır.
