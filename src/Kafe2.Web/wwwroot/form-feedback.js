"use strict";
(()=>{
    let sequence=0;
    const liveErrors=new WeakMap();
    function localMessage(el){
        const v=el.validity;
        if(v.valueMissing)return "این فیلد را تکمیل کنید.";
        if(v.typeMismatch||v.patternMismatch||v.badInput)return "مقدار واردشده با قالب این فیلد هماهنگ نیست.";
        if(v.rangeUnderflow)return "مقدار کمتر از حداقل مجاز است.";
        if(v.rangeOverflow)return "مقدار بیشتر از حداکثر مجاز است.";
        if(v.tooShort||v.tooLong)return "طول این مقدار در محدودهٔ مجاز نیست.";
        if(v.stepMismatch)return "مقدار را با گام مجاز وارد کنید.";
        return "مقدار این فیلد را بررسی کنید.";
    }
    function clear(el){
        const old=liveErrors.get(el);if(!old)return;
        old.note.remove();
        if(old.aria===null)el.removeAttribute("aria-invalid");else el.setAttribute("aria-invalid",old.aria);
        const ids=(el.getAttribute("aria-describedby")??"").split(/\s+/).filter(x=>x&&x!==old.note.id);
        if(ids.length)el.setAttribute("aria-describedby",ids.join(" "));else el.removeAttribute("aria-describedby");
        liveErrors.delete(el);
    }
    document.addEventListener("invalid",event=>{
        const el=event.target;
        if(!(el instanceof HTMLElement)||!el.matches("input,select,textarea")||el.validity.valid)return;
        // Keep the native validation/focus behavior. This is the persistent localized error.
        let current=liveErrors.get(el);
        if(!current){
            const note=document.createElement("small");note.className="field-note";note.id="invalid-field-"+(++sequence);
            note.setAttribute("role","alert");current={note,aria:el.getAttribute("aria-invalid")};liveErrors.set(el,current);
            const label=el.closest("label");(label??el).after(note);
            el.setAttribute("aria-invalid","true");
            el.setAttribute("aria-describedby",((el.getAttribute("aria-describedby")??"")+" "+note.id).trim());
        }
        current.note.textContent=localMessage(el);
    },true);
    function onEdit(event){
        const el=event.target;
        if(!liveErrors.has(el))return;
        if(el.validity.valid)clear(el);
        else liveErrors.get(el).note.textContent=localMessage(el);
    }
    document.addEventListener("input",onEdit);document.addEventListener("change",onEdit);
    document.addEventListener("reset",event=>event.target.querySelectorAll("input,select,textarea").forEach(clear));
})();