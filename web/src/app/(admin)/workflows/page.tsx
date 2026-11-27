"use client";
import { Suspense, useState } from "react";
import Link from "next/link";
import { useSearchParams } from "next/navigation";
import { Button, Card, Flex, Input, Space, Table, Tag, Typography } from "antd";
import { PlusOutlined } from "@ant-design/icons";
import { api } from "@/lib/api";
import { useLoad } from "@/components/useLoad";
import { useSession } from "@/components/AdminShell";
import type { WorkflowDefinition } from "@/lib/types";

function Workflows() {
  const { orgCode, can } = useSession();
  const [q, setQ] = useState(useSearchParams().get("q") ?? "");
  const { data: all, loading } = useLoad(() => api.get<WorkflowDefinition[]>("/api/workflows"));
  const data = q ? all?.filter((w) => `${w.name} ${orgCode(w.organizationId)} ${w.triggerFolder} ${w.filePattern}`.toLowerCase().includes(q.toLowerCase())) : all;
  return (
    <>
      <Flex justify="space-between" align="center">
        <Typography.Title level={3} style={{ marginTop: 0 }}>Workflow tanımları</Typography.Title>
        {can("Admin") && <Link href="/workflows/new"><Button type="primary" icon={<PlusOutlined />}>Yeni workflow</Button></Link>}
      </Flex>
      <Card>
        <Input.Search placeholder="Ad, kurum, klasör veya desen ara" allowClear value={q} onChange={(e) => setQ(e.target.value)} style={{ width: 340, marginBottom: 12 }} />
        <Table<WorkflowDefinition> rowKey="id" size="small" loading={loading} dataSource={data ?? []} pagination={{ pageSize: 50, hideOnSinglePage: true }}
          columns={[
            { title: "Ad", dataIndex: "name", render: (v, w) => <Link href={`/workflows/${w.id}`}>{v}</Link>, sorter: (a, b) => a.name.localeCompare(b.name) },
            { title: "Kurum", render: (_, w) => orgCode(w.organizationId), filters: [...new Set((data ?? []).map((w) => w.organizationId))].map((id) => ({ text: orgCode(id), value: id })), onFilter: (v, w) => w.organizationId === v },
            { title: "Tetik", render: (_, w) => <span className="mono">{w.triggerFolder}/{w.filePattern}</span> },
            { title: "Adımlar", render: (_, w) => <Space size={2} wrap>{w.steps.map((s) => <Tag key={s.id}>{s.order}. {s.action}</Tag>)}</Space> },
            { title: "Sürüm", dataIndex: "version", width: 70 },
            { title: "Durum", dataIndex: "enabled", width: 90, render: (v) => v ? <Tag color="green">Etkin</Tag> : <Tag>Pasif</Tag> },
            { title: "", width: 100, render: (_, w) => <Link href={`/runs?definition=${w.id}`}>çalışmalar</Link> },
          ]} />
      </Card>
    </>
  );
}

export default function WorkflowsPage() { return <Suspense><Workflows /></Suspense>; }
