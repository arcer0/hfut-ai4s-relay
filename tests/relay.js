const {start}=require('./runtime/index');
const {once}=require('node:events');
const assert=require('node:assert/strict');
const fs=require('node:fs'),vm=require('node:vm'),crypto=require('node:crypto');
const {WebSocket}=require('./runtime/node_modules/ws');
const server=start(18792);
const host='http://127.0.0.1:18792';
let ws,calls=0;
async function mock(url,init){
  calls++;
  assert.equal(init.credentials,'include');
  assert.equal(init.redirect,'manual');
  if(url.endsWith('/models')){
    if(init.headers.Authorization==='Bearer EXPLICIT')return Response.json({data:[{id:'explicit'}]});
    assert.equal(init.headers.Authorization,undefined);
    if(calls===2)return new Response('<html>',{headers:{'content-type':'text/html'}});
    if(calls===9)return Response.json({error:'private details'},{status:401});
    return Response.json({data:[{id:'GLM-5.3',privateInfo:'not forwarded'},{id:'unconfigured'}]})
  }
  assert(url.endsWith('/chat/completions'));
  assert.equal(init.headers.Authorization,'Bearer EXAMPLE');
  const input=JSON.parse(init.body);
  if(input.messages.length){
    assert.equal(input.stream,false);
    assert(!('stream_options' in input));
    const finish_reason=input.messages[0].content;
    if(finish_reason==='cut')return new Response('{"choices":[{"message":{"content":"partial"}',{headers:{'content-type':'application/json'}});
    if(finish_reason==='disconnect')return new Response(new ReadableStream({
      start(ctrl){ctrl.enqueue(new TextEncoder().encode('{"choices":[{"message":{"content":"partial"}'));},
      pull(ctrl){ctrl.error(new Error('simulated disconnect'))}
    }),{headers:{'content-type':'application/json'}});
    return Response.json({model:input.model,choices:[{message:{role:'assistant',reasoning_content:'mock',content:'测试'},finish_reason}],usage:{completion_tokens:2}});
  }
  if(!JSON.parse(init.body).stream)return Response.json({error:{message:'denied'}},{status:403});
  return new Response('data: 测试\n\ndata: [DONE]\n\n',{headers:{'content-type':'text/event-stream'}});
}
(async()=>{
 await once(server,'listening');
 assert.equal((await fetch(host+'/v1/models')).status,503);
 const ready=Promise.withResolvers();
 const handlers=[];
 const event={addListener:f=>handlers.push(f)};
 const chrome={action:{onClicked:event,setTitle(o){if(o.title.includes('已连接'))ready.resolve()}},runtime:{onStartup:event,onInstalled:event},alarms:{get:async()=>null,create:async()=>{},onAlarm:event}};
 let sockets=0;
 const sandbox={chrome,crypto:crypto.webcrypto,TextEncoder,btoa,AbortController,fetch:mock,setTimeout:()=>{},clearTimeout:()=>{},WebSocket:class extends WebSocket{constructor(){super('ws://127.0.0.1:18792/bridge',{origin:'chrome-extension://'+'a'.repeat(32)});sockets++;ws=this}}};
 const ctx=vm.createContext(sandbox);
 sandbox.importScripts=(...files)=>files.forEach(f=>vm.runInContext(fs.readFileSync('edge/'+f,'utf8'),ctx));
 sandbox.importScripts('open.js');
 await ready.promise;
 await Promise.all(handlers.map(f=>f({name:'hfut-local-reconnect'})));
 assert.equal(sockets,1);
 const get=()=>fetch(host+'/v1/models');
 assert.deepEqual((await (await get()).json()).data,[{id:'GLM-5.3',object:'model'}]);
 assert.equal((await get()).status,502);
 assert.equal((await fetch(host+'/v1/models',{headers:{Origin:'https://example.com'}})).status,403);
 assert.equal((await fetch(host+'/v1/other')).status,404);
 const post=(model,stream)=>fetch(host+'/v1/chat/completions',{method:'POST',headers:{Authorization:'Bearer EXAMPLE','Content-Type':'application/json'},body:JSON.stringify({model,stream,messages:[]})});
 assert.equal((await post('test',true)).status,400);
 assert.equal((await post('DeepSeek-V4.1-Flash',false)).status,403);
 assert.equal((await post('GLM-5.3-Flash',true)).status,403);
 const deep=(reason,model='DeepSeek-V4.1-Flash')=>fetch(host+'/v1/chat/completions',{method:'POST',headers:{Authorization:'Bearer EXAMPLE','Content-Type':'application/json'},body:JSON.stringify({model,stream:true,stream_options:{include_usage:true},messages:[{role:'user',content:reason}]})});
 assert.equal((await post('DeepSeek-V4.1-Flash',true)).status,403);
 const text=await (await deep('stop')).text();
 assert.match(text,/"content":"测试".*"finish_reason":"stop".*"completion_tokens":2.*\[DONE\]/s);
 assert.equal((await deep(null)).status,502);
 assert.match(await (await deep('length')).text(),/"finish_reason":"length"/);
 const tools=require('./runtime/complete-stream').toSse({choices:[{message:{tool_calls:[{id:'call1',type:'function',function:{name:'mock',arguments:'{}'}}]},finish_reason:'tool_calls'}]},'mock');
 assert.match(tools,/"index":0.*"finish_reason":"tool_calls".*\[DONE\]/s);
 assert.equal(calls,8);
 const denied=await get();
 assert.equal(denied.status,401);
 assert.doesNotMatch(await denied.text(),/WebVPN sign-in|private details/);
 assert.equal((await fetch(host+'/v1/chat/completions',{method:'POST'})).status,401);
 const explicit=await fetch(host+'/v1/models',{headers:{Authorization:'Bearer EXPLICIT'}});
 assert.equal((await explicit.json()).data[0].id,'explicit');
  assert.equal(calls,10);
 const meta=await (await fetch(host+'/healthz')).json();
 assert.equal(meta.service,'hfut-ai4s-relay');
 assert.equal(meta.lastClient.status,200);
 assert(!JSON.stringify(meta).includes("EXPLICIT"));
 assert.equal(meta.edge,true);
 for(const model of ['DeepSeek-V4.1-Flash','GLM-5.3','GLM-5.3-Flash','Qwen3.8-Flash']){
   const before=calls;
   for(const reason of ['cut','disconnect',null]){
     const res=await deep(reason,model);
     assert.equal(res.status,502);
     assert.doesNotMatch(await res.text(),/partial|\[DONE\]|"finish_reason"/);
   }
   for(const reason of ['stop','length']){
     const res=await deep(reason,model);
     assert.equal(res.status,200);
     assert.match(res.headers.get('content-type'),/^text\/event-stream/);
     const events=(await res.text()).trim().split('\n\n');
     assert.equal(events.pop(),'data: [DONE]');
     const frames=events.map(s=>JSON.parse(s.slice(6)));
     assert(frames.every(f=>f.model===model));
     const choices=frames.flatMap(f=>f.choices);
     assert.equal(choices.map(c=>c.delta.content||'').join(''),'测试');
     assert.deepEqual(choices.map(c=>c.finish_reason).filter(Boolean),[reason]);
     assert.equal(frames.at(-1).usage.completion_tokens,2);
   }
   assert.equal(calls-before,5);
   console.log('PASS',model,'cut, disconnect, missing finish, stop, length, no replay');
 }
  const endState=await (await fetch(host+'/healthz')).json();
 assert.equal(endState.lastClient.status,200);
 assert.equal(endState.active,0);
 assert(!JSON.stringify(endState).includes("EXAMPLE"));
 assert.equal((await get()).status,200);
 console.log('PASS no automatic auth; client key not persisted; no auth inherited by subsequent checks');
 console.log('PASS offline: pairing, GET, HTML rejection, origin, scope, model, 403, SSE');
})().catch(e=>{console.error(e);process.exitCode=1}).finally(()=>{ws?.terminate();server.close()});
