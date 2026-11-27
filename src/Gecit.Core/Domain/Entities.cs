using System.ComponentModel.DataAnnotations;

namespace Gecit.Core.Domain;

public enum CutoverMode { None = 0, PerUser = 1, PerOrganization = 2 }
public enum UserKind { Human = 0, Service = 1 }
public enum UserStatus { PendingActivation = 0, Active = 1, Locked = 2, Disabled = 3 }

[Flags]
public enum FolderPerms
{
    None = 0, List = 1, Read = 2, Write = 4, Delete = 8, Rename = 16, MkDir = 32,
    All = List | Read | Write | Delete | Rename | MkDir
}

public class Organization
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(64)] public string Code { get; set; } = "";
    [MaxLength(256)] public string Name { get; set; } = "";
    /// <summary>Folder name under storage root, e.g. "acme".</summary>
    [MaxLength(128)] public string RootFolder { get; set; } = "";
    public CutoverMode CutoverMode { get; set; } = CutoverMode.None;
    public bool IsActive { get; set; } = true;
    [MaxLength(128)] public string? LegacyId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class UserAccount
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Organization? Organization { get; set; }
    [MaxLength(128)] public string Username { get; set; } = "";
    public UserKind Kind { get; set; }
    public UserStatus Status { get; set; } = UserStatus.PendingActivation;
    [MaxLength(256)] public string? Email { get; set; }
    [MaxLength(32)] public string? Phone { get; set; }
    [MaxLength(512)] public string? PasswordHash { get; set; }
    public DateTime? PasswordChangedAt { get; set; }
    public bool MustChangePassword { get; set; }
    public int FailedAttempts { get; set; }
    public DateTime? LockoutUntil { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(128)] public string? CreatedBy { get; set; }
    public DateTime? ActivatedAt { get; set; }
    [MaxLength(128)] public string? ActivationApprovedBy { get; set; }
    public DateTime? FirstLoginAt { get; set; }
    [MaxLength(16)] public string? FirstLoginChannel { get; set; }
    public DateTime? LastLoginAt { get; set; }
    [MaxLength(128)] public string? LegacyId { get; set; }
}

public class PasswordHistory
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    [MaxLength(512)] public string Hash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class TemporaryCredential
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    [MaxLength(512)] public string Hash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    [MaxLength(16)] public string Channel { get; set; } = "email";
    [MaxLength(128)] public string? IssuedBy { get; set; }
}

public class SshPublicKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    [MaxLength(64)] public string Algorithm { get; set; } = "";
    public string KeyBase64 { get; set; } = "";
    [MaxLength(128)] public string Fingerprint { get; set; } = "";
    [MaxLength(256)] public string? Comment { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAt { get; set; }
    [MaxLength(128)] public string? LegacyId { get; set; }
}

public class LegacyIdentity
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid? UserId { get; set; }
    [MaxLength(128)] public string LegacyUsername { get; set; } = "";
    public UserKind Kind { get; set; }
}

public class FolderPermission
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    /// <summary>null = applies to every user of the organization.</summary>
    public Guid? UserId { get; set; }
    [MaxLength(512)] public string Path { get; set; } = "/";
    public FolderPerms Perms { get; set; }
    [MaxLength(128)] public string? LegacyId { get; set; }
}

public class PasswordPolicy
{
    public int Id { get; set; }
    [MaxLength(128)] public string Name { get; set; } = "";
    public bool IsSample { get; set; }
    public bool IsActive { get; set; }
    public int MinLength { get; set; } = 12;
    public bool RequireUpper { get; set; } = true;
    public bool RequireLower { get; set; } = true;
    public bool RequireDigit { get; set; } = true;
    public bool RequireSpecial { get; set; } = true;
    public bool DisallowUsername { get; set; } = true;
    public int HistoryCount { get; set; } = 5;
    public int MaxAgeDays { get; set; } = 90;
    public int MaxFailedAttempts { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    public int TempPasswordValidityMinutes { get; set; } = 1440;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(128)] public string? UpdatedBy { get; set; }
}

public enum CutoverState { Triggered = 0, ClosureRequested = 1, Completed = 2, Failed = 3 }

public class CutoverRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(8)] public string ScopeType { get; set; } = "user"; // user | org
    [MaxLength(64)] public string ScopeKey { get; set; } = "";
    public Guid OrganizationId { get; set; }
    public Guid TriggerUserId { get; set; }
    [MaxLength(128)] public string TriggerUsername { get; set; } = "";
    [MaxLength(16)] public string Channel { get; set; } = "";
    [MaxLength(64)] public string? SourceIp { get; set; }
    public DateTime TriggeredAt { get; set; }
    public Guid ClosureId { get; set; } = Guid.NewGuid();
    public CutoverState State { get; set; }
    public int Attempts { get; set; }
    public DateTime? LastAttemptAt { get; set; }
    public DateTime NextAttemptAt { get; set; }
    [MaxLength(64)] public string? LeaseOwner { get; set; }
    public DateTime? LeaseUntil { get; set; }
    [MaxLength(2000)] public string? LastError { get; set; }
    public DateTime? CompletedAt { get; set; }
    public string? SubjectsJson { get; set; }
    public string? VerificationJson { get; set; }
}

public enum TransferDirection { Inbound = 0, Outbound = 1 }
public enum TransferOperation { Upload = 0, Download = 1 }
public enum TransferResult { InProgress = 0, Success = 1, Failed = 2, Incomplete = 3, HostKeyMismatch = 4, Denied = 5 }

