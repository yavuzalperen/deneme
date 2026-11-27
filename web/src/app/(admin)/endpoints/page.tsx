"use client";
import { useState } from "react";
import { App, Button, Card, Form, Input, InputNumber, Modal, Select, Space, Switch, Table, Tag, Typography } from "antd";
import { api } from "@/lib/api";
import { useLoad } from "@/components/useLoad";
import { useSession } from "@/components/AdminShell";
import OrgSelect from "@/components/OrgSelect";
import type { OutboundResult, PartnerEndpoint } from "@/lib/types";

type Dialog = { kind: "push" | "pull"; ep: PartnerEndpoint } | null;

export default function EndpointsPage() {
  const { orgs, orgCode, can } = useSession();
  const { message, modal } = App.useApp();
  const { data, loading, reload } = useLoad(() => api.get<PartnerEndpoint[]>("/api/endpoints"));
  const [dialog, setDialog] = useState<Dialog>(null);
  const [busy, setBusy] = useState(false);
  const [tform] = Form.useForm();
  const [cform] = Form.useForm();
  const operate = can("Admin") || can("Operator");

  const scan = async (ep: PartnerEndpoint) => {
    try {
      const r = await api.post<{ observed: string; pinned?: string | null }>(`/api/endpoints/${ep.id}/scan-hostkey`);
      modal.confirm({
        title: "Host key sabitlensin mi?", okText: "Sabitle", cancelText: "Vazgeç", width: 560,
        content: <>
          <p>Gözlenen: <span className="mono"><b>{r.observed}</b></span></p>
          <p>Mevcut pin: <span className="mono">{r.pinned ?? "—"}</span></p>
          <p>Parmak izini partnerle <b>bant dışı</b> doğrulamadan sabitlemeyin.</p>
        </>,
        onOk: async () => { await api.put(`/api/endpoints/${ep.id}/pin`, { hostKeySha256: r.observed }); message.success("Pin kaydedildi"); await reload(); },
      });
    } catch (e) { message.error((e as Error).message); }
  };

  const transfer = async () => {
    if (!dialog) return;
    const v = await tform.validateFields();
    setBusy(true);
    try {
      const r = dialog.kind === "push"
        ? await api.post<OutboundResult>(`/api/endpoints/${dialog.ep.id}/push`, { localPath: v.path, remoteName: v.remoteName || null })
        : await api.post<OutboundResult>(`/api/endpoints/${dialog.ep.id}/pull`, { remoteName: v.remoteName, localFolder: v.path });
      if (r.success) message.success(`Tamamlandı · SHA-256 ${r.sha256}`);
      else modal.error({ title: `Başarısız: ${r.result}`, content: r.error });
      setDialog(null); tform.resetFields();
    } catch (e) { message.error((e as Error).message); }
    finally { setBusy(false); }
  };

  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Partner SFTP uç noktaları (banka → partner)</Typography.Title>
      <Card>
        <Table<PartnerEndpoint> rowKey="id" size="small" loading={loading} dataSource={data ?? []} scroll={{ x: 1000 }} pagination={false}
          columns={[
            { title: "Ad", render: (_, e) => <>{e.name}<br /><Typography.Text type="secondary">{orgCode(e.organizationId)}</Typography.Text></> },
            { title: "Adres", render: (_, e) => <><span className="mono">{e.username}@{e.host}:{e.port}</span><br /><span className="mono">{e.remoteDirectory}</span></> },
            { title: "Kimlik", render: (_, e) => <Space size={2}>{e.hasPassword && <Tag>parola</Tag>}{e.privateKeyPath && <Tag>anahtar</Tag>}</Space> },
            { title: "Sabitlenmiş host key", dataIndex: "hostKeySha256", render: (v) => v ? <span className="mono">{v}</span> : <Tag color="red">yok — bağlantı kurulmaz</Tag> },
            { title: "Geri okuma", dataIndex: "verifyByReadBack", render: (v) => v ? "evet" : "hayır", width: 90 },
            {
              title: "", width: 260, render: (_, e) => <Space size={4} wrap>
                {can("Admin") && <Button size="small" onClick={() => scan(e)}>Host key tara</Button>}
                {operate && <Button size="small" onClick={() => setDialog({ kind: "push", ep: e })}>Gönder</Button>}
                {operate && <Button size="small" onClick={() => setDialog({ kind: "pull", ep: e })}>Al</Button>}
              </Space>,
            },
          ]} />
      </Card>
      {can("Admin") && (
        <Card title="Yeni uç nokta" style={{ marginTop: 16 }}>
          <Form form={cform} layout="vertical" initialValues={{ port: 22, remoteDirectory: "/", verifyByReadBack: true, organizationId: orgs[0]?.id }} onFinish={async (v) => {
            try { await api.post("/api/endpoints", v); message.success("Uç nokta eklendi"); cform.resetFields(); await reload(); }
            catch (e) { message.error((e as Error).message); }
          }}>
            <Space wrap align="start">
              <Form.Item name="organizationId" label="Kurum" rules={[{ required: true }]}><OrgSelect /></Form.Item>
              <Form.Item name="name" label="Ad" rules={[{ required: true }]}><Input /></Form.Item>
              <Form.Item name="host" label="Host" rules={[{ required: true }]}><Input /></Form.Item>
              <Form.Item name="port" label="Port"><InputNumber min={1} max={65535} /></Form.Item>
              <Form.Item name="username" label="Kullanıcı" rules={[{ required: true }]}><Input /></Form.Item>
              <Form.Item name="password" label="Parola"><Input.Password autoComplete="new-password" /></Form.Item>
              <Form.Item name="privateKeyPath" label="Özel anahtar yolu"><Input /></Form.Item>
              <Form.Item name="hostKeySha256" label="Host key (SHA256:…)"><Input className="mono" style={{ width: 340 }} /></Form.Item>
              <Form.Item name="remoteDirectory" label="Uzak klasör"><Input className="mono" /></Form.Item>
              <Form.Item name="verifyByReadBack" label="Geri okuyarak doğrula" valuePropName="checked"><Switch /></Form.Item>
            </Space>
            <Button type="primary" htmlType="submit">Ekle</Button>
          </Form>
        </Card>
      )}
      <Modal open={!!dialog} confirmLoading={busy} onOk={transfer} onCancel={() => setDialog(null)} okText={dialog?.kind === "push" ? "Gönder" : "Al"} cancelText="Vazgeç" destroyOnHidden
        title={dialog?.kind === "push" ? `Partnere gönder — ${dialog?.ep.name}` : `Partnerden al — ${dialog?.ep.name}`}>
        <Form form={tform} layout="vertical" initialValues={{ path: dialog?.kind === "push" ? "/outbox/" : "/inbox" }}>
          <Form.Item name="path" label={dialog?.kind === "push" ? "Yerel dosya (kurum köküne göre)" : "Yerel hedef klasör"} rules={[{ required: true }]}><Input className="mono" /></Form.Item>
          <Form.Item name="remoteName" label="Uzak dosya adı" rules={[{ required: dialog?.kind === "pull" }]} extra={dialog?.kind === "push" ? "Boşsa yerel dosya adı kullanılır." : undefined}><Input className="mono" /></Form.Item>
        </Form>
      </Modal>
    </>
  );
}
