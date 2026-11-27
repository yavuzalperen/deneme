"use client";
import { App, Alert, Button, Card, Table, Typography } from "antd";
import { api } from "@/lib/api";
import { fmtTime } from "@/lib/format";
import { useLoad } from "@/components/useLoad";
import { useSession } from "@/components/AdminShell";
import StatusTag from "@/components/StatusTag";
import type { CutoverRecord } from "@/lib/types";

const subjects = (c: CutoverRecord) => (JSON.parse(c.subjectsJson || "[]") as { legacyUsername: string; kind: string }[]);

export default function CutoversPage() {
  const { orgCode, can } = useSession();
  const { message } = App.useApp();
  const { data, loading, reload } = useLoad(() => api.get<CutoverRecord[]>("/api/cutovers"));
  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Eski SFTP erişimini kapatma (geçiş)</Typography.Title>
      <Alert type="info" showIcon style={{ marginBottom: 16 }} title="Kayıt ilk başarılı kimlik doğrulamada oluşur. Eski sistem yeni bağlantıları engellediğini ve açık oturumları sonlandırdığını doğrulayana kadar yeni sistemde dosya erişimi açılmaz." />
      <Card extra={<Button onClick={reload}>Yenile</Button>}>
        <Table<CutoverRecord> rowKey="id" size="small" loading={loading} dataSource={data ?? []} scroll={{ x: 1300 }} pagination={{ pageSize: 50, hideOnSinglePage: true }}
          columns={[
            { title: "Kapsam", render: (_, c) => <>{c.scopeType === "org" ? "kurum" : "kullanıcı"}<br /><Typography.Text type="secondary">{orgCode(c.organizationId)}</Typography.Text></> },
            { title: "Tetikleyen", render: (_, c) => <>{c.triggerUsername}<br /><Typography.Text type="secondary">{c.channel} · {c.sourceIp}</Typography.Text></> },
            { title: "Tetik", dataIndex: "triggeredAt", render: (v) => fmtTime(v), width: 160 },
            { title: "Durum", dataIndex: "state", render: (v) => <StatusTag value={v} />, filters: ["Triggered", "ClosureRequested", "Completed", "Failed"].map((v) => ({ text: v, value: v })), onFilter: (v, c) => c.state === v },
            { title: "Deneme", dataIndex: "attempts", width: 80 },
            { title: "Tamamlanma", dataIndex: "completedAt", render: (v) => fmtTime(v), width: 160 },
            { title: "Eski kimlikler", render: (_, c) => subjects(c).map((s) => <div key={s.legacyUsername}>{s.legacyUsername} <Typography.Text type="secondary">({s.kind})</Typography.Text></div>) },
            { title: "Closure ID", dataIndex: "closureId", render: (v) => <span className="mono">{v}</span>, width: 160 },
            { title: "Son hata", dataIndex: "lastError", render: (v) => <Typography.Text type="secondary">{v}</Typography.Text> },
            {
              title: "", width: 130, render: (_, c) => c.state === "Failed" && can("SecurityAdmin") && (
                <Button size="small" onClick={async () => {
                  try { await api.post(`/api/cutovers/${c.id}/retry`); message.success("Yeni closureId ile yeniden tetiklendi"); await reload(); }
                  catch (e) { message.error((e as Error).message); }
                }}>Yeniden tetikle</Button>
              ),
            },
          ]} />
      </Card>
    </>
  );
}
