'use strict';
const http = require('node:http');
const {randomBytes,randomUUID,createHmac,timingSafeEqual} = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const {WebSocketServer} = require('ws');
const {toSse}=require('./complete-stream');
const PORT=18791;
const config=path.join(__dirname,'..','edge','pair.js');
if(!fs.existsSync(config)) fs.writeFileSync(config,'const PAIR="'+randomBytes(32).toString('hex')+'";\n',{flag:'wx'});
const pair=fs.readFileSync(config,'utf8').match(/"([0-9a-f]{64})"/)[1];
const models = ['DeepSeek-V4.1-Flash','GLM-5.3','GLM-5.3-Flash','Qwen3.8-Flash'];
const bodyLimit=8*1024*1024;
function start(port=PORT){
 let browser=null;
 let lastClient=null;
 const pending=new Map();
 function result(res,code,value){
   if(res.destroyed || res.writableEnded) return;
   if(res.headersSent){res.destroy();return}
   res.writeHead(code,{'Content-Type':'application/json; charset=utf-8','Cache-Control':'no-store','X-Content-Type-Options':'nosniff'});
   res.end(JSON.stringify(value));
 }
 function fail(res,code,message){result(res,code,{error:{message,type:'local_bridge_error'}})}
 const allowed=req=>req.headers.host==='127.0.0.1:'+port;
 const server=http.createServer(async(req,res)=>{
   if(!allowed(req)||req.headers.origin||req.headers['sec-fetch-site']) return fail(res,403,'Local API clients only');
   const list=req.method==='GET' && req.url==='/v1/models';
   const chat=req.method==='POST'&&req.url==='/v1/chat/completions';
   if(req.method==='GET'&&req.url==='/healthz')return result(res,200,{service:'hfut-ai4s-relay',pid:process.pid,edge:browser?.readyState===1,active:pending.size,lastClient});
   if(!list&&!chat)return fail(res,404,'Unsupported endpoint');
   const auth=req.headers.authorization||'';
   if((chat||auth)&&!/^Bearer [\x21-\x7e]{6,4096}$/.test(auth))return fail(res,401,'A school API key is required');
   if(!browser)return fail(res,503,'Open the HFUT AI4S extension in the signed-in Edge profile');
   let body;
   if(chat){
     if(!/^application\/json\b/i.test(req.headers['content-type']||''))return fail(res,415,'Expected JSON');
     let n=0;const parts=[];
     try{
       for await(const chunk of req){ n+=chunk.length;if(n>bodyLimit)return fail(res,413,'Request exceeds 8 MiB');parts.push(chunk)}
       body=Buffer.concat(parts).toString('utf8');
       const input=JSON.parse(body);
       if(!models.includes(input?.model)||!Array.isArray(input.messages))return fail(res,400,'Check model ID and messages');
       // Validate the complete reply before emitting SSE for any allowed school model.
       if(input.stream===true){
         res.repack=input.model;
         input.stream=false;
         delete input.stream_options;
         body=JSON.stringify(input);
       }
     }catch{return fail(res,400,'Invalid JSON')}
   }
   if(!browser||browser.readyState!==1)return fail(res,503,'Edge disconnected');
   if(pending.size>=4)return fail(res,429,'Up to four parallel requests');
   res.catalogProbe=list&&!auth;
   if(auth){
     const owner=browser;
     res.once('finish',()=>{
       if(browser===owner)lastClient={status:res.statusCode,at:Date.now(),login:!!res.loginRequired};
     });
   }
   const id=randomUUID(), peer=browser;
   const timer=setTimeout(()=>fail(res,504,'AI4S timeout'),list?30000:600000);
   pending.set(id,res);
   res.once('close',()=>{
     clearTimeout(timer);
     if(pending.delete(id)&&peer.readyState===1)peer.send(JSON.stringify({cancel:id}));
   });
   peer.send(JSON.stringify({id,op:list?'models':'chat',auth,body}));
 });
 const wss=new WebSocketServer({noServer:true,maxPayload:2*1024*1024,perMessageDeflate:false});
 server.on('upgrade',(req,socket,head)=>{
   if(!allowed(req)||req.url!=='/bridge'||!/^chrome-extension:\/\/[a-p]{32}$/.test(req.headers.origin||''))return socket.destroy();
   wss.handleUpgrade(req,socket,head,ws=>{
     ws.on('error',()=>ws.terminate());
     const mac=s=>createHmac('sha256',pair).update(s).digest('hex');
     const nonce=randomBytes(24).toString('hex');
     const timer=setTimeout(()=>ws.terminate(),5000);
     ws.send(JSON.stringify({nonce}));
     ws.once('message',raw=>{
       let m;
       try{m=JSON.parse(raw)}catch{return ws.terminate()}
       if(!/^[a-f0-9]{48}$/.test(m?.salt)||!/^[a-f0-9]{64}$/.test(m?.proof)||
          !timingSafeEqual(Buffer.from(m.proof),Buffer.from(mac('edge:'+nonce+m.salt))))return ws.terminate();
       clearTimeout(timer);
       if(browser)return ws.close(4001,'already connected');
       browser=ws;
       ws.send(JSON.stringify({proof:mac('local:'+nonce+m.salt)}));
       ws.on('close',()=>{
          if(browser!==ws)return;
          browser=null;lastClient=null;
          for(const res of pending.values())fail(res,502,'Edge disconnected');
          pending.clear();
       });
       ws.on('message',raw=>{
         try{
           const msg=JSON.parse(raw),res=pending.get(msg.id);
           if(!res||res.destroyed||res.writableEnded)return;
           if(msg.start){
             if(!Number.isInteger(msg.status)||msg.status<200||msg.status>599||res.headersSent)throw Error();
             if(res.catalogProbe&&msg.status!==200){
               if(msg.status===401||msg.status===403)return fail(res,msg.status,'Supply a valid API key in your client');
               return fail(res,msg.status>=400?msg.status:502,'School catalog unavailable');
             }
             if((res.catalogProbe||res.repack) && msg.status===200){
               if(msg.sse)return fail(res,502,'Expected a complete AI4S response');
               res.parts=[];res.size=0;return;
             }
             res.writeHead(msg.status,{'Cache-Control':'no-store','Content-Type':msg.sse?'text/event-stream; charset=utf-8':'application/json; charset=utf-8','X-Content-Type-Options':'nosniff'});
             res.flushHeaders();
           }else if(msg.data&&res.parts){
             const chunk=Buffer.from(msg.data,'base64');
             res.size+=chunk.length;
             if(res.size>16*1024*1024)return fail(res,502,'AI4S response exceeds 16 MiB');
             res.parts.push(chunk);
           }else if(msg.end&&res.parts){
             pending.delete(msg.id);
             try{
               const obj=JSON.parse(Buffer.concat(res.parts).toString('utf8'));
               if(res.catalogProbe){
                 const ids=new Set((Array.isArray(obj?.data)?obj.data:[]).map(item=>item?.id));
                 const data=models.filter(id=>ids.has(id)).map(id=>({id,object:'model'}));
                 if(!data.length)return fail(res,502,'No configured models returned by school API');
                 return result(res,200,{object:'list',data});
               }
               if(obj?.error)return result(res,502,obj);
               const data=toSse(obj,res.repack);
               res.writeHead(200,{'Content-Type':'text/event-stream; charset=utf-8','Cache-Control':'no-store','X-Content-Type-Options':'nosniff'});
               res.end(data);
             }catch{fail(res,502,'AI4S returned an incomplete or invalid completion')}
           }else if(msg.data&&res.headersSent){
             if(res.writableLength>16*1024*1024)return res.destroy();
             res.write(Buffer.from(msg.data,'base64'));
           }else if(msg.end&&res.headersSent){pending.delete(msg.id);res.end()}
           else if(msg.error){res.loginRequired=msg.error==='login';fail(res,502,res.loginRequired?'Check WebVPN sign-in or routing':'WebVPN request failed or returned an unexpected format')}
           else throw Error();
         }catch{ws.terminate()}
       });
     });
   });
 });
 server.listen(port,'127.0.0.1',()=>console.log('HFUT AI4S   http://127.0.0.1:'+port+'/v1'));
 return server;
}
if(require.main===module){
  start();
  process.stdin.resume();
  process.stdin.on('end',()=>process.exit(0));
}
module.exports={start};
