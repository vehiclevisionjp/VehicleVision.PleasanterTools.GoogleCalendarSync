using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using VehicleVision.PleasanterTools.Core.Mail;
using VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Notifications;

namespace VehicleVision.PleasanterTools.GoogleCalendarSync.Web.Tests;

/// <summary>失敗のメール通知（Issue #44）。件名・本文に秘密が出ないことと、設定の検査を確かめる。</summary>
public sealed class MailFailureNotifierTests
{
    private sealed class Recorder : IMailTransport
    {
        public List<OutgoingMail> Sent { get; } = [];
        public HashSet<string> FailFor { get; } = [];

        public Task SendAsync(OutgoingMail mail, CancellationToken cancellationToken)
        {
            if (FailFor.Contains(mail.ToAddress))
            {
                throw new InvalidOperationException("送れない");
            }

            Sent.Add(mail);
            return Task.CompletedTask;
        }
    }

    private static FailureMailOptions Options(Dictionary<string, string?> values) =>
        FailureMailOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    private static readonly Dictionary<string, string?> Valid = new()
    {
        ["MAIL_ENABLED"] = "true",
        ["MAIL_SMTP_HOST"] = "smtp.example.test",
        ["MAIL_FROM_ADDRESS"] = "sync@example.test",
        ["Notification:To"] = "ops@example.test; admin@example.test",
    };

    private static Dictionary<string, string?> With(params (string Key, string? Value)[] changes)
    {
        var copy = new Dictionary<string, string?>(Valid);
        foreach (var (key, value) in changes)
        {
            copy[key] = value;
        }

        return copy;
    }

    private static MailFailureNotifier Notifier(Recorder mail, params string[] to) => new(mail, to.Length == 0 ? ["ops@example.test"] : to, "[同期]");

