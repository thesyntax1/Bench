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
| Bozuk sistem dosyaları | Son denetim veya onarımdan sonra bozuk dosya kaldı | Dikkat |
| Sürücüde düzeltilmemiş hata | Son disk denetiminde bulunan hatalar kullanımdayken düzeltilemedi | Kritik |
| Aynı nedenle donma | 7 günde 3 veya daha çok donma kaydının ana nedeni aynı | Dikkat |
| Dayanıklılık testi | Son 90 günün geçerli testinde yanlış sonuç, çökme veya donanım hatası | Kritik |
| Dayanıklılık testi: sıcaklık | Test sıcaklık sınırında durduruldu | Dikkat |
| Bilgisayar yavaşladı | Son iki güvenilir performans testinin ikisinde de aynı ölçüm, ilk sonuçlardan belirgin düşük | Dikkat |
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

## Mavi ekran dökümleri

Windows mavi ekranda küçük bir döküm yazar. Bench, "Dökümleri incele" denince bunları okur (`CrashAnalyzer.cs`):

1. Durdurma kodu, hatanın oluştuğu adresi veriyorsa o adresin ait olduğu sürücü **hatanın yeri** olarak gösterilir.
2. Adres bir sürücüye ait değilse yığında adı geçen en çok 3 sürücü **ipucu** olarak gösterilir. Donanım, bellek ve disk kodlarında bu adım atlanır.
3. Microsoft'un dosyaları sayılmaz: her çökmede yer alırlar ve nadiren nedendirler. Şirket adı taşımayan dosya, Windows'un bileşen deposuna (WinSxS) aitse Microsoft'un sayılır.

Birden çok dökümde bir sürücünün öne çıkması için ya bir kez hatanın yerinde ya da en az 2 dökümün yığınında olması gerekir. En az 3 dökümde 3 farklı kod var ve ortak sürücü yoksa bellek testi önerilir. Sürücü dosyası o günden sonra değiştiyse veya silindiyse bu da yazılır. Sonuç kesin kanıt değildir: başka bir bileşen, suçlanan sürücünün belleğini bozmuş olabilir.

## Güvenlik

Yalnızca "Dikkat" ve "Kritik" sonuçlar Genel bakış'ta bulgu olur. Okunamayan ayar hiçbir zaman sorun sayılmaz.

| Ayar | Koşul | Önem |
| --- | --- | --- |
| Virüsten koruma | Etkin ürün yok | Kritik |
| | Etkin ama tanımları eski | Dikkat |
| Güvenlik duvarı | Bütün ağ türlerinde kapalı ve başka etkin duvar yok | Kritik |
| | Bazı ağ türlerinde kapalı | Dikkat |
| Windows desteği | Sürümün güncelleme süresi bitmiş | Kritik |
| | 60 gün içinde bitiyor veya Windows 10 uzatılmış güncellemelerle çalışıyor | Bilgi |
| Güncellemeler | Son güncelleme 60 gün veya daha eski | Dikkat |
| Hesaplar | Konuk hesabı veya yerleşik yönetici hesabı açık | Dikkat |
| | Birden çok yönetici hesabı | Bilgi |
| Yönetici onayı | Programlar yetkiyi sormadan alıyor | Dikkat |
| Oturum açma | Otomatik ve parola kayıt defterinde açık yazılı | Dikkat |
| | Otomatik | Bilgi |
| Uzak masaüstü | Açık ve ağ düzeyinde kimlik doğrulaması kapalı | Dikkat |
| | Açık | Bilgi |
| Dosya paylaşımı | SMB 1 açık | Dikkat |
| Disk şifreleme | Kapalı, pilli bilgisayar; ya da koruma askıda | Dikkat |
| | Kapalı, masaüstü | Bilgi |
| Güvenli Önyükleme | Kapalı | Bilgi |

Windows sürümlerinin destek tarihleri `WindowsSupport.cs` içindedir ve yeni sürüm çıktıkça elle güncellenir. Listede olmayan sürüm için tarih "bilinmiyor" yazar. Windows 10, destek bittikten 30 günden uzun süre sonra güncelleme almışsa ve son güncellemesi 60 günden yeniyse uzatılmış programda sayılır.

## Donmalar

