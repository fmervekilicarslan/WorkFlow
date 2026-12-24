# WorkFlow sürüm geçmişi

## V2.3 · 24 Aralık 2026

- Görev ayrıntısında düzenleme, yorum, bahsetme, takip, dosya ekleri ve değişiklik geçmişi. Bildirim kutusunda görev ve davet olayları.
- Görev detayında alt görev yönetimi ve ilerleme çubuğu. Liste, pano ve detayda görev türü ikonları. Proje raporlarında durum halkası, tür ve öncelik çubukları ve istatistik kartları.
- Yeni hesaplarda e-posta doğrulaması ve davet kabulünde doğrulanmış adres kontrolü.
- Salt okunur görevlerde işlem kontrollerinin görünümü, Türkçe görev etiketleri ve yeni görev penceresi düzeni iyileştirildi.
- Windows kaynak paketi, ayrı yerel PostgreSQL kurulumu ve kurgusal ekip örneği için [kurulum rehberi](INSTALL-WINDOWS.md).
- Eşzamanlı düzenlemelerde sürüm denetimi, seçili sekmeye göre görev sayaçları ve mobil bildirim metinlerinde satır kaydırma.
- .NET ve ASP.NET Core 10.0.16 alt sınırı, yerel HTTPS adresi 5503, boş izole veritabanından başlayan testler ve GitHub Actions yayın paketi.

Mevcut kurulumlarda migration geçmişini kontrol edin. V2.2 sonrası geçişler sırasıyla `AddTaskWorkspace`, `AddSubtasks` ve `AddTaskKind` adımlarını içerir. Eski görevler Task türünü alır. Geçmiş etkinlik, bildirim ve alt görev üretilmez. Yedekleme ve geçiş adımları [kurulum bölümünde](README.md#yerel-kurulum) yer alır.

## V2.2 · 7 Aralık 2026

Proje üyeliği, rol bazlı erişim, davetler, görev sorumlusu ve Görevlerim görünümleri.

## V2.0 · 30 Kasım 2026

Çoklu proje yönetimi, proje bazlı görev kodları, arşivleme ve proje kapsamındaki liste, pano ve takvim.
