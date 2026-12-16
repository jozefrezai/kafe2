"use strict";
const version = "kafe2-public-shell-v20";
const paths = ["/offline.html","/typography.css?v=blue-1","/discovery.css?v=blue-offline","/discovery.css?v=my-bookings-1","/theme.js?v=1","/discovery.js?v=my-bookings-1","/street-map.js","/fonts/Vazirmatn.woff2","/manifest.webmanifest?v=blue-1","/cafe-icon.svg?v=blue-1","/cafe-192.png?v=blue-1","/cafe-512.png","/app-install.js","/form-feedback.js"];
self.addEventListener("install", event => {
    event.waitUntil(caches.open(version).then(cache => cache.addAll(paths)));
});
self.addEventListener("activate", event => {
    event.waitUntil(caches.keys().then(keys => Promise.all(keys
        .filter(key => key.startsWith("kafe2-public-shell-") && key !== version).map(key => caches.delete(key)))));
});
self.addEventListener("message", event => {
    const source=event.source?.url;
    if(event.data?.type==="ACTIVATE_PUBLIC_SHELL"&&source){
        const url=new URL(source);
        if(url.origin===self.location.origin&&url.pathname==="/") event.waitUntil(self.skipWaiting());
    }
});
self.addEventListener("fetch", event => {
    const req = event.request, url = new URL(req.url);
    if (req.method !== "GET" || url.origin !== self.location.origin) return;
    if (url.pathname === "/api" || url.pathname.startsWith("/api/")) return;
    if (req.mode === "navigate") {
        if (url.pathname !== "/") return;
        event.respondWith(fetch(req).catch(async () => await caches.match("/offline.html") || Response.error()));
        return;
    }
    if (!paths.includes(url.pathname + url.search)) return;
    event.respondWith(fetch(req).catch(async () => await caches.match(req) || Response.error()));
});