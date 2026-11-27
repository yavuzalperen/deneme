"use client";
import { useParams } from "next/navigation";
import { Result, Spin, Typography } from "antd";
import { api } from "@/lib/api";
import { useLoad } from "@/components/useLoad";
import WorkflowEditor from "@/components/WorkflowEditor";
import type { WorkflowDefinition } from "@/lib/types";

export default function EditWorkflowPage() {
  const { id } = useParams<{ id: string }>();
  const { data, loading } = useLoad(async () => {
    const [list, actions] = await Promise.all([api.get<WorkflowDefinition[]>("/api/workflows"), api.get<string[]>("/api/workflow-actions")]);
    return { def: list.find((w) => w.id === id), actions };
  }, [id]);
  if (loading || !data) return <Spin />;
  if (!data.def) return <Result status="404" title="Workflow bulunamadı" />;
  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Workflow düzenle: {data.def.name}</Typography.Title>
      <WorkflowEditor initial={data.def} actions={data.actions} />
    </>
  );
}
