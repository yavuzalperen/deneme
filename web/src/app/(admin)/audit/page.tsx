"use client";
import { useState } from "react";
import { Card, Flex, Input, Select, Table, Tag, Typography } from "antd";
import { api, qs } from "@/lib/api";
import { fmtTime } from "@/lib/format";
import { useLoad } from "@/components/useLoad";
import type { AuditEvent } from "@/lib/types";

const TYPES = ["LoginSuccess", "LoginFailure", "AccountLocked", "Upload", "Download", "UploadIncomplete", "AccessDenied", "Delete", "Rename", "MkDir",
  "CutoverTriggered", "CutoverCompleted", "CutoverAttemptFailed", "CutoverStalled", "HostKeyMismatch", "WorkflowStep", "PasswordChanged",
  "TempPasswordIssued", "ServiceAccountActivated", "AdminChange"];

export default function AuditPage() {
  const [type, setType] = useState<string | undefined>();
  const [user, setUser] = useState<string>("");
  const { data, loading } = useLoad(() => api.get<AuditEvent[]>(`/api/audit${qs({ type, user, take: 1000 })}`), [type, user]);
  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Audit</Typography.Title>
      <Card>
        <Typography.Paragraph type="secondary">Aynı olaylar SIEM için RFC 5424 syslog / JSON satırları olarak da yazılır (foType: 3 = upload, 1 = download).</Typography.Paragraph>
        <Flex gap={12} style={{ marginBottom: 12 }} wrap>
          <Select allowClear placeholder="Olay türü" style={{ width: 240 }} value={type} onChange={setType} options={TYPES.map((t) => ({ value: t }))} showSearch />
          <Input.Search placeholder="Kullanıcı" allowClear onSearch={setUser} style={{ width: 220 }} />
        </Flex>
        <Table<AuditEvent> rowKey="id" size="small" loading={loading} dataSource={data ?? []} scroll={{ x: 1100 }} pagination={{ pageSize: 50 }}
          columns={[
            { title: "Zaman", dataIndex: "time", render: (v) => fmtTime(v), width: 160 },
            { title: "Tür", render: (_, a) => <>{a.type} {a.foType != null && <Tag>foType {a.foType}</Tag>}</>, width: 220 },
            { title: "Kullanıcı", dataIndex: "username" },
            { title: "Kanal", dataIndex: "channel", width: 90 },
            { title: "IP", dataIndex: "sourceIp", width: 110 },
            { title: "Ayrıntı", dataIndex: "detail", render: (v) => <span className="mono">{v}</span> },
          ]} />
      </Card>
    </>
  );
}
