"use strict";
(() => {
    const key = "kafe2-color-mode", modes = ["auto", "light", "dark"];
    const labels = { auto: "خودکار", light: "روشن", dark: "تاریک" };
    const root = document.documentElement, button = document.getElementById("theme");
    let mode = "auto";
    function select(value) {
        mode = modes.includes(value) ? value : "auto";
        root.dataset.theme = mode;
        if (button) {
            button.setAttribute("aria-label", "ظاهر: " + labels[mode] + "؛ برای تغییر فشار دهید");
            button.title = "ظاهر: " + labels[mode];
            const caption = button.querySelector("span");
            if (caption) caption.textContent = labels[mode];
        }
    }
    try { select(localStorage.getItem(key)); } catch { select("auto"); }
    button?.addEventListener("click", () => {
        select(modes[(modes.indexOf(mode) + 1) % modes.length]);
        try { localStorage.setItem(key, mode); } catch { /* visual mode still works without storage */ }
    });
    window.addEventListener("storage", event => { if (event.key === key || event.key === null) select(event.key === null ? null : event.newValue); });
})();
