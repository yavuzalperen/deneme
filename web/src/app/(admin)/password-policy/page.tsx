"use client";
import { useEffect } from "react";
import { App, Alert, Button, Card, Col, Form, Input, InputNumber, Row, Spin, Switch, Typography } from "antd";
import { api } from "@/lib/api";
import { fmtTime } from "@/lib/format";
import { useLoad } from "@/components/useLoad";
import { useSession } from "@/components/AdminShell";
import type { PasswordPolicy } from "@/lib/types";

export default function PasswordPolicyPage() {
  const { can } = useSession();
  const { message } = App.useApp();
  const { data, loading, reload } = useLoad(() => api.get<PasswordPolicy>("/api/password-policy"));
  const [form] = Form.useForm<PasswordPolicy>();
  useEffect(() => { if (data) form.setFieldsValue(data); }, [data, form]);
  const editable = can("SecurityAdmin");
  if (loading && !data) return <Spin />;
  const num = (name: keyof PasswordPolicy, label: string, min = 0) => (
    <Col xs={24} sm={12} md={8}><Form.Item name={name} label={label} rules={[{ required: true }]}><InputNumber min={min} style={{ width: "100%" }} /></Form.Item></Col>
  );
  const sw = (name: keyof PasswordPolicy, label: string) => (
    <Col xs={12} md={4}><Form.Item name={name} label={label} valuePropName="checked"><Switch /></Form.Item></Col>
  );
  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Parola politikası</Typography.Title>
      {data?.isSample && <Alert type="error" showIcon style={{ marginBottom: 16 }} title="Bu bir ÖRNEK TEST PROFİLİDİR. DenizBank parola politikasının gerçek değerleri henüz verilmedi." />}
      <Form form={form} layout="vertical" disabled={!editable} onFinish={async (v) => {
        try { await api.put("/api/password-policy", { ...data, ...v }); message.success("Politika kaydedildi"); await reload(); }
        catch (e) { message.error((e as Error).message); }
      }}>
        <Card title="Profil">
          <Row gutter={16}>
            <Col xs={24} md={12}><Form.Item name="name" label="Profil adı" rules={[{ required: true }]}><Input /></Form.Item></Col>
            <Col xs={24} md={6}><Form.Item name="isSample" label="Örnek / test profili" valuePropName="checked"><Switch /></Form.Item></Col>
          </Row>
        </Card>
        <Card title="Uzunluk ve karmaşıklık" style={{ marginTop: 16 }}>
          <Row gutter={16}>
            {num("minLength", "En az uzunluk", 8)}
            {sw("requireUpper", "Büyük harf")}{sw("requireLower", "Küçük harf")}{sw("requireDigit", "Rakam")}{sw("requireSpecial", "Özel karakter")}
            {sw("disallowUsername", "Kullanıcı adı içeremez")}
          </Row>
        </Card>
        <Card title="Geçmiş ve süre" style={{ marginTop: 16 }}>
          <Row gutter={16}>
            {num("historyCount", "Parola geçmişi (adet)")}
            {num("maxAgeDays", "Geçerlilik (gün, 0 = sınırsız)")}
            {num("tempPasswordValidityMinutes", "Geçici parola süresi (dk)", 5)}
          </Row>
        </Card>
        <Card title="Hatalı deneme ve kilitlenme" style={{ marginTop: 16 }}>
          <Row gutter={16}>
            {num("maxFailedAttempts", "Hatalı deneme sınırı (0 = kapalı)")}
            {num("lockoutMinutes", "Kilit süresi (dk)")}
          </Row>
          <Typography.Text type="secondary">Sayaç kanaldan bağımsızdır: SFTP, keyboard-interactive ve web aynı sayacı paylaşır.</Typography.Text>
        </Card>
        <Card style={{ marginTop: 16 }}>
          {editable ? <Button type="primary" htmlType="submit">Kaydet</Button> : <Typography.Text type="secondary">Değiştirmek için SecurityAdmin rolü gerekir.</Typography.Text>}
          <Typography.Text type="secondary" style={{ marginLeft: 16 }}>Son güncelleme: {fmtTime(data?.updatedAt)} · {data?.updatedBy}</Typography.Text>
        </Card>
      </Form>
    </>
  );
}
