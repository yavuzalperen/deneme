namespace Gecit.Core;

public class GecitOptions
{
    public string DataRoot { get; set; } = "data";
    public string StorageRoot => Path.Combine(DataRoot, "storage");
    public string StagingRoot => Path.Combine(DataRoot, "staging");
    public string OutboxRoot => Path.Combine(DataRoot, "outbox");
    public string KeysRoot => Path.Combine(DataRoot, "keys");

    public int SftpPort { get; set; } = 2222;
    public string SftpBindAddress { get; set; } = "0.0.0.0";
    /// <summary>How long a file operation waits for a pending cutover before it is denied.</summary>
    public int GateWaitSeconds { get; set; } = 15;
    public string NodeId { get; set; } = Environment.MachineName + "-" + Environment.ProcessId;

    public LegacyCloserOptions LegacyCloser { get; set; } = new();
    public SandboxOptions Sandbox { get; set; } = new();
    public SyslogOptions Syslog { get; set; } = new();
    /// <summary>Workflow encryption keys: id -> base64(32 bytes). Production: from HSM / key vault.</summary>
    public Dictionary<string, string> EncryptionKeys { get; set; } = new();
    public TestingOptions Testing { get; set; } = new();
}

public class LegacyCloserOptions
{
    public string BaseUrl { get; set; } = "http://127.0.0.1:5080";
    public string BearerToken { get; set; } = "";
    public string HmacSecret { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 10;
    public int StallAlertAttempts { get; set; } = 10;
}

public class SandboxOptions
{
    public string BaseUrl { get; set; } = "http://127.0.0.1:5090";
    public string BearerToken { get; set; } = "";
    public int RequestTimeoutSeconds { get; set; } = 30;
}

public class SyslogOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 514;
    public string? JsonFile { get; set; } = "data/logs/audit.jsonl";
}

public class TestingOptions
{
    /// <summary>Development only: kill the process after a Copy/Move wrote its target but before the DB records it.</summary>
    public string? CrashAfterDeliveryWrite { get; set; }
}
