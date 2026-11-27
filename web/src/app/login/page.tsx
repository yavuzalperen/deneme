"use client";
import { Suspense, useState } from "react";
import { useRouter, useSearchParams } from "next/navigation";
import { App, Button, Card, Flex, Form, Input, Typography } from "antd";
import { LockOutlined, UserOutlined } from "@ant-design/icons";
import { api } from "@/lib/api";

function LoginForm() {
  const router = useRouter();
  const next = useSearchParams().get("next") || "/";
  const { message } = App.useApp();
  const [busy, setBusy] = useState(false);
  return (
    <Form layout="vertical" onFinish={async (v) => {
      setBusy(true);
      try { await api.post("/api/auth/login", v); router.replace(next.startsWith("/") ? next : "/"); }
      catch { message.error("Giriş başarısız"); }
      finally { setBusy(false); }
    }}>
      <Form.Item name="username" label="Kullanıcı adı" rules={[{ required: true }]}><Input prefix={<UserOutlined />} autoComplete="username" /></Form.Item>
      <Form.Item name="password" label="Parola" rules={[{ required: true }]}><Input.Password prefix={<LockOutlined />} autoComplete="current-password" /></Form.Item>
      <Button type="primary" htmlType="submit" block loading={busy}>Giriş</Button>
    </Form>
  );
}

export default function LoginPage() {
  return (
    <Flex justify="center" align="center" style={{ minHeight: "100vh", padding: 16 }}>
      <Card style={{ width: 380 }}>
        <Typography.Title level={4} style={{ marginTop: 0 }}>Geçit MFT yönetim girişi</Typography.Title>
        <Suspense><LoginForm /></Suspense>
      </Card>
    </Flex>
  );
}
