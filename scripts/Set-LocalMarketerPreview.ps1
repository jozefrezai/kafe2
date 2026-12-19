param([Parameter(Mandatory)][string]$out)
$ErrorActionPreference='Stop'
$repoRoot=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$artifactRoot=(Resolve-Path -LiteralPath (Join-Path $repoRoot 'artifacts')).Path
$out=(Resolve-Path -LiteralPath $out).Path
if(!$out.StartsWith($artifactRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or
   (Split-Path -Leaf $out) -cne 'wwwroot'){
 throw 'The preview overlay is restricted to a copied wwwroot under the excluded local artifacts directory.'
}
if(!(Test-Path -LiteralPath (Join-Path $out 'ops.html'))){throw 'Publish not ready'}
function Replace-One([string]$s,[string]$pat,[string]$with){
  $r=[regex]::new($pat)
  $m=$r.Matches($s)
  if($m.Count -ne 1){throw "Expected exactly one match: $pat, got $($m.Count)"}
  return $s.Substring(0,$m[0].Index)+$with+$s.Substring($m[0].Index+$m[0].Length)
}
$html=[IO.File]::ReadAllText((Join-Path $out 'ops.html'))
$html=Replace-One $html '</head>' '<link rel="stylesheet" href="/marketer-login-v2.css"></head>'
$html=Replace-One $html '/ops\.js\?v=states(?:-dashboard(?:-labels(?:-role1)?)?)?' '/ops-marketer-v2.js'
$html=Replace-One $html 'class="ops-page"' 'class="ops-page marketer-only"'
$html=[regex]::Replace($html,'(?s)<section id="role-signin".*?</section>\s*','')
$html=[regex]::Replace($html,'<script defer src="/ops-entry\.js\?v=\d+"></script>','')
$html=Replace-One $html '<a href="/">[^<]*</a>' ''
$html=Replace-One $html '(?s)<p class="status"(?: id="legacy-session")?>.*?</nav>\s*' @'
<section id="marketer-signin" aria-labelledby="marketer-heading">
  <aside class="marketer-story" aria-label="دربارهٔ پنل">
    <div class="story-top"><span class="story-icon" aria-hidden="true"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><path d="M5 8h12v5a4 4 0 0 1-4 4H9a4 4 0 0 1-4-4zM17 9h2a2 2 0 0 1 0 4h-2M3 20h17M8 3v2m4-2v2"/></svg></span><strong>کافه‌یاب</strong></div>
    <div class="story-text"><span class="story-eyebrow">پنل همکاران · بوشهر</span><h2>از معرفی کافه<br>تا اولین تخفیف</h2><p>شعبه‌های خودت را ثبت کن، پیشنهاد بساز و وضعیتشان را یکجا ببین.</p></div>
    <div class="story-map" aria-hidden="true"><svg viewBox="0 0 380 155" fill="none"><path d="M-25 55 130 127l89-49 61 19 111-47M5 125l92-52 149 54 116-70M43 13l61 99m53-96 81 129m44-115 62 100" stroke="#90BAFF" stroke-opacity=".36" stroke-width="1.5"/><path d="m85 107 52-28 47 20 57-41 64 23" stroke="#A7E7FF" stroke-width="3" stroke-linecap="round" stroke-dasharray="3 7"/><g fill="#071C45" stroke="#A7E7FF" stroke-width="2"><circle cx="85" cy="107" r="7"/><circle cx="305" cy="81" r="7"/></g><path d="M241 78s-21-19-21-33a21 21 0 1 1 42 0c0 14-21 33-21 33Z" fill="#DCF7FF"/><circle cx="241" cy="45" r="7" fill="#2373D4"/></svg></div>
    <span class="story-footer">پنل بازاریابی کافه‌یاب</span>
  </aside>
  <div class="marketer-auth">
    <span class="marketer-badge"><span aria-hidden="true"></span> دسترسی اختصاصی بازاریاب</span>
    <h1 id="marketer-heading">خوش اومدی!</h1>
    <p class="marketer-subtitle">برای ورود به پنل بازاریابی، مشخصات حسابت را وارد کن.</p>
    <form id="marketer-login" method="post">
      <label for="marketer-username">نام کاربری</label>
      <input id="marketer-username" name="username" autocomplete="username" autocapitalize="none" spellcheck="false" maxlength="32" dir="ltr" required>
      <label for="marketer-password">رمز عبور</label>
      <div class="marketer-password-row">
        <input id="marketer-password" name="password" type="password" autocomplete="current-password" maxlength="128" dir="ltr" required>
        <button type="button" class="secondary" id="marketer-reveal" aria-controls="marketer-password" aria-pressed="false">نمایش</button>
      </div>
      <button type="submit" id="marketer-submit">ورود به پنل <span aria-hidden="true">←</span></button>
      <p id="marketer-feedback" role="status" aria-live="polite"></p>
    </form>
    <div class="marketer-separator"><span>یا</span></div>
    <a class="marketer-google" id="marketer-google" aria-disabled="true" aria-describedby="marketer-google-note">
      <svg viewBox="0 0 24 24" width="21" height="21" aria-hidden="true"><path fill="#4285F4" d="M21.6 12.2c0-.7-.1-1.4-.2-2.1H12v4h5.3a4.5 4.5 0 0 1-2 2.9v2.6h3.2c2-1.8 3.1-4.4 3.1-7.4Z"/><path fill="#34A853" d="M12 22c2.7 0 5-1 6.6-2.4l-3.2-2.6c-.9.6-2 .9-3.4.9-2.6 0-4.8-1.7-5.6-4H3v2.7A10 10 0 0 0 12 22Z"/><path fill="#FBBC05" d="M6.4 13.9a6 6 0 0 1 0-3.8V7.4H3a10 10 0 0 0 0 9.2Z"/><path fill="#EA4335" d="M12 6.1c1.5 0 2.8.5 3.8 1.5l2.8-2.8C17 3 14.7 2 12 2a10 10 0 0 0-9 5.4l3.4 2.7A5.9 5.9 0 0 1 12 6.1Z"/></svg> ورود با حساب گوگل
    </a>
    <p id="marketer-google-note">برای ورود با گوگل، اتصال این نسخه باید فعال باشد.</p>
  </div>
</section>
<section id="marketer-workspace" hidden>
<nav class="filters" aria-label="نشست بازاریاب"><button type="button" id="ops-logout" class="secondary" hidden>خروج</button></nav>

'@
$html=Replace-One $html '<h1 id="role-title"(?: tabindex="-1")?>' '<h1 id="role-title" tabindex="-1">'
$html=Replace-One $html '</main>' '</section></main>'
$ops=[IO.File]::ReadAllText((Join-Path $out 'ops.js'))
$ops=Replace-One $ops '(?s)for\(const button of document\.querySelectorAll\("button\[data-role\]"\)\).*?\}\)\);' @'
async function configureGoogleLogin(){
    const link=$("marketer-google"), note=$("marketer-google-note");
    try {
        const response=await fetch(api+"/google/status",{cache:"no-store"});
        if(response.ok && (await response.json()).enabled===true){
            link.href=api+"/google/start";
            link.removeAttribute("aria-disabled");
            note.textContent="فقط حساب گوگلی که برای بازاریاب مجاز شده می‌تواند وارد شود.";
        }
    } catch { }
    const params=new URLSearchParams(location.search);
    if(params.get("google")==="denied"){
        $("marketer-feedback").textContent="ورود با گوگل انجام نشد یا این حساب مجاز نیست.";
        history.replaceState(null,"",location.pathname);
    }
}
configureGoogleLogin();
$("marketer-reveal").addEventListener("click", event => {
    const field = $("marketer-password"), reveal = field.type === "password";
    field.type = reveal ? "text" : "password";
    event.currentTarget.setAttribute("aria-pressed", String(reveal));
    event.currentTarget.textContent = reveal ? "پنهان" : "نمایش";
});
$("marketer-login").addEventListener("submit", async event => {
    event.preventDefault();
    if (busy) return;
    busy = true;
    const secret = $("marketer-password"), submit = $("marketer-submit"), feedback = $("marketer-feedback");
    const payload = { role:"Marketer", username:$("marketer-username").value.trim(), password:secret.value };
    submit.disabled = true;
    feedback.textContent = "در حال بررسی…";
    secret.value = "";
    secret.type = "password";
    $("marketer-reveal").setAttribute("aria-pressed","false");
    $("marketer-reveal").textContent = "نمایش";
    try {
        const session = await call("/signin", payload);
        if (session?.role !== "Marketer") {
            feedback.textContent = "نام کاربری یا رمز عبور درست نیست.";
            secret.focus();
            return;
        }
        await read();
        if (role !== "Marketer") throw new Error();
        feedback.textContent = "";
        (document.querySelector(".dash-hero h2")||$("role-title")).focus();
    } catch {
        feedback.textContent = "ورود انجام نشد. دوباره تلاش کن.";
    } finally {
        payload.password = "";
        submit.disabled = false;
        busy = false;
    }
});
'@
$ops=Replace-One $ops '(?s)(?:const expected=\{owner:"Owner",marketer:"Marketer"\}.*?role=visible\?view\.role:null;|role=view\?\.role\?\?null;)' @'
role=view?.role==="Marketer"?"Marketer":null;
    $("marketer-workspace").hidden=!role;
    $("marketer-signin").hidden=!!role;
'@
$css=@'
.ops-page.marketer-only{--login-ink:#172846;--login-soft:#546784;--login-paper:#fff;--login-input:#f6f9ff;--login-border:#c8d6ea;background:radial-gradient(ellipse at 86% 16%,#e0efff,transparent 58%),#f4f8ff;min-height:100vh}
.marketer-only .ops:has(#marketer-signin:not([hidden])){min-height:calc(100vh - 105px);max-width:1120px;display:grid;place-items:center;padding:30px 14px}
#marketer-signin{box-sizing:border-box;display:grid;grid-template-columns:1fr 1.1fr;width:min(100%,870px);border:1px solid var(--login-border);border-radius:29px;overflow:hidden;background:var(--login-paper);color:var(--login-ink);box-shadow:0 24px 80px #173a7428}
.marketer-story{min-width:0;display:grid;align-content:space-between;gap:12px;padding:clamp(24px,4.4vw,47px) clamp(22px,4vw,38px);background:radial-gradient(ellipse at 40% 14%,#266bd6,transparent 58%),linear-gradient(142deg,#173e83,#081b41);color:#fff}
.story-top{display:flex;gap:10px;align-items:center;font-size:1.15rem}.story-icon{width:39px;height:39px;border:1px solid #87bcff73;border-radius:12px;background:#a0d4ff26;display:grid;place-items:center}.story-icon svg{width:23px}
.story-eyebrow,.story-footer{font-size:.82rem;color:#c2dfff}.story-text h2{color:#fff;font-size:clamp(1.75rem,4vw,2.5rem);line-height:1.35;margin:8px 0 10px}.story-text p{color:#d8eaff;line-height:1.75;margin:0}
.story-map svg{display:block;width:100%;height:auto}.marketer-auth{min-width:0;padding:clamp(22px,5vw,47px)}
.marketer-badge{display:inline-flex;align-items:center;gap:7px;padding:4px 11px;border-radius:999px;background:#e7f2ff;color:#18549a;font-size:.8rem;font-weight:700}.marketer-badge>span{display:inline-block;width:7px;height:7px;border-radius:50%;background:#1671d2}
#marketer-heading{margin:12px 0 3px;color:var(--login-ink);font-size:clamp(1.6rem,4vw,2.2rem);line-height:1.4}
.marketer-subtitle{margin:0 0 20px;color:var(--login-soft)}
#marketer-login{display:grid;gap:7px}#marketer-login label{font-weight:700;margin-top:3px}
#marketer-login input{width:100%;box-sizing:border-box;min-width:0;min-height:47px;background:var(--login-input);color:var(--login-ink);border:1px solid var(--kafe-control-border,var(--login-border));border-radius:12px;padding:8px 13px}
#marketer-login input:focus{border-color:var(--kafe-control-focus);outline:2px solid var(--kafe-control-focus);outline-offset:1px}
#marketer-signin :focus-visible{outline:2px solid #2876df;outline-offset:3px}
.marketer-password-row{display:grid;grid-template-columns:minmax(0,1fr) auto;gap:6px}.marketer-password-row button{min-height:47px}
#marketer-submit{margin-top:7px;min-height:48px;display:flex;justify-content:center;align-items:center;gap:10px;background:linear-gradient(115deg,#1458b7,#2877db);color:#fff;border-radius:13px;font-weight:800;box-shadow:0 5px 16px #2469bc43}
#marketer-submit:disabled{opacity:.7;cursor:wait}#marketer-feedback{color:var(--login-soft);margin:0!important;font-size:.9rem}#marketer-feedback:empty{display:none}
.marketer-separator{display:flex;gap:11px;align-items:center;color:var(--login-soft);font-size:.84rem;margin:14px 0}
.marketer-separator::before,.marketer-separator::after{content:"";flex:1;height:1px;background:var(--login-border)}
.marketer-google{box-sizing:border-box;display:flex;justify-content:center;align-items:center;gap:9px;min-height:46px;color:var(--login-ink);border:1px solid var(--login-border);border-radius:12px;font-weight:700;text-decoration:none}
.marketer-google[aria-disabled=true]{opacity:.64;cursor:not-allowed}.marketer-google[href]:hover{background:var(--login-input);border-color:#3080d8}
#marketer-google-note{font-size:.77rem;line-height:1.55;margin:7px 0 0;color:var(--login-soft)}
#marketer-signin[hidden],#marketer-workspace[hidden]{display:none!important}
:root[data-theme="dark"] .ops-page.marketer-only{--login-paper:#142137;--login-ink:#e7f0ff;--login-soft:#b0c2e0;--login-input:#172941;--login-border:#436080;background:#0b1528}
@media(max-width:670px){#marketer-signin{grid-template-columns:1fr;border-radius:19px}.marketer-story{padding:17px 22px;gap:0;display:flex;justify-content:space-between;align-items:center}.story-map,.story-text{display:none}.story-footer{font-size:.72rem}.marketer-auth{padding:22px}.marketer-only .ops:has(#marketer-signin:not([hidden])){min-height:0;padding:16px 9px}}
@media(prefers-reduced-motion:no-preference){.marketer-google,#marketer-submit{transition:background .16s ease,border-color .16s ease}}
'@
[IO.File]::WriteAllText((Join-Path $out 'ops.html'),$html,[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $out 'index.html'),$html,[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $out 'ops-marketer-v2.js'),$ops,[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $out 'marketer-login-v2.css'),$css,[Text.UTF8Encoding]::new($false))
node --check (Join-Path $out 'ops-marketer-v2.js')
if($LASTEXITCODE){throw 'Invalid JS'}
