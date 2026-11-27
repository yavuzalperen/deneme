import { Tag } from "antd";

const colors: Record<string, string> = {
  Success: "green", Completed: "green", Succeeded: "green", Active: "green", AlreadyDelivered: "cyan", clean: "green",
  InProgress: "blue", Pending: "gold", Running: "blue", Triggered: "gold", ClosureRequested: "orange", PendingActivation: "gold",
  Incomplete: "orange", Blocked: "orange", Skipped: "default", Disabled: "default",
  Failed: "red", HostKeyMismatch: "red", Denied: "red", Locked: "red",
};

export default function StatusTag({ value }: { value?: string | null }) {
  if (!value) return null;
  return <Tag color={colors[value] ?? "default"}>{value}</Tag>;
}
