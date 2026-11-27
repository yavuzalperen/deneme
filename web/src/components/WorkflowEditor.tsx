"use client";
import { useState } from "react";
import { useRouter } from "next/navigation";
import { App, Alert, Button, Card, Flex, Form, Input, List, Select, Switch, Tag, Typography } from "antd";
import { ArrowDownOutlined, ArrowUpOutlined, DeleteOutlined, PlusOutlined } from "@ant-design/icons";
import { api } from "@/lib/api";
import { useSession } from "./AdminShell";
import OrgSelect from "./OrgSelect";
import type { WorkflowDefinition } from "@/lib/types";

interface StepDraft { key: number; action: string; config: string }

const DEFAULTS: Record<string, string> = {
  SandboxScan: '{"timeoutSeconds":60,"quarantineFolder":"/quarantine"}',
  Copy: '{"targetFolder":"/archive/{yyyy}{MM}{dd}","onConflict":"fail"}',
  Move: '{"targetFolder":"/processing","onConflict":"fail"}',
  Delete: "{}",
  CreateFolder: '{"path":"/archive/{yyyy}/{MM}"}',
  Encrypt: '{"keyId":"default","deleteInput":true}',
  Decrypt: '{"deleteInput":true}',
  Compress: '{"deleteInput":true}',
  Extract: '{"targetFolder":"/extracted","maxEntries":1000}',
};

const HELP: Record<string, string> = {
  SandboxScan: "Tarama servisine akış halinde gönderir. Sonuç alınamazsa akış Blocked olur ve dosya teslim edilmez (fail-closed).",
  Copy: "Hedefe kopyalar ve hash'i doğrular. Kaynak yerinde kalır.",
  Move: "Hedefe kopyalar, hedef hash'i doğrulandıktan sonra kaynağı siler.",
  Delete: "Geçerli dosyayı (veya path) siler.",
  CreateFolder: "Klasörü idempotent oluşturur; {yyyy} {MM} {dd} {runId} şablonları.",
  Encrypt: "AES-256-GCM, .genc çıktısı. keyId sunucu anahtar deposundan.",
  Decrypt: "GENC1 dosyasını çözer; bütünlük etiketi doğrulanmazsa Failed.",
  Compress: "ZIP (Deflate).",
  Extract: "ZIP açar; zip-slip ve boyut sınırı denetimi.",
};

let seq = 1;

export default function WorkflowEditor({ initial, actions }: { initial?: WorkflowDefinition; actions: string[] }) {
  const router = useRouter();
  const { orgs } = useSession();
  const { message } = App.useApp();
  const [steps, setSteps] = useState<StepDraft[]>(() =>
    initial ? initial.steps.map((s) => ({ key: seq++, action: s.action, config: s.configJson }))
      : ["SandboxScan", "Copy", "Move"].map((a) => ({ key: seq++, action: a, config: DEFAULTS[a] })));
  const [busy, setBusy] = useState(false);

  const move = (i: number, d: number) => setSteps((s) => { const c = [...s]; [c[i], c[i + d]] = [c[i + d], c[i]]; return c; });
  const update = (i: number, patch: Partial<StepDraft>) => setSteps((s) => s.map((x, j) => j === i ? { ...x, ...patch } : x));
  const invalid = (cfg: string) => { try { JSON.parse(cfg || "{}"); return false; } catch { return true; } };

  const save = async (v: { name: string; organizationId: string; triggerFolder: string; filePattern: string; enabled: boolean }) => {
    if (steps.some((s) => invalid(s.config))) return message.error("Adım yapılandırması geçerli JSON olmalı");
    if (!steps.length) return message.error("En az bir adım gerekli");
    setBusy(true);
    try {
      const body = { ...v, steps: steps.map((s) => ({ action: s.action, config: JSON.parse(s.config || "{}") })) };
      if (initial) await api.put(`/api/workflows/${initial.id}`, body); else await api.post("/api/workflows", body);
      message.success("Workflow kaydedildi");
      router.push(`/workflows?q=${encodeURIComponent(v.name)}`);
    } catch (e) { message.error((e as Error).message); }
    finally { setBusy(false); }
  };

  return (
    <Form layout="vertical" onFinish={save} initialValues={initial ?? { triggerFolder: "/inbox", filePattern: "MUTABAKAT_*.csv", enabled: true, organizationId: orgs[0]?.id }}>
      <Card title="Tanım">
        <Flex gap={16} wrap>
          <Form.Item name="name" label="Ad" rules={[{ required: true }]} style={{ minWidth: 240 }}><Input /></Form.Item>
          <Form.Item name="organizationId" label="Kurum" rules={[{ required: true }]} style={{ minWidth: 200 }}><OrgSelect style={{ width: "100%" }} /></Form.Item>
          <Form.Item name="triggerFolder" label="Tetik klasörü" rules={[{ required: true }]}><Input className="mono" /></Form.Item>
          <Form.Item name="filePattern" label="Dosya deseni" rules={[{ required: true }]}><Input className="mono" /></Form.Item>
          <Form.Item name="enabled" label="Etkin" valuePropName="checked"><Switch /></Form.Item>
        </Flex>
        {initial && <Typography.Text type="secondary">Sürüm {initial.version}. Kaydedince sürüm artar; çalışmakta olan akışlar başladıkları sürümü kullanır.</Typography.Text>}
      </Card>
      <Card title="Adımlar (sırayla çalışır)" style={{ marginTop: 16 }}
        extra={<Button icon={<PlusOutlined />} onClick={() => setSteps((s) => [...s, { key: seq++, action: "Copy", config: DEFAULTS.Copy }])}>Adım ekle</Button>}>
        <List dataSource={steps} renderItem={(s, i) => (
          <List.Item key={s.key} style={{ display: "block" }}>
            <Flex gap={8} align="center" wrap>
              <Tag color="blue">{i + 1}</Tag>
              <Select value={s.action} style={{ width: 180 }} options={actions.map((a) => ({ value: a }))}
                onChange={(a) => update(i, { action: a, config: DEFAULTS[a] ?? "{}" })} />
              <Button size="small" icon={<ArrowUpOutlined />} disabled={i === 0} onClick={() => move(i, -1)} aria-label="Yukarı" />
              <Button size="small" icon={<ArrowDownOutlined />} disabled={i === steps.length - 1} onClick={() => move(i, 1)} aria-label="Aşağı" />
              <Button size="small" danger icon={<DeleteOutlined />} onClick={() => setSteps((x) => x.filter((_, j) => j !== i))} aria-label="Kaldır" />
              <Typography.Text type="secondary">{HELP[s.action]}</Typography.Text>
            </Flex>
            <Input.TextArea className="mono" style={{ marginTop: 8 }} autoSize={{ minRows: 1, maxRows: 6 }} value={s.config}
              status={invalid(s.config) ? "error" : undefined} onChange={(e) => update(i, { config: e.target.value })} />
          </List.Item>
        )} />
        {steps.some((s) => s.action === "Move") && steps.findIndex((s) => s.action === "Move") < steps.map((s) => s.action).lastIndexOf("Copy") && (
          <Alert type="warning" showIcon style={{ marginTop: 8 }} title="Move adımından sonra gelen Copy, taşınmış dosya üzerinde çalışır." />
        )}
      </Card>
      <Flex gap={8} style={{ marginTop: 16 }}>
        <Button type="primary" htmlType="submit" loading={busy}>Kaydet</Button>
        <Button onClick={() => router.push("/workflows")}>Vazgeç</Button>
      </Flex>
    </Form>
  );
}
