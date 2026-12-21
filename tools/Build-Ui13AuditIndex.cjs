
const fs=require('node:fs'),path=require('node:path');
const dir='docs/Reports/UI-13';
const traces=fs.readdirSync(dir).filter(n=>/^STEP-01-[A-Z]+-TRACE\.md$/.test(n)).sort();
const known = new Map(), references = new Map(), historical = [];
for(const filename of traces) fs.readFileSync(path.join(dir,filename),'utf8').split(/\r?\n/).forEach((line,i)=>{
 if(!/^\|\s*(?:[PT]\d{2}-|\d{2}:BUILD-)/.test(line)) return;
 for(const id of (line.split('|')[1].match(/\b(?:[PT]\d{2}(?:-[A-Z0-9]+)+|\d{2}:BUILD(?:-[A-Z0-9]+)+)\b/g)||[])){
   if(!references.has(id))references.set(id,[]);
   references.get(id).push({file:filename,line:i+1});
 }
});
const missingEvidence=[], missingFiles=new Set(), phases=[];
for(let n=1;n<=12;n++){
 const phase=String(n).padStart(2,'0'), file='docs/Reports/PHASE-'+phase+'.json';
 const report=JSON.parse(fs.readFileSync(file,'utf8').replace(/^\uFEFF/,''));
 const evidence=new Map(report.evidence.map(e=>[e.id,e]));
 let total=0, linked=0;
 for(const c of report.checks.filter(c=>c.required)){
  if(historical.some(x=>x.phase===phase&&x.id===c.id))throw Error('duplicate within phase '+phase+':'+c.id);
  if(c.result!=='VERIFIED')throw Error('historical result changed: '+c.id);
  const items=[];
  for(const key of c.evidenceIds||[]){
   const e=evidence.get(key);
   if(!e){missingEvidence.push({control:c.id,key});continue;}
   if(!e.path||!fs.existsSync(e.path))missingFiles.add(e.path||key);
   items.push({id:key,path:e.path,kind:e.kind});
  }
  const scoped=phase+":"+c.id; const doc=[...(references.get(c.id)||[]),...(references.get(scoped)||[])];
  historical.push({key:phase+':'+c.id,id:c.id,phase,report:file,label:c.title||c.label||null,historicalEvidence:items,traceReferences:doc,auditStatus:doc.length?'PartialOrDetailedTrace':'NeedsSpecificTrace'});
  known.set(c.id,true); known.set(scoped,true);total++; if(doc.length)linked++;
 }
 phases.push({phase,required:total,withOneOrMoreDetailedReferences:linked,withoutDetailedReferences:total-linked});
}
const unknownControlReferences=[...references.keys()].filter(k=>!known.has(k));
if(historical.length!==300||missingEvidence.length||missingFiles.size||unknownControlReferences.length)throw Error(JSON.stringify({total:historical.length,missingEvidence,missingFiles:[...missingFiles],unknownControlReferences}));
const linked=historical.filter(x=>x.traceReferences.length).length;
const distinctEvidenceFiles=new Set(historical.flatMap(c=>c.historicalEvidence.map(e=>e.path))).size;
fs.writeFileSync(path.join(dir,'STEP-01-CONTROL-INDEX.json'),JSON.stringify({
  declaration:'Historical pointers only. File existence checked; no old test re-executed by this index. A link does not assert full coverage of compound requirements.',
  total:historical.length, withDetailedReferences:linked, withoutDetailedReferences:historical.length-linked,distinctEvidenceFiles,phases,controls:historical
},null,2)+'\n');
console.log(JSON.stringify({total:historical.length, linked,unlinked:historical.length-linked,distinctEvidenceFiles,phases}));

