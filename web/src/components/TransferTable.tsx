"use client";
import { Table, Typography } from "antd";
import type { ColumnsType } from "antd/es/table";
import StatusTag from "./StatusTag";
import { fmtBytes, fmtTime } from "@/lib/format";
import type { Transfer } from "@/lib/types";

const columns: ColumnsType<Transfer> = [
  { title: "Başlangıç", dataIndex: "startedAt", render: (v) => fmtTime(v), width: 160 },
  { title: "Kurum", dataIndex: "organizationCode" },
  { title: "Kullanıcı", dataIndex: "username" },
  { title: "Yön", render: (_, t) => <>{t.direction}<br /><Typography.Text type="secondary">{t.operation} · {t.channel}</Typography.Text></> },
  { title: "Dosya", dataIndex: "path", render: (v) => <span className="mono">{v}</span> },
  { title: "Boyut", dataIndex: "bytes", render: (v) => fmtBytes(v), align: "right" },
  { title: "SHA-256", dataIndex: "sha256", render: (v) => <span className="mono">{v}</span>, width: 220 },
  { title: "Sonuç", render: (_, t) => <><StatusTag value={t.result} />{t.error && <div><Typography.Text type="secondary">{t.error}</Typography.Text></div>}</> },
  { title: "Uzak", dataIndex: "remoteHost", render: (v) => <span className="mono">{v}</span> },
];

export default function TransferTable({ rows, loading }: { rows: Transfer[]; loading?: boolean }) {
  return <Table rowKey="id" size="small" columns={columns} dataSource={rows} loading={loading} pagination={{ pageSize: 25, hideOnSinglePage: true }} scroll={{ x: 1100 }} />;
}
