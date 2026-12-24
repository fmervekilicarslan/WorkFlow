# WorkFlow V2.3 · Windows kurulumu

Bu kaynak paketinde MVC çözümü, 11 EF Core migration, testler, yerel kurulum betiği ve kurgusal ekip örnekleri bulunur. Örnekler `Tools/TeamSampleCatalog.cs` üzerinden yeni veritabanında üretilir. Kayıtlar, parolalar ve sertifikalar yeni bilgisayarda oluşturulur.

## Gerekli araçlar

- Windows 10 veya 11, Windows PowerShell 5.1 ve Docker Desktop için Linux konteynerleri.
- .NET 10 SDK 10.0.405 veya daha güncel bir .NET 10 SDK. `dotnet --list-runtimes` çıktısında Microsoft.NETCore.App ve Microsoft.AspNetCore.App en az 10.0.16 olmalıdır.
- İlk kurulumda NuGet ve Docker Hub erişimi. Chrome yalnızca tarayıcı testleri için gerekir.

## İlk kurulum

1. Arşivi yerel bir klasöre açın. PowerShell'i `WorkFlow.Mvc.csproj` dosyasının olduğu dizinde başlatın. Docker Desktop çalışırken `docker info` ve `dotnet --version` komutlarını kontrol edin.
2. Aşağıdaki komutu çalıştırın. Windows'un yerel geliştirme sertifikası için gösterdiği güven isteğini inceleyin. Betik yeni bir PostgreSQL 17 konteyneri ve kalıcı Docker birimi oluşturur, Release derlemesini yapar ve yalnızca yeni veritabanına migration uygular.

   ```powershell
   .\Install-WorkFlow.ps1 -Mode Install
   ```

3. Tarayıcıda **https://localhost:5503** adresini açın. Uygulamayı Ctrl+C ile kapatın. Sonraki oturumlarda Docker Desktop çalışırken `.\Install-WorkFlow.ps1 -Mode Run` kullanın.
4. Port çakışmasında ilk kuruluma `-DatabasePort 5434 -HttpsPort 5504` ekleyin. Sonraki çalıştırmalarda HTTPS portunu tekrar belirtin. Kurgusal ekip aracı 5433 gerektirir. Veritabanı bağlantısı, bu Windows hesabına özel DPAPI korumalı `.local-checkpoints/portable.clixml` dosyasında tutulur.

## Kurgusal ekip ve demo

1. Yeni kurulumda tek bir kurgusal ana hesap oluşturun. Örneğin `demo@workflow.example.invalid` kullanın. Başka bir hesabın parolasını kullanmayın.
2. `.local-checkpoints/mail` dizinindeki yeni `.eml` dosyasını bir posta istemcisinde açın. Doğrulama bağlantısını izleyin ve hesap parolasıyla doğrulamayı tamamlayın. Giriş yaptıktan sonra uygulamayı durdurun.
3. İlk kurulumda 5433 kullanıldıysa aşağıdaki komutla beş kurgusal hesap, üç proje, 30 görev, davetler ve örnek iş birliği kayıtları oluşturun.

   ```powershell
   .\Install-WorkFlow.ps1 -Mode Demo
   .\Install-WorkFlow.ps1 -Mode Run
   ```

Ana hesap Kuzey API Platformu'nda Owner, Rota Müşteri Portalı'nda Admin ve Pusula Veri Hattı'nda Viewer rolündedir. Diğer hesaplar için [örnek ekip tablosuna](README.md#v23-kurgusal-ekip-ortamı) bakın. Örnek parolaları yerel DPAPI kasasında saklanır. İlgili hesap için `.\Run-TeamSample.ps1 -Mode CopyPassword -Account elif` komutunu kullanabilirsiniz. İşlemden sonra panoyu temizleyin.

## Elle yapılandırma ve sorun giderme

- `appsettings.example.json` ayar adlarını gösterir. Kendi bağlantınızı User Secrets veya ortam değişkenleriyle sağlayın. Yerel SMTP yerine `Email__PickupDirectory` için web kökü dışındaki bir klasör kullanın.
- `dotnet dev-certs https --check --trust` ile HTTPS sertifikasını doğrulayın. Tarayıcı adresi ile `Email__PublicOrigin` aynı olmalıdır.
- Kurulum şema oluşturulmadan kesildiyse `-Mode Resume` yalnızca kayıtlı konteynerdeki boş şemada yeniden dener. Mevcut veri için [migration rehberini](README.md#ef-core-migration-kullanımı) izleyin.
- `dotnet build WorkFlow.Mvc.csproj -c Debug` ve `dotnet build WorkFlow.Mvc.csproj -c Release` ile derlemeleri kontrol edin. [İzole testler](Tests/README.md) ayrı bir test rolü ve veritabanı kullanır. Windows test çalıştırıcısı sabit `workflow-postgres` konteyner adını ve 5433 portunu bekler. Otomatik kurulum kendi benzersiz konteyner adını kullanır.
- Yeni bilgisayara yalnızca kaynak arşivini taşıyın. Yerel kontrol dosyalarını, veritabanı yedeklerini, posta kutusunu, sertifikaları ve parolaları paylaşmayın.
