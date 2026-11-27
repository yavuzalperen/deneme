"use client";
import { useState } from "react";
import { App, Button, Card, Flex, Form, Input, Modal, Radio, Select, Space, Table, Tag, Typography } from "antd";
import { api, qs } from "@/lib/api";
import { fmtTime, isLocked } from "@/lib/format";
import { useLoad } from "@/components/useLoad";
import { useSession } from "@/components/AdminShell";
import StatusTag from "@/components/StatusTag";
import OrgSelect from "@/components/OrgSelect";
import type { User } from "@/lib/types";

type Dialog = { kind: "temp" | "key" | "approve" | "legacy"; user: User } | null;

export default function UsersPage() {
  const { orgCode, can } = useSession();
  const { message, modal } = App.useApp();
  const [org, setOrg] = useState<string | undefined>();
  const [q, setQ] = useState("");
  const { data, loading, reload } = useLoad(() => api.get<User[]>(`/api/users${qs({ org, q })}`), [org, q]);
  const [dialog, setDialog] = useState<Dialog>(null);
  const [dform] = Form.useForm();
  const [cform] = Form.useForm();

  const run = async (fn: () => Promise<unknown>, ok: string) => {
    try { await fn(); message.success(ok); setDialog(null); dform.resetFields(); await reload(); return true; }
    catch (e) { message.error((e as Error).message); return false; }
  };

  const submitDialog = async () => {
    if (!dialog) return;
    const v = await dform.validateFields();
    const id = dialog.user.id;
    if (dialog.kind === "temp")
      await run(async () => {
        const r = await api.post<{ sentVia: string; expiresAt: string }>(`/api/users/${id}/temporary-password`, { channel: v.channel });
        modal.info({ title: "Geçici parola gönderildi", content: `Kanal: ${r.sentVia} · geçerlilik: ${fmtTime(r.expiresAt)}. Parola bu ekranda gösterilmez.` });
      }, "Geçici parola iletildi");
    if (dialog.kind === "key") await run(() => api.post(`/api/users/${id}/keys`, { publicKey: v.publicKey }), "Anahtar eklendi");
    if (dialog.kind === "approve") await run(() => api.post(`/api/users/${id}/approve-activation`, { fingerprint: v.fingerprint }), "Servis hesabı aktive edildi");
    if (dialog.kind === "legacy") await run(() => api.post(`/api/users/${id}/legacy-identities`, { legacyUsername: v.legacyUsername }), "Eski kimlik eşlendi");
  };

  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Kullanıcılar ve servis hesapları</Typography.Title>
      <Card>
        <Flex gap={12} wrap style={{ marginBottom: 12 }}>
          <OrgSelect allowClear placeholder="Kurum (tümü)" style={{ width: 280 }} value={org} onChange={setOrg} />
          <Input.Search placeholder="Kullanıcı adı ara" allowClear onSearch={setQ} style={{ width: 260 }} />
        </Flex>
        {!org && !q && (data?.length ?? 0) >= 500 && <Typography.Paragraph type="secondary">İlk 500 kayıt gösteriliyor; kurum seçin veya arayın.</Typography.Paragraph>}
        <Table<User> rowKey="id" size="small" loading={loading} dataSource={data ?? []} scroll={{ x: 1200 }} pagination={{ pageSize: 50, hideOnSinglePage: true }}
          columns={[
            { title: "Kullanıcı", render: (_, u) => <><b>{u.username}</b><br /><Typography.Text type="secondary">{orgCode(u.organizationId)} · {u.kind}</Typography.Text></> },
            {
              title: "Durum", render: (_, u) => <Space size={4} wrap>
                <StatusTag value={u.status} />
                {u.mustChangePassword && <Tag color="gold">parola değişimi</Tag>}
                {isLocked(u.lockoutUntil) && <Tag color="red">kilitli</Tag>}
              </Space>,
            },
            { title: "İlk giriş", render: (_, u) => u.firstLoginAt ? <>{fmtTime(u.firstLoginAt)}<br /><Typography.Text type="secondary">{u.firstLoginChannel}</Typography.Text></> : "—" },
            { title: "Eski kimlik", render: (_, u) => u.legacyIdentities.map((l) => <div key={l}>{l}</div>) },
            { title: "SSH anahtarları", render: (_, u) => u.keys.map((k) => <div key={k.id} className="mono">{k.algorithm} {k.fingerprint}</div>) },
            {
              title: "İşlem", width: 330, render: (_, u) => can("Admin") || can("Approver") ? (
                <Space size={4} wrap>
                  {can("Admin") && u.kind === "Human" && <Button size="small" onClick={() => setDialog({ kind: "temp", user: u })}>Geçici parola</Button>}
                  {can("Admin") && <Button size="small" onClick={() => setDialog({ kind: "key", user: u })}>Anahtar ekle</Button>}
                  {can("Approver") && u.kind === "Service" && u.status === "PendingActivation" &&
                    <Button size="small" type="primary" onClick={() => setDialog({ kind: "approve", user: u })}>Aktivasyonu onayla</Button>}
                  {can("Admin") && <Button size="small" onClick={() => setDialog({ kind: "legacy", user: u })}>Eski kimlik eşle</Button>}
                  {can("Admin") && isLocked(u.lockoutUntil) && <Button size="small" onClick={() => run(() => api.post(`/api/users/${u.id}/unlock`), "Kilit açıldı")}>Kilidi aç</Button>}
                </Space>
              ) : null,
            },
          ]} />
      </Card>

      {can("Admin") && (
        <Card title="Yeni kullanıcı / servis hesabı" style={{ marginTop: 16 }}>
          <Form form={cform} layout="inline" initialValues={{ kind: "Human", organizationId: org }} onFinish={async (v) => {
            if (await run(() => api.post("/api/users", v), "Kullanıcı oluşturuldu (PendingActivation)")) { cform.resetFields(); setOrg(v.organizationId); }
          }}>
            <Form.Item name="organizationId" label="Kurum" rules={[{ required: true }]}><OrgSelect /></Form.Item>
            <Form.Item name="username" label="Kullanıcı adı" rules={[{ required: true }]}><Input /></Form.Item>
            <Form.Item name="kind" label="Tür"><Radio.Group options={[{ value: "Human", label: "İnsan" }, { value: "Service", label: "Servis" }]} /></Form.Item>
            <Form.Item name="email" label="E-posta" rules={[{ type: "email" }]}><Input /></Form.Item>
            <Form.Item name="phone" label="Telefon"><Input /></Form.Item>
            <Form.Item><Button type="primary" htmlType="submit">Oluştur</Button></Form.Item>
          </Form>
          <Typography.Paragraph type="secondary" style={{ marginTop: 12, marginBottom: 0 }}>
            İnsan kullanıcılar e-posta/SMS ile süreli, tek kullanımlık geçici parola alır ve ilk girişte parolasını değiştirir.
            Servis hesapları parolasızdır: açık anahtar kaydedilir, hesabı oluşturandan farklı bir onaylayıcı parmak izini teyit ederek aktive eder.
          </Typography.Paragraph>
        </Card>
      )}

      <Modal open={!!dialog} onCancel={() => { setDialog(null); dform.resetFields(); }} onOk={submitDialog} okText="Kaydet" cancelText="Vazgeç" destroyOnHidden
        title={dialog && { temp: "Geçici parola gönder", key: "SSH açık anahtarı ekle", approve: "Servis hesabı aktivasyonu (dört göz)", legacy: "Eski sistem kimliği eşle" }[dialog.kind] + ` — ${dialog?.user.username}`}>
        <Form form={dform} layout="vertical" initialValues={{ channel: "email" }}>
          {dialog?.kind === "temp" && (
            <Form.Item name="channel" label="Kanal">
              <Radio.Group options={[{ value: "email", label: `E-posta (${dialog.user.email ?? "yok"})`, disabled: !dialog.user.email }, { value: "sms", label: `SMS (${dialog.user.phone ?? "yok"})`, disabled: !dialog.user.phone }]} />
            </Form.Item>
          )}
          {dialog?.kind === "key" && (
            <Form.Item name="publicKey" label="authorized_keys satırı" rules={[{ required: true }]} extra="ECDSA (nistp256/384/521) veya RSA ≥ 2048 (öneri 3072). ed25519 bu sürümde desteklenmez.">
              <Input.TextArea rows={4} className="mono" placeholder="ecdsa-sha2-nistp384 AAAA... yorum" />
            </Form.Item>
          )}
          {dialog?.kind === "approve" && (
            <Form.Item name="fingerprint" label="Bant dışı teyit edilen parmak izi" rules={[{ required: true }]}>
              <Select options={dialog.user.keys.map((k) => ({ value: k.fingerprint, label: `${k.algorithm} ${k.fingerprint}` }))} />
            </Form.Item>
          )}
          {dialog?.kind === "legacy" && (
            <Form.Item name="legacyUsername" label="Eski SFTP kullanıcı adı" rules={[{ required: true }]}><Input /></Form.Item>
          )}
        </Form>
      </Modal>
    </>
  );
}
