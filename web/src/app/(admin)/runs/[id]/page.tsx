"use client";
import { useParams } from "next/navigation";
import { App, Button, Card, Descriptions, Result, Spin, Steps, Table, Typography } from "antd";
import { api } from "@/lib/api";
import { fmtTime } from "@/lib/format";
import { useLoad } from "@/components/useLoad";
import { useSession } from "@/components/AdminShell";
import StatusTag from "@/components/StatusTag";
import type { Delivery, StepState, WorkflowRun } from "@/lib/types";

const stepStatus = (s: StepState): "wait" | "process" | "finish" | "error" =>
  s === "Succeeded" || s === "AlreadyDelivered" || s === "Skipped" ? "finish" : s === "Running" ? "process" : s === "Pending" ? "wait" : "error";

export default function RunDetailPage() {
  const { id } = useParams<{ id: string }>();
  const { orgCode, can } = useSession();
  const { message } = App.useApp();
  const { data, loading, reload } = useLoad(() => api.get<{ run: WorkflowRun; deliveries: Delivery[] }>(`/api/workflow-runs/${id}`), [id]);
  if (loading && !data) return <Spin />;
  if (!data) return <Result status="404" title="Çalışma bulunamadı" />;
  const { run, deliveries } = data;
  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Çalışma ayrıntısı</Typography.Title>
      <Card extra={(can("Admin") || can("Operator")) && <Button onClick={async () => {
        try { await api.post(`/api/workflow-runs/${run.id}/retry`); message.success("Yeniden çalıştırıldı"); setTimeout(reload, 1500); } catch (e) { message.error((e as Error).message); }
      }}>Yeniden çalıştır</Button>}>
        <Descriptions size="small" column={{ xs: 1, md: 2 }} items={[
          { label: "Dosya", children: <span className="mono">{run.sourcePath}</span> },
          { label: "Durum", children: <StatusTag value={run.state} /> },
          { label: "Kurum", children: orgCode(run.organizationId) },
          { label: "Tanım sürümü", children: run.definitionVersion },
          { label: "Kaynak SHA-256", children: <span className="mono">{run.sourceSha256}</span> },
          { label: "Geçerli dosya", children: <span className="mono">{run.currentPath ?? "—"}</span> },
          { label: "Oluşturma", children: fmtTime(run.createdAt) },
          { label: "Deneme", children: run.attempts },
        ]} />
      </Card>
      <Card title="Adımlar" style={{ marginTop: 16 }}>
        <Steps orientation="vertical" items={run.stepRuns.map((s) => ({
          status: stepStatus(s.state),
          title: <>{s.order}. {s.action} <StatusTag value={s.state} /></>,
          content: <>
            <div>{s.message}</div>
            {s.inputPath && <div className="mono">girdi: {s.inputPath}</div>}
            {s.outputPath && <div className="mono">çıktı: {s.outputPath}</div>}
            {s.sha256 && <div className="mono">sha256: {s.sha256}</div>}
            {s.startedAt && <Typography.Text type="secondary">{fmtTime(s.startedAt)} → {fmtTime(s.endedAt)}</Typography.Text>}
          </>,
        }))} />
      </Card>
      <Card title="Teslimat defteri" style={{ marginTop: 16 }}>
        <Table<Delivery> rowKey="id" size="small" dataSource={deliveries} pagination={false} columns={[
          { title: "Adım", dataIndex: "stepOrder", width: 70 },
          { title: "Hedef", dataIndex: "targetPath", render: (v) => <span className="mono">{v}</span> },
          { title: "SHA-256", dataIndex: "sha256", render: (v) => <span className="mono">{v}</span> },
          { title: "Zaman", dataIndex: "deliveredAt", render: (v) => fmtTime(v) },
        ]} />
        <Typography.Paragraph type="secondary" style={{ marginTop: 8, marginBottom: 0 }}>(çalışma, adım) çifti benzersizdir; yeniden çalıştırma ikinci teslimat üretmez.</Typography.Paragraph>
      </Card>
    </>
  );
}
