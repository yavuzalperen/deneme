"use client";
import { useState } from "react";
import { useRouter } from "next/navigation";
import { App, Button, Card, Flex, Form, Input, Typography } from "antd";
import { LockOutlined, UserOutlined } from "@ant-design/icons";
import { api } from "@/lib/api";

export default function PortalLoginPage() {
  const router = useRouter();
  const { message } = App.useApp();
  const [busy, setBusy] = useState(false);
  return (
    <Flex justify="center" style={{ paddingTop: "8vh" }}>
      <Card style={{ width: 400 }}>
        <Typography.Title level={4} style={{ marginTop: 0 }}>Giriş</Typography.Title>
        <Form layout="vertical" onFinish={async (v) => {
          setBusy(true);
          try {
            const r = await api.post<{ mustChangePassword: boolean }>("/portal/api/login", v);
            router.replace(r.mustChangePassword ? "/portal/change-password?forced=1" : "/portal/files");
          } catch (e) { message.error((e as Error).message); }
          finally { setBusy(false); }
        }}>
          <Form.Item name="username" label="Kullanıcı adı" rules={[{ required: true }]}><Input prefix={<UserOutlined />} autoComplete="username" /></Form.Item>
          <Form.Item name="password" label="Parola" extra="İlk girişte e-posta veya SMS ile gelen geçici parolayı kullanın." rules={[{ required: true }]}>
            <Input.Password prefix={<LockOutlined />} autoComplete="current-password" />
          </Form.Item>
          <Button type="primary" htmlType="submit" block loading={busy}>Giriş</Button>
        </Form>
      </Card>
    </Flex>
  );
}