public class Transfer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? SessionId { get; set; }
    public Guid? OrganizationId { get; set; }
    [MaxLength(64)] public string? OrganizationCode { get; set; }
    public Guid? UserId { get; set; }
    [MaxLength(128)] public string? Username { get; set; }
    public TransferDirection Direction { get; set; }
    public TransferOperation Operation { get; set; }
    [MaxLength(24)] public string Channel { get; set; } = "sftp";
    [MaxLength(1024)] public string Path { get; set; } = "";
    [MaxLength(256)] public string FileName { get; set; } = "";
    [MaxLength(256)] public string? RemoteHost { get; set; }
    public long Bytes { get; set; }
    [MaxLength(64)] public string? Sha256 { get; set; }
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? EndedAt { get; set; }
    public TransferResult Result { get; set; }
    [MaxLength(2000)] public string? Error { get; set; }
    [MaxLength(64)] public string? SourceIp { get; set; }
}

public class AuditEvent
{
    public long Id { get; set; }
    public DateTime Time { get; set; } = DateTime.UtcNow;
    [MaxLength(64)] public string Type { get; set; } = "";
    /// <summary>FileOrbis-compatible numeric type where defined (3 = upload, 1 = download).</summary>
    public int? FoType { get; set; }
    public Guid? OrganizationId { get; set; }
    public Guid? UserId { get; set; }
    [MaxLength(128)] public string? Username { get; set; }
    [MaxLength(24)] public string? Channel { get; set; }
    [MaxLength(64)] public string? SourceIp { get; set; }
    public Guid? SessionId { get; set; }
    [MaxLength(4000)] public string? Detail { get; set; }
}

public class WorkflowDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(256)] public string Name { get; set; } = "";
    public Guid OrganizationId { get; set; }
    [MaxLength(512)] public string TriggerFolder { get; set; } = "/inbox";
    [MaxLength(256)] public string FilePattern { get; set; } = "*";
    public bool Enabled { get; set; } = true;
    public int Version { get; set; } = 1;
    [MaxLength(128)] public string? LegacyId { get; set; }
    public List<WorkflowStep> Steps { get; set; } = new();
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class WorkflowStep
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DefinitionId { get; set; }
    public int Order { get; set; }
    [MaxLength(32)] public string Action { get; set; } = "";
    public string ConfigJson { get; set; } = "{}";
}

public enum RunState { Pending = 0, Running = 1, Completed = 2, Failed = 3, Blocked = 4 }
public enum StepState { Pending = 0, Running = 1, Succeeded = 2, Skipped = 3, AlreadyDelivered = 4, Failed = 5, Blocked = 6 }

public class WorkflowRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DefinitionId { get; set; }
    public int DefinitionVersion { get; set; }
    public Guid OrganizationId { get; set; }
    [MaxLength(450)] public string IdempotencyKey { get; set; } = "";
    [MaxLength(1024)] public string SourcePath { get; set; } = "";
    [MaxLength(64)] public string SourceSha256 { get; set; } = "";
    [MaxLength(1024)] public string? CurrentPath { get; set; }
    public RunState State { get; set; }
    public string StepsSnapshotJson { get; set; } = "[]";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    [MaxLength(64)] public string? LeaseOwner { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public int Attempts { get; set; }
    public List<WorkflowStepRun> StepRuns { get; set; } = new();
}

public class WorkflowStepRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public int Order { get; set; }
    [MaxLength(32)] public string Action { get; set; } = "";
    public StepState State { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? EndedAt { get; set; }
    [MaxLength(1024)] public string? InputPath { get; set; }
    [MaxLength(1024)] public string? OutputPath { get; set; }
    [MaxLength(64)] public string? Sha256 { get; set; }
    [MaxLength(2000)] public string? Message { get; set; }
}

public class Delivery
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid RunId { get; set; }
    public int StepOrder { get; set; }
    [MaxLength(1024)] public string TargetPath { get; set; } = "";
    [MaxLength(64)] public string Sha256 { get; set; } = "";
    public DateTime DeliveredAt { get; set; } = DateTime.UtcNow;
}

public class PartnerEndpoint
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    [MaxLength(128)] public string Name { get; set; } = "";
    [MaxLength(256)] public string Host { get; set; } = "";
    public int Port { get; set; } = 22;
    [MaxLength(128)] public string Username { get; set; } = "";
    /// <summary>Data-Protection protected password (never returned by the API).</summary>
    public string? ProtectedPassword { get; set; }
    [MaxLength(1024)] public string? PrivateKeyPath { get; set; }
    [MaxLength(128)] public string? HostKeySha256 { get; set; }
    [MaxLength(512)] public string RemoteDirectory { get; set; } = "/";
    public bool VerifyByReadBack { get; set; } = true;
}

public class AdminUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [MaxLength(128)] public string Username { get; set; } = "";
    [MaxLength(512)] public string PasswordHash { get; set; } = "";
    [MaxLength(256)] public string Roles { get; set; } = "";
}

public class MigrationItem
{
    public long Id { get; set; }
    [MaxLength(32)] public string Kind { get; set; } = "";
    [MaxLength(400)] public string LegacyKey { get; set; } = "";
    [MaxLength(128)] public string? TargetId { get; set; }
    [MaxLength(64)] public string? ContentHash { get; set; }
    [MaxLength(32)] public string Status { get; set; } = "";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
