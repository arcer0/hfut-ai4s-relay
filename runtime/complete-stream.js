'use strict';
// Only convert complete responses. A lost upstream connection is never a stop signal.
function toSse(reply, model) {
  const choices=reply?.choices;
  if(!Array.isArray(choices)||!choices.length||reply.error)throw Error('Missing completion');
  const base={id:reply.id||'chatcmpl-'+require('node:crypto').randomUUID(),
    object:'chat.completion.chunk',created:reply.created??Math.floor(Date.now()/1000),model:reply.model||model};
  const frames=[];
  for(const [i,c] of choices.entries()){
    const index=c.index??i, msg=c.message;
    if(!msg||typeof c.finish_reason!=='string'||!c.finish_reason)throw Error('Missing finish reason');
    const emit=(delta,finish_reason=null)=>frames.push({...base,choices:[{index,delta,finish_reason}]});
    emit({role:msg.role||'assistant'});
    if(msg.reasoning_content)emit({reasoning_content:msg.reasoning_content});
    if(msg.content)emit({content:msg.content});
    if(msg.refusal)emit({refusal:msg.refusal});
    if(msg.tool_calls?.length)emit({tool_calls:msg.tool_calls.map((t,index)=>({...t,index:t.index??index}))});
    if(msg.function_call)emit({function_call:msg.function_call});
    emit({},c.finish_reason);
  }
  if(reply.usage)frames.push({...base,choices:[],usage:reply.usage});
  return frames.map(f=>'data: '+JSON.stringify(f)+'\n\n').join('')+'data: [DONE]\n\n';
}
module.exports={toSse};
