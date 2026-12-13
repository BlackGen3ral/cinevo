export {AccountStore} from './accounts.mjs';
import {accountApi} from './accounts.mjs';
import {importCatalog,ImportError,boundedText,fetchPublic,loadDownloads} from './importer.mjs';
import html from './index.html';
const security={'X-Content-Type-Options':'nosniff','Referrer-Policy':'no-referrer','Cache-Control':'no-store','Permissions-Policy':'camera=(), microphone=(), geolocation=()'};
function json(value,status=200){return Response.json(value,{status,headers:security});}
function catalogItem(row){return {...JSON.parse(row.data),id:row.id,added:row.created_at};}
function sessionKey(request){const bearer=(request.headers.get('Authorization')||'').replace(/^Bearer /,'');const cookie=(request.headers.get('Cookie')||'').match(/(?:^|;\s*)cinevo_session=([a-f0-9]{64})(?:;|$)/)?.[1]||'';const key=bearer||cookie;return /^[a-f0-9]{64}$/.test(key)?key:'';}
function newKey(){return [...crypto.getRandomValues(new Uint8Array(32))].map(b=>b.toString(16).padStart(2,'0')).join('');}
function sessionCookie(key){return `cinevo_session=${key}; Path=/; HttpOnly; Secure; SameSite=Strict; Max-Age=31536000`;}
async function ownerHash(key){return [...new Uint8Array(await crypto.subtle.digest('SHA-256',new TextEncoder().encode(key)))].map(b=>b.toString(16).padStart(2,'0')).join('');}
export default {async fetch(request,env){
 try{
  const url=new URL(request.url);
  if(url.pathname==='/health'&&request.method==='GET')return json({ok:true,app:'Cinevo Portal'});
  if(url.pathname==='/'&&['GET','HEAD'].includes(request.method))return new Response(request.method==='HEAD'?null:html,{headers:{...security,'Set-Cookie':sessionCookie(sessionKey(request)||newKey()),'Content-Type':'text/html; charset=utf-8','Content-Security-Policy':"default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; media-src https:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'"}});
  if(url.pathname==='/robots.txt')return new Response('User-agent: *\nDisallow: /',{headers:{'Content-Type':'text/plain'}});
  if(!url.pathname.startsWith('/api/'))return json({error:'Página não encontrada.'},404);
  const origin=request.headers.get('Origin');if(origin&&origin!==url.origin)return json({error:'Origem inválida.'},403);
  if(url.pathname.startsWith('/api/account/'))return await accountApi(request,env,json);
  if(url.pathname==='/api/session'&&request.method==='POST'){
   let body;try{body=JSON.parse(await boundedText(request,512));}catch{throw new ImportError('Conexão inválida.');}
   if(!/^[a-f0-9]{64}$/.test(body.connection||''))throw new ImportError('Conexão inválida.');
   return Response.json({ok:true},{headers:{...security,'Set-Cookie':sessionCookie(body.connection)}});
  }
  const key=sessionKey(request);if(!key)return json({error:'Abra o portal no navegador para iniciar sua coleção.'},401);const owner=await ownerHash(key);
  if(url.pathname==='/api/connection'&&request.method==='GET')return json({endpoint:url.origin,key});
  if(url.pathname==='/api/downloads'&&request.method==='POST'){
   let data;try{data=JSON.parse(await boundedText(request,8192));}catch{throw new ImportError('Endereço inválido.');}
   if(typeof data?.url!=='string'||data.url.length>4000)throw new ImportError('Informe o endereço da origem.');
   return json({options:await loadDownloads(data.url)});
  }
  if(url.pathname==='/api/items'&&request.method==='GET'){
   if(url.searchParams.has('cursor')){
    const cursor=url.searchParams.get('cursor');
    let before,id;
    if(cursor){
     [before,id]=cursor.split('|');
     if(!/^[a-f0-9]{64}$/.test(id||'')||!/^[\dTZ:.-]{10,30}$/.test(before)||cursor!==before+'|'+id)
      throw new ImportError('Página inválida.');
    }
    const size=400;
    const base='SELECT id,data,created_at FROM catalog_items WHERE owner_hash=?';
    const order=' ORDER BY created_at DESC,id DESC LIMIT ?';
    const query=cursor?env.DB.prepare(base+' AND (created_at,id)<(?,?)'+order).bind(owner,before,id,size+1):
     env.DB.prepare(base+order).bind(owner,size+1);
    const {results}=await query.all(),last=results[size-1];
    return json({items:results.slice(0,size).map(catalogItem),nextCursor:results.length>size?last.created_at+'|'+last.id:null});
   }
   const paged = url.searchParams.has('offset');
   const offset = Number(url.searchParams.get('offset') || 0);
   if (!Number.isSafeInteger(offset) || offset < 0) throw new ImportError('Página inválida.');
   const size = paged ? 200 : 1000;
   const {results}=await env.DB.prepare('SELECT id,data,created_at FROM catalog_items WHERE owner_hash=? ORDER BY created_at DESC,id DESC LIMIT ? OFFSET ?').bind(owner,size+1,offset).all();
   const hasMore = results.length > size;
   return json({items:results.slice(0,size).map(catalogItem),limitReached:hasMore,nextOffset:hasMore?offset+size:null});
  }
  if((url.pathname==='/api/import'||url.pathname==='/api/import-local')&&request.method==='POST'){
   const desktop=url.pathname==='/api/import-local';
   const text=await boundedText(request,8192);let data;try{data=JSON.parse(text);}catch{throw new ImportError('Endereço inválido.');}
   if(typeof data.url!=='string'||data.url.length>4000)throw new ImportError('Cole o endereço da página.');
   // Old desktop clients retry partial batches without advancing the cursor or syncing D1.
   if(!desktop && request.headers.has('Authorization')){
    const message='Atualize o Cinevo para continuar a importação no PC sem gravar no portal.';
    return json({count:0,changed:0,next:'',pages:0,partial:message,message});
   }
   if(!desktop && data.saveToPortal!==true)
    return json({error:'Recarregue o portal para confirmar a importação.'},409);
   const {items:imported,next,partial,total,pages,totalPages}=await importCatalog(data.url,{catalogPage:data.continuation===true});
   const statements=[],items=[];
   for(const item of imported){
    const identity = item.canonicalSource ? item.sourceUrl : item.sourceUrl+'|'+item.title.toLowerCase();
    const key=await crypto.subtle.digest('SHA-256',new TextEncoder().encode(owner+'|'+identity));const id=[...new Uint8Array(key)].map(b=>b.toString(16).padStart(2,'0')).join('');
    const available = Object.fromEntries(Object.entries(item).filter(([name, value]) => name !== 'canonicalSource' && value !== '' && value != null));
    if (item.canonicalSource) available.catalogSource = 'wordpress';
    if(desktop){
     items.push({...available,id});
     continue;
    }
    statements.push(env.DB.prepare(`INSERT INTO catalog_items(id,owner_hash,source_url,title,data,created_at)
      VALUES(COALESCE((SELECT id FROM catalog_items WHERE owner_hash=? AND source_url=?
        AND (?=1 OR json_extract(data,'$.catalogSource')='wordpress') ORDER BY created_at,id LIMIT 1),?),?,?,?,?,?)
      ON CONFLICT DO UPDATE SET data=json_patch(catalog_items.data, excluded.data)
      WHERE catalog_items.data <> json_patch(catalog_items.data, excluded.data)`)
      .bind(owner,item.sourceUrl,item.canonicalSource?1:0,id,owner,item.sourceUrl,item.title,JSON.stringify(available),new Date().toISOString()));
   }
   if(desktop) return json({items,count:items.length,next,partial,total,pages,totalPages,
    message:items.length+' títulos processados no PC.'});
   let changed=0;
   for(let start=0;start<statements.length;start+=40){
    const results=await env.DB.batch(statements.slice(start,start+40));
    for(const {meta} of results) changed+=meta.changes;
   }
   const count = imported.length;
   const savedLink = count === 1 && imported[0].linkOnly;
   const message = savedLink?'Salvamos o link da página. Nenhum filme foi identificado. Tente o endereço de um filme específico.':`${count} ${count===1?'título processado':'títulos processados'}.`;
   return json({count,changed,next,message,partial,total,pages,totalPages});
  }
  const match=url.pathname.match(/^\/api\/items\/([a-f0-9]{64})(\/cover|\/downloads)?$/);
  if(match&&request.method==='DELETE'&&!match[2]){await env.DB.prepare('DELETE FROM catalog_items WHERE id=? AND owner_hash=?').bind(match[1],owner).run();return json({ok:true});}
  if(match&&match[2]==='/downloads'&&request.method==='GET'){
   const row=await env.DB.prepare('SELECT data FROM catalog_items WHERE id=? AND owner_hash=?').bind(match[1],owner).first();
   if(!row)return json({error:'Título não encontrado na coleção do portal.'},404);
   const item=JSON.parse(row.data);
   const options=item.downloadUrl===item.sourceUrl ? [] : await loadDownloads(item.sourceUrl);
   if(item.downloadUrl&&!options.some(option=>option.url===item.downloadUrl))
    options.unshift({url:item.downloadUrl,label:'Baixar arquivo',kind:'file'});
   return json({options});
  }
  if(match&&match[2]==='/cover'&&request.method==='GET'){
   const row=await env.DB.prepare('SELECT data FROM catalog_items WHERE id=? AND owner_hash=?').bind(match[1],owner).first();if(!row)return json({error:'Capa não encontrada.'},404);
   const item=JSON.parse(row.data);if(!item.coverUrl)return new Response(null,{status:404,headers:security});
   const {response}=await fetchPublic(item.coverUrl);if(!response.ok||!/^image\/(jpeg|png|webp|gif)(;|$)/i.test(response.headers.get('content-type')||'')){await response.body?.cancel();return new Response(null,{status:404,headers:security});}
   const data=await boundedTextBytes(response,5*1024*1024);return new Response(data,{headers:{...security,'Content-Type':response.headers.get('content-type'),'Cache-Control':'private, max-age=86400'}});
  }
  return json({error:'Operação não encontrada.'},404);
 }catch(e){if(e instanceof ImportError)return json({error:e.message},e.status);const details=String(e?.cause?.message||e?.message||'');const reason=/quota|daily|exceeded.*limit|too many/i.test(details)?'quota':/schema|column|table|syntax/i.test(details)?'sql':/timeout|timed out/i.test(details)?'timeout':/overload|reset|unavailable|internal|network/i.test(details)?'backend':/D1_/i.test(details)?'database':'runtime';console.error(JSON.stringify({event:'request_failed',type:e?.name||'Error',reason}));return reason==='quota' ? json({error:'O portal atingiu um limite temporário do banco de dados.'},503) : json({error:'Não foi possível concluir agora. Tente novamente.'},502);}
}};
async function boundedTextBytes(response,max){const reader=response.body.getReader();const chunks=[];let total=0;try{while(true){const {done,value}=await reader.read();if(done)break;total+=value.byteLength;if(total>max)throw new ImportError('Imagem grande demais.',413);chunks.push(value);}}finally{await reader.cancel();}const bytes=new Uint8Array(total);let offset=0;for(const c of chunks){bytes.set(c,offset);offset+=c.length;}return bytes;}
