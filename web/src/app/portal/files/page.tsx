"use client";
import { useCallback, useEffect, useState } from "react";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { Alert, App, Breadcrumb, Button, Card, Descriptions, Flex, Result, Spin, Table, Upload } from "antd";
import { FileOutlined, FolderOutlined, ReloadOutlined, UploadOutlined } from "@ant-design/icons";
import { api, ApiError } from "@/lib/api";
import { fmtBytes, fmtTime } from "@/lib/format";
import StatusTag from "@/components/StatusTag";
import type { PortalFile, PortalMe } from "@/lib/types";

export default function PortalFilesPage() {
  const router = useRouter();
  const { message } = App.useApp();
  const [me, setMe] = useState<PortalMe | null>(null);
  const [path, setPath] = useState("/");
  const [files, setFiles] = useState<PortalFile[] | null>(null);
  const [denied, setDenied] = useState<{ status: number; text: string } | null>(null);
  const [loading, setLoading] = useState(true);

  const load = useCallback(async () => {
    setLoading(true); setDenied(null);
    try {
      const m = await api.get<PortalMe>("/portal/api/me");
      setMe(m);
      if (m.mustChangePassword) { router.replace("/portal/change-password?forced=1"); return; }
      setFiles(await api.get<PortalFile[]>(`/portal/api/files?path=${encodeURIComponent(path)}`));
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) { router.replace("/portal/login"); return; }
      if (e instanceof ApiError) setDenied({ status: e.status, text: e.message }); else message.error((e as Error).message);
      setFiles(null);
    } finally { setLoading(false); }
  }, [path, router, message]);

  useEffect(() => { void load(); }, [load]);

  if (!me) return <Flex justify="center"><Spin /></Flex>;
  const segments = path.split("/").filter(Boolean);
  const join = (name: string) => (path === "/" ? "" : path) + "/" + name;

  return (
    <>
      <Card style={{ marginBottom: 16 }}>
        <Descriptions size="small" column={{ xs: 1, md: 3 }} items={[
          { label: "Kullanıcı", children: me.username },
          { label: "Kurum", children: me.organization },
          { label: "Eski sistem geçişi", children: me.cutover ? <><StatusTag value={me.cutover.state} /> {fmtTime(me.cutover.completedAt ?? me.cutover.triggeredAt)}</> : "gerekmiyor" },
        ]} />
        <Link href="/portal/change-password">Parola değiştir</Link>
      </Card>
      {denied ? (
        <Result status={denied.status === 423 ? "warning" : "403"} title={denied.status === 423 ? "Dosya erişimi henüz açılmadı" : "Erişim yok"} subTitle={denied.text}
          extra={<Button icon={<ReloadOutlined />} onClick={load}>Tekrar dene</Button>} />
      ) : (
        <Card title={<Breadcrumb items={[{ title: <a onClick={() => setPath("/")}>kök</a> },
          ...segments.map((s, i) => ({ title: <a onClick={() => setPath("/" + segments.slice(0, i + 1).join("/"))}>{s}</a> }))]} />}
          extra={<Flex gap={8}>
            <Button icon={<ReloadOutlined />} onClick={load} />
            <Upload showUploadList={false} customRequest={async ({ file, onSuccess, onError }) => {
              const fd = new FormData(); fd.append("file", file as Blob);
              try {
                const r = await api.post<{ path: string; sha256: string }>(`/portal/api/upload?folder=${encodeURIComponent(path)}`, fd);
                message.success(`Yüklendi · SHA-256 ${r.sha256}`); onSuccess?.(r); void load();
              } catch (e) { message.error((e as Error).message); onError?.(e as Error); }
            }}><Button type="primary" icon={<UploadOutlined />}>Yükle</Button></Upload>
          </Flex>}>
          <Table<PortalFile> rowKey="name" size="small" loading={loading} dataSource={files ?? []} pagination={false}
            columns={[
              {
                title: "Ad", render: (_, f) => f.isDir
                  ? <a onClick={() => setPath(join(f.name))}><FolderOutlined /> {f.name}</a>
                  : <a href={`/portal/api/download?path=${encodeURIComponent(join(f.name))}`}><FileOutlined /> {f.name}</a>,
              },
              { title: "Boyut", render: (_, f) => f.isDir ? "" : fmtBytes(f.size), align: "right", width: 120 },
              { title: "Değişiklik", dataIndex: "modified", render: (v) => fmtTime(v), width: 180 },
            ]} />
          <Alert type="info" style={{ marginTop: 12 }} title="Yüklenen dosyalar tamamlandığında SHA-256 ile kaydedilir ve tanımlı iş akışı (ör. tarama → arşiv → işleme) tetiklenir." />
        </Card>
      )}
    </>
  );
}
