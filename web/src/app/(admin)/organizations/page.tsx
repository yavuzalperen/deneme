"use client";
import { useState } from "react";
import { App, Button, Card, Form, Input, Select, Table, Typography } from "antd";
import { api } from "@/lib/api";
import { fmtTime } from "@/lib/format";
import { useSession } from "@/components/AdminShell";
import type { CutoverMode, Organization } from "@/lib/types";

const modes: { value: CutoverMode; label: string }[] = [
  { value: "None", label: "None — geçiş yok" },
  { value: "PerUser", label: "PerUser — yalnızca giriş yapan kullanıcı" },
  { value: "PerOrganization", label: "PerOrganization — kurumun tüm hesapları" },
];

export default function OrganizationsPage() {
  const { orgs, reloadOrgs, can } = useSession();
  const { message } = App.useApp();
  const [form] = Form.useForm();
  const [q, setQ] = useState("");
  const shown = q ? orgs.filter((o) => (o.code + " " + o.name).toLowerCase().includes(q.toLowerCase())) : orgs;

  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Kurumlar</Typography.Title>
      <Card>
        <Input.Search placeholder="Kod veya ad ara" allowClear value={q} onChange={(e) => setQ(e.target.value)} style={{ width: 280, marginBottom: 12 }} />
        <Table<Organization> rowKey="id" size="small" dataSource={shown} pagination={{ pageSize: 50, hideOnSinglePage: true }}
          columns={[
            { title: "Kod", dataIndex: "code", sorter: (a, b) => a.code.localeCompare(b.code) },
            { title: "Ad", dataIndex: "name" },
            { title: "Kök klasör", dataIndex: "rootFolder", render: (v) => <span className="mono">{v}</span> },
            {
              title: "Geçiş kapsamı", dataIndex: "cutoverMode", width: 320,
              render: (v: CutoverMode, o) => (
                <Select value={v} options={modes} style={{ width: "100%" }} disabled={!can("SecurityAdmin")}
                  onChange={async (mode) => {
                    try { await api.put(`/api/organizations/${o.id}`, { cutoverMode: mode }); message.success("Geçiş kapsamı güncellendi"); await reloadOrgs(); }
                    catch (e) { message.error((e as Error).message); }
                  }} />
              ),
            },
            { title: "Eski ID", dataIndex: "legacyId" },
            { title: "Oluşturma", dataIndex: "createdAt", render: (v) => fmtTime(v) },
          ]} />
      </Card>
      {can("Admin") && (
        <Card title="Yeni kurum" style={{ marginTop: 16 }}>
          <Form form={form} layout="inline" initialValues={{ cutoverMode: "PerUser" }} onFinish={async (v) => {
            try { await api.post("/api/organizations", v); message.success("Kurum oluşturuldu"); form.resetFields(); await reloadOrgs(); setQ(v.code); }
            catch (e) { message.error((e as Error).message); }
          }}>
            <Form.Item name="code" label="Kod" rules={[{ required: true }]}><Input /></Form.Item>
            <Form.Item name="name" label="Ad" rules={[{ required: true }]}><Input /></Form.Item>
            <Form.Item name="rootFolder" label="Kök klasör" rules={[{ required: true, pattern: /^[a-z0-9._-]+$/, message: "küçük harf, rakam, . _ -" }]}><Input /></Form.Item>
            <Form.Item name="cutoverMode" label="Geçiş kapsamı"><Select options={modes} style={{ width: 300 }} /></Form.Item>
            <Form.Item><Button type="primary" htmlType="submit">Oluştur</Button></Form.Item>
          </Form>
        </Card>
      )}
    </>
  );
}
