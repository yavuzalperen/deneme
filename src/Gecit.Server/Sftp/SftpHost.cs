using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text;
using Gecit.Core;
using Gecit.Core.Data;
using Gecit.Core.Domain;
using Gecit.Core.Services;
using Microsoft.DevTunnels.Ssh;
using Microsoft.DevTunnels.Ssh.Algorithms;
using Microsoft.DevTunnels.Ssh.Events;
using Microsoft.DevTunnels.Ssh.IO;
using Microsoft.DevTunnels.Ssh.Keys;
using Microsoft.DevTunnels.Ssh.Messages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Gecit.Server.Sftp;

/// <summary>Per SSH connection state, available after authentication.</summary>
public class SshConnectionState
{
    public Guid SessionId { get; } = Guid.NewGuid();
    public string RemoteIp { get; init; } = "";
    public UserAccount? User { get; set; }
    public Organization? Org { get; set; }
    public string Channel { get; set; } = "sftp";
    /// <summary>keyboard-interactive: error to show in the next prompt round.</summary>
    public string? PendingKiMessage { get; set; }
    public bool KiActivation { get; set; }
    public List<string> KiAnswers { get; } = new();
}

/// <summary>"subsystem" channel request payload (RFC 4254 §6.5): string subsystem-name.</summary>
public class SubsystemRequestMessage : ChannelRequestMessage
{
    public string Name { get; set; } = "";
    protected override void OnRead(ref SshDataReader reader)
    {
        base.OnRead(ref reader);
        Name = reader.ReadString(Encoding.UTF8);
    }
}

