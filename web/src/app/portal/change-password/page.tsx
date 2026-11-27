"use client";
import { Suspense, useState } from "react";
import { useRouter, useSearchParams } from "next/navigation";
import { Alert, App, Button, Card, Flex, Form, Input, Typography } from "antd";
import { api } from "@/lib/api";

function ChangeForm() {
  const router = useRouter();
  const forced = useSearchParams().get("forced") === "1";
  const { message } = App.useApp();
  const [errors, setErrors] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  return (
    <Card style={{ width: 460 }}>
      <Typography.Title level={4} style={{ marginTop: 0 }}>{forced ? "Yeni parola belirleyin" : "Parola değiştir"}</Typography.Title>
      {forced && <Alert type="warning" showIcon style={{ marginBottom: 16 }} title="İlk giriş veya süresi dolmuş parola: dosya erişimi parolanızı değiştirdikten sonra açılır." />}
      {errors && <Alert type="error" showIcon style={{ marginBottom: 16 }} title={errors} />}
      <Form layout="vertical" onFinish={async (v) => {
        setBusy(true); setErrors(null);
        try {
          await api.post("/portal/api/change-password", { currentPassword: v.currentPassword ?? null, newPassword: v.newPassword });
          message.success("Parola değiştirildi"); router.replace("/portal/files");
        } catch (e) { setErrors((e as Error).message); }
        finally { setBusy(false); }
      }}>
        {!forced && <Form.Item name="currentPassword" label="Mevcut parola" rules={[{ required: true }]}><Input.Password autoComplete="current-password" /></Form.Item>}
        <Form.Item name="newPassword" label="Yeni parola" rules={[{ required: true }]}><Input.Password autoComplete="new-password" /></Form.Item>
        <Form.Item name="confirm" label="Yeni parola (tekrar)" dependencies={["newPassword"]} rules={[{ required: true },
          ({ getFieldValue }) => ({ validator: (_, v) => !v || v === getFieldValue("newPassword") ? Promise.resolve() : Promise.reject(new Error("Parolalar eşleşmiyor")) })]}>
          <Input.Password autoComplete="new-password" />
        </Form.Item>
        <Button type="primary" htmlType="submit" block loading={busy}>Kaydet</Button>
      </Form>
    </Card>
  );
}

export default function ChangePasswordPage() {
  return <Flex justify="center" style={{ paddingTop: "6vh" }}><Suspense><ChangeForm /></Suspense></Flex>;
}
