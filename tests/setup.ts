class ResizeObserverStub{observe(){}unobserve(){}disconnect(){}}
Object.defineProperty(globalThis,"ResizeObserver",{configurable:true,value:ResizeObserverStub});
Object.defineProperty(window,"matchMedia",{configurable:true,value:(query:string)=>({matches:false,media:query,onchange:null,addListener:()=>{},removeListener:()=>{},addEventListener:()=>{},removeEventListener:()=>{},dispatchEvent:()=>false})});
