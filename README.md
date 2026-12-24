# WorkFlow.Mvc

[Windows kurulum rehberi](INSTALL-WINDOWS.md) · [Sürüm geçmişi](CHANGELOG.md) · [İzole testler](Tests/README.md)

WorkFlow V2.3, kişisel ve ortak projeleri planlamak için geliştirilmiş bir ASP.NET Core MVC uygulamasıdır. Proje üyeleri görevleri Liste, Kanban ve Takvim üzerinden yönetebilir ve görev detayında birlikte çalışabilir.

## Mevcut özellikler

| Alan | Neler yapabilirsiniz? |
| --- | --- |
| Başlangıç | Herkese açık ana sayfadan özellikleri inceleyebilir, kayıt olabilir veya giriş yapabilirsiniz. |
| Projelerim | Renk paleti, özel renk, ikon seçimi ve canlı önizlemeyle proje oluşturabilir veya düzenleyebilirsiniz. Genel Bakış, Liste, Pano ve Takvim sekmeleri arasında geçiş yapabilir, aktif ve arşivlenmiş projeleri ayrı inceleyebilirsiniz. |
| Üyeler ve davetler | Yetkili kişiler, kayıtlı bir kullanıcıyı e-posta adresiyle davet edebilir ve proje rollerini yönetebilir. Alıcı daveti uygulamadaki Davetler ekranında kabul veya reddeder. |
| Görev Listesi | Sol menüden erişebildiğiniz etkin projelerin görevlerini veya tek projenin görevlerini açabilir, görev kodu, başlık veya açıklamayla arama yapabilir ve sorumlu, durum ya da önceliğe göre filtreleyebilirsiniz. |
| Görevlerim | Projeler arasında Bana Atananlar, Oluşturduklarım ve Tüm Görevler görünümlerini kullanabilirsiniz. |
| Görev detayı | Başlık, açıklama, durum, öncelik, sorumlu ve teslim tarihini aynı sayfada düzenleyebilirsiniz. Yorumlar, dosyalar ve aktivite geçmişi görevle birlikte görünür. |
| Hızlı oluşturma | Seçili proje bağlamında kompakt formu açabilir veya ayrıntılı görev formunu kullanabilirsiniz. Proje ve sorumluyu aramayla seçebilirsiniz. |
| Bildirimler | Görev atamalarını, yorumları, bahsetmeleri, takip edilen görevlerin güncellemelerini, proje davetlerini ve davet yanıtlarını tek kutuda görür ve okundu olarak işaretleyebilirsiniz. |
| Kanban | **Yapılacak**, **Devam ediyor** ve **Tamamlandı** sütunlarından görev açabilir ve kart taşıyabilirsiniz. Sürükle-bırak ve durum seçicisi PostgreSQL'e kaydeder; başarısız istekte kart eski sütununa döner. |
| Takvim | Teslim tarihlerini pazartesi başlayan **Gün**, **Hafta** ve **Ay** görünümlerinde inceleyebilirsiniz. Yoğun günlerde ek görevler açılabilir. Tarihsiz görevler ayrı listelenir. |
| Profil ve ayarlar | Görünen ad ve Hakkımda alanını düzenleyebilir, profil fotoğrafı yükleyebilir, değiştirebilir veya kaldırabilirsiniz. Profilde kayıtlıysa üyelik tarihi görünür. Hesap Ayarları'nda parola ve tema değiştirilebilir. |

Arayüz Türkçedir, açık ve koyu temayı destekler ve mobil ekranlara uyarlanır. Takvim İstanbul yerel günlerini kullanır; teslim tarihleri PostgreSQL'de UTC olarak saklanır.

Her görev bir projeye bağlıdır. Yeni görevde bir proje seçebilir veya varsayılan projeyi kullanabilirsiniz. `WF` kodu her hesabın tek varsayılan projesine ayrılmıştır. Diğer proje kodları sistem genelinde benzersizdir. Proje oluşturulurken görev kodu öneki belirlenir. Örneğin `BP` projesi `BP-001` ile başlar. Sonradan proje kodunu düzenlediğinizde görev öneki ve mevcut görev kodları korunur. Arşivlenen projelerin görevlerini Projelerim ekranından okuyabilirsiniz. Görev eklemek, düzenlemek, silmek veya durum değiştirmek için projeyi yeniden etkinleştirin.

## Proje rolleri ve görev atama

