// DTOs returned by the Geçit REST API (camelCase JSON, enums as strings).

export type CutoverMode = "None" | "PerUser" | "PerOrganization";
export type UserKind = "Human" | "Service";
export type UserStatus = "PendingActivation" | "Active" | "Locked" | "Disabled";
export type TransferDirection = "Inbound" | "Outbound";
export type TransferResult = "InProgress" | "Success" | "Failed" | "Incomplete" | "HostKeyMismatch" | "Denied";
export type RunState = "Pending" | "Running" | "Completed" | "Failed" | "Blocked";
export type StepState = "Pending" | "Running" | "Succeeded" | "Skipped" | "AlreadyDelivered" | "Failed" | "Blocked";
export type CutoverState = "Triggered" | "ClosureRequested" | "Completed" | "Failed";

export interface Me { name: string; roles: string[] }

export interface Organization {
  id: string; code: string; name: string; rootFolder: string; cutoverMode: CutoverMode;
  isActive: boolean; legacyId?: string | null; createdAt: string;
}

export interface UserKey { id: string; algorithm: string; fingerprint: string; comment?: string | null; isActive: boolean; lastUsedAt?: string | null }

export interface User {
  id: string; organizationId: string; username: string; kind: UserKind; status: UserStatus;
  email?: string | null; phone?: string | null; mustChangePassword: boolean; failedAttempts: number;
  lockoutUntil?: string | null; firstLoginAt?: string | null; firstLoginChannel?: string | null; lastLoginAt?: string | null;
  activatedAt?: string | null; activationApprovedBy?: string | null; createdBy?: string | null;
  keys: UserKey[]; legacyIdentities: string[];
}

export interface FolderPermission { id: string; organizationId: string; userId?: string | null; path: string; perms: string }

export interface Transfer {
  id: string; sessionId?: string | null; organizationId?: string | null; organizationCode?: string | null; userId?: string | null;
  username?: string | null; direction: TransferDirection; operation: "Upload" | "Download"; channel: string; path: string;
  fileName: string; remoteHost?: string | null; bytes: number; sha256?: string | null; startedAt: string; endedAt?: string | null;
  result: TransferResult; error?: string | null; sourceIp?: string | null;
}

export interface WorkflowStep { id: string; definitionId: string; order: number; action: string; configJson: string }
export interface WorkflowDefinition {
  id: string; name: string; organizationId: string; triggerFolder: string; filePattern: string; enabled: boolean;
  version: number; legacyId?: string | null; steps: WorkflowStep[]; updatedAt: string;
}

export interface WorkflowStepRun {
  id: string; runId: string; order: number; action: string; state: StepState; startedAt?: string | null; endedAt?: string | null;
  inputPath?: string | null; outputPath?: string | null; sha256?: string | null; message?: string | null;
}
export interface WorkflowRun {
  id: string; definitionId: string; definitionVersion: number; organizationId: string; sourcePath: string; sourceSha256: string;
  currentPath?: string | null; state: RunState; createdAt: string; updatedAt: string; attempts: number; stepRuns: WorkflowStepRun[];
}
export interface Delivery { id: string; runId: string; stepOrder: number; targetPath: string; sha256: string; deliveredAt: string }

export interface CutoverRecord {
  id: string; scopeType: "user" | "org"; scopeKey: string; organizationId: string; triggerUserId: string; triggerUsername: string;
  channel: string; sourceIp?: string | null; triggeredAt: string; closureId: string; state: CutoverState; attempts: number;
  lastAttemptAt?: string | null; nextAttemptAt: string; lastError?: string | null; completedAt?: string | null;
  subjectsJson?: string | null; verificationJson?: string | null;
}

export interface PasswordPolicy {
  id: number; name: string; isSample: boolean; isActive: boolean; minLength: number; requireUpper: boolean; requireLower: boolean;
  requireDigit: boolean; requireSpecial: boolean; disallowUsername: boolean; historyCount: number; maxAgeDays: number;
  maxFailedAttempts: number; lockoutMinutes: number; tempPasswordValidityMinutes: number; updatedAt: string; updatedBy?: string | null;
}

export interface PartnerEndpoint {
  id: string; organizationId: string; name: string; host: string; port: number; username: string; hasPassword: boolean;
  privateKeyPath?: string | null; hostKeySha256?: string | null; remoteDirectory: string; verifyByReadBack: boolean;
}
export interface OutboundResult { success: boolean; transferId: string; result: TransferResult; sha256?: string | null; bytes: number; error?: string | null }

export interface AuditEvent {
  id: number; time: string; type: string; foType?: number | null; organizationId?: string | null; userId?: string | null;
  username?: string | null; channel?: string | null; sourceIp?: string | null; sessionId?: string | null; detail?: string | null;
}

export interface PortalMe {
  username: string; organization: string; mustChangePassword: boolean;
  cutover?: { state: CutoverState; triggeredAt: string; completedAt?: string | null } | null;
}
export interface PortalFile { name: string; isDir: boolean; size: number; modified: string }
