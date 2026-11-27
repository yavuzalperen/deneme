"use client";
import { App, ConfigProvider } from "antd";
import trTR from "antd/locale/tr_TR";
import dayjs from "dayjs";
import "dayjs/locale/tr";

dayjs.locale("tr");

export default function Providers({ children }: { children: React.ReactNode }) {
  return (
    <ConfigProvider locale={trTR} theme={{ token: { colorPrimary: "#0b5fff", borderRadius: 6 } }}>
      <App>{children}</App>
    </ConfigProvider>
  );
}
