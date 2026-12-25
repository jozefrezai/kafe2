const colors=["background","surface","text","muted","primary","onPrimary","focus"];
const hex=/^#[0-9a-f]{6}$/i;
export const valid=p=>p&&["light","dark"].every(m=>colors.every(c=>hex.test(p[m]?.[c]??"")));
const key=k=>k.replace(/[A-Z]/g,c=>"-"+c.toLowerCase());
export const validReadability=value=>value==="standard"||value==="spacious";
export const validGeometry=value=>value==="standard"||value==="soft"||value==="flat";
export const validTypography=(family,size)=>(family==="vazir"||family==="system")&&(size==="standard"||size==="large");
export const validEffects=value=>["none","motion","glass","both"].includes(value);
export const validAccent=value=>value==null||["light","dark"].every(m=>hex.test(value[m]?.color??"")&&hex.test(value[m]?.onColor??""));
const validComponent=value=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&
    Object.keys(value).sort().join(",")==="dark,light"&&["light","dark"].every(m=>
        value[m]!==null&&typeof value[m]==="object"&&!Array.isArray(value[m])&&
        Object.keys(value[m]).sort().join(",")==="color,onColor"&&
        [value[m].color,value[m].onColor].every(c=>typeof c==="string"&&hex.test(c)));
export function paint(target,palette,readability="standard",geometry="standard",family="vazir",size="standard",effects="none",accent,accentPreset="base",components){
    if(!valid(palette)||!validReadability(readability)||!validGeometry(geometry)||!validTypography(family,size)||!validEffects(effects)||!validAccent(accent)||(components!=null&&![components.menu,components.card,components.chart].every(validComponent)))return false;
    for(const mode of ["light","dark"]){
        for(const c of colors)target.style.setProperty("--ui13-brand-"+mode+"-"+key(c),palette[mode][c]);
        target.style.setProperty("--ui13-brand-"+mode+"-accent",accent?.[mode].color??palette[mode].primary);
        target.style.setProperty("--ui13-brand-"+mode+"-on-accent",accent?.[mode].onColor??palette[mode].onPrimary);
        for(const [name,fallback] of [["menu",palette[mode].primary],["card",palette[mode].surface],["chart",palette[mode].primary]]){
            target.style.setProperty("--ui13-brand-"+mode+"-"+name,components?.[name]?.[mode].color??fallback);
            target.style.setProperty("--ui13-brand-"+mode+"-on-"+name,components?.[name]?.[mode].onColor??(name==="card"?palette[mode].text:palette[mode].onPrimary));
        }
    }
    target.toggleAttribute("data-brand-accent-custom",accentPreset!=="base"&&accent!=null);
    target.dataset.brandPalette=palette.id;
    target.dataset.brandReadability=readability;
    target.dataset.brandGeometry=geometry;
    target.dataset.brandFont=family;
    target.dataset.brandTextSize=size;
    target.dataset.brandEffects=effects;
    return true;
}
// All login branding content comes from fixed local text and static markup, never from a saved HTML or URL string.
const loginCopy=Object.freeze({
    welcome:["به کافه‌یاب خوش آمدید","از حساب خود به خدمات کافه‌یاب دسترسی دارید."],
    bushehr:["کافه‌یاب، همراه کافه‌های بوشهر","برای کافه‌ها و کافه‌دوستان بوشهر."]
});
const standardTitles={manager:"حساب همکاران کافه‌یاب",marketer:"حساب همکاران کافه‌یاب",
    owner:"حساب همکاران کافه‌یاب",customer:"از اینجا به میزت نزدیک‌تری"};
export const validIdentity=(story,mark)=>(story==="standard"||Object.hasOwn(loginCopy,story))&&
    (mark==="standard"||mark==="monogram");
