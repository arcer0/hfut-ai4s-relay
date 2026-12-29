'use strict';
const root='https://webvpn.hfut.edu.cn/http/77726476706e69737468656265737421a1a013d2746126022a5bc7fec802/v1/';
let connection=null, retryTimer, retryCount=0;
function statusText(label){
  chrome.action.setTitle({title:'AI4S · '+label});
}
const hex=bytes=>Array.from(bytes,b=>b.toString(16).padStart(2,'0')).join('');
const encode=new TextEncoder();
const key=crypto.subtle.importKey('raw',encode.encode(PAIR),{name:'HMAC',hash:'SHA-256'},false,['sign']);
async function proof(msg){return hex(new Uint8Array(await crypto.subtle.sign('HMAC',await key,encode.encode(msg))))}
async function forward(ws,m,signal){
  const {id,op,auth,body}=m;
  const list=op==='models';
  if(!list&&op!=='chat')throw Error();
  const headers={Accept:list?'application/json':'application/json, text/event-stream'};
  if(auth)headers.Authorization=auth;
  if(!list)headers['Content-Type']='application/json';
  const resp=await fetch(root+(list?'models':'chat/completions'),{
    method:list?'GET':'POST',headers,signal,body:list?undefined:body,
    credentials:'include',cache:'no-store',redirect:'manual',referrerPolicy:'no-referrer'
  });
  const type=resp.headers.get('content-type')||'';
  if(resp.type==='opaqueredirect'||resp.status===0||type.includes('text/html')){
    ws.send(JSON.stringify({id,error:'login'}));return;
  }
  const sse=type.includes('text/event-stream');
  if(!type.includes('json')&&!(sse&&!list))throw Error();
  ws.send(JSON.stringify({id,start:true,status:resp.status,sse}));
  const reader=resp.body.getReader();
  while(true){
    const {value,done}=await reader.read();
    if(done)break;
    for(let i=0;i<value.length;i+=16384){
      while(ws.bufferedAmount>524288 && ws.readyState===1 && !signal.aborted) await new Promise(r=>setTimeout(r,20));
      if(signal.aborted||ws.readyState!==1)return;
      ws.send(JSON.stringify({id,data:btoa(String.fromCharCode(...value.subarray(i,i+16384)))}));
    }
  }
  ws.send(JSON.stringify({id,end:true}));
}
function connect(){
 if(connection&&connection.readyState<=1)return;
 clearTimeout(retryTimer);
 const ws=connection=new WebSocket('ws://127.0.0.1:18791/bridge');
 const handshake=setTimeout(()=>{if(!ready)ws.close()},6000);
 const active=new Map();
 let nonce,salt,ready=false;
 ws.onmessage=async e=>{
  try{
   const msg=JSON.parse(e.data);
   if(!nonce){
     if(!/^[a-f0-9]{48}$/.test(msg.nonce))return ws.close();
     nonce=msg.nonce;
     salt=hex(crypto.getRandomValues(new Uint8Array(24)));
     ws.send(JSON.stringify({salt,proof:await proof('edge:'+nonce+salt)}));return;
   }
   if(!ready){
     if(msg.proof!==await proof('local:'+nonce+salt))return ws.close();
     ready=true;clearTimeout(handshake);retryCount=0;statusText('已连接本机服务');return;
   }
   if(msg.cancel){active.get(msg.cancel)?.abort();return}
   const ctrl=new AbortController();
   active.set(msg.id,ctrl);
   try{await forward(ws,msg,ctrl.signal)}
   catch{
     if(!ctrl.signal.aborted&&ws.readyState===1){
       ws.send(JSON.stringify({id:msg.id,error:'network'}));
     }
   }finally{active.delete(msg.id)}
  }catch{ws.close()}
 };
 ws.onclose=e=>{
   clearTimeout(handshake);
   for(const ctrl of active.values())ctrl.abort();
   if(connection!==ws)return;
   connection=null;
   statusText('等待本机中转');
   if(retryCount++<3)retryTimer=setTimeout(connect,3500);
 };
}