/// <summary>SSH-2 listener built on Microsoft.DevTunnels.Ssh; hosts the SFTP subsystem and the "passwd" exec command.</summary>
public class SftpHost(IServiceProvider sp, IOptions<GecitOptions> opt, ILogger<SftpHost> log) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, SshServerSession> _sessions = new();
    public static string HostKeyFingerprint { get; private set; } = "";
    public static string HostPublicKey { get; private set; } = "";
    public int ActiveSessions => _sessions.Count;

    private IKeyPair LoadOrCreateHostKey()
    {
        var dir = opt.Value.KeysRoot;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "host_ecdsa384.pem");
        IKeyPair key;
        if (File.Exists(path)) key = KeyPair.ImportKeyFile(path, null, KeyFormat.Pkcs8, KeyEncoding.Pem);
        else
        {
            key = SshAlgorithms.PublicKey.ECDsaSha2Nistp384!.GenerateKeyPair();
            KeyPair.ExportPrivateKeyFile(key, path, null, KeyFormat.Pkcs8, KeyEncoding.Pem);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        var blob = key.GetPublicKeyBytes(key.KeyAlgorithmName).ToArray();
        HostKeyFingerprint = Core.Security.SshKeyUtil.Fingerprint(blob);
        HostPublicKey = key.KeyAlgorithmName + " " + Convert.ToBase64String(blob);
        File.WriteAllText(Path.Combine(dir, "host_ecdsa384.pub"), HostPublicKey + "\n");
        return key;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var hostKey = LoadOrCreateHostKey();
        log.LogInformation("SFTP host key {Fingerprint}", HostKeyFingerprint);
        var listener = new TcpListener(IPAddress.Parse(opt.Value.SftpBindAddress), opt.Value.SftpPort);
        listener.Start(512);
        log.LogInformation("SFTP listening on {Addr}:{Port}", opt.Value.SftpBindAddress, opt.Value.SftpPort);
        stoppingToken.Register(() => listener.Stop());
        while (!stoppingToken.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stoppingToken); }
            catch (Exception) when (stoppingToken.IsCancellationRequested) { break; }
            _ = Task.Run(() => HandleConnectionAsync(client, hostKey, stoppingToken), stoppingToken);
        }
    }

    private static SshSessionConfiguration BuildConfig()
    {
        var cfg = new SshSessionConfiguration();
        cfg.AuthenticationMethods.Remove(AuthenticationMethods.HostBased);
        return cfg;
    }

    private async Task HandleConnectionAsync(TcpClient client, IKeyPair hostKey, CancellationToken ct)
    {
        client.NoDelay = true;
        var state = new SshConnectionState { RemoteIp = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "" };
        var trace = new TraceSource("gecit-ssh", SourceLevels.Warning);
        var session = new SshServerSession(BuildConfig(), trace) { Credentials = new SshServerCredentials(hostKey) };
        _sessions[state.SessionId] = session;
        var closed = new TaskCompletionSource();
        session.Closed += (_, _) => closed.TrySetResult();
        session.Authenticating += (_, e) => e.AuthenticationTask = AuthenticateAsync(state, e);
        session.ChannelOpening += (_, e) => OnChannelOpening(state, e);
        try
        {
            await session.ConnectAsync(client.GetStream(), ct);
            await closed.Task.WaitAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogDebug(ex, "SSH connection from {Ip} ended", state.RemoteIp);
        }
        finally
        {
            _sessions.TryRemove(state.SessionId, out _);
            session.Dispose();
            client.Dispose();
        }
    }

    private static ClaimsPrincipal Principal(UserAccount u) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Name, u.Username), new Claim(ClaimTypes.NameIdentifier, u.Id.ToString())], "gecit"));

    private async Task<ClaimsPrincipal?> AuthenticateAsync(SshConnectionState state, SshAuthenticatingEventArgs e)
    {
        using var scope = sp.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        try
        {
            switch (e.AuthenticationType)
            {
                case SshAuthenticationType.ClientPassword:
                {
                    var r = await auth.AuthenticatePasswordAsync(e.Username ?? "", e.Password ?? "", "sftp", state.RemoteIp, state.SessionId);
                    return r.Success ? await BindAsync(state, r.User!, "sftp") : null;
                }
                case SshAuthenticationType.ClientPublicKeyQuery:
                case SshAuthenticationType.ClientPublicKey:
                {
                    var pk = e.PublicKey!;
                    var blob = Convert.ToBase64String(pk.GetPublicKeyBytes(pk.KeyAlgorithmName).ToArray());
                    var verified = e.AuthenticationType == SshAuthenticationType.ClientPublicKey;
                    var r = await auth.AuthenticatePublicKeyAsync(e.Username ?? "", blob, verified, "sftp-key", state.RemoteIp, state.SessionId);
                    if (!r.Success) return null;
                    return verified ? await BindAsync(state, r.User!, "sftp-key") : Principal(r.User!);
                }
                case SshAuthenticationType.ClientInteractive:
                    return await KeyboardInteractiveAsync(state, e, auth);
                default:
                    return null;
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Authentication error for {User}", e.Username);
            return null;
        }
    }

    /// <summary>
    /// keyboard-interactive. Normal users get one "Parola" prompt. Users that must change their password (temporary or expired)
    /// are asked, one prompt per round: current/temporary password, new password, confirmation, so a plain OpenSSH `sftp`
    /// completes activation. (One prompt per round: the SSH library mis-encodes multi-prompt info requests.)
    /// </summary>
    private async Task<ClaimsPrincipal?> KeyboardInteractiveAsync(SshConnectionState state, SshAuthenticatingEventArgs e, AuthService auth)
    {
        var username = e.Username ?? "";
        AuthenticationInfoRequestMessage Ask(string prompt, string instruction)
        {
            var req = new AuthenticationInfoRequestMessage("Gecit MFT") { Instruction = instruction };
            req.AddPrompt(prompt, false);
            return req;
        }
        if (e.InfoResponse == null)
        {
            state.KiAnswers.Clear();
            state.KiActivation = await auth.HasPendingTemporaryPasswordAsync(username);
            var msg = state.PendingKiMessage is { } m ? m + "\n" : "";
            state.PendingKiMessage = null;
            e.InfoRequest = state.KiActivation
                ? Ask("Gecici veya mevcut parola: ", msg + "Ilk giris / parola degisimi: gecici (veya mevcut) parolanizi ve yeni parolanizi girin.")
                : Ask("Parola: ", msg);
            return null;
        }
        var answer = e.InfoResponse.Responses.FirstOrDefault() ?? "";
        if (!state.KiActivation)
        {
            var r = await auth.AuthenticatePasswordAsync(username, answer, "sftp", state.RemoteIp, state.SessionId);
            return r.Success ? await BindAsync(state, r.User!, "sftp") : null;
        }
        state.KiAnswers.Add(answer);
        if (state.KiAnswers.Count == 1) { e.InfoRequest = Ask("Yeni parola: ", ""); return null; }
        if (state.KiAnswers.Count == 2) { e.InfoRequest = Ask("Yeni parola (tekrar): ", ""); return null; }
        var (cur, n1, n2) = (state.KiAnswers[0], state.KiAnswers[1], state.KiAnswers[2]);
        state.KiAnswers.Clear();
        var change = await auth.ActivateAsync(username, cur, n1, n2, "sftp", state.RemoteIp, state.SessionId);
        if (!change.Success)
        {
            state.PendingKiMessage = "Parola degistirilemedi: " + string.Join(" ", change.Errors.Select(Ascii));
            return null;
        }
        var ok = await auth.AuthenticatePasswordAsync(username, n1, "sftp", state.RemoteIp, state.SessionId);
        return ok.Success ? await BindAsync(state, ok.User!, "sftp") : null;
    }

    private static string Ascii(string s) => s.Replace('ı', 'i').Replace('ş', 's').Replace('ğ', 'g').Replace('ü', 'u').Replace('ö', 'o').Replace('ç', 'c')
        .Replace('İ', 'I').Replace('Ş', 'S').Replace('Ğ', 'G').Replace('Ü', 'U').Replace('Ö', 'O').Replace('Ç', 'C');

    private async Task<ClaimsPrincipal> BindAsync(SshConnectionState state, UserAccount user, string channel)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IDbContextFactory<GecitDbContext>>();
        await using var ctx = await db.CreateDbContextAsync();
        state.User = user;
        state.Org = await ctx.Organizations.AsNoTracking().FirstAsync(o => o.Id == user.OrganizationId);
        state.Channel = channel;
        return Principal(user);
    }

    private void OnChannelOpening(SshConnectionState state, SshChannelOpeningEventArgs e)
    {
        if (e.Request.ChannelType != SshChannel.SessionChannelType)
        {
            e.FailureReason = SshChannelOpenFailureReason.AdministrativelyProhibited;
            e.FailureDescription = "Only session channels are allowed";
            return;
        }
        var channel = e.Channel;
        bool started = false;
        channel.Request += (_, r) =>
        {
            if (state.User == null) { r.IsAuthorized = false; return; }
            switch (r.RequestType)
            {
                case "subsystem":
                    var sub = r.Request.ConvertTo<SubsystemRequestMessage>();
                    r.IsAuthorized = sub.Name == "sftp" && !started;
                    if (r.IsAuthorized)
                    {
                        started = true;
                        r.ResponseContinuation = m => { _ = RunSftpAsync(state, channel); return Task.CompletedTask; };
                    }
                    break;
                case "exec":
                    var cmd = r.Request.ConvertTo<CommandRequestMessage>().Command?.Trim();
                    r.IsAuthorized = cmd == "passwd" && !started;
                    if (r.IsAuthorized)
                    {
                        started = true;
                        r.ResponseContinuation = m => { _ = RunPasswdAsync(state, channel); return Task.CompletedTask; };
                    }
                    break;
                case "shell":
                    r.IsAuthorized = !started;
                    if (r.IsAuthorized)
                    {
                        started = true;
                        r.ResponseContinuation = async _ =>
                        {
                            await channel.SendAsync(Microsoft.DevTunnels.Ssh.Buffer.From(Encoding.UTF8.GetBytes("Bu sunucu yalnizca SFTP ve 'passwd' komutunu destekler.\r\n")), CancellationToken.None);
                            await channel.CloseAsync(1, CancellationToken.None);
                        };
                    }
                    break;
                case "env":
                case "pty-req":
                case "window-change":
                    r.IsAuthorized = true;
                    break;
                default:
                    r.IsAuthorized = false;
                    break;
            }
        };
    }

    private async Task RunSftpAsync(SshConnectionState state, SshChannel channel)
    {
        using var scope = sp.CreateScope();
        var sub = ActivatorUtilities.CreateInstance<SftpSubsystem>(scope.ServiceProvider, state);
        var stream = new SshStream(channel);
        try { await sub.RunAsync(stream, CancellationToken.None); }
        catch (Exception ex) { log.LogDebug(ex, "SFTP subsystem ended for {User}", state.User?.Username); }
        finally
        {
            await sub.AbortOpenHandlesAsync();
            try { await channel.CloseAsync(0, CancellationToken.None); } catch { }
        }
    }

    /// <summary>`ssh -p 2222 user@host passwd`: interactive password change for SFTP-only users.</summary>
    private async Task RunPasswdAsync(SshConnectionState state, SshChannel channel)
    {
        using var scope = sp.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        var stream = new SshStream(channel);
        uint exit = 1;
        try
        {
            async Task Write(string s) { var b = Encoding.UTF8.GetBytes(s); await stream.WriteAsync(b); await stream.FlushAsync(); }
            async Task<string?> ReadLine()
            {
                var sb = new StringBuilder();
                var one = new byte[1];
                while (true)
                {
                    var n = await stream.ReadAsync(one);
                    if (n == 0) return sb.Length > 0 ? sb.ToString() : null;
                    if (one[0] is (byte)'\n' or (byte)'\r') { if (sb.Length == 0 && one[0] == '\n') continue; await Write("\r\n"); return sb.ToString(); }
                    if (one[0] == 0x7f && sb.Length > 0) { sb.Length--; continue; }
                    sb.Append((char)one[0]);
                    if (sb.Length > 512) return null;
                }
            }
            await Write($"Gecit MFT parola degisimi: {state.User!.Username}\r\n");
            await Write("Gecici veya mevcut parola: ");
            var cur = await ReadLine();
            await Write("Yeni parola: ");
            var n1 = await ReadLine();
            await Write("Yeni parola (tekrar): ");
            var n2 = await ReadLine();
            if (cur == null || n1 == null || n2 == null) { await Write("Iptal edildi.\r\n"); }
            else
            {
                var res = await auth.ActivateAsync(state.User.Username, cur, n1, n2, "sftp", state.RemoteIp, state.SessionId);
                if (res.Success) { await Write("Parola degistirildi.\r\n"); exit = 0; }
                else await Write("Parola degistirilemedi: " + string.Join(" ", res.Errors.Select(Ascii)) + "\r\n");
            }
        }
        catch (Exception ex) { log.LogDebug(ex, "passwd command ended"); }
        try { await channel.CloseAsync(exit, CancellationToken.None); } catch { }
    }
}