    [Fact]
    public async Task 失敗の通知は_設定ID_回数_固定の説明だけで_渡された文言は入れない()
    {
        var mail = new Recorder();
        var notifier = Notifier(mail);
        const string leak = "https://pleasanter.example/api?ApiKey=SECRET-KEY-123 user@example.com private_key=ABCDEF";

        await notifier.NotifyFailureAsync("sales-calendar", 3, leak);

        var sent = Assert.Single(mail.Sent);
        var (subject, body) = (sent.Subject, sent.Body);
        Assert.Contains("sales-calendar", subject, StringComparison.Ordinal);
        Assert.Contains("3 回", body, StringComparison.Ordinal);
        foreach (var secret in new[] { "SECRET-KEY-123", "ApiKey", "user@example.com", "private_key", "ABCDEF", "https://" })
        {
            Assert.DoesNotContain(secret, subject + body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task 復旧の通知も_設定IDだけ()
    {
        var mail = new Recorder();
        await Notifier(mail).NotifyRecoveredAsync("sales-calendar");

        var sent = Assert.Single(mail.Sent);
        var (subject, body) = (sent.Subject, sent.Body);
        Assert.Contains("復旧", subject, StringComparison.Ordinal);
        Assert.Contains("sales-calendar", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 設定IDに改行があっても_ヘッダーへ注入されず_長さも切る()
    {
        var mail = new Recorder();
        var notifier = new MailFailureNotifier(mail, ["ops@example.test"], "[同期]\r\nBcc: evil@example.test");

        await notifier.NotifyFailureAsync("a\r\nBcc: evil@example.test" + new string('x', 200), 1, "");

        var subject = Assert.Single(mail.Sent).Subject;
        Assert.DoesNotContain('\r', subject);
        Assert.DoesNotContain('\n', subject);
        Assert.DoesNotContain("evil@example.test", subject.Replace("Bcc: evil@example.test", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(subject.Length < 200);
    }

    [Fact]
    public async Task 宛先ごとに1通送り_1つが失敗しても残りへ送る()
    {
        var mail = new Recorder();
        mail.FailFor.Add("a@example.test");

        await Assert.ThrowsAsync<AggregateException>(() => Notifier(mail, "a@example.test", "b@example.test").NotifyRecoveredAsync("c1"));

        Assert.Equal(["b@example.test"], mail.Sent.Select(m => m.ToAddress));
    }

    [Fact]
    public void 設定は_有効で_接続先_送信元_宛先がそろって初めて使う()
    {
        Assert.True(Options(Valid).IsConfigured);
        Assert.False(Options(With(("MAIL_ENABLED", "false"))).IsConfigured);
        Assert.False(Options(With(("Notification:To", " "))).IsConfigured);
        Assert.False(Options([]).IsConfigured);
        Assert.Equal(["ops@example.test", "admin@example.test"], Options(Valid).Recipients());
    }

    [Fact]
    public void 検査は_誤りを設定名だけで知らせ_値_パスワードを出さない()
    {
        var bad = With(("Notification:To", "not-an-address-SENTINEL"), ("MAIL_SMTP_PASSWORD", "pw-SENTINEL"));
        var ex = Assert.Throws<InvalidOperationException>(() => Options(bad).Validate());
        Assert.Contains("Notification:To", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL", ex.Message, StringComparison.Ordinal);

        // 有効なのに、接続先が無い（Core.Mail が読む時に知らせる。値は出さない）・宛先が無い
        var missingHost = Assert.Throws<InvalidOperationException>(() => Options(With(("MAIL_SMTP_HOST", null), ("MAIL_SMTP_PASSWORD", "pw-SENTINEL"))));
        Assert.DoesNotContain("SENTINEL", missingHost.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => Options(With(("Notification:To", null))).Validate());

        Options(Valid).Validate();
        // 無効なら、何も検査しない
        Options(With(("MAIL_ENABLED", "false"), ("Notification:To", "x"))).Validate();
        Options([]).Validate();
    }

    /// <summary>最小の SMTP サーバ（暗号化なし）。受け取ったやり取りの全文を返す。</summary>
    private static async Task<string> ReceiveMailsAsync(TcpListener listener, int connections)
    {
        var all = new StringBuilder();
        for (var i = 0; i < connections; i++)
        {
            all.Append(await ReceiveOneMailAsync(listener));
        }

        return all.ToString();
    }

    private static async Task<string> ReceiveOneMailAsync(TcpListener listener)
    {
        using var client = await listener.AcceptTcpClientAsync();
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        var transcript = new StringBuilder();

        async Task ReplyAsync(string line) => await stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r\n"));

        await ReplyAsync("220 test");
        while (await reader.ReadLineAsync() is { } line)
        {
            transcript.AppendLine(line);
            if (line.StartsWith("EHLO", StringComparison.OrdinalIgnoreCase) || line.StartsWith("HELO", StringComparison.OrdinalIgnoreCase))
            {
                await ReplyAsync("250 test");
            }
            else if (line.Equals("DATA", StringComparison.OrdinalIgnoreCase))
            {
                await ReplyAsync("354 go");
                while (await reader.ReadLineAsync() is { } data && data != ".")
                {
                    transcript.AppendLine(data);
                }

                await ReplyAsync("250 ok");
            }
            else if (line.Equals("QUIT", StringComparison.OrdinalIgnoreCase))
            {
                await ReplyAsync("221 bye");
                break;
            }
            else
            {
                await ReplyAsync("250 ok");
            }
        }

        return transcript.ToString();
    }

    [Fact]
    public async Task 実際のSMTPで送ると_宛先全員へ届き_本文にも秘密は無い()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var options = Options(With(("MAIL_SMTP_HOST", "127.0.0.1"), ("MAIL_SMTP_PORT", port.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("MAIL_SMTP_SECURITY", "None")));
            options.Validate();
            var receive = ReceiveMailsAsync(listener, 2);

            await new MailFailureNotifier(new SmtpMailTransport(options.Mail, NullLogger<SmtpMailTransport>.Instance), options.Recipients(), options.SubjectPrefix).NotifyFailureAsync("cal-1", 5, "https://x/?ApiKey=SECRET-KEY-123");

            var transcript = await receive.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Contains("MAIL FROM:<sync@example.test>", transcript, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("RCPT TO:<ops@example.test>", transcript, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("RCPT TO:<admin@example.test>", transcript, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SECRET-KEY-123", transcript, StringComparison.Ordinal);
        }
        finally
        {
            listener.Stop();
        }
    }
}
