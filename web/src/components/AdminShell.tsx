"use client";
import { createContext, useCallback, useContext, useEffect, useState } from "react";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { Button, Flex, Layout, Menu, Spin, Typography } from "antd";
import {
  ApartmentOutlined, AuditOutlined, BranchesOutlined, CloudServerOutlined, DashboardOutlined, KeyOutlined,
  LockOutlined, LogoutOutlined, PlayCircleOutlined, SafetyOutlined, SwapOutlined, TeamOutlined,
} from "@ant-design/icons";
import { api, ApiError } from "@/lib/api";
import type { Me, Organization } from "@/lib/types";

interface Session {
  me: Me;
  orgs: Organization[];
  reloadOrgs: () => Promise<void>;
  can: (role: string) => boolean;
  orgCode: (id?: string | null) => string;
}

const SessionCtx = createContext<Session | null>(null);
export function useSession(): Session {
  const s = useContext(SessionCtx);
  if (!s) throw new Error("useSession outside AdminShell");
  return s;
}

const items = [
  { key: "/", icon: <DashboardOutlined />, label: "Özet" },
  { key: "/organizations", icon: <ApartmentOutlined />, label: "Kurumlar" },
  { key: "/users", icon: <TeamOutlined />, label: "Kullanıcılar" },
  { key: "/permissions", icon: <KeyOutlined />, label: "Yetkiler" },
  { key: "/transfers", icon: <SwapOutlined />, label: "Transferler" },
  { key: "/workflows", icon: <BranchesOutlined />, label: "Workflow" },
  { key: "/runs", icon: <PlayCircleOutlined />, label: "Çalışmalar" },
  { key: "/cutovers", icon: <SafetyOutlined />, label: "Geçiş" },
  { key: "/password-policy", icon: <LockOutlined />, label: "Parola politikası" },
  { key: "/endpoints", icon: <CloudServerOutlined />, label: "Partner uç noktaları" },
  { key: "/audit", icon: <AuditOutlined />, label: "Audit" },
];

export default function AdminShell({ children }: { children: React.ReactNode }) {
  const router = useRouter();
  const pathname = usePathname();
  const [me, setMe] = useState<Me | null>(null);
  const [orgs, setOrgs] = useState<Organization[]>([]);

  const reloadOrgs = useCallback(async () => setOrgs(await api.get<Organization[]>("/api/organizations")), []);

  useEffect(() => {
    api.get<Me>("/api/me")
      .then(async (m) => { setMe(m); await reloadOrgs(); })
      .catch((e) => { if (e instanceof ApiError && e.status === 401) router.replace(`/login?next=${encodeURIComponent(pathname)}`); });
  }, [router, pathname, reloadOrgs]);

  if (!me) return <Flex justify="center" align="center" style={{ height: "100vh" }}><Spin size="large" /></Flex>;

  const selected = items.map((i) => i.key).filter((k) => k === "/" ? pathname === "/" : pathname.startsWith(k)).pop() ?? "/";
  const session: Session = {
    me, orgs, reloadOrgs,
    can: (r) => me.roles.includes(r),
    orgCode: (id) => orgs.find((o) => o.id === id)?.code ?? (id ? id.slice(0, 8) : ""),
  };

  return (
    <SessionCtx.Provider value={session}>
      <Layout style={{ minHeight: "100vh" }}>
        <Layout.Sider breakpoint="lg" collapsedWidth={0} width={220} theme="light" style={{ borderRight: "1px solid #eee" }}>
          <div style={{ padding: "18px 20px", fontWeight: 700, fontSize: 16 }}>Geçit MFT <Typography.Text type="secondary" style={{ fontWeight: 400 }}>yönetim</Typography.Text></div>
          <Menu mode="inline" selectedKeys={[selected]} items={items.map((i) => ({ ...i, label: <Link href={i.key}>{i.label}</Link> }))} />
        </Layout.Sider>
        <Layout>
          <Layout.Header style={{ background: "#fff", padding: "0 24px", borderBottom: "1px solid #eee" }}>
            <Flex justify="end" align="center" gap={12} style={{ height: "100%" }}>
              <Typography.Text type="secondary">{me.name} · {me.roles.join(", ")}</Typography.Text>
              <Button icon={<LogoutOutlined />} onClick={async () => { await api.post("/api/auth/logout"); router.replace("/login"); }}>Çıkış</Button>
            </Flex>
          </Layout.Header>
          <Layout.Content style={{ padding: 24 }}>{children}</Layout.Content>
        </Layout>
      </Layout>
    </SessionCtx.Provider>
  );
}
