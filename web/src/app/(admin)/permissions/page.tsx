"use client";
import { useEffect, useState } from "react";
import { App, Button, Card, Checkbox, Flex, Form, Input, Popconfirm, Select, Table, Tag, Typography } from "antd";
import { api } from "@/lib/api";
import { useLoad } from "@/components/useLoad";
import { useSession } from "@/components/AdminShell";
import OrgSelect from "@/components/OrgSelect";
import type { FolderPermission, User } from "@/lib/types";

const FLAGS = ["List", "Read", "Write", "Delete", "Rename", "MkDir"];

export default function PermissionsPage() {
  const { orgs, can } = useSession();
  const { message } = App.useApp();
  const [org, setOrg] = useState<string | undefined>();
  useEffect(() => { if (!org && orgs.length) setOrg(orgs[0].id); }, [orgs, org]);
  const { data, loading, reload } = useLoad(async () => org
    ? Promise.all([api.get<FolderPermission[]>(`/api/permissions?org=${org}`), api.get<User[]>(`/api/users?org=${org}`)])
    : [[], []] as [FolderPermission[], User[]], [org]);
  const [perms, users] = data ?? [[], []];
  const [form] = Form.useForm();

  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Klasör ve işlem yetkileri</Typography.Title>
      <Card>
        <Flex gap={12} style={{ marginBottom: 12 }}>
          <OrgSelect style={{ width: 280 }} value={org} onChange={setOrg} />
        </Flex>
        <Table<FolderPermission> rowKey="id" size="small" loading={loading} dataSource={perms} pagination={false}
          columns={[
            { title: "Yol", dataIndex: "path", render: (v) => <span className="mono">{v}</span> },
            { title: "Kapsam", render: (_, p) => p.userId ? users.find((u) => u.id === p.userId)?.username ?? p.userId : <i>kurumun tüm kullanıcıları</i> },
            { title: "İzinler", dataIndex: "perms", render: (v: string) => v.split(",").map((x) => <Tag key={x}>{x.trim()}</Tag>) },
            {
              title: "", width: 80, render: (_, p) => can("Admin") && (
                <Popconfirm title="Yetki silinsin mi?" onConfirm={async () => { await api.del(`/api/permissions/${p.id}`); await reload(); }}>
                  <Button size="small" danger>Sil</Button>
                </Popconfirm>
              ),
            },
          ]} />
      </Card>
      {can("Admin") && org && (
        <Card title="Yetki ekle / güncelle" style={{ marginTop: 16 }}>
          <Form form={form} layout="inline" initialValues={{ path: "/", perms: ["List"] }} onFinish={async (v) => {
            try {
              await api.post("/api/permissions", { organizationId: org, userId: v.userId ?? null, path: v.path, perms: v.perms });
              message.success("Yetki kaydedildi"); await reload();
            } catch (e) { message.error((e as Error).message); }
          }}>
            <Form.Item name="path" label="Yol" rules={[{ required: true }]}><Input className="mono" /></Form.Item>
            <Form.Item name="userId" label="Kullanıcı"><Select allowClear style={{ width: 220 }} placeholder="(kurumun tümü)" options={users.map((u) => ({ value: u.id, label: u.username }))} /></Form.Item>
            <Form.Item name="perms" label="İzinler"><Checkbox.Group options={FLAGS} /></Form.Item>
            <Form.Item><Button type="primary" htmlType="submit">Kaydet</Button></Form.Item>
          </Form>
          <Typography.Paragraph type="secondary" style={{ marginTop: 12, marginBottom: 0 }}>En uzun yol öneki geçerlidir; kullanıcıya özel kural, aynı yoldaki kurum kuralını geçersiz kılar.</Typography.Paragraph>
        </Card>
      )}
    </>
  );
}
