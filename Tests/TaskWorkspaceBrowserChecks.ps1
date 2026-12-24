[CmdletBinding()]
param([Parameter(Mandatory)][string]$BaseUrl, [Parameter(Mandatory)][Guid]$ProjectId,
    [Parameter(Mandatory)][Guid]$TaskId, [Parameter(Mandatory)][string]$CurrentUserId)
$ErrorActionPreference = 'Stop'
if ($BaseUrl -notmatch '^https://127\.0\.0\.1:\d+$' -or $env:WORKFLOW_BROWSER_CERT_SPKI -notmatch '^[A-Za-z0-9+/]{43}=$' -or [string]::IsNullOrWhiteSpace($env:WORKFLOW_BROWSER_COOKIE)) { throw 'A pinned isolated HTTPS server and authenticated cookie are required.' }
if ($CurrentUserId -notmatch '^[a-f0-9]{32}$') { throw 'An owned QA account identity is required.' }
$chromePath = 'C:\Program Files\Google\Chrome\Application\chrome.exe'
if (-not (Test-Path -LiteralPath $chromePath)) { throw 'Chrome is required for optional collaboration browser checks.' }
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start(); $debugPort = $probe.LocalEndpoint.Port; $probe.Stop()
$profile = Join-Path ([IO.Path]::GetTempPath()) ('workflow-task-workspace-' + [Guid]::NewGuid().ToString('N'))
$chrome = Start-Process $chromePath -WindowStyle Hidden -PassThru -ArgumentList @('--headless=new', "--ignore-certificate-errors-spki-list=$env:WORKFLOW_BROWSER_CERT_SPKI", '--remote-debugging-address=127.0.0.1', "--remote-debugging-port=$debugPort", "--user-data-dir=$profile", '--no-first-run', '--no-default-browser-check', 'about:blank')
$socket = [Net.WebSockets.ClientWebSocket]::new()
$script:messageId = 0
$script:passed = 0
function Cdp($method, $parameters) {
    $timeout = [Threading.CancellationTokenSource]::new(15000)
    $script:messageId++; $id = $script:messageId
    $bytes = [Text.Encoding]::UTF8.GetBytes((@{id=$id;method=$method;params=$parameters} | ConvertTo-Json -Depth 30 -Compress))
    $socket.SendAsync([ArraySegment[byte]]::new($bytes),[Net.WebSockets.WebSocketMessageType]::Text,$true,$timeout.Token).GetAwaiter().GetResult() | Out-Null
    do {
        $stream = [IO.MemoryStream]::new()
        do { $buffer=New-Object byte[] 65536; $received=$socket.ReceiveAsync([ArraySegment[byte]]::new($buffer),$timeout.Token).GetAwaiter().GetResult();$stream.Write($buffer,0,$received.Count) } while(-not $received.EndOfMessage)
        $reply = [Text.Encoding]::UTF8.GetString($stream.ToArray()) | ConvertFrom-Json
        $stream.Dispose()
    } while($reply.id -ne $id)
    $timeout.Dispose()
    if ($reply.error) { throw ('CDP failed: ' + $method) }
    return $reply.result
}
function Eval($expression) {
    $result = Cdp 'Runtime.evaluate' @{expression=$expression;returnByValue=$true;awaitPromise=$true}
    if ($result.exceptionDetails) { throw ('Browser evaluation failed: ' + $result.exceptionDetails.text) }
    return $result.result.value
}
function OpenPage($path) {
    Cdp 'Page.navigate' @{url=($BaseUrl + $path)} | Out-Null
    Start-Sleep -Milliseconds 150
    Eval 'new Promise(resolve=>{function wait(){if(document.readyState==="complete"&&document.querySelector("main"))document.fonts.ready.then(()=>resolve(true));else setTimeout(wait,30)}wait()})' | Out-Null
}
function Check($ok, $label) {
    if (-not $ok) { throw ('FAIL: ' + $label) }
    $script:passed++; Write-Output ('PASS: Task workspace browser ' + $label)
}
function WaitPage {
    Start-Sleep -Milliseconds 350
    Eval 'new Promise(resolve=>{function wait(){if(document.readyState==="complete"&&document.querySelector("main"))resolve(true);else setTimeout(wait,30)}wait()})' | Out-Null
}
try {
    for ($i=0;$i -lt 30;$i++) {
        try { $targets=Invoke-RestMethod "http://127.0.0.1:$debugPort/json/list" -TimeoutSec 1; break } catch { Start-Sleep -Milliseconds 100 }
    }
    $page=$targets | Where-Object type -eq 'page' | Select-Object -First 1
    $socket.ConnectAsync([Uri]$page.webSocketDebuggerUrl,[Threading.CancellationToken]::None).GetAwaiter().GetResult() | Out-Null
    Cdp 'Page.enable' @{} | Out-Null
    Cdp 'Network.enable' @{} | Out-Null
    $cookie = Cdp 'Network.setCookie' @{name='.WorkFlow.Identity';value=$env:WORKFLOW_BROWSER_COOKIE;url=$BaseUrl;secure=$true;httpOnly=$true;sameSite='Lax'}
    if (-not $cookie.success) { throw 'Authenticated browser cookie was rejected.' }
    foreach ($width in @(1440,768,390,320)) {
        foreach ($theme in @('light','dark')) {
            Cdp 'Emulation.setDeviceMetricsOverride' @{width=$width;height=900;deviceScaleFactor=1;mobile=$false} | Out-Null
            OpenPage ('/Tasks/Details/' + $TaskId + '?projectId=' + $ProjectId)
            Eval ('localStorage.setItem("workflow-theme","' + $theme + '");document.documentElement.dataset.theme="' + $theme + '"') | Out-Null
            Check (Eval '!!document.querySelector("[data-task-workspace]") && !!document.querySelector(".pen-workspace-main") && !!document.querySelector(".pen-workspace-side")') "two-section detail at $width px $theme"
            $fits = Eval 'document.documentElement.scrollWidth<=innerWidth+1'
            if (-not $fits) {
                $overflow = Eval 'JSON.stringify([...document.querySelectorAll("body *")].map(e=>({tag:e.tagName,cls:e.className?.baseVal??e.className,left:Math.round(e.getBoundingClientRect().left),right:Math.round(e.getBoundingClientRect().right),width:Math.round(e.getBoundingClientRect().width),scroll:e.scrollWidth})).filter(x=>x.right>innerWidth+1||x.left< -1).slice(0,12))'
                Write-Output ("Overflow details at {0} px {1}: {2}" -f $width, $theme, $overflow)
            }
            Check $fits "detail fits viewport at $width px $theme"
            Check (Eval '!!document.querySelector("#subtasks form input[name=__RequestVerificationToken]") && !!document.querySelector(".pen-workspace-side .pen-kind svg")') "inline subtasks and kind at $width px $theme"
            OpenPage ('/Subtasks?taskId=' + $TaskId)
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth+1 && !!document.querySelector(".pen-sidebar") && !!document.querySelector(".pen-topbar") && !!document.querySelector("#subtasks input[name=title]")') "standalone subtasks and shell at $width px $theme"
            OpenPage ('/ProjectReports/Index/' + $ProjectId)
            Check (Eval 'document.documentElement.scrollWidth<=innerWidth+1 && document.querySelectorAll(".pen-report-stats dd").length===3 && !!document.querySelector(".pen-report-ring") && document.querySelectorAll(".pen-report-bar progress").length===8') "project charts at $width px $theme"
            OpenPage ('/Tasks/Details/' + $TaskId + '?projectId=' + $ProjectId)
            Check (Eval '!!document.querySelector("[data-comment-form] textarea") && !!document.querySelector("[data-mention-picker]") && !!document.querySelector("[data-attachment-drop] input[type=file]")') "comment mention and upload controls at $width px $theme"
            Check (Eval '!!document.querySelector("[data-follow-toggle] input[name=__RequestVerificationToken]") && !!document.querySelector("[data-copy-task-link]")') "follow and copy controls at $width px $theme"
            Check (Eval 'document.querySelectorAll("[data-activity-filter] button").length===3') "activity filters at $width px $theme"
            Eval 'document.querySelector("[data-filter=comments]").click()' | Out-Null
            Check (Eval '[...document.querySelectorAll("[data-activity-kind=changes]")].every(x=>x.hidden) && document.querySelector("[data-filter=comments]").getAttribute("aria-pressed")==="true"') "activity filter limits visible changes at $width px $theme"
            OpenPage ('/Tasks?projectId=' + $ProjectId)
            Eval 'document.querySelector("[data-quick-create]").click()' | Out-Null
            Check (Eval 'new Promise(resolve=>{const started=Date.now();function wait(){const d=document.querySelector("[data-quick-dialog]");if(d?.open){const r=d.getBoundingClientRect();resolve(r.left>=0&&r.right<=innerWidth+1&&r.top>=0&&r.bottom<=innerHeight+1&&document.activeElement.name==="Title"&&d.querySelectorAll("select[name=Kind] option").length===4&&d.querySelectorAll("select[name=Priority] option").length===4&&!!d.querySelector("input[name=DueDate]"))}else if(Date.now()-started>12000)resolve(false);else setTimeout(wait,40)}wait()})') "quick modal fits and focuses title at $width px $theme"
            Eval 'document.querySelector("[data-close-quick]").click()' | Out-Null
            Check (Eval 'new Promise(resolve=>{const started=Date.now();function wait(){if(!document.querySelector("[data-quick-dialog]").open&&document.activeElement.matches("[data-quick-create]"))resolve(true);else if(Date.now()-started>2000)resolve(false);else setTimeout(wait,20)}wait()})') "quick close restores focus at $width px $theme"
        }
    }
    Cdp 'Emulation.setDeviceMetricsOverride' @{width=320;height=900;deviceScaleFactor=1;mobile=$false} | Out-Null
    OpenPage '/Notifications'
    Check (Eval '(()=>{const list=document.querySelector("[data-notification-list]");if(!list)return false;const row=document.createElement("article");row.className="pen-notification-row is-unread";const content=document.createElement("div");const link=document.createElement("a");link.href="#";link.textContent="UzunBildirim".repeat(50);content.append(link);const form=document.createElement("form");const button=document.createElement("button");button.type="button";button.className="pen-button pen-secondary";button.textContent="Okundu";form.append(button);row.append(content,form);list.append(row);const r=row.getBoundingClientRect(),b=button.getBoundingClientRect();const fits=document.documentElement.scrollWidth<=innerWidth+1&&b.left>=r.left-1&&b.right<=r.right+1;row.remove();return fits})()') 'long notification and read action fit at 320 px'
    OpenPage ('/Tasks/Details/' + $TaskId + '?projectId=' + $ProjectId)
    Eval 'document.querySelector("[data-follow-toggle] button").click()' | Out-Null
    WaitPage
    Check (Eval 'document.querySelector("[data-follow-toggle] input[name=follow]").value==="false"') 'browser follows task through protected form'
    Eval 'document.querySelector("[data-follow-toggle] button").click()' | Out-Null
    WaitPage
    Check (Eval 'document.querySelector("[data-follow-toggle] input[name=follow]").value==="true"') 'browser unfollows task through protected form'
    Eval 'document.querySelector("[data-comment-form] textarea").value="QA browser comment";document.querySelector("[data-comment-form] button[type=submit]").click()' | Out-Null
    WaitPage
    Check (Eval '[...document.querySelectorAll(".pen-comment-body")].some(p=>p.textContent==="QA browser comment")') 'browser posts comment'
    Eval '(()=>{const item=[...document.querySelectorAll(".pen-activity-item")].find(e=>e.querySelector(".pen-comment-body")?.textContent==="QA browser comment");const edit=item.querySelector("details");edit.open=true;edit.querySelector("textarea").value="QA edited comment";edit.querySelector("button[type=submit]").click()})()' | Out-Null
    WaitPage
    Check (Eval '[...document.querySelectorAll(".pen-comment-body")].some(p=>p.textContent==="QA edited comment")') 'browser edits own comment'
    Eval '(()=>{const item=[...document.querySelectorAll(".pen-activity-item")].find(e=>e.querySelector(".pen-comment-body")?.textContent==="QA edited comment");item.querySelector("form[action*=DeleteComment] button").click()})()' | Out-Null
    WaitPage
    Check (Eval '![...document.querySelectorAll(".pen-comment-body")].some(p=>p.textContent==="QA edited comment")') 'browser deletes own comment'
    Eval '(()=>{const f=document.querySelector("[data-attachment-drop]");const transfer=new DataTransfer();transfer.items.add(new File(["QA browser upload"],"qa-browser.txt",{type:"text/plain"}));f.querySelector("input[type=file]").files=transfer.files;f.querySelector("button[type=submit]").click()})()' | Out-Null
    WaitPage
    Check (Eval '[...document.querySelectorAll(".pen-attachment-list li")].some(e=>e.textContent.includes("qa-browser.txt"))') 'browser uploads text attachment'
    Check (Eval 'new Promise(async resolve=>{const link=[...document.querySelectorAll(".pen-attachment-list a")].find(e=>e.textContent==="qa-browser.txt");const response=await fetch(link.href);resolve(response.ok&&(await response.text())==="QA browser upload"&&response.headers.get("content-disposition")?.includes("attachment"))})') 'browser downloads uploaded attachment'
    Eval '(()=>{const row=[...document.querySelectorAll(".pen-attachment-list li")].find(e=>e.textContent.includes("qa-browser.txt"));row.querySelector("form button").click()})()' | Out-Null
    WaitPage
    Check (Eval '![...document.querySelectorAll(".pen-attachment-list li")].some(e=>e.textContent.includes("qa-browser.txt"))') 'browser removes own attachment'
    Check (Eval '(()=>{const zone=document.querySelector("[data-attachment-drop]");const file=new File(["ek"],"ek.txt",{type:"text/plain"});const transfer=new DataTransfer();transfer.items.add(file);zone.dispatchEvent(new DragEvent("drop",{bubbles:true,cancelable:true,dataTransfer:transfer}));const selected=zone.querySelector("input[type=file]").files;return selected.length===1&&selected[0].name==="ek.txt"&&selected[0].size===2})()') 'file drop selects the provided file'
    $originalTitle = Eval 'document.querySelector("#workspace-title").value'
    Check (Eval 'new Promise(async resolve=>{const submit=async form=>{const response=await fetch(form.action,{method:"POST",body:new FormData(form)});if(!response.ok||!response.redirected||!response.url.includes("/Tasks/Details/"))throw Error("subtask redirect");const page=new DOMParser().parseFromString(await response.text(),"text/html");document.querySelector("#subtasks").replaceWith(page.querySelector("#subtasks"))};try{const create=document.querySelector("#subtasks form");create.elements.title.value="QA".repeat(60);await submit(create);const row=document.querySelector(".pen-subtask-row");if(!row||document.documentElement.scrollWidth>innerWidth+1)return resolve(false);await submit(row.querySelector(".pen-subtask-toggle").form);if(document.querySelector("#subtasks progress").value!==1)return resolve(false);const edit=document.querySelector(".pen-subtask-edit");edit.open=true;const form=edit.querySelector("form");form.elements.title.value="QA edited";await submit(form);if(document.querySelector(".pen-subtask-title").textContent!=="QA edited")return resolve(false);await submit(document.querySelector(".pen-subtask-delete").form);resolve(!document.querySelector(".pen-subtask-row"))}catch{resolve(false)}})') 'inline subtask creation, progress, editing and deletion'
    Check (Eval 'new Promise(resolve=>{const form=document.querySelector("#workspace-title").form;const input=form.querySelector("[name=value]");input.value=" ";form.requestSubmit();const started=Date.now();function wait(){if(document.querySelector("[data-workspace-error]").textContent.trim()&&!form.querySelector("[type=submit]").disabled)resolve(input.value===" ");else if(Date.now()-started>12000)resolve(false);else setTimeout(wait,50)}wait()})') 'invalid inline update preserves entered title and shows error'
    $updatedTitle = $originalTitle + ' QA'
    $updatedTitleJson = $updatedTitle | ConvertTo-Json -Compress
    Check (Eval ('new Promise(resolve=>{const form=document.querySelector("#workspace-title").form;const input=form.querySelector("[name=value]");input.value=' + $updatedTitleJson + ';form.requestSubmit();const started=Date.now();function wait(){const text=document.querySelector("[data-workspace-error]").textContent;if(text.includes("g\u00fcncellendi"))resolve(input.value===' + $updatedTitleJson + ');else if(Date.now()-started>12000)resolve(false);else setTimeout(wait,50)}wait()})')) 'inline update persists without leaving the task'
    $originalTitleJson = $originalTitle | ConvertTo-Json -Compress
    Check (Eval ('new Promise(resolve=>{const form=document.querySelector("#workspace-title").form;const input=form.querySelector("[name=value]");document.querySelector("[data-workspace-error]").textContent="";input.value=' + $originalTitleJson + ';form.requestSubmit();const started=Date.now();function wait(){const text=document.querySelector("[data-workspace-error]").textContent;if(text.includes("g\u00fcncellendi"))resolve(input.value===' + $originalTitleJson + ');else if(Date.now()-started>12000)resolve(false);else setTimeout(wait,50)}wait()})')) 'fixture title restored after inline check'
    Check (Eval '(()=>{const search=document.querySelector("[data-mention-search]");search.value="no-person-matches";search.dispatchEvent(new Event("input",{bubbles:true}));return [...document.querySelectorAll("[data-mention-options] label")].every(x=>x.hidden)})()') 'mention search filters members'
    Check (Eval ('(()=>{const picker=document.querySelector("[data-task-workspace] [data-assignee-picker]");const field=picker.querySelector("[data-assignee-select]");picker.querySelector("[data-assign-self]").click();const self=field.value==="' + $CurrentUserId + '";picker.querySelector("[data-clear-assignee]").click();return self&&field.value===""&&field.name==="value"&&!!picker.querySelector("[data-assignee-search]")&&!!picker.querySelector("[data-assignee-selection]")})()')) 'inline assignment reuses the searchable picker'
    OpenPage ('/Tasks?projectId=' + $ProjectId)
    Check (Eval 'new Promise(resolve=>{document.querySelector("[data-quick-create]").click();const start=Date.now();function wait(){if(document.querySelector("[data-quick-dialog]").open)resolve(true);else if(Date.now()-start>12000)resolve(false);else setTimeout(wait,50)}wait()})') 'quick create opens from project context'
    Check (Eval ('document.querySelector("[data-quick-dialog] select[name=ProjectId]").value==="' + $ProjectId + '"')) 'quick create keeps selected project'
    Check (Eval 'new Promise(resolve=>{const f=document.querySelector("[data-quick-create-form]");f.querySelector("[name=Title]").value="";f.requestSubmit();const start=Date.now();function wait(){if(document.querySelector("[data-quick-create-form] [role=alert]")?.textContent.includes("bo\u015f"))resolve(true);else if(Date.now()-start>12000)resolve(false);else setTimeout(wait,50)}wait()})') 'quick create preserves validation in dialog'
    Cdp 'Input.dispatchKeyEvent' @{type='keyDown';key='Escape';code='Escape';windowsVirtualKeyCode=27} | Out-Null
    Cdp 'Input.dispatchKeyEvent' @{type='keyUp';key='Escape';code='Escape';windowsVirtualKeyCode=27} | Out-Null
    Check (Eval 'new Promise(resolve=>{const started=Date.now();function wait(){if(!document.querySelector("[data-quick-dialog]").open&&document.activeElement.matches("[data-quick-create]"))resolve(true);else if(Date.now()-started>2000)resolve(false);else setTimeout(wait,20)}wait()})') 'Escape closes quick modal and restores focus'
    Eval 'document.querySelector("[data-quick-create]").click()' | Out-Null
    Check (Eval 'new Promise(resolve=>{const started=Date.now();function wait(){if(document.querySelector("[data-quick-dialog]")?.open)resolve(true);else if(Date.now()-started>12000)resolve(false);else setTimeout(wait,40)}wait()})') 'quick modal reopens after cancellation'
    Check (Eval '(()=>{const f=document.querySelector("[data-quick-create-form]");f.elements.Title.value="QA modal task";for(const [name,value] of [["Kind","1"],["Priority","3"]]){f.elements[name].value=value;f.elements[name].dispatchEvent(new Event("change",{bubbles:true}))}f.elements.DueDate.value="31.12.2028";return f.querySelector("[data-kind-field] use").getAttribute("href")==="#pen-alert"&&new URL(f.querySelector("[data-quick-full-form]").href).searchParams.get("projectId")===f.elements.ProjectId.value})()') 'selected type icon and full form keep current project'
    Eval 'document.querySelector("[data-quick-create-form]").requestSubmit()' | Out-Null
    WaitPage
    Check (Eval 'location.pathname.includes("/Tasks/Details/")&&document.querySelector("#workspace-title")?.value==="QA modal task"&&!!document.querySelector(".pen-workspace-side .kind-Bug")&&document.querySelector("#workspace-priority")?.value==="3"&&document.querySelector("#workspace-due")?.value==="31.12.2028"') 'quick modal saves selected kind priority and date through normal submit'
    if ($env:WORKFLOW_BROWSER_VIEWER_COOKIE) {
        Cdp 'Network.setCookie' @{name='.WorkFlow.Identity';value=$env:WORKFLOW_BROWSER_VIEWER_COOKIE;url=$BaseUrl;secure=$true;httpOnly=$true;sameSite='Lax'} | Out-Null
        OpenPage ('/Tasks/Details/' + $TaskId + '?projectId=' + $ProjectId)
        Check (Eval '!!document.querySelector("[data-task-workspace]") && !document.querySelector("[data-workspace-field]") && !document.querySelector("[data-comment-form]") && !document.querySelector("[data-attachment-drop]")') 'Viewer sees read-only task'
        Check (Eval '!!document.querySelector("#subtasks") && !document.querySelector("#subtasks form")') 'Viewer cannot edit subtasks'
    }
    Write-Output "$script:passed task workspace browser checks passed. Real Chrome DOM and viewport emulation."
} finally {
    $socket.Dispose()
    if (-not $chrome.HasExited) { Stop-Process -Id $chrome.Id -ErrorAction SilentlyContinue }
}
