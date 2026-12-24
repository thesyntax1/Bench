# Bench

Windows 10 ve 11 için bilgisayar kontrol merkezi. Bilgisayarın durumunu tek ekranda gösterir, sorunların nedenini ölçümlere dayanarak açıklar ve düzeltmeleri onayınla, mümkün olduğunda geri alınabilir şekilde yapar.

Arayüz Türkçe ve İngilizcedir.

## Neler yapar

| Bölüm | İçerik |
| --- | --- |
| Genel bakış | İşlemci, bellek, disk, çalışma süresi ve kanıtlarıyla birlikte bulgular |
| Sistem durumu | Canlı ve geçmiş kullanım grafiği, disk sağlığı, pil, donanım veriyorsa sıcaklık |
| Performans | İşlemci, bellek ve disk hızını ölçer, bilgisayarı kendi ilk sonuçlarıyla karşılaştırır. Dayanıklılık testi işlemciyi, belleği, diski ve ekran kartını tam yükte denetler |
| Depolama | Alan haritası, klasör klasör gezinme, en büyük dosyalar |
| Başlangıç | Windows ile açılan programlar, ölçülen etkileri, açma ve kapatma |
| Uygulamalar | Hangi uygulama ne kadar kaynak kullanıyor ve neden |
| Hata geçmişi | Çökmeler, mavi ekranlar ve donanım hataları; kurulan, güncellenen ve kaldırılan program ve sürücülerle aynı zaman çizelgesinde. Mavi ekran dökümünü okuyup öne çıkan sürücüyü gösterir |
| Donmalar | Donan pencereleri ve duran bilgisayarı yakalar, o anda neyin yoğun olduğunu gösterir |
| Güvenlik | Virüsten koruma, güvenlik duvarı, güncellemeler, Windows desteği, hesaplar, uzak masaüstü, disk şifreleme ve benzeri ayarları denetler |
| Ağ testi | Bağdaştırıcı, modem, DNS, internet ve gecikme; ilk kopan halkayı söyler |
| Onarım | Bozuk Windows sistem dosyalarını ve disk hatalarını bulur, onayınla onarır |
| Güncellemeler | Programları `winget` ile günceller, sorun çıkaran sürücüyü önceki sürümüne döndürür, Windows güncellemelerinin neden yüklenmediğini açıklar ve sıfırlar |
| Önce ve sonra | Bir işten önceki ve sonraki durumu karşılaştırır; firma adı, logo ve müşteri bilgisiyle servis raporu hazırlar (PDF veya HTML) |
| Temizlik ve geri alma | Eski geçici dosyalar, işlem geçmişi ve geri alma |
| Rapor | PDF, HTML veya JSON; bilgisayar ve kullanıcı adı istenirse gizlenir |

Pencere kapalıyken arka planda çalışabilir ve yeni bir sorun çıktığında bir kez bildirir.

## Komut satırı

Uzaktan destek ve betikler için pencere açmadan rapor alınır:

```powershell
$p = Start-Process "$env:ProgramFiles\Bench\Bench.exe" '--report', 'C:\rapor.json' -Wait -PassThru
$p.ExitCode
```

Dosya uzantısı `.html`, `.pdf` veya `.json` olur. Bilgisayar ve kullanıcı adı gizlenir; gizlenmesin istenirse sona `--with-names` eklenir. Çıkış kodu: 0 başarılı, 1 hata, 2 yanlış parametre.

## İlkeler

- Bilgisayara puan verilmez. Her bulgu, dayandığı ölçümle birlikte gösterilir. Kurallar: [docs/diagnostics.md](docs/diagnostics.md)
- Ölçülemeyen değer tahmin edilmez, "bilinmiyor" yazar.
- "RAM boşaltma" yoktur. Windows boş belleği zaten önbellek olarak kullanır.
- Hiçbir dosya onaysız taşınmaz. Temizlenen dosyalar 7 gün saklanır ve geri alınabilir.
- Veri bilgisayardan çıkmaz. Ayrıntılar: [docs/privacy.md](docs/privacy.md)

## Derleme

Windows ve .NET 10 SDK gerekir.

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Betik projeyi derler, testleri çalıştırır ve `artifacts` klasörüne kurulum programını (`BenchSetup-*.exe`), MSI paketini ve kurulumsuz ZIP'i yazar. İmzalama ve yayın adımları: [docs/release.md](docs/release.md)

Geliştirme sırasında:

```powershell
dotnet run --project src/Bench.App
dotnet test
```

## Yapı

```
src/Bench.Core       Teşhis kuralları, depolama taraması, geri alma, veritabanı, dil dosyaları
src/Bench.Platform   Windows API, olay günlüğü, kayıt defteri, WMI
src/Bench.App        WPF arayüzü
tests                Çekirdek ve Windows testleri
installer            MSI ve kurulum programı
```
