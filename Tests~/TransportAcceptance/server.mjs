
import http from 'node:http';
import fs from 'node:fs';
const blob = Buffer.alloc(512*1024, 97);
const counts={};
const srv=http.createServer((req,res)=>{
 const u=new URL(req.url,'http://127.0.0.1');
 if (u.pathname === '/observe') {
   const event = name => fs.appendFileSync(process.argv[2] + '.events', Date.now() + ' ' + name + '\n');
   event('received');
   res.on('finish', () => event('sent'));
   const delay = u.searchParams.get('case') === 'pending' ? 22000 : 450;
   const timer = setTimeout(() => res.end('observed'), delay);
   res.on('close', () => { clearTimeout(timer); event('closed'); });
   return;
 }
 const key=u.searchParams.get('id');
 if(key)counts[key]=(counts[key]??0)+1;
 if(u.pathname==='/count'){ res.end(String(counts[u.searchParams.get('key')]??0)); return; }
 if(u.pathname==='/stall'){ const t=setTimeout(()=>res.end('late'),12000);res.on('close',()=>clearTimeout(t));return; }
 if(u.pathname==='/redirect'){res.writeHead(302,{Location:'/ok'});res.end('redirect');return;}
 if(u.pathname==='/missing'){res.writeHead(404,{'X-Fixture':'missing'});res.end('missing');return;}
 if(u.pathname==='/fail'){res.writeHead(503);res.end('try later');return;}
 if(u.pathname==='/blob'){res.writeHead(200,{'Content-Length':blob.length});res.end(blob);return;}
 if(u.pathname==='/slow'){
   res.writeHead(200,{'Content-Length':blob.length});
   res.write(blob.subarray(0,8192));
   let sent=8192;
   const timer=setInterval(()=>{
    const next=Math.min(sent+8192,blob.length);
    res.write(blob.subarray(sent,next));sent=next;
    if(sent===blob.length){clearInterval(timer);res.end();}
   },150);
   res.on('close',()=>clearInterval(timer));return;
 }
 if(u.pathname==='/echo'){const c=[];req.on('data',b=>c.push(b));req.on('end',()=>res.end(Buffer.concat(c)));return;}
 res.writeHead(200,{'X-Fixture':'ok','Content-Type':'text/plain; charset=utf-8'});res.end('ok');
});
srv.listen(0,'127.0.0.1',()=>fs.writeFileSync(process.argv[2],String(srv.address().port)));
