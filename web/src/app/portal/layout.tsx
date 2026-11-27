"use client";
import { usePathname, useRouter } from "next/navigation";
import { Button, Flex, Layout, Typography } from "antd";
import { LogoutOutlined } from "@ant-design/icons";
import { api } from "@/lib/api";

export default function PortalLayout({ children }: { children: React.ReactNode }) {
  const router = useRouter();
  const path = usePathname();
  return (
    <Layout style={{ minHeight: "100vh" }}>
      <Layout.Header style={{ background: "#fff", borderBottom: "1px solid #eee", padding: "0 24px" }}>
        <Flex justify="space-between" align="center" style={{ height: "100%" }}>
          <span style={{ fontWeight: 700, fontSize: 16 }}>Geçit MFT <Typography.Text type="secondary" style={{ fontWeight: 400 }}>partner portalı</Typography.Text></span>
          {path !== "/portal/login" && (
            <Button icon={<LogoutOutlined />} onClick={async () => { await api.post("/portal/api/logout"); router.replace("/portal/login"); }}>Çıkış</Button>
          )}
        </Flex>
      </Layout.Header>
      <Layout.Content style={{ padding: 24, maxWidth: 1100, width: "100%", margin: "0 auto" }}>{children}</Layout.Content>
    </Layout>
  );
}