Projeler özeldir. Proje sahibi ve daveti kabul eden üyeler erişebilir. Bekleyen davet proje erişimi vermez. Davetler gönderildikten sonra uygulama içinde görünür ve bekleyen, kabul edilen, reddedilen veya iptal edilen durumlarıyla kaydedilir. Bir kullanıcı için aynı projede tek bekleyen davet bulunabilir.

| Rol | İzinler |
| --- | --- |
| Owner | Proje ayarları, arşivleme ve geri açma, davetler, diğer üyelerin yönetimi ve görev işlemleri |
| Admin | Proje ayarları, Member ve Viewer rollerindeki üyelerin ve davetlerin yönetimi, görev işlemleri |
| Member | Ortak görünümler, görev oluşturma, düzenleme, durum değiştirme, silme ve atama |
| Viewer | Ortak görünümler ve görev ayrıntılarını okuma |

Owner rolü proje sahibine bağlıdır ve üye yönetimi üzerinden değiştirilemez. Arşivde görevler salt okunur. Görevlerde oluşturucu ayrı saklanır ve kabul edilmiş üyeler arasından bir sorumlu seçilebilir. Seçicide kullanıcı arama, kendine atama ve atamayı kaldırma bulunur. Bir üyelik kaldırıldığında ilgili projedeki atamalar temizlenir ve görev kayıtları korunur. Görevlerim sayaçları seçili sekmenin kapsamını kullanır. Sekmeler erişebildiğiniz arşiv görevlerini de içerir.

