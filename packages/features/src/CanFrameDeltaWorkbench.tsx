import React, { useEffect, useMemo, useState } from "react";
import { Alert, Button, Input, Select, Space, Table, Tag, Typography, type TableColumnsType } from "antd";
import type { CanFrame, CanPort, Scope } from "@autotest/contracts";
import { SectionTitle } from "@autotest/ui";

const MAX_VISIBLE_SOURCE_FRAMES = 1000;
const hexId = (value: number) => `0x${value.toString(16).toUpperCase()}`;
const hexData = (data: readonly number[]) => data.map(value => value.toString(16).padStart(2, "0").toUpperCase()).join(" ");

type ByteDelta = { index: number; before: number | undefined; after: number | undefined; changed: boolean };

function readLatestFrames(can: CanPort, scope: Scope): readonly CanFrame[] {
  const latest = can.frameStats(scope).latestSequence;
  return can.queryFrames(scope, Math.max(0, latest - MAX_VISIBLE_SOURCE_FRAMES), MAX_VISIBLE_SOURCE_FRAMES);
}

export function CanFrameDeltaWorkbench({ scope, can }: { scope: Scope; can: CanPort }) {
  const [frames, setFrames] = useState<readonly CanFrame[]>(() => readLatestFrames(can, scope));
  const [channel, setChannel] = useState<CanFrame["channel"]>("CAN1");
  const [canIdText, setCanIdText] = useState("730");
  const [baseline, setBaseline] = useState<CanFrame>();
  const [comparison, setComparison] = useState<CanFrame>();

  useEffect(() => {
    let scheduledFrame: number | undefined;
    let active = true;
    const refresh = () => {
      scheduledFrame = undefined;
      if (active) setFrames(readLatestFrames(can, scope));
    };
    setFrames(readLatestFrames(can, scope));
    const unsubscribe = can.subscribe(scope, () => {
      if (scheduledFrame !== undefined) return;
      scheduledFrame = window.requestAnimationFrame(refresh);
    });
    return () => {
      active = false;
      if (scheduledFrame !== undefined) window.cancelAnimationFrame(scheduledFrame);
      unsubscribe();
    };
  }, [can, scope]);

  const normalizedId = canIdText.trim().replace(/^0x/i, "").toUpperCase();
  const targetId = Number.parseInt(normalizedId, 16);
  const validId = /^[0-9A-F]{1,8}$/.test(normalizedId) && Number.isInteger(targetId) && targetId <= 0x1fffffff;
  const matching = useMemo(
    () => validId ? frames.filter(frame => frame.channel === channel && frame.canId === targetId).slice(-30).reverse() : [],
    [channel, frames, targetId, validId]
  );
  const deltas: readonly ByteDelta[] = baseline && comparison
    ? Array.from({ length: Math.max(baseline.data.length, comparison.data.length) }, (_, index) => ({
      index,
      before: baseline.data[index],
      after: comparison.data[index],
      changed: baseline.data[index] !== comparison.data[index]
    }))
    : [];
  const changed = deltas.filter(value => value.changed);

  const columns: TableColumnsType<CanFrame> = [
    { title: "序号", dataIndex: "sequence", width: 78 },
    { title: "方向", dataIndex: "direction", width: 72, render: value => <Tag color={value === "tx" ? "blue" : "green"}>{value === "tx" ? "TX" : "RX"}</Tag> },
    { title: "ID", dataIndex: "canId", width: 96, render: value => hexId(value) },
    { title: "DATA (HEX)", dataIndex: "data", render: value => <Typography.Text code>{hexData(value)}</Typography.Text> },
    {
      title: "对照操作",
      width: 190,
      render: (_, frame) => <Space>
        <Button size="small" onClick={() => { setBaseline(frame); setComparison(undefined); }}>设为基线</Button>
        <Button size="small" disabled={!baseline || baseline.sequence === frame.sequence} onClick={() => setComparison(frame)}>与基线比较</Button>
      </Space>
    }
  ];

  return <div className="feature-workspace" role="region" aria-label="CAN 报文变化对照">
    <div className="feature-heading">
      <SectionTitle title="CAN 报文变化对照" sub="只读公共 CAN 端口，不修改报文或启动任务。视图卸载会解除订阅，不会停止其他服务任务。" />
      <Tag color="blue">模块实验</Tag>
    </div>
    <Alert type="info" title="在同一实例的已记录原始帧之间对照字节变化。TX 记录或 ECU 响应都不直接代表功能判定。" />
    <Space wrap>
      <Select
        aria-label="变化对照 CAN 通道"
        value={channel}
        options={[{ value: "CAN0", label: "CAN0" }, { value: "CAN1", label: "CAN1" }]}
        onChange={value => { setChannel(value); setBaseline(undefined); setComparison(undefined); }}
      />
      <Input
        aria-label="变化对照 CAN ID"
        placeholder="CAN ID (HEX)"
        value={canIdText}
        onChange={event => { setCanIdText(event.target.value); setBaseline(undefined); setComparison(undefined); }}
        style={{ width: 160 }}
      />
      <Typography.Text type="secondary">匹配帧 {matching.length} 条</Typography.Text>
    </Space>
    {!validId ? <Alert type="error" showIcon title="请输入有效的十六进制 CAN ID（0x000–0x1FFFFFFF）。" /> : null}
    <FrameDeltaResult baseline={baseline} comparison={comparison} changed={changed} />
    <Table<CanFrame>
      size="small"
      rowKey="sequence"
      columns={columns}
      dataSource={[...matching]}
      pagination={{ pageSize: 10, showSizeChanger: false }}
      locale={{ emptyText: "当前实例尚无匹配的原始帧" }}
    />
  </div>;
}

function FrameDeltaResult({ baseline, comparison, changed }: { baseline: CanFrame | undefined; comparison: CanFrame | undefined; changed: readonly ByteDelta[] }) {
  const label = baseline && comparison
    ? `基线 ${hexId(baseline.canId)} #${baseline.sequence} → 对照 #${comparison.sequence}`
    : baseline
      ? `已选择基线 ${hexId(baseline.canId)} #${baseline.sequence} · 请选择一条对照帧`
      : "请选择一条原始帧作为基线";
  return <div className="frame-delta-result">
    <Typography.Title level={5}>原始字节差异</Typography.Title>
    <div role="status" aria-label="报文变化结果">
      <Typography.Text>{label}</Typography.Text>
      {baseline && comparison ? <div className="frame-delta-bytes">
        {changed.length
          ? changed.map(item => <Tag key={item.index} color="orange">B{item.index} {item.before === undefined ? "—" : item.before.toString(16).padStart(2, "0").toUpperCase()} → {item.after === undefined ? "—" : item.after.toString(16).padStart(2, "0").toUpperCase()}</Tag>)
          : <Tag color="green">DATA 未变化</Tag>}
        <Typography.Text type="secondary">基线 DATA {hexData(baseline.data)} · 对照 DATA {hexData(comparison.data)}</Typography.Text>
      </div> : null}
    </div>
  </div>;
}
