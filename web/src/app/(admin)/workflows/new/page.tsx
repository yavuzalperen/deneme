"use client";
import { Spin, Typography } from "antd";
import { api } from "@/lib/api";
import { useLoad } from "@/components/useLoad";
import WorkflowEditor from "@/components/WorkflowEditor";

export default function NewWorkflowPage() {
  const { data: actions } = useLoad(() => api.get<string[]>("/api/workflow-actions"));
  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Yeni workflow</Typography.Title>
      {actions ? <WorkflowEditor actions={actions} /> : <Spin />}
    </>
  );
}
