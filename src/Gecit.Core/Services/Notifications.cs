using Microsoft.Extensions.Options;

namespace Gecit.Core.Services;

public record Notification(string Channel, string Recipient, string Subject, string Body);

/// <summary>Email / SMS delivery. Production adapters (SMTP relay, bank SMS gateway) implement this.</summary>
public interface INotificationSender
{
    Task SendAsync(Notification n, CancellationToken ct = default);
}

/// <summary>
/// Development sink: writes each message to data/outbox/{recipient}-{ticks}.txt (directory mode 0700).
/// Never logs message bodies (they contain temporary passwords).
/// </summary>
public class DevOutboxNotificationSender(IOptions<GecitOptions> opt) : INotificationSender
{
    public async Task SendAsync(Notification n, CancellationToken ct = default)
    {
        var dir = opt.Value.OutboxRoot;
        Directory.CreateDirectory(dir);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var safe = string.Concat(n.Recipient.Select(c => char.IsLetterOrDigit(c) || c is '.' or '@' or '_' or '-' ? c : '_'));
        var path = Path.Combine(dir, $"{safe}-{DateTime.UtcNow.Ticks}.txt");
        await File.WriteAllTextAsync(path, $"channel: {n.Channel}\nto: {n.Recipient}\nsubject: {n.Subject}\n\n{n.Body}\n", ct);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
