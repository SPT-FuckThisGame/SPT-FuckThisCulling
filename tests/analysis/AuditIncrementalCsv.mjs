import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
const source=process.argv[2];
if(!source)throw Error('Usage: node tests/analysis/AuditIncrementalCsv.mjs <runtime.csv> [output.json]');
const output=process.argv[3]||path.join(fileURLToPath(new URL('../../artifacts/test-output/',import.meta.url)),path.basename(source).replace('.csv','-audit.json'));
const lines=fs.readFileSync(source,'utf8').trim().split(/\r?\n/),header=lines.shift().split(',');
const rows=lines.map(l=>Object.fromEntries(l.split(',').map((v,i)=>[header[i],Number.isNaN(Number(v))&&v!=='NaN'?v:Number(v)])));
if(rows.some(r=>Object.keys(r).length!==header.length))throw Error('CSV shape mismatch');
const active=rows.filter(r=>r.mode==='D'&&!r.frozen);
const metrics=['frameMs','prepMs','consumeMs','decodeMs','applyMs','callbackMs','coverageSafetyMs','changedRenderers','decodedWords','confirmationVisits','newHides','newRestores','pendingAdmissions','pendingHides','sourceTranslationMetres','sourceRotationDegrees','decodeSetupMs','packedScanMs','classificationMs','confirmationMs','diagnosticDecodeMs','restoreMs','hideApplyMs','actionableRenderers','scannedWords'];
function stats(rs,k){let vs=rs.map(r=>r[k]).filter(Number.isFinite).sort((a,b)=>a-b);return vs.length?{mean:vs.reduce((a,b)=>a+b,0)/vs.length,p50:vs[Math.floor((vs.length-1)*.5)],p95:vs[Math.floor((vs.length-1)*.95)],p99:vs[Math.floor((vs.length-1)*.99)],max:vs.at(-1)}:null;}
function report(rs){return {n:rs.length,frameStart:rs[0]?.frame,frameEnd:rs.at(-1)?.frame,metrics:Object.fromEntries(metrics.map(k=>[k,stats(rs,k)])),totals:Object.fromEntries(['newHides','newRestores','confirmationVisits','changedRenderers','actionableRenderers'].map(k=>[k,rs.reduce((s,r)=>s+(r[k]||0),0)]))};}
function range(k){return {first:active[0]?.[k],last:active.at(-1)?.[k],min:Math.min(...active.map(r=>r[k])),max:Math.max(...active.map(r=>r[k]))};}
const still=r=>r.sourceTranslationMetres===0&&r.sourceRotationDegrees===0;
const buckets={all:active,exactStill:active.filter(still),poseNearStill:active.filter(r=>r.sourceTranslationMetres<=.001&&r.sourceRotationDegrees<=.1),moving:active.filter(r=>!still(r)),walkLowTurn:active.filter(r=>r.sourceTranslationMetres>.01&&r.sourceRotationDegrees<=.5),turning:active.filter(r=>r.sourceRotationDegrees>.5),turningOver8:active.filter(r=>r.sourceRotationDegrees>8),noWrites:active.filter(r=>r.newHides===0&&r.newRestores===0),manyDeltas:active.filter(r=>r.changedRenderers>=10000),fewDeltas:active.filter(r=>r.changedRenderers<1000)};
const counters=['classificationResets','incrementalPoseResults','staleExpiryRestores','otherRestorations','coverageInvalidations','readbackErrors','busyDrops','startupSuppressed','stabilityViewResets','stabilizedVisible','nativeJitterCycle','effectiveConfirmation'];
const result={source,headers:header.length,activeRows:active.length,buckets:Object.fromEntries(Object.entries(buckets).map(([k,v])=>[k,report(v)])),counters:Object.fromEntries(counters.map(k=>[k,range(k)])),poseHoldFramesWithHides:active.filter(r=>r.rejectionReason!=='none'&&r.newHides>0),worstDecode:[...active].sort((a,b)=>b.decodeMs-a.decodeMs).slice(0,10),worstRestore:[...active].sort((a,b)=>b.newRestores-a.newRestores).slice(0,10),windows:[]};
for(let i=0;i<active.length;i+=100)result.windows.push({...report(active.slice(i,i+100)),still:active.slice(i,i+100).filter(still).length});
fs.mkdirSync(path.dirname(output),{recursive:true});fs.writeFileSync(output,JSON.stringify(result,null,2));
console.log(JSON.stringify({counters:result.counters,holdFramesWithHides:result.poseHoldFramesWithHides.length,buckets:Object.fromEntries(Object.entries(result.buckets).map(([k,v])=>[k,{n:v.n,consume:v.metrics.consumeMs,decode:v.metrics.decodeMs,apply:v.metrics.applyMs,changes:v.metrics.changedRenderers,confirmationVisits:v.totals.confirmationVisits,newRestores:v.totals.newRestores}])),windows:result.windows.map(w=>({start:w.frameStart,end:w.frameEnd,still:w.still,consume:w.metrics.consumeMs.mean,decode:w.metrics.decodeMs.mean,changed:w.metrics.changedRenderers.mean}))},null,2));
