"use client";
import { useState } from "react";
import { Button, Card, DatePicker, Form, Input, Select, Typography } from "antd";
import type { Dayjs } from "dayjs";
import { api, qs } from "@/lib/api";
import { useLoad } from "@/components/useLoad";
import OrgSelect from "@/components/OrgSelect";
import TransferTable from "@/components/TransferTable";
import type { Transfer } from "@/lib/types";

interface Filter { org?: string; user?: string; file?: string; direction?: string; result?: string; range?: [Dayjs, Dayjs] }

export default function TransfersPage() {
  const [f, setF] = useState<Filter>({});
  const { data, loading } = useLoad(() => api.get<Transfer[]>(`/api/transfers${qs({
    org: f.org, user: f.user, file: f.file, direction: f.direction, result: f.result,
    from: f.range?.[0]?.toISOString(), to: f.range?.[1]?.toISOString(), take: 1000,
  })}`), [f]);

  return (
    <>
      <Typography.Title level={3} style={{ marginTop: 0 }}>Transfer arama</Typography.Title>
      <Card>
        <Form layout="inline" onFinish={(v: Filter) => setF(v)} style={{ rowGap: 8 }}>
          <Form.Item name="org" label="Kurum"><OrgSelect allowClear /></Form.Item>
          <Form.Item name="user" label="Kullanıcı"><Input allowClear /></Form.Item>
          <Form.Item name="file" label="Dosya"><Input allowClear /></Form.Item>
          <Form.Item name="direction" label="Yön"><Select allowClear style={{ width: 130 }} options={["Inbound", "Outbound"].map((v) => ({ value: v }))} /></Form.Item>
          <Form.Item name="result" label="Sonuç"><Select allowClear style={{ width: 170 }} options={["Success", "Failed", "Incomplete", "HostKeyMismatch", "InProgress", "Denied"].map((v) => ({ value: v }))} /></Form.Item>
          <Form.Item name="range" label="Zaman"><DatePicker.RangePicker showTime /></Form.Item>
          <Form.Item><Button type="primary" htmlType="submit">Ara</Button></Form.Item>
        </Form>
      </Card>
      <Card style={{ marginTop: 16 }} title={`${data?.length ?? 0} kayıt`}>
        <TransferTable rows={data ?? []} loading={loading} />
      </Card>
    </>
  );
}
