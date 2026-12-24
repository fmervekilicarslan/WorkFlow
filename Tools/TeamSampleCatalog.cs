using WorkFlow.Mvc.Models;

namespace WorkFlow.Mvc.Tools;

internal static class TeamSampleCatalog
{
    internal const string Primary = "primary";
    internal sealed record Account(string Alias, string Name, string Specialty)
    {
        public string Email => Alias + "@workflow.example.invalid";
    }

    internal sealed record ProjectPlan(string Code, string Name, string Owner, string Color, string Icon,
        string[] Contributors, string[] Assignees, string[] Titles);

    internal sealed record InvitationPlan(string Project, string Sender, string Recipient, ProjectRole Role,
        InvitationStatus Status = InvitationStatus.Accepted);

    public static readonly Account[] Accounts =
    [
        new("deniz", "Deniz Aras", "API ve altyapı geliştiricisi"),
        new("elif", "Elif Sönmez", "Ürün ve web geliştiricisi"),
        new("mert", "Mert Kaya", "Kalite ve entegrasyon mühendisi"),
        new("selin", "Selin Akın", "Veri platformu geliştiricisi"),
        new("arda", "Arda Demir", "Operasyon ve gözlemlenebilirlik mühendisi")
    ];

    public static readonly ProjectPlan[] Projects =
    [
        new("EKIPAPI", "Kuzey API Platformu", Primary, "#2563EB", "code",
            ["deniz", "elif", "mert"], [Primary, "deniz", "mert", "", "elif", "selin"],
            ["Ödeme API sürüm planını hazırla", "Sipariş uçlarında yetki kontrolünü gözden geçir",
             "İşlem anahtarı testlerini genişlet", "Hata yanıtlarını standartlaştır", "Yük testi için veri seti oluştur",
             "Webhook imza doğrulamasını ekle", "Sürüm geçiş rehberini yaz", "İzleme panosuna gecikme metriği ekle",
             "Oran sınırlama politikasını doğrula", "Ödeme iadeleri için entegrasyon senaryosu hazırla"]),
        new("EKIPWEB", "Rota Müşteri Portalı", "elif", "#7C3AED", "globe",
            ["elif", "arda", "selin"], ["elif", Primary, "arda", "", "deniz", "selin"],
            ["Üyelik akışının ekranlarını eşleştir", "Profil sayfasının mobil yerleşimini düzelt",
             "Destek taleplerine durum filtresi ekle", "Fatura liste görünümünü iyileştir", "Erişilebilirlik kontrolü yap",
             "Hesap ayarları form mesajlarını düzenle", "Tarayıcı hata takibini kur", "Sık sorulan sorular içeriğini hazırla",
             "Oturum süresi uyarısını test et", "Portal sürüm notlarını derle"]),
        new("EKIPVERI", "Pusula Veri Hattı", "selin", "#047857", "chart",
            ["selin", "arda", "mert", "elif"], ["selin", "arda", "mert", "", Primary, "elif"],
            ["Kaynak şema envanterini çıkar", "Gecikmeli olaylar için yeniden işleme kuralı yaz",
             "Veri kalite kontrollerini tanımla", "Günlük aktarım görevini izle", "Raporlama tablolarını doğrula",
             "Arşiv veri saklama politikasını belgeye dök", "Boş veri serileri için uyarı ekle",
             "Dönüşüm işlemlerini paralel çalıştır", "Alan değişikliği bildirimini test et", "Gün sonu karşılaştırmasını hazırla"])
    ];

    public static readonly InvitationPlan[] Invitations =
    [
        new("EKIPAPI", Primary, "deniz", ProjectRole.Admin),
        new("EKIPAPI", "deniz", "elif", ProjectRole.Member),
        new("EKIPAPI", "deniz", "mert", ProjectRole.Member),
        new("EKIPAPI", Primary, "selin", ProjectRole.Viewer),
        new("EKIPAPI", "deniz", "arda", ProjectRole.Viewer, InvitationStatus.Pending),
        new("EKIPWEB", "elif", Primary, ProjectRole.Admin),
        new("EKIPWEB", Primary, "arda", ProjectRole.Member),
        new("EKIPWEB", Primary, "selin", ProjectRole.Member),
        new("EKIPWEB", "elif", "deniz", ProjectRole.Viewer),
        new("EKIPWEB", "elif", "mert", ProjectRole.Member, InvitationStatus.Rejected),
        new("EKIPVERI", "selin", "arda", ProjectRole.Admin),
        new("EKIPVERI", "arda", "mert", ProjectRole.Member),
        new("EKIPVERI", "arda", "elif", ProjectRole.Member),
        new("EKIPVERI", "selin", Primary, ProjectRole.Viewer),
        new("EKIPVERI", "arda", "deniz", ProjectRole.Viewer, InvitationStatus.Pending)
    ];
}
