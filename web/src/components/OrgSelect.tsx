"use client";
import { Select } from "antd";
import type { SelectProps } from "antd";
import { useSession } from "./AdminShell";

/** Organization picker with type-to-search (hundreds of partner organizations are expected). */
export default function OrgSelect(props: Omit<SelectProps<string>, "options">) {
  const { orgs } = useSession();
  return (
    <Select<string> placeholder="Kurum" style={{ width: 220 }} {...props}
      showSearch={{ optionFilterProp: "label" }}
      options={orgs.map((o) => ({ value: o.id, label: `${o.code} — ${o.name}` }))} />
  );
}
