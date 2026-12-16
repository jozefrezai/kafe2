"use strict";
(() => {
    const get=id=>document.getElementById(id);
    const action=get("purchase-auth"), state=get("test-receipt");
    action.textContent="پیش‌نمایش انتخاب";
    get("test-purchase").querySelector("h3").textContent="انتخاب از منوی آزمایشی";
    action.addEventListener("click",event=>{
        event.preventDefault();event.stopImmediatePropagation();
        const item=get("order-mode"), time=get("slot-select");
        if(!time.value){state.textContent="اول یک سانس را انتخاب کن.";return;}
        if(!item.value||item.value==="credit"){state.textContent="از فهرست نوع خرید، یک آیتم از منو انتخاب کن.";return;}
        const clean=item.selectedOptions[0].textContent.replace(/^پیش‌سفارش:\s*/,"");
        state.textContent="انتخاب آزمایشی: "+clean+"، سانس "+time.selectedOptions[0].textContent+
            "، "+get("party-count").textContent+". هیچ رزرو یا پرداختی انجام نشد.";
    },true);
})();