Görevlerim görünümleri ve tek sorumlu akışı için Linear, proje içi rol sınırları için Jira referans alındı. [Linear Görevlerim](https://linear.app/docs/my-issues) · [Linear görev atama](https://linear.app/docs/assigning-issues) · [Jira proje erişimi](https://support.atlassian.com/jira-software-cloud/docs/manage-how-people-access-your-team-managed-project/)

## Görev üzerinde birlikte çalışma

Owner, Admin ve Member aktif projelerde yorum ekleyebilir, kendi yorumlarını düzenleyip silebilir, görevleri takip edebilir ve dosya yükleyebilir. Dosyayı yükleyen kişi, Owner ve Admin dosyayı kaldırabilir. Viewer ve arşivlenmiş görevlerde yorumlar, aktivite ve ekler salt okunur. Proje üyeliği kaldırıldığında görev erişimi ile o projedeki takip ve bildirimler sona erer.

Görev detayında aranabilir üye listesinden yorumda @mention ekleyebilirsiniz. Aktivite, işlemi yapan kişiyi, zamanı ve alan değişikliklerinde önceki ve yeni değeri gösterir. Tümü, Yorumlar ve Değişiklik geçmişi filtreleri bulunur. Eşzamanlı bir düzenleme sürüm uyuşmazlığı oluşturursa önceki değer korunur ve ekranda yeniden deneme mesajı görünür.

Her görev için en fazla 10 PNG, JPEG veya UTF-8 TXT eki yüklenebilir. Tek dosya sınırı 5 MiB'dir. Görseller çözümlenip yeniden kodlanır ve yetkili üyeler önizleyebilir. Ekler PostgreSQL'de saklanır. İndirme ve önizleme proje erişimi doğrulandıktan sonra sunulur. Görev formları teslim tarihini GG.AA.YYYY biçiminde gösterir.

Hızlı oluşturma, filtreli aktivite, yorum ve bildirim akışları ile yan panel için ürünlerin işlev belgeleri referans alındı. [Jira görev akışı](https://support.atlassian.com/jira-software-cloud/docs/work-on-and-progress-your-issues/) · [Linear görev oluşturma](https://linear.app/docs/creating-issues) · [Linear yorumlar](https://linear.app/docs/comment-on-issues) · [Linear bildirim kutusu](https://linear.app/docs/inbox) · [ClickUp görev yan paneli](https://help.clickup.com/hc/en-us/articles/35041742373015-Tasks-right-sidebar) · [Asana görev ayrıntıları](https://help.asana.com/s/article/understanding-tasks)

## Teknolojiler ve mimari

- **C# ve .NET 10** · ASP.NET Core MVC, Razor ve ASP.NET Core Identity
- **PostgreSQL 17** · Entity Framework Core ve Npgsql
- **Arayüz** · HTML, CSS, JavaScript ve WorkFlow'un Pen.dev kaynaklı bileşenleri
- **Profil fotoğrafı** · SkiaSharp ile görüntü doğrulama ve yeniden kodlama
- **Geliştirme** · JetBrains Rider, Docker, Git ve izole HTTPS/Chrome regresyonları

| Katman | Sorumluluk |
| --- | --- |
| Controllers | HTTP rotaları, yetki kontrolü ve ekran akışları |
| Views ve ViewModels | Razor arayüzü, form alanları, doğrulama ve kullanıcı geri bildirimi |
| Services | Görev ve proje kurallarını, rol izinlerini, görev kodlarını, davetleri, görev detayındaki iş birliğini ve yüklenen görselleri yönetir. |
| Models, Data ve Migrations | Identity, proje, üyelik, davet, görev, yorum, aktivite, ek, takipçi ve bildirim kayıtlarını PostgreSQL'e eşler. |

Console örneğindeki `Project`, `TaskItem`, `ITaskService` ve `TaskService` ayrımı MVC'de de kullanılır. Controller HTTP isteğini ve formu doğrular, servis iş kurallarını uygular, `WorkFlowDbContext` ise değişiklikleri PostgreSQL'e kaydeder.

### Identity ve görev erişimi

ASP.NET Core Identity parolaları hash olarak saklar ve HTTPS üzerinden güvenli oturum çerezi kullanır. Girişte deneme sınırlaması uygulanır. Durum değiştirme, profil güncelleme, fotoğraf işlemleri ve çıkış gibi yazma istekleri CSRF korumalıdır.

Sunucu, proje ve görev erişimini oturum sahibi ile proje rolüne göre doğrular. Liste, Kanban, Takvim, sayaçlar ve doğrudan bağlantılar aynı erişim kapsamını kullanır. Görev kartlarındaki üye fotoğrafları proje erişimi doğrulandıktan sonra gösterilir. JPEG veya PNG yüklemeleri 2 MiB ve her boyutta 2048 piksel ile sınırlandırılır. Doğrulanan görüntü yeniden kodlanıp PostgreSQL'de saklanır.

Yeni kayıtlar e-posta sahipliğini doğruladıktan sonra giriş yapabilir. Önceden oluşturulmuş hesaplar giriş yapmaya devam eder. Bekleyen bir daveti kabul etmek için oturum sahibinin hem davetin alıcısı olması hem de e-posta adresini doğrulamış olması gerekir. Giriş ekranındaki bağlantıyla yeni bir doğrulama iletisi istenebilir.

Posta teslimi için `Email:PublicOrigin` değerini uygulamanın dışarıdan erişilen HTTPS kök adresine ayarlayın. `Email:From`, `Email:Smtp:Host`, `Email:Smtp:Port` (varsayılan 587) ve sağlayıcı gerektiriyorsa kullanıcı adı ile parolayı (`Email:Smtp:Username`, `Email:Smtp:Password`) dağıtım ortamında tanımlayın. SMTP bağlantısı TLS kullanır. Yerel geliştirmede `Email:PickupDirectory` özel ve web kökü dışında bir dizini gösterebilir. Bu dizindeki iletiler doğrulama bağlantıları içerir.

Görev oluşturma ve düzenleme formlarında **Görev**, **Hata**, **Özellik** ve **İyileştirme** türleri seçilebilir. Tür migration’ı mevcut görevlere Görev değerini verir. Görev detayındaki **Alt görevler** bölümünde ilerleme çubuğu ve tamamlanma sayısı görünür. Etkin projelerde düzenleme izni olan üyeler adım ekleyebilir, düzenleyebilir, tamamlayabilir ve silebilir. **Raporlar** sekmesinde istatistik kartları, durum halkası ve tür ile öncelik çubukları bulunur.

## Yerel kurulum

1. Bu depoyu klonlayın. Rider'da **WorkFlow.Mvc.csproj** dosyasını açın. ASP.NET Core 10.0.16 çalışma zamanını içeren .NET 10 SDK 10.0.405 sürümünü veya daha yeni bir .NET 10 güvenlik yamasını kullanın.
2. PostgreSQL 17'yi yerel olarak çalıştırın. Docker ile yeni kurulumda proje kökünde **.local-checkpoints** klasörünü oluşturun. Buradaki **postgres.env** dosyasına **POSTGRES_DB**, **POSTGRES_USER** ve **POSTGRES_PASSWORD** değerlerini ayrı satırlarda `ANAHTAR=değer` biçiminde ekleyin. Geliştirme örneğinde veritabanı **workflow_db**, rol **workflow_user** ve yerel port **5433**. Yeni konteyneri bir kez oluşturun:

   ~~~powershell
   docker run -d --name workflow-postgres --env-file .local-checkpoints/postgres.env --publish 127.0.0.1:5433:5432 --mount source=workflow-pgdata,target=/var/lib/postgresql/data postgres:17
   ~~~

   Mevcut **workflow-postgres** konteyneriniz ve veritabanınız varsa bunları kullanın.
3. **ConnectionStrings:WorkFlowDb** değerini projenin **User Secrets** yapılandırmasına ekleyin. PostgreSQL host, port, veritabanı, rol ve kendi parolanızı kullanın. Diğer çalışma ortamlarında bağlantıyı **ConnectionStrings__WorkFlowDb** üzerinden güvenli biçimde sağlayın.
4. Geliştirme sertifikasını ve yerel posta teslimini hazırlayın. PowerShell komutlarını proje kökünde çalıştırın.

   ~~~powershell
   dotnet dev-certs https --trust
   $env:ASPNETCORE_ENVIRONMENT = 'Development'
   $env:Email__PublicOrigin = 'https://localhost:5503'
   $env:Email__From = 'workflow@example.invalid'
   $env:Email__PickupDirectory = Join-Path $PWD '.local-checkpoints/mail'
   New-Item -ItemType Directory -Force -Path $env:Email__PickupDirectory
   dotnet restore WorkFlow.Mvc.csproj
   dotnet build WorkFlow.Mvc.csproj --no-restore
   dotnet tool install dotnet-ef --tool-path .local-checkpoints/tools --version 10.0.16
   $env:Path = "$(Join-Path $PWD '.local-checkpoints/tools');$env:Path"
   ~~~

5. Aşağıdaki migration adımlarından sonra aynı terminalde `dotnet run --project WorkFlow.Mvc.csproj --no-build` çalıştırın. Rider kullanıyorsanız **.NET Project** yapılandırmasına aynı ortam değişkenlerini girin. Varsayılan adres **https://localhost:5503**. Port doluysa `--urls https://localhost:5504` ekleyin ve `Email__PublicOrigin` değerini de aynı adrese ayarlayın.

`dotnet` bulunamazsa SDK klasörünü PATH'e ekleyin. Windows kullanıcı kurulumunda `$env:Path = "$env:USERPROFILE\.dotnet;$env:Path"` komutunu kullanın. `dotnet --version` ve `dotnet --list-runtimes` ile SDK'yı ve iki çalışma zamanını kontrol edin. Bağlantı hatasında `docker port workflow-postgres 5432/tcp` çıktısını ve User Secrets içindeki host, port, kullanıcı ve veritabanı adını karşılaştırın. Yerel konteyner için host `127.0.0.1`, port `5433` olmalıdır. Yerel doğrulama bağlantısını posta dizinindeki `.eml` dosyasını bir posta istemcisinde açarak kullanın.

### EF Core migration kullanımı

Uygulama açılışta şema değişikliği yapmaz. Proje ile uyumlu **dotnet-ef 10.0.16** aracını kullanın. Hedef veritabanını doğrulayın ve önce SQL'i gözden geçirin.

~~~powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet-ef migrations list --project WorkFlow.Mvc.csproj
dotnet-ef migrations script --idempotent --project WorkFlow.Mvc.csproj --output .local-checkpoints/migrations.sql
~~~

Yeni ve boş bir yerel veritabanını hazırlamak için **dotnet-ef database update --project WorkFlow.Mvc.csproj** komutunu kullanabilirsiniz. Mevcut veri içeren bir veritabanında önce tam yedek alın, geri yüklemeyi ayrı bir kopyada doğrulayın ve migration'ı o kopyada deneyin. `AddSubtasks` ve `AddTaskKind` bekliyorsa uygulamayı başlatmadan önce geçiş için onay alın.

Çoklu proje migration'ı mevcut görevleri sahiplerinin varsayılan projesine bağlar. İş birliği migration'ı davet tablosunu ekler ve mevcut proje sahiplerinin Owner üyeliğini güvenceye alır. `AddTaskWorkspace` yorum, aktivite, dosya, takipçi ve bildirim tablolarını, ayrıca görev sürüm alanını ekler. Görev kimlikleri, `WF` kodları, oluşturucular, tarihler ve içerik korunur. Aktivite, bu sürümde gerçekleşen işlemlerle başlar. Sahibi bulunmayan eski kayıtlar, kullanıcılara kapalı arşiv projesinde saklanır. Migration uygulandıktan sonra Rider Run, mevcut **ConnectionStrings:WorkFlowDb** ayarıyla **workflow_db** üzerinde çalışır. İzole test bağlantısı ayrıca yapılandırılır.

## Test ve sunum

### V2.3 kurgusal ekip ortamı

Yerel ana `workflow_db` üzerinde Kuzey API Platformu (`EKIPAPI`), Rota Müşteri Portalı (`EKIPWEB`) ve Pusula Veri Hattı (`EKIPVERI`) örnekleri hazırlanabilir. İlk kurulumda araç tek mevcut hesabı belirler ve bu hesabı örnek projelere Owner, Admin ve Viewer olarak ekler. Kurulumdan önce ana veritabanının yedeğini alın.

| Kurgusal kullanıcı | Giriş adresi |
| --- | --- |
| Deniz Aras | `deniz@workflow.example.invalid` |
| Elif Sönmez | `elif@workflow.example.invalid` |
| Mert Kaya | `mert@workflow.example.invalid` |
| Selin Akın | `selin@workflow.example.invalid` |
| Arda Demir | `arda@workflow.example.invalid` |

```powershell
dotnet build WorkFlow.Mvc.csproj -c Release
.\Run-TeamSample.ps1 -Mode Seed
.\Run-TeamSample.ps1 -Mode Status
.\Run-TeamSample.ps1 -Mode CopyPassword -Account deniz
```

Giriş parolaları Windows DPAPI ile `.local-checkpoints/team-sample/credentials.clixml` dosyasında, dosyayı oluşturan Windows hesabına özel olarak saklanır. `CopyPassword` seçilen parolayı panoya kopyalar. Aynı yerel çalışma alanı kaydıyla `Seed` tekrar çalıştığında mevcut örnekleri kullanır.

`-Mode Cleanup` örnek kayıt kimliklerini ve kurulum sonu özetini doğrular. Örnek projelerde sonradan eklenen veya değiştirilen içerik varsa durur. Temizlik sırasında örnek dışı kayıtların özeti aynı kalmalıdır. Bu komut ayrı bir işlem olarak çalıştırılır.

Bildirim menüsündeki çan, görev ve davet kaynaklarındaki okunmamış kayıtları sayar. Davet bildirimi alıcıya, kabul veya ret bildirimi proje erişimi bulunan davet edene görünür. Yorum, görevin oluşturucusuna, sorumlusuna ve takipçilerine ulaşır. @mention aynı olaydaki genel yorum bildiriminin önüne geçer ve işlemi yapan kişi kendi olayına bildirim almaz.

### Testleri çalıştırma

~~~powershell
dotnet build -c Release
dotnet restore Tests/WorkFlow.Stage1Checks/WorkFlow.Stage1Checks.csproj
dotnet build Tests/WorkFlow.Stage1Checks/WorkFlow.Stage1Checks.csproj -c Release
dotnet Tests/WorkFlow.Stage1Checks/bin/Release/net10.0/WorkFlow.Stage1Checks.dll
~~~

Son komut veritabanı gerektirmeyen kontrolleri çalıştırır. Mevcut izole PostgreSQL ortamında HTTPS ve Chrome dahil tam regresyon için şu komutları kullanın.

~~~powershell
$env:WORKFLOW_BROWSER_CHECKS = '1'
.\Tests\Run-IsolatedChecks.ps1 -ExistingOnly
~~~

Yazma testleri ayrı bir test veritabanı ve kısıtlı rol kullanır. Çalıştırıcı ana veritabanındaki kayıtların özetini salt okunur biçimde karşılaştırır. İlk kurulum ve odaklı kontroller [izole test yönergelerinde](Tests/README.md) yer alır.

Parolaları, bağlantı dizelerini, sertifikaları, yedekleri ve yerel kontrol dosyalarını Git dışında tutun.

## Yayın paketi

GitHub Actions, özellik dallarına ve main'e gönderimlerde, main'e açılan pull request'lerde ve elle başlatıldığında temiz PostgreSQL 17 üzerinde testleri çalıştırır. Başarılı koşunun `workflow-<commit>` çıktısı 14 gün saklanır. Paket `app/`, incelenebilir `migrations.sql`, README, CHANGELOG, Windows rehberi ve örnek yapılandırma içerir. Windows kurulum betiği kaynak paketinde bulunur.

Hedef sunucuda ASP.NET Core Runtime 10.0.16 veya daha güncel bir .NET 10 yaması kurun. HTTPS uç noktasını, kalıcı ve erişimi sınırlı Data Protection anahtar deposunu, bağlantı dizesini ve SMTP ayarlarını sağlayın. Onaylanan şema geçişinden sonra `app` klasöründe `dotnet WorkFlow.Mvc.dll` çalıştırın. Ana sayfayı, giriş ekranını ve doğrulama e-postasını kontrol edin.

## Sonraki geliştirme başlıkları

- Parola sıfırlama ve çok faktörlü kimlik doğrulama
