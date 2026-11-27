"use client";
import { Suspense } from "react";
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { App, Button, Card, Flex, Select, Table, Typography } from "antd";
import { api, qs } from "@/lib/api";
import { fmtTime } from "@/lib/format";
import { useLoad } from "@/components/useLoad";
import { useSession } from "@/components/AdminShell";
import StatusTag from "@/components/StatusTag";
import { useState } from "react";
import type { RunState, WorkflowRun } from "@/lib/types";

function Runs() {
  const definition = useSearchParams().get("definition") ?? undefined;
  const { can } = useSession();
  const { message } = App.useApp();
  const [state, setState] = useState<RunState | undefined>();
  const { data, loading, reload } = useLoad(() => api.get<WorkflowRun[]>(`/api/workflow-runs${qs({ definition, state, take: 500 })}`), [definition, state]);
  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Workflow çalışmaları</Typography.Title>
      <Card>
        <Flex gap={12} style={{ marginBottom: 12 }}>
          <Select allowClear placeholder="Durum" style={{ width: 180 }} value={state} onChange={setState}
            options={["Pending", "Running", "Completed", "Failed", "Blocked"].map((v) => ({ value: v }))} />
          <Button onClick={reload}>Yenile</Button>
          {definition && <Link href="/runs">Tüm tanımlar</Link>}
        </Flex>
        <Table<WorkflowRun> rowKey="id" size="small" loading={loading} dataSource={data ?? []} scroll={{ x: 1100 }} pagination={{ pageSize: 50, hideOnSinglePage: true }}
          columns={[
            { title: "Dosya", render: (_, r) => <Link href={`/runs/${r.id}`}><span className="mono">{r.sourcePath}</span></Link> },
            { title: "Durum", dataIndex: "state", width: 110, render: (v) => <StatusTag value={v} /> },
            { title: "Oluşturma", dataIndex: "createdAt", width: 160, render: (v) => fmtTime(v) },
            {
              title: "Adım sonuçları", render: (_, r) => r.stepRuns.map((s) => (
                <div key={s.id}>{s.order}. <b>{s.action}</b> <StatusTag value={s.state} /> <Typography.Text type="secondary">{s.message}</Typography.Text></div>
              )),
            },
            {
              title: "", width: 140, render: (_, r) => (can("Admin") || can("Operator")) && (
                <Button size="small" onClick={async () => {
                  try { await api.post(`/api/workflow-runs/${r.id}/retry`); message.success("Yeniden çalıştırıldı; tamamlanmış adımlar tekrarlanmaz"); setTimeout(reload, 1500); }
                  catch (e) { message.error((e as Error).message); }
                }}>Yeniden çalıştır</Button>
              ),
            },
          ]} />
      </Card>
    </>
  );
}

export default function RunsPage() { return <Suspense><Runs /></Suspense>; }
