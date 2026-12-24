import React, { type PropsWithChildren } from "react";
import { App as AntdApp, ConfigProvider, Layout, Tag, theme } from "antd";
const ReactECharts=React.lazy(async()=>({default:(await import("echarts-for-react")).default}));
import zhCN from "antd/locale/zh_CN";
import "./ui.css";

export function VirtualShell({ title, extra, children }: PropsWithChildren<{title:string;extra?:React.ReactNode}>) {
  return <ConfigProvider locale={zhCN} wave={{disabled:true}} theme={{algorithm:theme.defaultAlgorithm,token:{colorPrimary:"#1677ff",borderRadius:8,fontSize:14},components:{Layout:{headerBg:"#fff",bodyBg:"#f4f7fb",siderBg:"#fff"}}}}>
    <AntdApp><Layout className="app-layout">
      <Layout.Header className="app-header"><div className="brand"><span className="brand-mark">AT</span><span>AutoTest</span><Tag color="blue">虚拟 UI</Tag><strong>{title}</strong></div><div className="header-extra">{extra}</div></Layout.Header>
      <Layout.Content className="app-content">{children}</Layout.Content>
    </Layout></AntdApp>
  </ConfigProvider>;
}
export function SectionTitle({title,sub}:{title:string;sub?:string}) { return <div className="section-title"><div><h2>{title}</h2>{sub&&<small>{sub}</small>}</div></div>; }
export function Notice({children}:{children:React.ReactNode}) { return <div className="notice">{children}</div>; }
export function SignalPlot({series,title="虚拟信号采集",height=280,xRange}:{series:readonly {name:string;data:readonly [number,number][];color?:string}[];title?:string;height?:number;xRange?:readonly [number,number]|undefined}) {
  return <React.Suspense fallback={<div className="plot-loading" role="status">正在加载波形绘图组件…</div>}><ReactECharts style={{height,width:"100%"}} option={{animation:false,title:{text:title,left:8,textStyle:{fontSize:13}},grid:{left:54,right:18,top:42,bottom:42},tooltip:{trigger:"axis"},legend:{top:10,right:16},xAxis:{type:"value",name:"相对时间 ms",...(xRange?{min:xRange[0],max:xRange[1]}:{}),axisLabel:{hideOverlap:true}},yAxis:{type:"value",scale:true},dataZoom:[{type:"inside"},{type:"slider",height:18,bottom:2}],series:series.map(s=>({name:s.name,type:"line",showSymbol:false,sampling:"none",lineStyle:{color:s.color,width:1.5},data:s.data}))}} notMerge lazyUpdate /></React.Suspense>;
}