Bench açıkken 2 saniyede bir, arka planda 5 saniyede bir ölçüm alır ve son 10 dakikayı ayrıntılı olarak bellekte tutar. Yalnızca bir donma kaydedilirse ilgili bölüm diske yazılır.

Bir donma üç yolla kaydedilir:

- Kullanıcı "Bilgisayarım az önce dondu" der. Son 2 dakika incelenir.
- Görünür bir pencere en az 5 saniye ileti işlemez (Windows'un "yanıt vermiyor" ölçütü). Pencere düzelince veya 60 saniye dolunca kaydedilir.
- Ölçüm planlanandan en az 4 saniye geç gelir. Uyku süresi sayılmaz.

Kendiliğinden oluşan kayıtlar arasında en az 60 saniye bırakılır. Nedenler aşağıdaki sırayla listelenir ve ilki başlık olur. Yük koşulları toplam en az 4 saniye sürmelidir.

| Neden | Koşul |
| --- | --- |
| Ekran kartı, disk veya donanım hatası | Windows günlüğünde donmanın en çok 30 saniye öncesinde veya sonrasında kayıt var |
| Disk çok geç yanıt verdi | Disk %90 veya daha meşgul, istek başına ortalama 200 ms veya daha çok, hız 20 MB/sn'nin altında |
| Disk tamamen meşguldü | Disk %90 veya daha meşgul, yukarıdaki koşul sağlanmıyor |
| Bellek yetmedi | Fiziksel bellek %90 veya ayrılan bellek %95 ve üzeri, **aynı anda** saniyede en az 300 sabit sayfa hatası |
| Bir sürücü işlemciyi meşgul etti | Bir çekirdeğin zamanının en az %40'ı kesme ve DPC işinde. Hangi sürücü olduğu ölçülemez |
| İşlemci tamamen doluydu | Toplam yük %90 veya üzeri |
| Program kendi işine takıldı | Pencere yanıt vermezken program ortalama 0,7 çekirdek veya daha çok kullandı |
| Program bir şeyi bekledi | Pencere yanıt vermezken bundan az kullandı |
| Bilgisayar hiçbir programa sıra vermedi | Ölçüm en az 4 saniye gecikti |

Hiçbiri sağlanmıyorsa "belirgin bir neden bulunamadı" yazar. Yük ile donmanın aynı anda olması güçlü bir ipucudur, kesin kanıt değildir.

## Performans testi

Bilgisayar yalnızca kendi eski sonuçlarıyla karşılaştırılır. Başlangıç değeri, aynı test sürümüyle alınan ilk 3 güvenilir sonucun ortancasıdır; böylece yavaş yavaş oluşan düşüş gizlenmez. Pilden çalışırken veya işlemci test öncesinde %20 veya daha meşgulken alınan sonuçlar güvenilir sayılmaz.

| Ölçüm | Yöntem | Fark sayılan sınır |
| --- | --- | --- |
| Tek çekirdek, tüm çekirdekler | Sabit bir hesap; tek çekirdekte 3 turun ortancası | %15 |
| Yük altında korunan hız | 12 saniyelik tam yükün son 3 saniyesi, 2-4. saniyelere oranla | %15 |
| Bellek hızı ve gecikmesi | 64 MB kopyalama; 64 MB içinde rastgele sırayla okuma | %20 |
| Disk | 512 MB'lık geçici dosyada, Windows önbelleği atlanarak, 1 MB'lık sıralı ve 4 KB'lık rastgele okuma ve yazma | %30 |

Bir ölçümün turları arasındaki fark bu sınırdan büyükse, o fark sınır olarak kullanılır. Test bilgisayarı bilerek yorduğu için bu sırada donma kaydı yapılmaz.

## Dayanıklılık testi

Seçilen parçalar aynı anda 5, 15, 30 veya 60 dakika çalıştırılır. Her sonuç beklenenle karşılaştırılır; sağlam bir bilgisayar hiç yanlış hesaplamadığı için **tek bir yanlış sonuç arıza sayılır**.

| Parça | Yapılan |
| --- | --- |
| İşlemci | Tüm çekirdeklerde sonucu önceden bilinen tamsayı ve kayan nokta hesapları |
| Bellek | Boş belleğin %60'ına kadarına (en az 1 GB boş bırakılır) desen yazılır ve geri okunur; her bit hem 0 hem 1 olarak denenir |
| Disk | 1 GB geçici dosya Windows önbelleği atlanarak okunur. Diski yıpratmamak için dosya yalnızca 10 dakikada bir yeniden yazılır |
| Ekran kartı | Görüntü belleğinin dörtte birinde (64–512 MB) Direct3D 11 hesapları. Sonucu kart kendisi, her turun bir değerini ayrıca işlemci denetler |

Test şu durumlarda kendiliğinden durur: bir ısı bölgesi 95 °C'ye veya bir disk 75 °C'ye ulaşırsa, bilgisayar pile geçerse. Sıcaklık 10 saniyede bir okunur. Disk sıcaklığı yönetici yetkisi ister; birçok masaüstü bilgisayar işlemci sıcaklığını Windows'a hiç bildirmez. Bu durumda "sıcaklık göstermiyor" yazar ve sınır çalışmaz; işlemci kendi koruma sınırında yavaşlar.

- **Hız kaybı:** İşlemcinin son yarım dakikadaki hızı, başlangıçtakinin %75'inin altındaysa soğutma yetersiz sayılır. İki dakikadan kısa testte bakılmaz. Tek başına bulgu oluşturmaz.
- **Çökme:** Test başlarken kaydedilir ve 5 saniyede bir yenilenir. Bilgisayar test sırasında kapanırsa kayıt yarım kalır; bir sonraki açılışta Windows günlüğünde o ana ait beklenmedik kapanma veya mavi ekran aranır. Böyle bir kayıt yoksa test yalnızca "tamamlanmadı" sayılır.
- **Windows günlüğü:** Test sırasında kaydedilen ekran sürücüsü, disk ve donanım hataları da sonuca eklenir.
- Bir arızayı ancak aynı parçayı en az o kadar uzun deneyen yeni ve hatasız bir test kaldırır.

Hatasız bir test sorunu dışlamaz. Ekran kartı oyun çizerek değil hesaplama yaparak zorlanır ve bir oyundan daha az ısınabilir.

## Önce ve sonra

İki durum yan yana konur. Aynı sayılan farklar: boş alanda 100 MB, bellekte 5 puan, boştaki işlemci yükünde 10 puan, açılış süresinde %15, performansta yukarıdaki sınırlar. Boş alan kaybı 1 GB'tan azsa gösterilir ama kötüleşme sayılmaz. Açılış süresi ancak ilk ölçümden sonra Windows yeniden başlatıldıysa karşılaştırılır. Çalışan program sayısı gösterilir ama yorumlanmaz.

## Onarım sayfası

| Denetim | Kullanılan Windows aracı | Sonuç nereden okunur |
| --- | --- | --- |
| Onarım deposu | DISM API | Dönüş değeri |
| Sistem dosyaları | `sfc` | `CBS.log` içindeki `[SR]` satırları. `sfc`, onaramadığı dosya olduğunda bile 0 koduyla biter ve ekran metni Windows'un diline göre değişir |
| Disk | `chkdsk /scan` | Çıkış kodu ve Windows'un birim için tuttuğu sağlık durumu |

Günlükte denetimin tamamlandığını gösteren satır yoksa sonuç "sağlam" değil, "denetlenemedi" olur. Disk denetimi yalnızca NTFS sürücülerde sunulur. `chkdsk /scan` kodlarından 5'in "hatalar bulundu ve düzeltildi" anlamı Microsoft belgelerinde yoktur; Windows Server 2025 üzerinde bilerek bozulan bir diskte ölçülmüştür.

## Güncellemeler sayfası

### Windows güncellemeleri

Windows'un kendi kayıtları okunur (`WindowsUpdate.cs`); arama başlatılmaz.

| Sorun | Koşul |
| --- | --- |
| Güncellemeler kapatılmış | `NoAutoUpdate` veya `DisableWindowsUpdateAccess` ilkesi açık |
| Hizmetler kapatılmış | `wuauserv`, `UsoSvc`, `BITS`, `CryptSvc` veya `TrustedInstaller` devre dışı |
| Güncelleme yüklenemiyor | Son 30 günde hata var ve aynı KB numarası sonradan başarıyla yüklenmemiş. Kullanıcının iptali sayılmaz |
| Uzun süredir aranmamış | Son başarılı arama 14 günden eski. Duraklatılmış, kapatılmış veya hatalı güncellemede ayrıca bildirilmez |
| Yer az | Sistem sürücüsünde 10 GB'tan az boş alan |

Bekleyen yeniden başlatma, duraklatma ve kurum sunucusu yalnızca bilgi olarak gösterilir. Sorunlar genel bakışta tek bir "Dikkat" bulgusu olur; az yer için zaten ayrı bir kural vardır.

Hata kodundan çıkarılan neden bir olasılıktır. Tanınmayan kodda neden uydurulmaz, kod gösterilir.

"Sıfırla" kapatılmış hizmetleri Windows'un kendi ayarına döndürür, `SoftwareDistribution` klasörünü kaldırır ve hizmetleri başlatır. Bir güncelleme yükleniyorsa başlamaz. İlkelere dokunmaz.

### Sürücüler

Yalnızca Microsoft dışındaki ve şu an bağlı aygıtların sürücüleri listelenir. Başka sürümler Windows'un sürücü deposundan okunur: aygıta uyan, aynı üreticinin paketleri. Aynı paketi kullanan aynı adlı aygıtlar birlikte değiştirilir. Mavi ekran sayısı, incelenmiş dökümlerde sürücü dosyasının kaç kez öne çıktığıdır.

### Programlar

Liste `winget upgrade` çıktısından okunur. Sürümü bilinmeyen programlar gösterilmez. `winget` uzun kimlikleri tabloda kısaltır; tamamı kurulu paket listesinden kesin olarak bulunamayan program atlanır, çünkü tahmin yanlış programı günceller.

İlk sürüm sayısı artıyorsa (7.0 → 9.0) program baştan seçili gelmez: eski dosyalar, eklentiler veya veritabanları yeni sürümle açılmayabilir. İlk sayısı 40 veya üzeri olan programlar, tarayıcılar gibi her ay sayı artırdığı için bunun dışındadır.

## Arka plan bildirimi

Pencere kapalıyken ve arka planda çalışma açıkken bulgular saatte bir yenilenir. "Dikkat" ve "Kritik" bulgular bir kez bildirilir. Aynı bulgu ancak önemi artarsa veya en az 7 gün görülmeyip geri gelirse yeniden bildirilir.

## Haftalık özet

Bench haftada bir bilgisayarın durumunu kaydeder ve bir önceki haftayla karşılaştırır: yeni ve ortadan kalkan bulgular (dikkat ve kritik), Windows'un beklenmedik durmaları, uygulama çökmeleri, donmalar, 1 GB'tan büyük boş alan değişimi ve değişen programlar. Program açıkken veya bildirim alanındayken çalışır; kapalıyken geçen hafta bir sonraki açılışta özetlenir. İlk kayıt yalnızca başlangıç noktasıdır.

- Sayılar yalnızca aynı uzunluktaki iki dönem arasında karşılaştırılır.
- Windows günlüğü bütün dönemi kapsamıyorsa dönem, günlüğün başladığı andan sayılır.
- "Yaklaşık N haftada dolar" ancak en az bir haftalık ölçümle ve 12 haftanın altındaysa yazılır. Bu bir tahmindir: aynı hızla sürerse.

## Başlangıç etkisi

1. Windows açılış günlüğünde program için gecikme kaydı varsa etki **yüksek** sayılır ve süre gösterilir.
2. Kayıt yoksa programın şu anki belleğine bakılır: 300 MB ve üzeri yüksek, 100 MB ve üzeri orta, altı düşük.
3. Program çalışmıyorsa ve kayıt da yoksa etki **bilinmiyor** olarak kalır.

Windows açılış günlüğünü yalnızca yöneticilere açar.

## Bilinen sınırlar

- Donma kaydı yalnızca Bench çalışırken yapılır. Bilgisayar yeniden başlatılmak zorunda kalırsa o anın kaydı kaybolur.
- Microsoft Store uygulamalarının kurulumu ve güncellemesi izlenmez.
- Program kapalıyken yapılan bir değişikliğin zamanı, Windows tarih vermediyse yalnızca iki denetim arası olarak bilinir.
- Sıcaklık, anakartın bildirdiği ısı bölgesidir; işlemci çekirdeğinin sıcaklığı değildir. Birçok bilgisayar bu değeri vermez.
- Bazı USB ve RAID diskleri sağlık bilgisi vermez.
- Modem ping'e yanıt vermiyorsa, ötesindeki bağlantı çalıştığı sürece bu bir arıza sayılmaz.
