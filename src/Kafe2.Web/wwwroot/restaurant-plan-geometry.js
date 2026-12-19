// Floor and placement values are millimetres. Origin is the top-left in all locales.
const integer=(n,min,max)=>Number.isInteger(n)&&n>=min&&n<=max;
const epsilon=1e-7;
export function tableOutline({xMm,yMm,widthMm,depthMm,rotationDegrees}) {
    if(!integer(xMm,0,1000000)||!integer(yMm,0,1000000)||
       !integer(widthMm,100,30000)||!integer(depthMm,100,30000)||
       !integer(rotationDegrees,0,359)) return null;
    const theta=rotationDegrees*Math.PI/180, cos=Math.cos(theta), sin=Math.sin(theta);
    return [[-1,-1],[1,-1],[1,1],[-1,1]].map(([i,j])=>{
        const x=i*widthMm/2, y=j*depthMm/2;
        return [xMm+x*cos-y*sin,yMm+x*sin+y*cos];
    });
}
function collide(a,b) {
    for(const vertices of [a,b]) for(let i=0;i<2;i++) {
        const d=[vertices[i+1][0]-vertices[i][0],vertices[i+1][1]-vertices[i][1]];
        const norm=Math.hypot(...d), axis=[-d[1]/norm,d[0]/norm];
        const ranges=[a,b].map(points=>points.map(([x,y])=>x*axis[0]+y*axis[1]));
        if(Math.max(...ranges[0])<=Math.min(...ranges[1])+epsilon||
           Math.max(...ranges[1])<=Math.min(...ranges[0])+epsilon) return false;
    }
    return true;
}
// Preflight for the editor only; the server must check permissions, inventory and the current revision.
export function validateFloor({widthMm,heightMm}, placements) {
    if(!integer(widthMm,500,1000000)||!integer(heightMm,500,1000000)||
       !Array.isArray(placements)||placements.length>200)
        return [{reason:"invalidFloor"}];
    const records=[], seen=new Set(), errors=[];
    for(const [index,p] of placements.entries()){
        if(!p||typeof p.seatId!=="string"||p.seatId.length<1||p.seatId.length>64) {
            errors.push({index,reason:"invalidTable"}); continue;
        }
        const seatId=p.seatId, outline=tableOutline(p);
        if(seen.has(seatId)) {errors.push({seatId,reason:"duplicateTable"}); continue;}
        seen.add(seatId);
        if(!outline){errors.push({seatId,reason:"invalidPlacement"});continue;}
        if(p.xMm>=widthMm||p.yMm>=heightMm||
           outline.some(([x,y])=>x < -epsilon || y < -epsilon || x > widthMm+epsilon || y > heightMm+epsilon)){
            errors.push({seatId,reason:"outsideFloor"});continue;
        }
        for(const other of records)
            if(collide(outline,other.outline))errors.push({seatId,otherSeatId:other.seatId,reason:"overlap"});
        records.push({seatId,outline});
    }
    return errors;
}
