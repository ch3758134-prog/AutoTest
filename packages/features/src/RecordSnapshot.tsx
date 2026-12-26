import { Card, Space, Tag, Typography, Alert } from "antd";
import type { RecordSourceSnapshot, TestStep } from "@autotest/contracts";

function RecordedSteps({ steps }: { steps: readonly TestStep[] }) {
  return <ol>{steps.map(step => <li key={step.id}>
    <Space size={6}><Typography.Text strong>{step.name}</Typography.Text><Tag>{step.kind}</Tag></Space>
    {Object.keys(step.input).length > 0 && <details><summary>查看输入参数</summary><pre>{JSON.stringify(step.input, null, 2)}</pre></details>}
    {step.children?.length ? <RecordedSteps steps={step.children} /> : null}
    {step.branches?.map(branch => <section key={branch.id} aria-label={`分支 ${branch.name}`}>
      <Typography.Text type="secondary">分支：{branch.name}</Typography.Text>
      <RecordedSteps steps={branch.children} />
    </section>)}
  </li>)}</ol>;
}

export function RecordSourceSnapshotView({ snapshot,compact=false }: { snapshot: RecordSourceSnapshot | undefined;compact?:boolean }) {
  if (!snapshot) return <Alert type="info" title="这条较早记录没有保存执行时的工程快照，仍可查阅下方事件证据。" />;
  return <Card size="small" title="执行时工程快照"><div role="region" aria-label="执行时工程快照">
    <Space wrap>
      <Typography.Text strong>{snapshot.projectName}</Typography.Text>
      {compact?snapshot.definitions.map(d=><Tag key={d.id}>{d.name} · r{d.revision}</Tag>):<Tag>工程 ID {snapshot.projectId}</Tag>}
      <Tag>工程更新时间 {new Date(snapshot.projectUpdatedAt).toLocaleString()}</Tag>
      <Tag>快照时间 {new Date(snapshot.capturedAt).toLocaleString()}</Tag>
    </Space>
    {snapshot.cases.map(testCase => <section key={testCase.id} aria-label={`快照用例 ${testCase.name}`}>
      {compact?<details><summary>{testCase.order}. {testCase.name} · {testCase.steps.length} 步</summary>
        <RecordedSteps steps={testCase.steps} />
      </details>:<>
        <Typography.Title level={5}>{testCase.order}. {testCase.name}</Typography.Title>
        <RecordedSteps steps={testCase.steps} />
      </>}
    </section>)}
    <details><summary>DBC 定义快照（{snapshot.definitions.length}）</summary>
      {snapshot.definitions.length ? snapshot.definitions.map(definition => <details key={definition.id}>
        <summary>{definition.name} · r{definition.revision} · {definition.messages.length} 报文</summary>
        <pre>{definition.rawText ?? JSON.stringify(definition.messages, null, 2)}</pre>
      </details>) : <Typography.Text type="secondary">无关联 DBC 定义</Typography.Text>}
    </details>
    <details><summary>波形参考快照（{snapshot.waveReferences.length}）</summary>
      {snapshot.waveReferences.length ? snapshot.waveReferences.map(reference => <details key={reference.id}>
        <summary>{reference.name} · {reference.signalIds.length} 路信号</summary>
        <pre>{JSON.stringify(reference, null, 2)}</pre>
      </details>) : <Typography.Text type="secondary">无关联波形参考</Typography.Text>}
    </details>
    {snapshot.preFlash && <details><summary>前置烧录输入快照</summary><pre>{JSON.stringify(snapshot.preFlash, null, 2)}</pre></details>}
  </div></Card>;
}
