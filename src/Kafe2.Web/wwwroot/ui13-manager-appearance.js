import {paint,valid,validReadability,validGeometry,validTypography,validEffects,validAccent,validIdentity,validArt,validTabIcon,tabIconPath,identityCopy,makeLoginMark,makeLoginArt,applyBrand} from "./ui13-brand.js";
const base="/ui13/organization/manager/appearance";
const surfaces={manager:"مدیر",marketer:"بازاریاب",owner:"کافه‌دار",customer:"مشتری"};
const palettes={ocean:"آبی",cyan:"فیروزه‌ای",emerald:"سبز",plum:"بنفش",amber:"کهربایی",slate:"خاکستری",orange:"نارنجی",espresso:"اسپرسو",blackgold:"مشکی طلایی"};
const readings={standard:"استاندارد",spacious:"درشت‌تر و با فاصله بیشتر"};
function el(tag,props={},text=""){
    const node=document.createElement(tag);
    for(const [k,v] of Object.entries(props))node.setAttribute(k,v);
    if(text)node.textContent=text;
    return node;
}
const call=(path,data)=>fetch(base+path,data?{method:"POST",cache:"no-store",credentials:"same-origin",redirect:"error",headers:{"Content-Type":"application/json"},body:JSON.stringify(data)}:{cache:"no-store",credentials:"same-origin",redirect:"error"});
const exact=(value,keys)=>value!==null&&typeof value==="object"&&!Array.isArray(value)&&Object.keys(value).sort().join(",")===keys;
const rowKeys="accent,accentPreset,artPreset,card,cardPreset,chart,chartPreset,effects,fontFamily,geometry,markPreset,menu,menuPreset,palette,primaryPreset,readability,storyPreset,surface,tabIconPreset,textSize";
const storedKeys=rowKeys.split(",").concat("revision").sort().join(",");
const previewKeys=rowKeys.split(",").concat("persisted").sort().join(",");
const colorKeys="background,focus,muted,onPrimary,primary,surface,text";
const hexValues=(value,keys)=>exact(value,keys)&&Object.values(value).every(v=>typeof v==="string"&&/^#[a-f0-9]{6}$/i.test(v));
const paletteShape=p=>exact(p,"dark,id,light")&&["dark","light"].every(mode=>hexValues(p[mode],colorKeys));
const accentShape=a=>exact(a,"dark,light")&&["dark","light"].every(mode=>hexValues(a[mode],"color,onColor"));
const defaults={palette:"ocean",primaryPreset:"base",accentPreset:"base",menuPreset:"base",cardPreset:"base",chartPreset:"base",readability:"standard",geometry:"standard",fontFamily:"vazir",textSize:"standard",effects:"none",storyPreset:"standard",markPreset:"standard",artPreset:"none",tabIconPreset:"standard"};
const matches=(row,data)=>Object.keys(defaults).every(key=>(key==="palette"?row.palette.id:row[key])===data[key]);

export function mount(account,onUnauthorized){
    if(!account||document.body.dataset.role!=="manager")return;
    const nav=el("button",{id:"manager-appearance-open",type:"button",class:"secondary","aria-expanded":"false","aria-controls":"manager-appearance-panel"},"ظاهر پنل‌ها");
    const panel=el("section",{id:"manager-appearance-panel",hidden:"","aria-labelledby":"manager-appearance-title"});
    const title=el("h3",{id:"manager-appearance-title",tabindex:"-1"},"رنگ پنل‌ها");
    const form=el("form",{class:"ops-form ui13-appearance-form"});
    const surface=el("select",{id:"manager-appearance-surface"});
    const palette=el("select",{id:"manager-appearance-palette"});
    const primary=el("select",{id:"manager-appearance-primary"});
    const accent=el("select",{id:"manager-appearance-accent"});
    const menu=el("select",{id:"manager-appearance-menu-color"}),card=el("select",{id:"manager-appearance-card-color"}),chart=el("select",{id:"manager-appearance-chart-color"});
    for(const select of [primary,accent,menu,card,chart]){
        select.append(el("option",{value:"base"},"همان رنگ قالب"));
        for(const [value,name] of Object.entries(palettes))select.append(el("option",{value},name));
    }
    const validColorPreset=value=>value==="base"||typeof value==="string"&&Object.hasOwn(palettes,value);
    const readability=el("select",{id:"manager-appearance-readability"});
    const geometry=el("select",{id:"manager-appearance-geometry"});
    const font=el("select",{id:"manager-appearance-font"});
    const textSize=el("select",{id:"manager-appearance-text-size"});
    const effects=el("select",{id:"manager-appearance-effects","aria-describedby":"manager-effects-hint"});
    const story=el("select",{id:"manager-appearance-login-story"});
    const mark=el("select",{id:"manager-appearance-login-mark"});
    const art=el("select",{id:"manager-appearance-login-art"});
    const tabIcon=el("select",{id:"manager-appearance-tab-icon"});
    for(const [value,name] of Object.entries({standard:"آیکون اصلی",cup:"فنجان قهوه"}))
        tabIcon.append(el("option",{value},name));
    for(const [value,name] of Object.entries({none:"بدون تصویر",coast:"ساحل بوشهر",coffee:"فنجان قهوه"}))
        art.append(el("option",{value},name));
    for(const [value,name] of Object.entries({standard:"پیش‌فرض هر نقش",welcome:"خوش‌آمدگویی",bushehr:"بوشهر"}))
        story.append(el("option",{value},name));
    for(const [value,name] of Object.entries({standard:"نشان اصلی کافه‌یاب",monogram:"نشان حرف «ک»"}))
        mark.append(el("option",{value},name));
    for(const [value,name] of Object.entries({none:"بدون جلوه",motion:"حرکت کوتاه",glass:"قاب شیشه‌ای",both:"حرکت کوتاه و قاب شیشه‌ای"}))
        effects.append(el("option",{value},name));
    for(const [value,name] of Object.entries({vazir:"وزیر",system:"فونت سیستم (تاهوما)"}))
        font.append(el("option",{value},name));
    for(const [value,name] of Object.entries({standard:"پیش‌فرض",large:"درشت (۱۲٫۵٪ بزرگ‌تر)"}))
        textSize.append(el("option",{value},name));
    for(const [value,name] of Object.entries({standard:"پیش‌فرض",soft:"گرد، با سایه",flat:"کم‌گرد، بدون سایه"}))
        geometry.append(el("option",{value},name));
    for(const [value,name] of Object.entries(readings))readability.append(el("option",{value},name));
    for(const [value,name] of Object.entries(surfaces))surface.append(el("option",{value},name));
    for(const [value,name] of Object.entries(palettes))palette.append(el("option",{value},name));
    const preview=el("button",{id:"manager-appearance-preview",type:"button",class:"secondary"},"پیش‌نمایش موقت");
    const save=el("button",{id:"manager-appearance-save",type:"submit"},"ذخیرهٔ ظاهر");
    const reset=el("button",{id:"manager-appearance-reset",type:"button",class:"secondary"},"بازنشانی ظاهر");
    const sample=el("div",{id:"manager-appearance-sample",class:"ui13-brand-sample",hidden:""});
    const status=el("p",{id:"manager-appearance-status",role:"status"});
    function field(control,label,hint){
        const group=el("div",{class:"ui13-appearance-field"});
        group.append(el("label",{for:control.id},label),control);
        if(hint)group.append(hint);
        return group;
    }
    const actions=el("div",{class:"ui13-appearance-actions"});
    actions.append(preview,save,reset);
    form.append(
        field(surface,"پنل"),field(palette,"رنگ"),field(primary,"رنگ اصلی"),field(accent,"رنگ مکمل"),field(menu,"رنگ منو"),field(card,"رنگ کارت"),field(chart,"رنگ نمودار"),
        field(readability,"خوانایی متن"),field(geometry,"گردی و سایه"),field(font,"فونت"),field(textSize,"اندازهٔ متن"),
        field(effects,"جلوه‌های بصری",el("small",{id:"manager-effects-hint"},"اگر کاهش حرکت را در دستگاه فعال کرده باشید، حرکت پخش نمی‌شود.")),
        field(story,"عنوان و شعار ورود"),field(mark,"نشان ورود"),field(art,"تصویر تزئینی ورود"),field(tabIcon,"آیکون زبانهٔ مرورگر"),
        actions);
    panel.append(title,el("p",{},"پیش‌نمایش فقط برای شماست. با ذخیره، ظاهر نقش انتخاب‌شده در بارگذاری بعدی تغییر می‌کند."),form,sample,status);
    let epoch=0, busy=false, loaded=false, rows=new Map(), displayedSurface=null;
    const controls=[surface,palette,primary,accent,menu,card,chart,readability,geometry,font,textSize,effects,story,mark,art,tabIcon,preview,save,reset];
    const available=()=>document.body.dataset.role==="manager"&&!account.hidden&&!document.hidden;
    const current=g=>g===epoch&&available()&&!panel.hidden;
    function state(value){busy=value;for(const control of controls)control.disabled=value||!loaded;}
    function invalidateSettings(message){
        loaded=false;rows.clear();displayedSurface=null;sample.hidden=true;sample.replaceChildren();status.textContent=message;
    }
    function clear(){
        epoch++;invalidateSettings("");panel.hidden=true;nav.setAttribute("aria-expanded","false");
        state(false);
    }
    function sync(){
        if(!available()){clear();nav.remove();panel.remove();}
        else if(!nav.isConnected)account.append(nav,panel);
    }
    new MutationObserver(sync).observe(account,{attributes:true,attributeFilter:["hidden"]});
    new MutationObserver(sync).observe(document.body,{attributes:true,attributeFilter:["data-role"]});
    window.addEventListener("pagehide",clear);
    window.addEventListener("pageshow",e=>{if(e.persisted)sync();});
    document.addEventListener("visibilitychange",sync);
    sync();
    function draw(isTemporary){
        const row=rows.get(surface.value);
        if(!row)return;
        if(!isTemporary){displayedSurface=surface.value;palette.value=row.palette.id;primary.value=row.primaryPreset??"base";accent.value=row.accentPreset??"base";menu.value=row.menuPreset;card.value=row.cardPreset;chart.value=row.chartPreset;readability.value=row.readability;geometry.value=row.geometry;font.value=row.fontFamily;textSize.value=row.textSize;effects.value=row.effects;story.value=row.storyPreset;mark.value=row.markPreset;art.value=row.artPreset;tabIcon.value=row.tabIconPreset;}
        sample.hidden=!paint(sample,row.palette,row.readability,row.geometry,row.fontFamily,row.textSize,row.effects,row.accent,row.accentPreset,{menu:row.menu,card:row.card,chart:row.chart});
        renderSample(row,surfaces[surface.value]+" · "+(isTemporary?"پیش‌نمایش موقت":"ظاهر ذخیره‌شده"));
    }
    function renderSample(row,label){
        if(!validIdentity(row.storyPreset,row.markPreset)||!validArt(row.artPreset)||!validTabIcon(row.tabIconPreset)){sample.hidden=true;return;}
        const [title,slogan]=identityCopy(row.surface,row.storyPreset);
        const copy=el("div",{class:"ui13-preview-identity"});
        copy.append(makeLoginMark(row.markPreset),el("strong",{class:"ui13-preview-headline"},title));
        if(slogan)copy.append(el("p",{class:"ui13-login-slogan"},slogan));
        const illustration=makeLoginArt(row.artPreset);
        if(illustration)copy.append(illustration);
        const tab=el("span",{class:"ui13-preview-tab-icon"},"آیکون زبانه");
        tab.prepend(el("img",{src:tabIconPath(row.tabIconPreset),width:"20",height:"20",alt:""}));
        copy.append(tab);
        sample.replaceChildren(el("strong",{},label),copy,el("span",{class:"ui13-brand-example"},"نمونهٔ دکمه"),el("span",{class:"ui13-accent-example"},"نمونهٔ رنگ مکمل"));
        {
            const surfaces=el("div",{class:"ui13-preview-surfaces"});
            surfaces.append(
                el("span",{class:"ui13-preview-selected-menu"},"نمونهٔ منوی انتخاب‌شده"),
                el("span",{class:"ui13-preview-card"},"نمونهٔ کارت"));
            sample.append(surfaces);
            const chart=el("div",{class:"ui13-preview-chart"},"نمونهٔ رنگ نمودار");
            chart.append(el("span",{"aria-hidden":"true"}),el("span",{"aria-hidden":"true"}));
            sample.append(chart);
        }
    }
    // Base component colors must agree with the corresponding composed palette pair.
    // Nonbase presets remain independently selected stock colors.
    const basePairsMatch=row=>[
        ["menu","menuPreset","primary","onPrimary"],
        ["card","cardPreset","surface","text"],
        ["chart","chartPreset","primary","onPrimary"]
    ].every(([component,preset,background,foreground])=>row[preset]!=="base"||["dark","light"].every(mode=>
        row[component][mode].color.toLowerCase()===row.palette[mode][background].toLowerCase()&&
        row[component][mode].onColor.toLowerCase()===row.palette[mode][foreground].toLowerCase()));
    const good=row=>row&&typeof row.surface==="string"&&Object.hasOwn(surfaces,row.surface)&&Number.isSafeInteger(row.revision)&&row.revision>=0&&row.revision<=2147483647&&
        paletteShape(row.palette)&&accentShape(row.accent)&&valid(row.palette)&&validAccent(row.accent)&&validColorPreset(row.primaryPreset)&&validColorPreset(row.accentPreset)&&[row.menuPreset,row.cardPreset,row.chartPreset].every(validColorPreset)&&[row.menu,row.card,row.chart].every(accentShape)&&validReadability(row.readability)&&validGeometry(row.geometry)&&validTypography(row.fontFamily,row.textSize)&&validEffects(row.effects)&&typeof row.storyPreset==="string"&&validIdentity(row.storyPreset,row.markPreset)&&validArt(row.artPreset)&&typeof row.tabIconPreset==="string"&&validTabIcon(row.tabIconPreset)&&typeof row.palette.id==="string"&&Object.hasOwn(palettes,row.palette.id)&&basePairsMatch(row);
    async function read(g){
        // A permission change or a failed conflict refresh must never leave the
        // old role configuration editable or a stale preview visible.
        if(!current(g))return false;
        invalidateSettings("در حال دریافت تنظیمات…");
        const response=await call("/settings");
        if(!current(g))return false;
        if(response.status===401){onUnauthorized();return false;}
        if(response.status!==200){invalidateSettings(response.status===403?"این حساب مجوز تنظیم سراسری ظاهر را ندارد.":"تنظیمات دریافت نشد.");return false;}
        const data=await response.json();
        if(!current(g))return false;
        if(!exact(data,"settings")||!Array.isArray(data.settings)||data.settings.length!==4||
            !data.settings.every(row=>exact(row,storedKeys)&&good(row)))throw Error();
        rows=new Map(data.settings.map(x=>[x.surface,x]));
        if(rows.size!==4)throw Error();
        loaded=true;draw(false);return true;
    }
    nav.addEventListener("click",async()=>{
        if(busy||!available())return;
        if(!panel.hidden){clear();nav.focus();return;}
        panel.hidden=false;title.focus();nav.setAttribute("aria-expanded","true");
        const g=++epoch;state(true);status.textContent="در حال دریافت تنظیمات…";
        try{if(await read(g))status.textContent="";}
        catch{if(current(g))status.textContent="تنظیمات دریافت نشد.";}
        finally{if(current(g))state(false);}
    });
    // APPEARANCE_DRAFT_NOTICE_BEGIN
    function draftAppearanceValues(){
        return {palette:palette.value,primaryPreset:primary.value,accentPreset:accent.value,menuPreset:menu.value,cardPreset:card.value,chartPreset:chart.value,
            readability:readability.value,geometry:geometry.value,fontFamily:font.value,textSize:textSize.value,effects:effects.value,
            storyPreset:story.value,markPreset:mark.value,artPreset:art.value,tabIconPreset:tabIcon.value};
    }
    function unsavedAppearance(name){
        const row=rows.get(name);
        return !!row&&!matches(row,draftAppearanceValues());
    }
    function editAppearanceDraft(){
        sample.hidden=true;
        status.textContent=unsavedAppearance(displayedSurface)?"تغییرات این ظاهر هنوز ذخیره نشده است.":"";
    }
    function changeAppearanceSurface(){
        const previous=displayedSurface;
        const discarded=previous!==null&&previous!==surface.value&&unsavedAppearance(previous);
        draw(false);
        status.textContent=discarded?"تغییرات ذخیره‌نشدهٔ ظاهر «"+surfaces[previous]+"» کنار گذاشته شد؛ ظاهر ذخیره‌شدهٔ نقش انتخابی نمایش داده می‌شود.":"";
    }
    surface.addEventListener("change",changeAppearanceSurface);
    for(const control of [palette,primary,accent,menu,card,chart,readability,geometry,font,textSize,effects,story,mark,art,tabIcon])control.addEventListener("change",editAppearanceDraft);
    // APPEARANCE_DRAFT_NOTICE_END
    preview.addEventListener("click",()=>void action("preview"));
    reset.addEventListener("click",()=>void action("reset"));
    form.addEventListener("submit",e=>{e.preventDefault();void action("save");});
    async function action(kind){
        if(!loaded||busy||!available()||panel.hidden)return;
        const g=epoch,name=surface.value,currentRow=rows.get(name);
        if(!currentRow)return;
        if(kind!=="preview"&&currentRow.revision===2147483647){status.textContent="نسخهٔ تنظیمات قابل تغییر نیست.";return;}
        const initiator={preview,save,reset}[kind];
        const restoreFocus=document.activeElement===initiator;
        const data={surface:name};
        if(kind!=="reset"){data.palette=palette.value;data.primaryPreset=primary.value;data.accentPreset=accent.value;data.menuPreset=menu.value;data.cardPreset=card.value;data.chartPreset=chart.value;data.readability=readability.value;data.geometry=geometry.value;data.fontFamily=font.value;data.textSize=textSize.value;data.effects=effects.value;data.storyPreset=story.value;data.markPreset=mark.value;data.artPreset=art.value;data.tabIconPreset=tabIcon.value;}
        if(kind!=="preview")data.revision=currentRow.revision;
        state(true);status.textContent="در حال ارسال…";
        try{
            const r=await call("/"+kind,data);
            if(!current(g))return;
            if(r.status===401){invalidateSettings("");onUnauthorized();return;}
            if(r.status===403){invalidateSettings("این حساب مجوز تنظیم سراسری ظاهر را ندارد.");return;}
            if(r.status===409){
                if(await read(g))status.textContent="تنظیمات تغییر کرده بود. نسخهٔ تازه بارگیری شد؛ دوباره انتخاب کنید.";
                return;
            }
            if(r.status!==200){
                if(r.status>=500||(r.status>=200&&r.status<300))invalidateSettings("پاسخ قطعی دریافت نشد؛ تنظیمات را دوباره باز کنید.");
                else status.textContent="درخواست انجام نشد.";
                return;
            }
            const row=await r.json();
            if(!current(g))return;
            if(!row||row.surface!==name||!valid(row.palette))throw Error();
            if(kind==="preview"){
                // Preview has no persisted revision, but every other property must
                // be well formed before displaying it as an approved temporary sample.
                if(!exact(row,previewKeys)||row.persisted!==false||
                    !good({...row,revision:currentRow.revision})||!matches(row,data))throw Error();
                sample.hidden=!paint(sample,row.palette,row.readability,row.geometry,row.fontFamily,row.textSize,row.effects,row.accent,row.accentPreset,{menu:row.menu,card:row.card,chart:row.chart});
                renderSample(row,surfaces[name]+" · پیش‌نمایش موقت");
                status.textContent="پیش‌نمایش ذخیره نشده است.";
            }else{
                // The authoritative writer increments the exact expected revision by
                // one. A stale/malformed 200 cannot establish that a write succeeded.
                if(!exact(row,storedKeys)||!good(row)||
                    row.revision!==currentRow.revision+1||!matches(row,kind==="reset"?defaults:data))throw Error();
                rows.set(name,row);draw(false);
                if(name==="manager")void applyBrand("manager");
                status.textContent=kind==="reset"?"ظاهر پیش‌فرض بازیابی شد.":"ظاهر ذخیره شد.";
            }
        }catch{if(current(g))invalidateSettings("پاسخ قطعی دریافت نشد؛ تنظیمات را دوباره باز کنید.");}
        finally{
            if(current(g)){
                state(false);
                // Native disabling may clear focus. Do not steal it if the person moved elsewhere.
                if(restoreFocus&&document.activeElement===document.body&&!initiator.disabled)
                    initiator.focus({preventScroll:true});
            }
        }
    }
}
