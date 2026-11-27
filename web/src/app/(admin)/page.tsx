"use client";
import Link from "next/link";
import { Alert, Card, Col, Row, Statistic, Typography } from "antd";
import { api } from "@/lib/api";
import { useLoad } from "@/components/useLoad";
import { useSession } from "@/components/AdminShell";
import TransferTable from "@/components/TransferTable";
import type { CutoverRecord, PasswordPolicy, Transfer, WorkflowRun } from "@/lib/types";

interface Overview { hk: { fingerprint: string; publicKey: string }; stats: { activeSshSessions: number }; transfers: Transfer[]; cutovers: CutoverRecord[]; policy: PasswordPolicy; runs: WorkflowRun[] }

export default function DashboardPage() {
  const { orgs } = useSession();
  const { data, loading } = useLoad<Overview>(async () => {
    const [hk, stats, transfers, cutovers, policy, runs] = await Promise.all([
      api.get<Overview["hk"]>("/api/system/host-key"), api.get<Overview["stats"]>("/api/system/stats"),
      api.get<Transfer[]>("/api/transfers?take=10"), api.get<CutoverRecord[]>("/api/cutovers"),
      api.get<PasswordPolicy>("/api/password-policy"), api.get<WorkflowRun[]>("/api/workflow-runs?take=200")]);
    return { hk, stats, transfers, cutovers, policy, runs };
  });
  const pendingCutovers = data?.cutovers.filter((c) => c.state !== "Completed").length ?? 0;
  const blockedRuns = data?.runs.filter((r) => r.state === "Blocked" || r.state === "Failed").length ?? 0;
  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Özet</Typography.Title>
      {data?.policy.isSample && (
        <Alert type="error" showIcon style={{ marginBottom: 16 }} title={<>Etkin parola politikası <b>{data.policy.name}</b> bir örnek test profilidir. bankanın gerçek değerleri girilmelidir. <Link href="/password-policy">Politikaya git</Link></>} />
      )}
      <Row gutter={[16, 16]}>
        <Col xs={12} md={6}><Card loading={loading}><Statistic title="Kurum" value={orgs.length} /></Card></Col>
        <Col xs={12} md={6}><Card loading={loading}><Statistic title="Aktif SSH oturumu" value={data?.stats.activeSshSessions} /></Card></Col>
        <Col xs={12} md={6}><Card loading={loading}><Link href="/cutovers"><Statistic title="Bekleyen / başarısız geçiş" value={pendingCutovers} styles={{ content: { color: pendingCutovers ? "#d46b08" : undefined } }} /></Link></Card></Col>
        <Col xs={12} md={6}><Card loading={loading}><Link href="/runs"><Statistic title="Engellenen / başarısız akış" value={blockedRuns} styles={{ content: { color: blockedRuns ? "#cf1322" : undefined } }} /></Link></Card></Col>
      </Row>
      <Card title="SFTP sunucu host key" style={{ marginTop: 16 }} loading={loading}>
        <div className="mono"><b>{data?.hk.fingerprint}</b></div>
        <div className="mono" style={{ color: "#888" }}>{data?.hk.publicKey}</div>
        <Typography.Text type="secondary">Partnerlere bant dışı (ör. imzalı e-posta) iletilmelidir.</Typography.Text>
      </Card>
      <Card title="Son transferler" style={{ marginTop: 16 }} extra={<Link href="/transfers">Tümü</Link>}>
        <TransferTable rows={data?.transfers ?? []} loading={loading} />
      </Card>
    </>
  );
}