export function identityCopy(surface,story){
    if(Object.hasOwn(loginCopy,story))return loginCopy[story];
    return [standardTitles[surface]??"کافه‌یاب",""];
}
export function makeLoginMark(preset){
    if(preset==="monogram"){
        const node=document.createElement("span");
        node.className="ui13-login-monogram";node.textContent="ک";
        node.setAttribute("aria-hidden","true");return node;
    }
    const node=document.createElement("img");
    node.src="/cafe-icon.svg";node.width=56;node.height=56;node.alt="";return node;
}
// Decorative login art is built entirely from local CSS, without any media URL or uploaded data.
export const validArt=(preset)=>["none","coast","coffee"].includes(preset);
export function makeLoginArt(preset){
    if(!validArt(preset)||preset==="none")return null;
    const art=document.createElement("span");
    art.className="ui13-login-art";
    art.dataset.art=preset;
    art.setAttribute("aria-hidden","true");
    return art;
}
// Favicon choices are trusted bundled assets only, independent of decorative branding in the page.
const tabIcons=Object.freeze({standard:"/cafe-icon.svg",cup:"/ui13-login-icon-cup.svg"});
export const validTabIcon=preset=>Object.hasOwn(tabIcons,preset);
export const tabIconPath=preset=>validTabIcon(preset)?tabIcons[preset]:tabIcons.standard;
function applyTabIcon(preset){
    if(!validTabIcon(preset))return;
    let link=document.getElementById("ui13-role-favicon");
    if(!link){
        link=document.createElement("link");link.id="ui13-role-favicon";
        link.rel="icon";link.type="image/svg+xml";link.setAttribute("sizes","any");
        document.head.append(link);
    }
    const href=tabIconPath(preset);
    if(link.getAttribute("href")!==href)link.href=href;
}
const originalHeadlines=new WeakMap();
function applyIdentity(surface,story,mark,art){
    if(!validIdentity(story,mark)||!validArt(art))return;
    const target=document.querySelector(".role-signin .role-story");
    if(!target)return;
    const heading=target.querySelector("h2");
    const previousMark=target.querySelector(':scope > img[src="/cafe-icon.svg"], :scope > .ui13-login-monogram');
    const [title,slogan]=identityCopy(surface,story);
    if(heading){
        if(!originalHeadlines.has(heading))originalHeadlines.set(heading,heading.textContent);
        heading.textContent=story==="standard"?originalHeadlines.get(heading):title;
        let line=target.querySelector(":scope > .ui13-login-slogan");
        if(slogan){
            if(!line){line=document.createElement("p");line.className="ui13-login-slogan";heading.after(line);}
            line.textContent=slogan;
        }else line?.remove();
    }
    if(previousMark && (previousMark.matches(".ui13-login-monogram")!==(mark==="monogram")))
        previousMark.replaceWith(makeLoginMark(mark));
    const previousArt=target.querySelector(":scope > .ui13-login-art");
    if(previousArt?.dataset.art!==art){
        const nextArt=makeLoginArt(art);
        if(nextArt && previousArt)previousArt.replaceWith(nextArt);
        else if(nextArt)target.append(nextArt);
        else previousArt?.remove();
    }
}
const roleForDocument=()=>document.body.dataset.role||"customer";
// The public response represents a single stored appearance revision. Validate every
// consumed field before changing any part of the role document.
const appearancePaletteIds=new Set(["ocean","cyan","emerald","plum","amber","slate","orange","espresso","blackgold"]);
const colorPreset=value=>value==="base"||appearancePaletteIds.has(value);
function completePublicAppearance(data,surface){
    const palette=data?.palette,accent=data?.accent;
    return data?.surface===surface&&Number.isInteger(data.revision)&&data.revision>=0&&data.revision<=2147483647&&
        appearancePaletteIds.has(palette?.id)&&valid(palette)&&["light","dark"].every(mode=>colors.every(c=>typeof palette[mode][c]==="string"))&&
        accent!=null&&validAccent(accent)&&["light","dark"].every(mode=>typeof accent[mode].color==="string"&&typeof accent[mode].onColor==="string")&&
        colorPreset(data.primaryPreset)&&colorPreset(data.accentPreset)&&[data.menuPreset,data.cardPreset,data.chartPreset].every(colorPreset)&&[data.menu,data.card,data.chart].every(validComponent)&&validReadability(data.readability)&&validGeometry(data.geometry)&&
        validTypography(data.fontFamily,data.textSize)&&validEffects(data.effects)&&typeof data.storyPreset==="string"&&validIdentity(data.storyPreset,data.markPreset)&&
        validArt(data.artPreset)&&typeof data.tabIconPreset==="string"&&validTabIcon(data.tabIconPreset);
}
let brandRequest=0;
export async function applyBrand(surface){
    if(surface!==roleForDocument()||!["manager","owner","marketer","customer"].includes(surface))return;
    const generation=++brandRequest;
    try{
        const r=await fetch("/ui13/appearance/"+surface,{cache:"no-store",credentials:"same-origin",redirect:"error"});
        if(r.status===200&&!r.redirected&&r.headers.get("content-type")?.split(";",1)[0].trim().toLowerCase()==="application/json"){
            const raw=await r.text();
            if(raw.length===0||raw.length>8192)return;
            const data=JSON.parse(raw);
            if(generation!==brandRequest||roleForDocument()!==surface||!completePublicAppearance(data,surface))return;
            if(paint(document.documentElement,data.palette,data.readability,data.geometry,data.fontFamily,data.textSize,data.effects,data.accent,data.accentPreset,{menu:data.menu,card:data.card,chart:data.chart})){
                applyIdentity(surface,data.storyPreset,data.markPreset,data.artPreset);applyTabIcon(data.tabIconPreset);
            }
        }
    }catch{/* The built-in appearance stays available. */}
}
// The site-wide preference selected on the map also applies to the dedicated role login.
const themeKey="kafe2-color-mode";
function chooseTheme(value){
    document.documentElement.dataset.theme=value==="light"||value==="dark"?value:"auto";
}
try{chooseTheme(localStorage.getItem(themeKey));}catch{chooseTheme(null);}
window.addEventListener("storage",event=>{
    if(event.key===themeKey||event.key===null)chooseTheme(event.key===null?null:event.newValue);
});
applyTabIcon("standard");
void applyBrand(document.body.dataset.role||"customer");
