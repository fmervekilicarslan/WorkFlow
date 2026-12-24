using System.Net;
using System.Net.Mail;

namespace WorkFlow.Mvc.Services;

public sealed class SmtpEmailSender(IConfiguration configuration, IWebHostEnvironment environment)
{
    public async Task Send(string recipient, string subject, string body)
    {
        var from = configuration["Email:From"] ?? throw new InvalidOperationException("Email:From yapılandırılmalıdır.");
        using var message = new MailMessage(from, recipient, subject, body);
        message.BodyEncoding = System.Text.Encoding.UTF8;
        message.BodyTransferEncoding = System.Net.Mime.TransferEncoding.Base64;
        using var client = new SmtpClient();
        var pickup = configuration["Email:PickupDirectory"];
        if (environment.IsDevelopment() && !string.IsNullOrWhiteSpace(pickup))
        {
            client.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            client.PickupDirectoryLocation = Path.GetFullPath(pickup);
        }
        else
        {
            client.Host = configuration["Email:Smtp:Host"] ?? throw new InvalidOperationException("SMTP sunucusu yapılandırılmalıdır.");
            client.Port = configuration.GetValue("Email:Smtp:Port", 587);
            client.EnableSsl = true;
            client.UseDefaultCredentials = false;
            var username = configuration["Email:Smtp:Username"];
            if (!string.IsNullOrWhiteSpace(username))
                client.Credentials = new NetworkCredential(username, configuration["Email:Smtp:Password"]);
            client.Timeout = 15000;
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await client.SendMailAsync(message, timeout.Token);
    }
}
