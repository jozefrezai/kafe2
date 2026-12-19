const assert=require("node:assert/strict");
const fs=require("node:fs");
const path=require("node:path");
(async()=>{
 const moduleBody=fs.readFileSync(path.join(__dirname,"../src/Kafe2.Web/wwwroot/restaurant-plan-geometry.js"));
 const {tableOutline,validateFloor}=await import("data:text/javascript;base64,"+moduleBody.toString("base64"));
 const floor={widthMm:4500,heightMm:3000};
 const table=(seatId,xMm=1000,yMm=1000,rotationDegrees=0)=>({seatId,xMm,yMm,widthMm:1000,depthMm:500,rotationDegrees});
 const lines=[
  ["aligned corners",()=>assert.deepEqual(tableOutline(table("a")),[[500,750],[1500,750],[1500,1250],[500,1250]])],
  ["valid layout",()=>assert.deepEqual(validateFloor(floor,[table("a"),table("b",2500)]),[])],
  ["adjacent table edges are not overlap",()=>assert.deepEqual(validateFloor(floor,[table("a"),table("b",2000)]),[])],
  ["rotated table overlap",()=>assert.deepEqual(validateFloor(floor,[table("a"),table("b",1450,1000,45)]),[{seatId:"b",otherSeatId:"a",reason:"overlap"}])],
  ["rotated separated table",()=>assert.deepEqual(validateFloor(floor,[table("a"),table("b",1950,1650,45)]),[])],
  ["rotated edge protrusion",()=>assert.equal(validateFloor(floor,[table("a",350,950,45)])[0].reason,"outsideFloor")],
  ["duplicate existing table identity",()=>assert.equal(validateFloor(floor,[table("a"),table("a",2500)])[0].reason,"duplicateTable")],
  ["invalid rotation not coerced",()=>assert.equal(validateFloor(floor,[table("a",1000,1000,360)])[0].reason,"invalidPlacement")],
  ["invalid floor not coerced",()=>assert.deepEqual(validateFloor({widthMm:"4500",heightMm:3000},[]),[{reason:"invalidFloor"}])],
 ];
 for(const [label,check] of lines){check();console.log("PASS: "+label);}
})().catch(err=>{console.error(err);process.exitCode=1;});
